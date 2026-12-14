using System.Threading.Channels;

namespace Webwonders.Baseline.SEO.Services;

/// <summary>URLs to send in one go, all with the same endpoint and key.</summary>
public sealed record IndexNowBatch(string Endpoint, string Key, string[] Urls);

/// <summary>
/// URLs waiting to be sent by <see cref="IndexNowBackgroundSender"/>. IndexNow has its own queue so a slow search engine
/// never holds up Umbraco's shared background queue, which also runs search indexing.
/// </summary>
public class IndexNowSendQueue
{
    private readonly Channel<IndexNowBatch> channel =
        Channel.CreateUnbounded<IndexNowBatch>(new UnboundedChannelOptions { SingleReader = true });

    public void Queue(IndexNowBatch batch) => channel.Writer.TryWrite(batch);

    public IAsyncEnumerable<IndexNowBatch> ReadAllAsync(CancellationToken cancellationToken) =>
        channel.Reader.ReadAllAsync(cancellationToken);
}
