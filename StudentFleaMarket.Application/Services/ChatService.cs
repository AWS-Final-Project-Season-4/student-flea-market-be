using Microsoft.EntityFrameworkCore;
using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.Common.Exceptions;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Chat;
using StudentFleaMarket.Application.Media;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Application.Services;

/// <summary>
/// Xử lý trò chuyện 1-1 giữa người mua và người bán, xoay quanh 1 món đồ.
///
/// QUY TẮC NGHIỆP VỤ
/// -----------------
/// 1. Mỗi cặp (món đồ, người mua) có ĐÚNG 1 hội thoại (unique index
///    ItemId + BuyerId). Bấm "Chat" nhiều lần vẫn trả về cùng 1 hội thoại.
/// 2. Người bán LUÔN là chủ món đồ (suy ra từ Item.SellerId) — không lấy từ
///    request để tránh chat nhầm người.
/// 3. Chỉ TẠO MỚI hội thoại khi món đồ còn "đang bán". Nếu hội thoại đã
///    tồn tại thì vẫn mở được và vẫn nhắn tin được — kể cả khi món đồ đã
///    bị gỡ / đã bán (giữ lịch sử chat).
/// 4. Chỉ 2 bên liên quan (Buyer / Seller) được xem và gửi tin trong hội thoại.
/// 5. Số tin chưa đọc đếm theo HƯỚNG NHẬN:
///    BuyerUnreadCount = tin của Seller mà Buyer chưa đọc.
/// 6. Chat KHÔNG bị khoá khi món đồ hết khả dụng — UI chỉ hiện cảnh báo.
/// </summary>
public class ChatService : IChatService
{
    /// <summary>Độ dài tối đa của nội dung tin nhắn.</summary>
    private const int MaxContentLength = 1000;

    /// <summary>Độ dài tối đa của nội dung xem trước (LastMessage).</summary>
    private const int MaxPreviewLength = 120;

    private readonly IChatRepository _chatRepo;
    private readonly IMessageRepository _messageRepo;
    private readonly IItemRepository _itemRepo;
    private readonly IUserRepository _userRepo;
    private readonly IChatMediaUploadService _chatMediaUploadService;

    public ChatService(
        IChatRepository chatRepo,
        IMessageRepository messageRepo,
        IItemRepository itemRepo,
        IUserRepository userRepo,
        IChatMediaUploadService chatMediaUploadService)
    {
        _chatRepo = chatRepo;
        _messageRepo = messageRepo;
        _itemRepo = itemRepo;
        _userRepo = userRepo;
        _chatMediaUploadService = chatMediaUploadService;
    }

    // =====================================================================
    // GET-OR-CREATE (1 cặp người dùng = 1 hội thoại chung + thẻ sản phẩm)
    // =====================================================================
    public async Task<ConversationDto> GetOrCreateConversationAsync(
        Guid userId,
        CreateConversationDto request,
        CancellationToken ct = default)
    {
        await EnsureUserActiveAsync(userId, ct);

        var item = await _itemRepo.GetDetailAsync(request.ItemId, ct);
        if (item is null)
        {
            var legacyConv = await _chatRepo.GetByItemAndBuyerAsync(request.ItemId, userId, ct);
            if (legacyConv is not null)
                return await BuildDtoAsync(legacyConv.Id, userId, ct);

            throw new NotFoundException("Không tìm thấy tin đăng.", "ITEM_NOT_FOUND");
        }

        if (item.SellerId == userId)
            throw new ValidationException(
                "Bạn không thể tự nhắn tin với chính mình.",
                "CANNOT_CHAT_WITH_SELF");

        var (pair1, pair2) = Conversation.CanonicalPair(userId, item.SellerId);
        var existing = await _chatRepo.GetByPairAsync(pair1, pair2, ct);
        var now = DateTime.UtcNow;

        if (existing is not null)
        {
            var latest = await _chatRepo.GetLatestMessageAsync(existing.Id, ct);
            var itemChanged = existing.ItemId != item.Id;

            if (itemChanged)
            {
                var trackedConv = await _chatRepo.GetByIdAsync(existing.Id, ct);
                if (trackedConv is not null)
                {
                    trackedConv.ItemId = item.Id;
                    await _chatRepo.SaveChangesAsync(ct);
                }
            }

            if (latest is null)
            {
                await AddProductContextMessageAsync(existing.Id, userId, item.Id, item.Title, now, ct);
            }
            else if (itemChanged)
            {
                if (latest.MessageType == 2)
                {
                    // Người dùng đang xem chuyển sang món khác trước khi nhắn tin -> cập nhật thẻ hiện tại để không spam.
                    var trackedLatest = await _messageRepo.GetByIdAsync(latest.Id, ct);
                    if (trackedLatest is not null)
                    {
                        trackedLatest.RelatedItemId = item.Id;
                        trackedLatest.Content = item.Title;
                        trackedLatest.SentAt = now;
                        await _messageRepo.SaveChangesAsync(ct);
                    }
                }
                else
                {
                    await AddProductContextMessageAsync(existing.Id, userId, item.Id, item.Title, now, ct);
                }
            }

            return await BuildDtoAsync(existing.Id, userId, ct);
        }

        if (item.Status != (int)ItemStatus.Available)
            throw new ValidationException(
                "Món đồ này không còn đang bán nên không thể mở cuộc trò chuyện mới.",
                "ITEM_NOT_AVAILABLE");

        // ----- Tạo hội thoại chung cho cặp người dùng -----
        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            ItemId = item.Id,
            BuyerId = userId,
            SellerId = item.SellerId,
            PairUser1Id = pair1,
            PairUser2Id = pair2,
            BuyerUnreadCount = 0,
            SellerUnreadCount = 0,
            CreatedAt = now
        };

        await _chatRepo.AddAsync(conversation, ct);
        await _chatRepo.SaveChangesAsync(ct);

        await AddProductContextMessageAsync(conversation.Id, userId, item.Id, item.Title, now, ct);

        return await BuildDtoAsync(conversation.Id, userId, ct);
    }

    private async Task AddProductContextMessageAsync(
        Guid conversationId,
        Guid actorUserId,
        Guid itemId,
        string itemTitle,
        DateTime sentAt,
        CancellationToken ct)
    {
        var contextMessage = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = actorUserId,
            Content = itemTitle,
            IsRead = true,
            IsDeleted = false,
            MessageType = 2,
            RelatedItemId = itemId,
            SentAt = sentAt
        };
        await _messageRepo.AddAsync(contextMessage, ct);
        await _messageRepo.SaveChangesAsync(ct);
    }

    // =====================================================================
    // LIST
    // =====================================================================
    public async Task<ConversationListDto> ListConversationsAsync(
        Guid userId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var (conversations, _) = await _chatRepo.ListForUserAsync(userId, page, pageSize, ct);
        var totalUnread = await _chatRepo.GetTotalUnreadAsync(userId, ct);

        return new ConversationListDto
        {
            Items = conversations.Select(c => MapDto(c, userId)).ToList(),
            TotalUnread = totalUnread
        };
    }

    public async Task<ConversationDto> GetConversationAsync(
        Guid userId,
        Guid conversationId,
        CancellationToken ct = default)
    {
        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        return MapDto(conversation, userId);
    }

    // =====================================================================
    // MESSAGES
    // =====================================================================
    public async Task<MessageListDto> ListMessagesAsync(
        Guid userId,
        Guid conversationId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var (messages, total) = await _chatRepo.ListMessagesAsync(
            conversationId, page, pageSize, ct);

        var pageNo = page < 1 ? 1 : page;
        var size = pageSize switch
        {
            < 1 => 50,
            > 100 => 100,
            _ => pageSize
        };

        return new MessageListDto
        {
            Items = messages.Select(MapMessage).ToList(),
            TotalCount = total,
            Page = pageNo,
            PageSize = size
        };
    }

    // =====================================================================
    // SEND
    // =====================================================================
    public async Task<MessageDto> SendMessageAsync(
        Guid userId,
        Guid conversationId,
        SendMessageDto request,
        CancellationToken ct = default)
    {
        await EnsureUserActiveAsync(userId, ct);

        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var content = request.Content?.Trim() ?? string.Empty;
        var objectKey = request.AttachmentObjectKey?.Trim();
        var hasAttachment = !string.IsNullOrWhiteSpace(objectKey);

        if (string.IsNullOrWhiteSpace(content) && !hasAttachment)
            throw new ValidationException(
                "Nội dung tin nhắn hoặc ảnh đính kèm không được để trống.",
                "MESSAGE_CONTENT_EMPTY");

        if (content.Length > MaxContentLength)
            throw new ValidationException(
                $"Nội dung tin nhắn không được vượt quá {MaxContentLength} ký tự.",
                "MESSAGE_CONTENT_TOO_LONG");

        if (request.ReplyToMessageId.HasValue)
        {
            var replyTarget = await _messageRepo.GetByIdAsync(request.ReplyToMessageId.Value, ct);
            if (replyTarget is null || replyTarget.ConversationId != conversationId)
                throw new NotFoundException(
                    "Không tìm thấy tin nhắn gốc để trả lời.",
                    "REPLY_MESSAGE_NOT_FOUND");
        }

        string? attachmentUrl = null;
        if (hasAttachment)
        {
            attachmentUrl = await _chatMediaUploadService.VerifyAndResolveAttachmentUrlAsync(
                userId,
                conversationId,
                objectKey!,
                ct);
        }

        var now = DateTime.UtcNow;

        var message = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = userId,
            Content = content,
            AttachmentUrl = attachmentUrl,
            IsRead = false,
            IsDeleted = false,
            SentAt = now,
            ReplyToMessageId = request.ReplyToMessageId
        };

        await _messageRepo.AddAsync(message, ct);
        await _messageRepo.SaveChangesAsync(ct);

        // Cập nhật preview + thời điểm tin mới nhất trên hội thoại.
        var trackedConv = await _chatRepo.GetByIdAsync(conversationId, ct);
        if (trackedConv is not null)
        {
            trackedConv.LastMessage = BuildMessagePreview(content, attachmentUrl);
            trackedConv.LastMessageAt = now;
            await _chatRepo.SaveChangesAsync(ct);
        }

        // Tăng số tin chưa đọc của phía NHẬN (người gửi không tự đếm tin mình).
        var recipientId = userId == conversation.BuyerId
            ? conversation.SellerId
            : conversation.BuyerId;

        await _chatRepo.IncrementUnreadAsync(conversationId, recipientId, ct);

        // Nạp lại để có quan hệ Sender / ReplyToMessage cho DTO.
        var saved = await _messageRepo.GetWithSenderAsync(message.Id, ct);
        return MapMessage(saved ?? message);
    }

    // =====================================================================
    // EDIT / RECALL / PIN
    // =====================================================================
    public async Task<MessageDto> EditMessageAsync(
        Guid userId,
        Guid conversationId,
        Guid messageId,
        EditMessageDto request,
        CancellationToken ct = default)
    {
        await EnsureUserActiveAsync(userId, ct);

        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var message = await _messageRepo.GetByIdAsync(messageId, ct);
        if (message is null || message.ConversationId != conversationId)
            throw new NotFoundException("Không tìm thấy tin nhắn.", "MESSAGE_NOT_FOUND");

        if (message.MessageType != 0)
            throw new ForbiddenException("Không thể chỉnh sửa thông báo hệ thống của đơn hàng.", "CANNOT_EDIT_SYSTEM_MESSAGE");

        if (message.SenderId != userId)
            throw new ForbiddenException("Bạn chỉ có thể chỉnh sửa tin nhắn của chính mình.", "FORBIDDEN_MESSAGE_EDIT");

        if (message.IsDeleted)
            throw new ValidationException("Không thể chỉnh sửa tin nhắn đã thu hồi.", "MESSAGE_ALREADY_RECALLED");

        var content = request.Content?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
            throw new ValidationException("Nội dung tin nhắn không được để trống.", "MESSAGE_CONTENT_EMPTY");

        if (content.Length > MaxContentLength)
            throw new ValidationException(
                $"Nội dung tin nhắn không được vượt quá {MaxContentLength} ký tự.",
                "MESSAGE_CONTENT_TOO_LONG");

        message.Content = content;
        message.EditedAt = DateTime.UtcNow;
        await _messageRepo.SaveChangesAsync(ct);

        await SyncConversationLastMessageAsync(conversationId, ct);

        var saved = await _messageRepo.GetWithSenderAsync(message.Id, ct);
        return MapMessage(saved ?? message);
    }

    public async Task<MessageDto> RecallMessageAsync(
        Guid userId,
        Guid conversationId,
        Guid messageId,
        CancellationToken ct = default)
    {
        await EnsureUserActiveAsync(userId, ct);

        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var message = await _messageRepo.GetByIdAsync(messageId, ct);
        if (message is null || message.ConversationId != conversationId)
            throw new NotFoundException("Không tìm thấy tin nhắn.", "MESSAGE_NOT_FOUND");

        if (message.MessageType != 0)
            throw new ForbiddenException("Không thể thu hồi thông báo hệ thống của đơn hàng.", "CANNOT_RECALL_SYSTEM_MESSAGE");

        if (message.SenderId != userId)
            throw new ForbiddenException("Bạn chỉ có thể thu hồi tin nhắn của chính mình.", "FORBIDDEN_MESSAGE_RECALL");

        if (!message.IsDeleted)
        {
            message.IsDeleted = true;
            message.IsPinned = false;
            message.PinnedAt = null;
            message.PinnedById = null;
            await _messageRepo.SaveChangesAsync(ct);

            await SyncConversationLastMessageAsync(conversationId, ct);
        }

        var saved = await _messageRepo.GetWithSenderAsync(message.Id, ct);
        return MapMessage(saved ?? message);
    }

    public async Task<MessageDto> SetPinMessageAsync(
        Guid userId,
        Guid conversationId,
        Guid messageId,
        bool isPinned,
        CancellationToken ct = default)
    {
        await EnsureUserActiveAsync(userId, ct);

        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var message = await _messageRepo.GetByIdAsync(messageId, ct);
        if (message is null || message.ConversationId != conversationId)
            throw new NotFoundException("Không tìm thấy tin nhắn.", "MESSAGE_NOT_FOUND");

        if (message.IsDeleted)
            throw new ValidationException("Không thể ghim tin nhắn đã thu hồi.", "MESSAGE_ALREADY_RECALLED");

        if (message.IsPinned != isPinned)
        {
            message.IsPinned = isPinned;
            message.PinnedAt = isPinned ? DateTime.UtcNow : null;
            message.PinnedById = isPinned ? userId : null;
            await _messageRepo.SaveChangesAsync(ct);
        }

        var saved = await _messageRepo.GetWithSenderAsync(message.Id, ct);
        return MapMessage(saved ?? message);
    }

    public async Task<List<MessageDto>> ListPinnedMessagesAsync(
        Guid userId,
        Guid conversationId,
        CancellationToken ct = default)
    {
        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var pinned = await _chatRepo.ListPinnedMessagesAsync(conversationId, ct);
        return pinned.Select(MapMessage).ToList();
    }

    public async Task<MessageDto> ToggleReactionAsync(
        Guid userId,
        Guid conversationId,
        Guid messageId,
        ReactMessageDto request,
        CancellationToken ct = default)
    {
        await EnsureUserActiveAsync(userId, ct);

        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var message = await _messageRepo.GetByIdAsync(messageId, ct);
        if (message is null || message.ConversationId != conversationId)
            throw new NotFoundException("Không tìm thấy tin nhắn.", "MESSAGE_NOT_FOUND");

        if (message.IsDeleted)
            throw new ValidationException("Không thể thả cảm xúc cho tin nhắn đã thu hồi.", "MESSAGE_ALREADY_RECALLED");

        var emoji = request.Emoji?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(emoji) || emoji.Length > 16)
            throw new ValidationException("Biểu tượng cảm xúc không hợp lệ.", "INVALID_REACTION_EMOJI");

        await _messageRepo.ToggleReactionAsync(messageId, userId, emoji, ct);

        var saved = await _messageRepo.GetWithSenderAsync(messageId, ct);
        return MapMessage(saved ?? message);
    }

    // =====================================================================
    // MARK AS READ
    // =====================================================================
    public async Task<MarkReadResultDto> MarkAsReadAsync(
        Guid userId,
        Guid conversationId,
        CancellationToken ct = default)
    {
        var conversation = await GetDetailAsync(conversationId, ct);
        EnsureParticipant(conversation, userId);

        var readAt = DateTime.UtcNow;
        var marked = await _chatRepo.MarkConversationAsReadAsync(
            conversationId, userId, readAt, ct);

        // Reset bộ đếm unread của phía người đọc.
        if (conversation.BuyerId == userId)
            conversation.BuyerUnreadCount = 0;
        else
            conversation.SellerUnreadCount = 0;

        _chatRepo.Update(conversation);
        await _chatRepo.SaveChangesAsync(ct);

        var totalUnread = await _chatRepo.GetTotalUnreadAsync(userId, ct);

        return new MarkReadResultDto
        {
            ConversationId = conversationId,
            MarkedCount = marked,
            TotalUnread = totalUnread
        };
    }

    public Task<int> GetTotalUnreadAsync(Guid userId, CancellationToken ct = default)
        => _chatRepo.GetTotalUnreadAsync(userId, ct);

    public async Task<OrderChatEventResult?> PostSystemOrderMessageAsync(
        Guid itemId,
        Guid buyerId,
        Guid actorUserId,
        Guid transactionId,
        string content,
        CancellationToken ct = default)
    {
        var item = await _itemRepo.GetDetailAsync(itemId, ct);
        if (item is null || item.SellerId == buyerId)
            return null;

        var (pair1, pair2) = Conversation.CanonicalPair(buyerId, item.SellerId);
        var existing = await _chatRepo.GetByPairAsync(pair1, pair2, ct);
        Guid conversationId;

        if (existing is not null)
        {
            conversationId = existing.Id;
        }
        else
        {
            var newConv = new Conversation
            {
                Id = Guid.NewGuid(),
                ItemId = item.Id,
                BuyerId = buyerId,
                SellerId = item.SellerId,
                PairUser1Id = pair1,
                PairUser2Id = pair2,
                BuyerUnreadCount = 0,
                SellerUnreadCount = 0,
                CreatedAt = DateTime.UtcNow
            };
            await _chatRepo.AddAsync(newConv, ct);
            await _chatRepo.SaveChangesAsync(ct);
            conversationId = newConv.Id;
        }

        var now = DateTime.UtcNow;
        var cleanContent = content.Trim();
        var message = new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = actorUserId,
            Content = cleanContent,
            IsRead = false,
            IsDeleted = false,
            MessageType = 1,
            RelatedTransactionId = transactionId,
            RelatedItemId = item.Id,
            SentAt = now
        };

        await _messageRepo.AddAsync(message, ct);
        await _messageRepo.SaveChangesAsync(ct);

        var preview = BuildPreview(cleanContent);
        var trackedConv = await _chatRepo.GetByIdAsync(conversationId, ct);
        if (trackedConv is not null)
        {
            trackedConv.ItemId = item.Id;
            trackedConv.LastMessage = preview;
            trackedConv.LastMessageAt = now;
            await _chatRepo.SaveChangesAsync(ct);
        }

        var recipientId = actorUserId == buyerId ? item.SellerId : buyerId;
        await _chatRepo.IncrementUnreadAsync(conversationId, recipientId, ct);

        var buyerUnread = await _chatRepo.GetTotalUnreadAsync(buyerId, ct);
        var sellerUnread = await _chatRepo.GetTotalUnreadAsync(item.SellerId, ct);
        var saved = await _messageRepo.GetWithSenderAsync(message.Id, ct);

        return new OrderChatEventResult(
            ConversationId: conversationId,
            BuyerId: buyerId,
            SellerId: item.SellerId,
            Message: MapMessage(saved ?? message),
            LastMessage: preview,
            LastMessageAt: now,
            BuyerUnreadCount: buyerUnread,
            SellerUnreadCount: sellerUnread);
    }

    // =====================================================================
    // HELPERS
    // =====================================================================

    private async Task<Conversation> GetDetailAsync(Guid id, CancellationToken ct)
    {
        var conversation = await _chatRepo.GetDetailAsync(id, ct)
            ?? throw new NotFoundException("Không tìm thấy cuộc trò chuyện.", "CONVERSATION_NOT_FOUND");

        return conversation;
    }

    /// <summary>
    /// Chỉ 2 bên liên quan (Buyer / Seller) được phép xem / gửi tin.
    /// </summary>
    private static void EnsureParticipant(Conversation conversation, Guid userId)
    {
        if (conversation.BuyerId != userId && conversation.SellerId != userId)
            throw new ForbiddenException(
                "Bạn không có quyền truy cập cuộc trò chuyện này.",
                "NOT_CONVERSATION_PARTICIPANT");
    }

    /// <summary>
    /// Chặn tài khoản bị Admin cấm.
    ///
    /// Lưu ý: middleware <c>BannedUserBlockMiddleware</c> KHÔNG áp dụng cho
    /// WebSocket của SignalR (handshake không đi qua pipeline HTTP), nên service
    /// phải tự kiểm tra — nếu không thì tài khoản bị cấm vẫn chat được.
    /// </summary>
    private async Task EnsureUserActiveAsync(Guid userId, CancellationToken ct)
    {
        var status = await _userRepo.GetStatusAsync(userId, ct);
        if (status.HasValue && status.Value.Status == (int)UserStatus.Banned)
            throw new ForbiddenException(
                "Tài khoản của bạn đã bị quản trị viên khoá nên không thể trò chuyện.",
                "ACCOUNT_BANNED");
    }

    /// <summary>
    /// Cắt ngắn nội dung để làm "xem trước" trong danh sách hội thoại.
    /// </summary>
    private static string BuildPreview(string content)
    {
        var normalized = content.Replace("\r", " ").Replace("\n", " ").Trim();
        if (normalized.Length <= MaxPreviewLength) return normalized;

        return normalized[..MaxPreviewLength] + "…";
    }

    private static string BuildMessagePreview(string? content, string? attachmentUrl)
    {
        var trimmed = content?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(attachmentUrl))
        {
            return string.IsNullOrWhiteSpace(trimmed)
                ? "📷 Đã gửi một hình ảnh"
                : BuildPreview($"📷 {trimmed}");
        }

        return BuildPreview(trimmed);
    }

    private async Task SyncConversationLastMessageAsync(Guid conversationId, CancellationToken ct)
    {
        var latest = await _chatRepo.GetLatestMessageAsync(conversationId, ct);
        var trackedConv = await _chatRepo.GetByIdAsync(conversationId, ct);
        if (trackedConv is null || latest is null) return;

        trackedConv.LastMessage = latest.IsDeleted
            ? "Tin nhắn đã được thu hồi"
            : latest.MessageType == 2
                ? $"Sản phẩm: {latest.RelatedItem?.Title ?? latest.Content}"
                : BuildMessagePreview(latest.Content, latest.AttachmentUrl);
        trackedConv.LastMessageAt = latest.SentAt;
        await _chatRepo.SaveChangesAsync(ct);
    }

    private static MessageDto MapMessage(Message message) => new()
    {
        Id = message.Id,
        ConversationId = message.ConversationId,
        SenderId = message.SenderId,
        SenderName = message.Sender?.FullName ?? "",
        SenderAvatarUrl = message.Sender?.AvatarUrl,
        Content = message.IsDeleted ? null : (string.IsNullOrEmpty(message.Content) ? null : message.Content),
        AttachmentUrl = message.IsDeleted ? null : message.AttachmentUrl,
        IsDeleted = message.IsDeleted,
        IsRead = message.IsRead,
        MessageType = message.MessageType,
        RelatedTransactionId = message.RelatedTransactionId,
        RelatedItemId = message.RelatedItemId,
        RelatedItem = message.RelatedItem is null ? null : BuildChatItemDto(message.RelatedItem, message.RelatedItem.Id),
        SentAt = message.SentAt,
        ReadAt = message.ReadAt,
        EditedAt = message.EditedAt,
        IsPinned = !message.IsDeleted && message.IsPinned,
        PinnedAt = message.IsDeleted ? null : message.PinnedAt,
        PinnedById = message.IsDeleted ? null : message.PinnedById,
        PinnedByName = message.IsDeleted ? null : message.PinnedBy?.FullName,
        ReplyToMessageId = message.ReplyToMessageId,
        ReplyTo = message.ReplyToMessage is null
            ? null
            : new ReplyPreviewDto
            {
                Id = message.ReplyToMessage.Id,
                SenderId = message.ReplyToMessage.SenderId,
                SenderName = message.ReplyToMessage.Sender?.FullName ?? "",
                Content = message.ReplyToMessage.IsDeleted ? null : (string.IsNullOrEmpty(message.ReplyToMessage.Content) ? null : message.ReplyToMessage.Content),
                AttachmentUrl = message.ReplyToMessage.IsDeleted ? null : message.ReplyToMessage.AttachmentUrl,
                IsDeleted = message.ReplyToMessage.IsDeleted
            },
        Reactions = message.IsDeleted
            ? new List<MessageReactionDto>()
            : message.Reactions
                .OrderBy(r => r.ReactedAt)
                .Select(r => new MessageReactionDto
                {
                    UserId = r.UserId,
                    UserName = r.User?.FullName ?? "",
                    Emoji = r.Emoji,
                    ReactedAt = r.ReactedAt
                })
                .ToList()
    };

    private static ConversationDto MapDto(Conversation c, Guid viewerId)
    {
        var viewerIsBuyer = c.BuyerId == viewerId;
        var other = viewerIsBuyer ? c.Seller : c.Buyer;

        var item = c.Item;
        var itemStatus = item?.Status ?? (int)ItemStatus.Available;
        var isItemUnavailable = item is null
            || item.IsDeleted
            || itemStatus != (int)ItemStatus.Available;

        return new ConversationDto
        {
            Id = c.Id,
            ItemId = c.ItemId,
            SellerId = c.SellerId,
            BuyerId = c.BuyerId,
            ViewerIsBuyer = viewerIsBuyer,
            Item = BuildChatItemDto(item, c.ItemId),
            OtherParty = new ChatPartyDto
            {
                Id = other?.Id ?? Guid.Empty,
                FullName = other?.FullName ?? "",
                Username = other?.Username,
                AvatarUrl = other?.AvatarUrl
            },
            LastMessage = c.LastMessage,
            LastMessageAt = c.LastMessageAt,
            UnreadCount = viewerIsBuyer ? c.BuyerUnreadCount : c.SellerUnreadCount,
            IsItemUnavailable = isItemUnavailable,
            CreatedAt = c.CreatedAt
        };
    }

    private static ChatItemDto BuildChatItemDto(Item? item, Guid fallbackItemId)
    {
        var itemStatus = item?.Status ?? (int)ItemStatus.Available;
        return new ChatItemDto
        {
            Id = item?.Id ?? fallbackItemId,
            Title = item?.Title ?? "",
            ItemCode = item?.ItemCode ?? "",
            Slug = item?.Slug ?? "",
            Price = item?.Price ?? 0,
            PrimaryImageUrl = GetPrimaryImageUrl(item),
            Status = itemStatus,
            StatusName = ChatLabels.ItemStatusName(itemStatus)
        };
    }

    private static string? GetPrimaryImageUrl(Item? item)
    {
        if (item?.Images is null) return null;

        var primary = item.Images
            .OrderBy(i => i.IsPrimary ? 0 : 1)
            .ThenBy(i => i.Order)
            .FirstOrDefault();

        return primary?.ImageUrl;
    }

    private async Task<ConversationDto> BuildDtoAsync(Guid id, Guid viewerId, CancellationToken ct)
    {
        var conversation = await GetDetailAsync(id, ct);
        return MapDto(conversation, viewerId);
    }
}
