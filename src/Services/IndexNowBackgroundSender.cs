using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Webwonders.Baseline.SEO.Services;

/// <summary>Sends the queued URLs to IndexNow, one batch at a time. Failures are logged and never retried.</summary>
public class IndexNowBackgroundSender(
    IndexNowSendQueue queue,
    IHttpClientFactory httpClientFactory,
    ILogger<IndexNowBackgroundSender> logger) : BackgroundService
{
    public const string HttpClientName = "Webwonders.Baseline.SEO.IndexNow";

    private const int MaxUrlsPerRequest = 10_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var batch in queue.ReadAllAsync(stoppingToken))
            {
                // An exception that escapes a BackgroundService stops the whole site, so every batch is caught.
                try
                {
                    await SendAsync(batch, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "IndexNow: sending {Count} URLs failed", batch.Urls.Length);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The site is shutting down. URLs still waiting are not sent.
        }
    }

    private async Task SendAsync(IndexNowBatch batch, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);

        // All URLs in one request must belong to the host that is sent with them.
        foreach (var hostGroup in batch.Urls.GroupBy(url => new Uri(url).Host, StringComparer.OrdinalIgnoreCase))
        {
            var first = new Uri(hostGroup.First());
            var keyLocation = $"{first.Scheme}://{first.Authority}/{batch.Key}.txt";

            foreach (var chunk in hostGroup.Chunk(MaxUrlsPerRequest))
            {
                // Sent with a Content-Length rather than chunked, like the IndexNow examples.
                var body = JsonSerializer.Serialize(new IndexNowRequest(hostGroup.Key, batch.Key, keyLocation, chunk), JsonOptions);
                try
                {
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    using var response = await client.PostAsync(batch.Endpoint, content, cancellationToken);
                    await LogResponseAsync(response, hostGroup.Key, chunk, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "IndexNow: sending {Count} URLs for {Host} failed", chunk.Length, hostGroup.Key);
                }
            }
        }
    }

    private async Task LogResponseAsync(HttpResponseMessage response, string host, string[] urls, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted)
        {
            logger.LogInformation(
                "IndexNow: sent {Count} URLs for {Host}, status {Status}: {Urls}",
                urls.Length, host, (int)response.StatusCode, urls);
            return;
        }

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (responseBody.Length > 500)
        {
            responseBody = responseBody[..500];
        }

        logger.LogWarning(
            "IndexNow: {Count} URLs for {Host} were refused, status {Status}, retry after {RetryAfter}: {Body}",
            urls.Length, host, (int)response.StatusCode, response.Headers.RetryAfter?.ToString() ?? "-", responseBody);
    }

    private sealed record IndexNowRequest(string Host, string Key, string KeyLocation, string[] UrlList);
}
