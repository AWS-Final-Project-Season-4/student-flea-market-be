using StudentFleaMarket.Application.DTOs.Chat;

namespace StudentFleaMarket.Application.Common.Interfaces;

public sealed record OrderChatEventResult(
    Guid ConversationId,
    Guid BuyerId,
    Guid SellerId,
    MessageDto Message,
    string? LastMessage,
    DateTime? LastMessageAt,
    int BuyerUnreadCount,
    int SellerUnreadCount);

public interface IChatRealtimeNotifier
{
    Task BroadcastOrderMessageAsync(OrderChatEventResult evt, CancellationToken ct = default);
}
