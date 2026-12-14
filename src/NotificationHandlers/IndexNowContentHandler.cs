using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Extensions;
using Webwonders.Baseline.SEO.Configuration;
using Webwonders.Baseline.SEO.Services;

namespace Webwonders.Baseline.SEO.NotificationHandlers;

/// <summary>
/// Sends the URLs that changed when pages are published, unpublished, moved, trashed or deleted.
/// For a publish or move, the URLs of the page and everything below it are read before and after the change, and
/// only the difference is sent, plus the published page itself. That covers renames, hidden pages and pages that
/// come back with their parent. URLs that stop working are read in the "-ing" notification, while the page is still
/// in the published cache.
/// </summary>
public class IndexNowContentHandler(
    IndexNowUrlCollector collector,
    IndexNowSubmitter submitter,
    IDocumentNavigationQueryService navigationQueryService,
    AppCaches appCaches,
    IOptionsMonitor<IndexNowSettings> settings,
    ILogger<IndexNowContentHandler> logger) :
    INotificationHandler<ContentPublishingNotification>,
    INotificationHandler<ContentPublishedNotification>,
    INotificationHandler<ContentUnpublishingNotification>,
    INotificationHandler<ContentUnpublishedNotification>,
    INotificationHandler<ContentMovingNotification>,
    INotificationHandler<ContentMovedNotification>,
    INotificationHandler<ContentMovingToRecycleBinNotification>,
    INotificationHandler<ContentMovedToRecycleBinNotification>,
    INotificationHandler<ContentDeletingNotification>
{
    private const string Prefix = "Webwonders.Baseline.SEO.IndexNow.";
    private const string BeforeStateKey = Prefix + "Before";
    private const string RemovedStateKey = Prefix + "Removed";
    private const string SentStateKey = Prefix + "Sent";

    // A branch publish does not share notification state between Publishing and Published, so the URLs from
    // before a publish are kept in the runtime cache instead.
    private const string PublishingCacheKeyPrefix = Prefix + "Publishing:";
    private const string BeforeCacheKeyPrefix = Prefix + "Before:";
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);

    public void Handle(ContentPublishingNotification notification) => Run(notification, () =>
    {
        var entities = notification.PublishedEntities.ToArray();
        foreach (var content in entities)
        {
            appCaches.RuntimeCache.Insert(PublishingCacheKeyPrefix + content.Key, () => true, CacheTime);
        }

        // In a branch publish the pages below the root were already read together with the root.
        var roots = entities.Where(content => !HasAncestorBeingPublished(content.Key)).Select(content => content.Key);
        foreach (var (key, urls) in collector.GetUrls(roots, includeDescendants: true))
        {
            appCaches.RuntimeCache.Insert(BeforeCacheKeyPrefix + key, () => urls, CacheTime);
        }
    });

    public void Handle(ContentPublishedNotification notification) => Run(notification, () =>
    {
        // Sorting raises Published without Publishing, and so do pages that come back with their parent.
        // Sorting changes nothing to send, and the parent covers the pages below it.
        var published = notification.PublishedEntities
            .Where(content => Take(PublishingCacheKeyPrefix + content.Key) is not null)
            .ToArray();

        var updated = new HashSet<string>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var after = new Dictionary<Guid, PageUrl[]>();

        foreach (var content in published.Where(content => !after.ContainsKey(content.Key)))
        {
            foreach (var (key, urls) in collector.GetUrls([content.Key], includeDescendants: true))
            {
                if (after.TryAdd(key, urls))
                {
                    Compare(Take(BeforeCacheKeyPrefix + key) as PageUrl[] ?? [], urls, updated, removed);
                }
            }
        }

        // The published pages changed, so they go out even when their URL stayed the same.
        foreach (var content in published)
        {
            if (!after.TryGetValue(content.Key, out var urls))
            {
                continue;
            }

            HashSet<string>? cultures = content.ContentType.VariesByCulture()
                ? content.PublishedCultures.Where(culture => notification.HasPublishedCulture(content, culture)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : null;

            updated.UnionWith(urls
                .Where(url => cultures is null || (url.Culture is not null && cultures.Contains(url.Culture)))
                .Select(url => url.Url));
        }

        // Unpublishing the last culture raises Unpublished first, which already sent these.
        removed.ExceptWith(StateSet(notification, SentStateKey));
        Submit(notification, updated, removed);
    });

    public void Handle(ContentUnpublishingNotification notification) => Run(notification, () =>
        StoreRemoved(notification, notification.UnpublishedEntities.Select(content => content.Key)));

    public void Handle(ContentUnpublishedNotification notification) => Run(notification, () =>
        Submit(notification, [], TakeRemoved(notification)));

    // A restored page comes back unpublished, so restoring from the recycle bin sends nothing.
    public void Handle(ContentMovingNotification notification) => Run(notification, () =>
        notification.State[BeforeStateKey] = collector.GetUrls(notification.MoveInfoCollection.Select(move => move.Entity.Key), includeDescendants: true));

    public void Handle(ContentMovedNotification notification) => Run(notification, () =>
    {
        if (!notification.State.TryGetValue(BeforeStateKey, out var value) || value is not Dictionary<Guid, PageUrl[]> before)
        {
            return;
        }

        notification.State.Remove(BeforeStateKey);
        var after = collector.GetUrls(notification.MoveInfoCollection.Select(move => move.Entity.Key), includeDescendants: true);

        var updated = new HashSet<string>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in before.Keys.Union(after.Keys))
        {
            Compare(before.GetValueOrDefault(key) ?? [], after.GetValueOrDefault(key) ?? [], updated, removed);
        }

        Submit(notification, updated, removed);
    });

    // Trashing does not unpublish, the page only stops being reachable.
    public void Handle(ContentMovingToRecycleBinNotification notification) => Run(notification, () =>
        StoreRemoved(notification, notification.MoveInfoCollection.Select(move => move.Entity.Key)));

    public void Handle(ContentMovedToRecycleBinNotification notification) => Run(notification, () =>
        Submit(notification, [], TakeRemoved(notification)));

    // Deleting a page that is not in the recycle bin shares no state with Deleted, so it is sent from here.
    public void Handle(ContentDeletingNotification notification) => Run(notification, () =>
    {
        var keys = notification.DeletedEntities.Where(content => !content.Trashed).Select(content => content.Key);
        submitter.Submit([], AllUrls(collector.GetUrls(keys, includeDescendants: true)));
    });

    // IndexNow is best effort. It must never stop an editor from publishing, moving or deleting.
    private void Run(INotification notification, Action handle)
    {
        if (!settings.CurrentValue.IsActive())
        {
            return;
        }

        try
        {
            handle();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IndexNow: handling {Notification} failed, the change itself went ahead", notification.GetType().Name);
        }
    }

    private bool HasAncestorBeingPublished(Guid key) =>
        navigationQueryService.TryGetAncestorsKeys(key, out var ancestorKeys)
        && ancestorKeys.Any(ancestorKey => appCaches.RuntimeCache.Get(PublishingCacheKeyPrefix + ancestorKey) is not null);

    private object? Take(string cacheKey)
    {
        var value = appCaches.RuntimeCache.Get(cacheKey);
        if (value is not null)
        {
            appCaches.RuntimeCache.Clear(cacheKey);
        }

        return value;
    }

    private static void Compare(PageUrl[] before, PageUrl[] after, ISet<string> updated, ISet<string> removed)
    {
        var beforeUrls = before.Select(url => url.Url).ToHashSet(StringComparer.Ordinal);
        var afterUrls = after.Select(url => url.Url).ToHashSet(StringComparer.Ordinal);
        removed.UnionWith(beforeUrls.Except(afterUrls));
        updated.UnionWith(afterUrls.Except(beforeUrls));
    }

    private void StoreRemoved(IStatefulNotification notification, IEnumerable<Guid> keys) =>
        StateSet(notification, RemovedStateKey).UnionWith(AllUrls(collector.GetUrls(keys, includeDescendants: true)));

    private static HashSet<string> TakeRemoved(IStatefulNotification notification)
    {
        var urls = StateSet(notification, RemovedStateKey);
        notification.State.Remove(RemovedStateKey);
        return urls;
    }

    private void Submit(IStatefulNotification notification, IEnumerable<string> updated, IReadOnlyCollection<string> removed)
    {
        submitter.Submit(updated, removed);
        StateSet(notification, SentStateKey).UnionWith(removed);
    }

    private static IEnumerable<string> AllUrls(Dictionary<Guid, PageUrl[]> urlsByPage) =>
        urlsByPage.Values.SelectMany(urls => urls).Select(url => url.Url);

    private static HashSet<string> StateSet(IStatefulNotification notification, string key)
    {
        if (notification.State.TryGetValue(key, out var value) && value is HashSet<string> set)
        {
            return set;
        }

        set = new HashSet<string>(StringComparer.Ordinal);
        notification.State[key] = set;
        return set;
    }
}
