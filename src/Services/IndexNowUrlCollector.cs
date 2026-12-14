using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.PublishedCache;
using Umbraco.Cms.Core.Routing;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.Navigation;
using Umbraco.Cms.Core.Web;
using Umbraco.Extensions;
using Webwonders.Baseline.SEO.Configuration;

namespace Webwonders.Baseline.SEO.Services;

/// <summary>A URL to send and the culture it belongs to. The culture is null on a site without cultures.</summary>
public sealed record PageUrl(string? Culture, string Url);

/// <summary>
/// Turns published pages into the absolute URLs to send. Reads the published cache, so it gives the URLs from
/// before a change in the "-ing" notifications and the URLs from after it in the "-ed" notifications.
/// </summary>
public class IndexNowUrlCollector(
    IPublishedContentCache contentCache,
    IPublishedUrlProvider urlProvider,
    IPublishedValueFallback publishedValueFallback,
    IUmbracoContextFactory umbracoContextFactory,
    IDocumentNavigationQueryService navigationQueryService,
    IPublicAccessService publicAccessService,
    IOptionsMonitor<IndexNowSettings> settings,
    ILogger<IndexNowUrlCollector> logger)
{
    /// <summary>
    /// The URLs of the pages, and of everything below them when <paramref name="includeDescendants"/> is true.
    /// Every page visited gets an entry, an empty one when it has nothing to send. Never throws.
    /// </summary>
    public Dictionary<Guid, PageUrl[]> GetUrls(IEnumerable<Guid> keys, bool includeDescendants)
    {
        var result = new Dictionary<Guid, PageUrl[]>();
        try
        {
            var options = settings.CurrentValue;
            var hidden = new Dictionary<(Guid Key, string? Culture), bool>();

            // The URL provider needs an Umbraco context, which a background publish (scheduled publishing) has not.
            using var _ = umbracoContextFactory.EnsureUmbracoContext();

            foreach (var key in keys)
            {
                foreach (var pageKey in WithDescendants(key, includeDescendants))
                {
                    if (!result.ContainsKey(pageKey))
                    {
                        result[pageKey] = PageUrls(pageKey, options, hidden);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IndexNow: could not read the page URLs");
        }

        return result;
    }

    private IEnumerable<Guid> WithDescendants(Guid key, bool includeDescendants)
    {
        yield return key;

        if (includeDescendants && navigationQueryService.TryGetDescendantsKeys(key, out var descendantKeys))
        {
            foreach (var descendantKey in descendantKeys)
            {
                yield return descendantKey;
            }
        }
    }

    private PageUrl[] PageUrls(Guid key, IndexNowSettings options, Dictionary<(Guid Key, string? Culture), bool> hidden)
    {
        try
        {
            var page = Published(key);
            if (page is null || publicAccessService.IsProtected(page.Path).Success)
            {
                return [];
            }

            var ancestorsOrSelf = AncestorsOrSelf(page);
            if (ancestorsOrSelf.Any(p => options.ExcludedDocumentTypes.Contains(p.ContentType.Alias, StringComparer.OrdinalIgnoreCase)))
            {
                return [];
            }

            var urls = new List<PageUrl>();
            foreach (var culture in CulturesOf(ancestorsOrSelf))
            {
                if (ancestorsOrSelf.Any(p => IsHidden(p, culture, options, hidden)))
                {
                    continue;
                }

                var url = urlProvider.GetUrl(page, UrlMode.Absolute, culture);
                if (IsSendable(url, options))
                {
                    urls.Add(new PageUrl(culture, url));
                }
            }

            return [.. urls];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IndexNow: could not get the URL of page {Key}", key);
            return [];
        }
    }

    // Never the draft. The published cache follows the preview cookie, on back office requests as well.
    private IPublishedContent? Published(Guid key) => contentCache.GetById(false, key);

    /// <summary>The page's own cultures, or for an invariant page the cultures of its first variant ancestor.</summary>
    private static IEnumerable<string?> CulturesOf(IReadOnlyList<IPublishedContent> ancestorsOrSelf)
    {
        var variant = ancestorsOrSelf.FirstOrDefault(p => p.ContentType.VariesByCulture() && p.Cultures.Count > 0);
        if (variant is null)
        {
            return [null];
        }

        return variant.Cultures.Keys;
    }

    private List<IPublishedContent> AncestorsOrSelf(IPublishedContent page)
    {
        var result = new List<IPublishedContent> { page };
        if (navigationQueryService.TryGetAncestorsKeys(page.Key, out var ancestorKeys))
        {
            result.AddRange(ancestorKeys.Select(Published).WhereNotNull());
        }

        return result;
    }

    private bool IsHidden(IPublishedContent page, string? culture, IndexNowSettings options, Dictionary<(Guid Key, string? Culture), bool> hidden)
    {
        if (!hidden.TryGetValue((page.Key, culture), out var isHidden))
        {
            isHidden = options.HidePropertyAliases.Any(alias =>
                !string.IsNullOrWhiteSpace(alias)
                && page.HasProperty(alias)
                && page.Value<bool>(publishedValueFallback, alias, culture));
            hidden[(page.Key, culture)] = isHidden;
        }

        return isHidden;
    }

    private static bool IsSendable(string? url, IndexNowSettings options)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        var host = uri.Host;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".umbraco.io", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !options.ExcludedHosts.Any(e =>
            !string.IsNullOrWhiteSpace(e) && host.EndsWith(e.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
