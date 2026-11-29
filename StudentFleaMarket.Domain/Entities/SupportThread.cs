namespace StudentFleaMarket.Domain.Entities;

/// <summary>
/// Phiên tư vấn / hỗ trợ khách hàng 1-1 giữa User và Moderator (hoặc Admin).
/// Tách riêng khỏi Conversation (chat mua bán theo món đồ) để giữ nguyên ràng buộc ItemId.
/// </summary>
public class SupportThread
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid? AssignedStaffId { get; set; }
    public string Subject { get; set; } = null!;
    public string Category { get; set; } = "general";
    public int Status { get; set; } = 1; // 1 = Open, 2 = InProgress, 3 = Resolved
    public string? LastMessage { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int CustomerUnreadCount { get; set; }
    public int StaffUnreadCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }

    public ApplicationUser Customer { get; set; } = null!;
    public ApplicationUser? AssignedStaff { get; set; }
    public ICollection<SupportMessage> Messages { get; set; } = new List<SupportMessage>();
}
