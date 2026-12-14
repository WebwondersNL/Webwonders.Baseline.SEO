using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Cache;
using Webwonders.Baseline.SEO.Configuration;

namespace Webwonders.Baseline.SEO.Services;

/// <summary>
/// Hands URLs to the send queue, so publishing never waits on the search engine. Outside Production the URLs are
/// only logged.
/// </summary>
public class IndexNowSubmitter(
    IndexNowSendQueue queue,
    IHostEnvironment hostEnvironment,
    AppCaches appCaches,
    IOptionsMonitor<IndexNowSettings> settings,
    ILogger<IndexNowSubmitter> logger)
{
    private const string SentCacheKeyPrefix = "Webwonders.Baseline.SEO.IndexNow.Sent:";

    /// <param name="updated">URLs that were added or changed. One sent within the resubmit window is skipped.</param>
    /// <param name="removed">URLs that stopped working or moved. Always sent.</param>
    public void Submit(IEnumerable<string> updated, IEnumerable<string> removed)
    {
        try
        {
            var options = settings.CurrentValue;
            if (!options.IsActive())
            {
                return;
            }

            var removedUrls = removed.ToHashSet(StringComparer.Ordinal);

            // A removed page can come back right away, and that must go out too.
            foreach (var url in removedUrls)
            {
                appCaches.RuntimeCache.Clear(SentCacheKeyPrefix + url);
            }

            var toSend = removedUrls
                .Concat(updated
                    .Distinct(StringComparer.Ordinal)
                    .Where(url => !removedUrls.Contains(url) && MarkAsSent(url, options.ResubmitWindowMinutes)))
                .ToArray();

            if (toSend.Length == 0)
            {
                return;
            }

            if (!hostEnvironment.IsProduction())
            {
                logger.LogInformation(
                    "IndexNow: {Count} URLs not sent because the environment is {Environment}: {Urls}",
                    toSend.Length, hostEnvironment.EnvironmentName, toSend);
                return;
            }

            queue.Queue(new IndexNowBatch(options.Endpoint, options.Key!, toSend));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IndexNow: could not queue the URLs");
        }
    }

    /// <summary>False when the URL was already sent within the resubmit window.</summary>
    private bool MarkAsSent(string url, int windowMinutes)
    {
        if (windowMinutes <= 0)
        {
            return true;
        }

        var cacheKey = SentCacheKeyPrefix + url;
        if (appCaches.RuntimeCache.Get(cacheKey) is not null)
        {
            return false;
        }

        appCaches.RuntimeCache.Insert(cacheKey, () => true, TimeSpan.FromMinutes(windowMinutes));
        return true;
    }
}
