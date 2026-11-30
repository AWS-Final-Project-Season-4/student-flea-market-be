using System.Threading.Channels;

namespace StudentFleaMarket.Infrastructure.Services;

public sealed record EmailQueueItem(string To, string Subject, string Body, bool IsHtml);

/// <summary>
/// Hàng đợi email chạy nền (Singleton) để các luồng nghiệp vụ không phải chờ SMTP phản hồi.
/// </summary>
public sealed class BackgroundEmailQueue
{
    private readonly Channel<EmailQueueItem> _channel = Channel.CreateBounded<EmailQueueItem>(
        new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    public void Enqueue(EmailQueueItem item)
    {
        if (string.IsNullOrWhiteSpace(item.To))
            return;

        _channel.Writer.TryWrite(item);
    }

    public IAsyncEnumerable<EmailQueueItem> ReadAllAsync(CancellationToken ct)
        => _channel.Reader.ReadAllAsync(ct);
}
