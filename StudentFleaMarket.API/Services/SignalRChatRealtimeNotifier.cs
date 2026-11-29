using Microsoft.AspNetCore.SignalR;
using StudentFleaMarket.API.Hubs;
using StudentFleaMarket.Application.Common.Interfaces;

namespace StudentFleaMarket.API.Services;

/// <summary>
/// Phát sự kiện tin nhắn hệ thống đơn hàng qua SignalR ChatHub để Buyer & Seller nhận realtime.
/// </summary>
public sealed class SignalRChatRealtimeNotifier : IChatRealtimeNotifier
{
    private readonly IHubContext<ChatHub> _hubContext;
    private readonly ILogger<SignalRChatRealtimeNotifier> _logger;

    public SignalRChatRealtimeNotifier(
        IHubContext<ChatHub> hubContext,
        ILogger<SignalRChatRealtimeNotifier> logger)
    {
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task BroadcastOrderMessageAsync(OrderChatEventResult evt, CancellationToken ct = default)
    {
        try
        {
            await _hubContext.Clients
                .Group($"conversation:{evt.ConversationId}")
                .SendAsync("ReceiveMessage", evt.Message, ct);

            var updatedPayload = new
            {
                id = evt.ConversationId,
                lastMessage = evt.LastMessage,
                lastMessageAt = evt.LastMessageAt
            };

            await _hubContext.Clients
                .Group($"conversation:{evt.ConversationId}")
                .SendAsync("ConversationUpdated", updatedPayload, ct);

            await _hubContext.Clients
                .Group($"user:{evt.BuyerId}")
                .SendAsync("ConversationUpdated", updatedPayload, ct);

            await _hubContext.Clients
                .Group($"user:{evt.SellerId}")
                .SendAsync("ConversationUpdated", updatedPayload, ct);

            await _hubContext.Clients
                .Group($"user:{evt.BuyerId}")
                .SendAsync("NotifyUnreadCount", new { totalUnread = evt.BuyerUnreadCount }, ct);

            await _hubContext.Clients
                .Group($"user:{evt.SellerId}")
                .SendAsync("NotifyUnreadCount", new { totalUnread = evt.SellerUnreadCount }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không phát được sự kiện đơn hàng lên ChatHub cho {ConversationId}", evt.ConversationId);
        }
    }

    public async Task BroadcastStaffAlertAsync(StaffQueueAlertEvent evt, CancellationToken ct = default)
    {
        try
        {
            await _hubContext.Clients
                .Group("support:staff")
                .SendAsync("StaffQueueUpdated", new
                {
                    kind = evt.Kind,
                    title = evt.Title,
                    message = evt.Message,
                    pendingItemsCount = evt.PendingItemsCount,
                    pendingSellersCount = evt.PendingSellersCount,
                    timestampUtc = evt.TimestampUtc
                }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không phát được thông báo hàng chờ duyệt tới nhóm support:staff ({Kind})", evt.Kind);
        }
    }
}
