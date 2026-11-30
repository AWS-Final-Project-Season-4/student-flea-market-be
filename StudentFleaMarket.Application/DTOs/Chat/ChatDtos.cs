using FluentValidation;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Application.DTOs.Chat;

// ============================================================ REQUEST (đầu vào)

/// <summary>
/// Mở (hoặc tạo) hội thoại chat về một món đồ.
///
/// Người dùng bấm nút "Chat với người bán" trên trang chi tiết tin đăng.
/// Người bán KHÔNG cần gửi — hệ thống luôn suy ra từ chủ tin đăng.
/// </summary>
public class CreateConversationDto
{
    /// <summary>Id (Guid) của món đồ cần chat.</summary>
    public Guid ItemId { get; set; }
}

public class CreateConversationDtoValidator : AbstractValidator<CreateConversationDto>
{
    public CreateConversationDtoValidator()
    {
        RuleFor(x => x.ItemId)
            .NotEmpty().WithMessage("Phải chọn món đồ cần trò chuyện.");
    }
}

/// <summary>
/// Gửi một tin nhắn vào hội thoại.
///
/// Endpoint REST này là ĐƯỜNG DỰ PHÒNG khi WebSocket không hoạt động
/// (mất mạng, app chưa mở SignalR). Cả hai đường đều gọi chung service.
/// </summary>
public class SendMessageDto
{
    /// <summary>Nội dung tin nhắn (tối đa 1000 ký tự; có thể bỏ trống nếu có ảnh đính kèm).</summary>
    public string? Content { get; set; }

    /// <summary>Id tin nhắn được trả lời (nếu có).</summary>
    public Guid? ReplyToMessageId { get; set; }

    /// <summary>Object key S3 của ảnh đã upload (dạng raw/users/{userId}/items/{conversationId}/{uploadId}.{ext}).</summary>
    public string? AttachmentObjectKey { get; set; }
}

public class SendMessageDtoValidator : AbstractValidator<SendMessageDto>
{
    public SendMessageDtoValidator()
    {
        RuleFor(x => x.Content)
            .NotEmpty()
            .When(x => string.IsNullOrWhiteSpace(x.AttachmentObjectKey))
            .WithMessage("Nội dung tin nhắn hoặc ảnh đính kèm không được để trống.");

        RuleFor(x => x.Content)
            .MaximumLength(1000)
            .WithMessage("Nội dung tin nhắn không được vượt quá 1000 ký tự.");

        RuleFor(x => x.AttachmentObjectKey)
            .MaximumLength(512)
            .When(x => !string.IsNullOrWhiteSpace(x.AttachmentObjectKey))
            .WithMessage("Đường dẫn ảnh đính kèm không hợp lệ.");
    }
}

/// <summary>
/// Chỉnh sửa nội dung tin nhắn đã gửi.
/// </summary>
public class EditMessageDto
{
    /// <summary>Nội dung mới (tối đa 1000 ký tự).</summary>
    public string Content { get; set; } = null!;
}

public class EditMessageDtoValidator : AbstractValidator<EditMessageDto>
{
    public EditMessageDtoValidator()
    {
        RuleFor(x => x.Content)
            .NotEmpty().WithMessage("Nội dung tin nhắn không được để trống.")
            .MaximumLength(1000).WithMessage("Nội dung tin nhắn không được vượt quá 1000 ký tự.");
    }
}

/// <summary>
/// Thả hoặc gỡ cảm xúc (react emoji) lên một tin nhắn.
/// </summary>
public class ReactMessageDto
{
    public string Emoji { get; set; } = null!;
}

public class ReactMessageDtoValidator : AbstractValidator<ReactMessageDto>
{
    public ReactMessageDtoValidator()
    {
        RuleFor(x => x.Emoji)
            .NotEmpty().WithMessage("Vui lòng chọn biểu tượng cảm xúc.")
            .MaximumLength(16).WithMessage("Biểu tượng cảm xúc không hợp lệ.");
    }
}

public class MessageReactionDto
{
    public Guid UserId { get; init; }
    public string UserName { get; init; } = null!;
    public string Emoji { get; init; } = null!;
    public DateTime ReactedAt { get; init; }
}

/// <summary>
/// Thông tin tóm tắt của tin nhắn gốc được trích dẫn khi trả lời.
/// </summary>
public class ReplyPreviewDto
{
    public Guid Id { get; init; }
    public Guid SenderId { get; init; }
    public string SenderName { get; init; } = null!;
    public string? Content { get; init; }
    public string? AttachmentUrl { get; init; }
    public bool IsDeleted { get; init; }
}

// ============================================================ RESPONSE (đầu ra)

/// <summary>
/// Một tin nhắn trong hội thoại.
/// </summary>
public class MessageDto
{
    public Guid Id { get; init; }
    public Guid ConversationId { get; init; }

    /// <summary>Id người gửi.</summary>
    public Guid SenderId { get; init; }

    /// <summary>Tên người gửi (hiển thị trong UI).</summary>
    public string SenderName { get; init; } = null!;

    /// <summary>Ảnh đại diện người gửi (nếu có).</summary>
    public string? SenderAvatarUrl { get; init; }

    /// <summary>Nội dung tin nhắn. Nếu tin đã bị xoá thì trả về null.</summary>
    public string? Content { get; init; }

    /// <summary>URL ảnh đính kèm trong tin nhắn (ví dụ bill chuyển khoản). Null nếu đã xoá hoặc không có ảnh.</summary>
    public string? AttachmentUrl { get; init; }

    /// <summary>Tin nhắn đã bị xoá/thu hồi hay không.</summary>
    public bool IsDeleted { get; init; }

    /// <summary>Bên nhận đã đọc tin này chưa.</summary>
    public bool IsRead { get; init; }

    /// <summary>Side-metadata cho tin nhắn hệ thống (0 = Text, 1 = SystemOrder, 2 = ItemContext).</summary>
    public int MessageType { get; init; }
    public Guid? RelatedTransactionId { get; init; }
    public Guid? RelatedItemId { get; init; }
    public ChatItemDto? RelatedItem { get; init; }

    /// <summary>Thời điểm gửi tin.</summary>
    public DateTime SentAt { get; init; }

    /// <summary>Thời điểm được đọc (null = chưa đọc).</summary>
    public DateTime? ReadAt { get; init; }

    /// <summary>Thời điểm chỉnh sửa nội dung lần cuối (null = chưa chỉnh sửa).</summary>
    public DateTime? EditedAt { get; init; }

    /// <summary>Tin nhắn có đang được ghim trong hội thoại hay không.</summary>
    public bool IsPinned { get; init; }

    /// <summary>Thời điểm ghim tin nhắn.</summary>
    public DateTime? PinnedAt { get; init; }

    /// <summary>Id người ghim tin nhắn.</summary>
    public Guid? PinnedById { get; init; }

    /// <summary>Tên người ghim tin nhắn.</summary>
    public string? PinnedByName { get; init; }

    /// <summary>Id tin nhắn được trả lời (nếu có).</summary>
    public Guid? ReplyToMessageId { get; init; }

    /// <summary>Thông tin tin nhắn gốc được trả lời (nếu có).</summary>
    public ReplyPreviewDto? ReplyTo { get; init; }

    /// <summary>Danh sách cảm xúc (react emoji) trên tin nhắn.</summary>
    public List<MessageReactionDto> Reactions { get; init; } = new();
}

/// <summary>
/// Bên kia trong cuộc trò chuyện (người mua hoặc người bán).
/// </summary>
public class ChatPartyDto
{
    public Guid Id { get; init; }
    public string FullName { get; init; } = null!;
    public string? Username { get; init; }
    public string? AvatarUrl { get; init; }
}

/// <summary>
/// Tóm tắt món đồ trong hội thoại (để UI hiển thị header + ảnh).
/// </summary>
public class ChatItemDto
{
    public Guid Id { get; init; }
    public string Title { get; init; } = null!;

    /// <summary>Mã hàng 8 ký tự — để 2 bên dễ trao đổi ngoài đời.</summary>
    public string ItemCode { get; init; } = null!;

    public string Slug { get; init; } = null!;
    public decimal Price { get; init; }
    public string? PrimaryImageUrl { get; init; }

    /// <summary>ItemStatus: 1 = Đang bán, 2 = Đã gỡ, 3 = Đã đặt, 4 = Đã bán.</summary>
    public int Status { get; init; }
    public string StatusName { get; init; } = null!;
}

/// <summary>
/// Một hội thoại trong danh sách / chi tiết.
///
/// Cờ <see cref="IsItemUnavailable"/> cho biết món đồ không còn "đang bán"
/// (đã gỡ / đã bán / đã đặt). Lưu ý: hội thoại KHÔNG bị khoá — hai bên
/// vẫn nhắn tin được, chỉ là UI nên hiện cảnh báo cho người dùng.
/// </summary>
public class ConversationDto
{
    public Guid Id { get; init; }
    public Guid ItemId { get; init; }
    public ChatItemDto Item { get; init; } = null!;

    /// <summary>Id chủ tin đăng (người bán).</summary>
    public Guid SellerId { get; init; }

    /// <summary>Id người mua.</summary>
    public Guid BuyerId { get; init; }

    /// <summary>Bên kia (đối tác trò chuyện) từ góc nhìn của người đang xem.</summary>
    public ChatPartyDto OtherParty { get; init; } = null!;

    /// <summary>
    /// Người đang xem là người mua hay người bán trong hội thoại này.
    /// Dùng để client biết tin nào là "của mình" khi hiển thị.
    /// </summary>
    public bool ViewerIsBuyer { get; init; }

    /// <summary>Nội dung xem trước của tin nhắn mới nhất.</summary>
    public string? LastMessage { get; init; }

    /// <summary>Thời điểm tin nhắn mới nhất.</summary>
    public DateTime? LastMessageAt { get; init; }

    /// <summary>Số tin chưa đọc của người đang xem trong hội thoại này.</summary>
    public int UnreadCount { get; init; }

    /// <summary>
    /// Món đồ không còn khả dụng (đã gỡ / đã bán / đã đặt) — UI hiện cảnh báo.
    /// </summary>
    public bool IsItemUnavailable { get; init; }

    public DateTime CreatedAt { get; init; }
}

/// <summary>
/// Danh sách hội thoại + tổng số tin chưa đọc (dùng cho badge toàn app).
/// </summary>
public class ConversationListDto
{
    public List<ConversationDto> Items { get; init; } = new();

    /// <summary>TỔNG số tin chưa đọc của người dùng trên tất cả hội thoại.</summary>
    public int TotalUnread { get; init; }
}

/// <summary>
/// Lịch sử tin nhắn của một hội thoại (phân trang).
/// </summary>
public class MessageListDto
{
    public List<MessageDto> Items { get; init; } = new();
    public int TotalCount { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;
}

/// <summary>
/// Kết quả đánh dấu đã đọc — dùng để client đồng bộ badge.
/// </summary>
public class MarkReadResultDto
{
    public Guid ConversationId { get; init; }

    /// <summary>Số tin vừa được đánh dấu đã đọc.</summary>
    public int MarkedCount { get; init; }

    /// <summary>Tổng số tin chưa đọc của người dùng (để cập nhật badge toàn app).</summary>
    public int TotalUnread { get; init; }
}

/// <summary>
/// Nhãn tiếng Việt cho trạng thái món đồ (hiển thị trong hội thoại).
/// </summary>
public static class ChatLabels
{
    public static string ItemStatusName(int status) => (ItemStatus)status switch
    {
        ItemStatus.Available => "Đang bán",
        ItemStatus.Removed => "Đã gỡ",
        ItemStatus.Reserved => "Đã đặt",
        ItemStatus.Sold => "Đã bán",
        _ => "Không xác định"
    };
}
