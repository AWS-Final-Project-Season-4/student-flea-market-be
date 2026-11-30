using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Infrastructure.Services;

namespace StudentFleaMarket.API.BackgroundServices;

/// <summary>
/// Worker chạy nền gửi các email thông báo đã được đưa vào <see cref="BackgroundEmailQueue"/>
/// để HTTP request trả kết quả tức thì cho người dùng.
/// </summary>
public sealed class BackgroundEmailWorker : BackgroundService
{
    private readonly BackgroundEmailQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BackgroundEmailWorker> _logger;

    public BackgroundEmailWorker(
        BackgroundEmailQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<BackgroundEmailWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var emailSender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
                await emailSender.SendAsync(item.To, item.Subject, item.Body, item.IsHtml, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to dispatch background email to {To} (Subject: {Subject}).",
                    item.To,
                    item.Subject);
            }
        }
    }
}
