namespace StudentFleaMarket.Domain.Entities;

/// <summary>
/// Quan hệ theo dõi giữa người dùng (Follower theo dõi Following / Seller).
/// </summary>
public class UserFollow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FollowerId { get; set; }
    public Guid FollowingId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ApplicationUser Follower { get; set; } = null!;
    public ApplicationUser Following { get; set; } = null!;
}
