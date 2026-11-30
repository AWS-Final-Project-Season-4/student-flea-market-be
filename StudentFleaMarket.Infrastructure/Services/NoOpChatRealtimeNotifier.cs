using StudentFleaMarket.Application.Common.Interfaces;

namespace StudentFleaMarket.Infrastructure.Services;

/// <summary>
/// Cài đặt mặc định không thao tác (dùng khi host không bật SignalR như test).
/// API sẽ ghi đè bằng SignalRChatRealtimeNotifier.
/// </summary>
public sealed class NoOpChatRealtimeNotifier : IChatRealtimeNotifier
{
    public Task BroadcastOrderMessageAsync(OrderChatEventResult evt, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task BroadcastStaffAlertAsync(StaffQueueAlertEvent evt, CancellationToken ct = default)
        => Task.CompletedTask;
}
