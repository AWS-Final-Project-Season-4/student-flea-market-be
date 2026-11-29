namespace StudentFleaMarket.Domain.Entities;

/// <summary>
/// Tin nhắn trong luồng tư vấn / hỗ trợ khách hàng.
/// </summary>
public class SupportMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SupportThreadId { get; set; }
    public Guid SenderId { get; set; }
    public string Content { get; set; } = null!;
    public bool IsFromStaff { get; set; }
    public bool IsRead { get; set; }
    public DateTime SentAt { get; set; } = DateTime.UtcNow;

    public SupportThread Thread { get; set; } = null!;
    public ApplicationUser Sender { get; set; } = null!;
}
