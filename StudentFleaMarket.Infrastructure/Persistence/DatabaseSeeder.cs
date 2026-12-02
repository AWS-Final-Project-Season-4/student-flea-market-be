using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Infrastructure.Persistence;

/// <summary>
/// Nạp dữ liệu khởi tạo (seed) vào database: tài khoản Admin + Moderator mặc định
/// và danh mục sản phẩm.
/// Chạy tự động khi khởi động API (idempotent — không ghi đè dữ liệu đã có).
/// <para>
/// Mật khẩu KHÔNG nằm trong source code: đọc từ cấu hình <c>Seed:AdminPassword</c> và
/// <c>Seed:ModeratorPassword</c> (user-secrets khi dev, biến môi trường <c>Seed__AdminPassword</c>
/// khi deploy). Thiếu cấu hình thì bỏ qua tạo tài khoản đó và ghi cảnh báo.
/// </para>
/// </summary>
public static class DatabaseSeeder
{
    /// <summary>Tài khoản Admin mặc định.</summary>
    private const string DefaultAdminUsername = "admin";
    private const string DefaultAdminEmail = "admin@gmail.com";
    private const string DefaultAdminFullName = "Administrator";

    /// <summary>Tài khoản Moderator (kiểm duyệt viên) mặc định.</summary>
    private const string DefaultModeratorUsername = "moderator";
    private const string DefaultModeratorEmail = "moderator@gmail.com";
    private const string DefaultModeratorFullName = "Moderator";

    public const string AdminPasswordKey = "Seed:AdminPassword";
    public const string ModeratorPasswordKey = "Seed:ModeratorPassword";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseSeeder));

        await SeedAdminAsync(db, config[AdminPasswordKey], logger);
        await SeedModeratorAsync(db, config[ModeratorPasswordKey], logger);
        await SeedCategoriesAsync(db);
    }

    private static async Task SeedAdminAsync(AppDbContext db, string? password, ILogger logger)
    {
        var adminExists = await db.Users.AnyAsync(u => u.Username == DefaultAdminUsername);

        if (adminExists)
            return;

        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("Bỏ qua tạo tài khoản admin mặc định: chưa cấu hình {Key}.", AdminPasswordKey);
            return;
        }

        // Tái sử dụng PasswordHasher của Infrastructure để hash giống hệt format lưu trong DB.
        var hasher = new Services.PasswordHasher();

        var admin = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            FullName = DefaultAdminFullName,
            Email = DefaultAdminEmail,
            Username = DefaultAdminUsername,
            PasswordHash = hasher.Hash(password),
            Role = (int)UserRole.Admin,
            Status = (int)UserStatus.Active,
            // Admin seed không cần OTP — đánh dấu đã xác thực để đăng nhập được ngay.
            IsEmailVerified = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.Users.Add(admin);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Seed tài khoản kiểm duyệt viên — chia sẻ công việc quản trị với Admin.
    /// Moderator có sẵn quyền đăng tin bán (không cần xin duyệt) nên
    /// SellerStatus được set luôn là Approved.
    /// </summary>
    private static async Task SeedModeratorAsync(AppDbContext db, string? password, ILogger logger)
    {
        var moderatorExists = await db.Users.AnyAsync(u => u.Username == DefaultModeratorUsername);

        if (moderatorExists)
            return;

        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("Bỏ qua tạo tài khoản moderator mặc định: chưa cấu hình {Key}.", ModeratorPasswordKey);
            return;
        }

        var hasher = new Services.PasswordHasher();

        var moderator = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            FullName = DefaultModeratorFullName,
            Email = DefaultModeratorEmail,
            Username = DefaultModeratorUsername,
            PasswordHash = hasher.Hash(password),
            Role = (int)UserRole.Moderator,
            Status = (int)UserStatus.Active,
            IsEmailVerified = true,
            // Moderator được phép đăng tin nhờ vai trò (SellerPermission.CanSell)
            // -> không cần SellerStatus = Approved.
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.Users.Add(moderator);
        await db.SaveChangesAsync();
    }

    private static async Task SeedCategoriesAsync(AppDbContext db)
    {
        await MigrateCategoryAsync(db, "giao-duc-tai-lieu", "dung-cu-tai-lieu-hoc-tap", "Dụng cụ & Tài liệu học tập", 2);
        await MigrateCategoryAsync(db, "the-thao-suc-khoe", "sac-dep-suc-khoe", "Sắc đẹp & Sức khỏe", 6);
        await MigrateCategoryAsync(db, "sac-dep-suc-khoe", "sac-dep-suc-khoe", "Sắc đẹp & Sức khỏe", 6);
        await MigrateCategoryAsync(db, "the-thao-thuc-pham-bo-sung", "the-thao-thuc-pham-bo-sung", "Thể thao & Thực phẩm bổ sung", 7);
        await MigrateCategoryAsync(db, "xe-co-phu-kien", "phu-kien-xe", "Phụ kiện xe", 8);
        await MigrateCategoryAsync(db, "nhac-cu", "nhac-cu", "Nhạc cụ", 9);
        await MigrateCategoryAsync(db, "khac", "khac", "Khác", 10);

        var categories = new (string Name, string Slug, int Order)[]
        {
            ("Sách", "sach", 1),
            ("Dụng cụ & Tài liệu học tập", "dung-cu-tai-lieu-hoc-tap", 2),
            ("Thời trang", "thoi-trang", 3),
            ("Đồ gia dụng", "do-gia-dung", 4),
            ("Điện tử", "dien-tu", 5),
            ("Sắc đẹp & Sức khỏe", "sac-dep-suc-khoe", 6),
            ("Thể thao & Thực phẩm bổ sung", "the-thao-thuc-pham-bo-sung", 7),
            ("Phụ kiện xe", "phu-kien-xe", 8),
            ("Nhạc cụ", "nhac-cu", 9),
            ("Khác", "khac", 10)
        };

        var existingSlugs = await db.Category.Select(c => c.Slug).ToListAsync();

        var missing = categories
            .Where(c => !existingSlugs.Contains(c.Slug))
            .Select(c => new Category
            {
                Id = 0,
                Name = c.Name,
                Slug = c.Slug,
                Order = c.Order
            })
            .ToList();

        if (missing.Count > 0)
        {
            db.Category.AddRange(missing);
            await db.SaveChangesAsync();
        }

        await MoveSportsSupplementItemsAsync(db);
    }

    private static async Task MoveSportsSupplementItemsAsync(AppDbContext db)
    {
        var beautyCat = await db.Category.FirstOrDefaultAsync(c => c.Slug == "sac-dep-suc-khoe");
        var sportsCat = await db.Category.FirstOrDefaultAsync(c => c.Slug == "the-thao-thuc-pham-bo-sung");
        if (beautyCat is null || sportsCat is null)
            return;

        string[] sportsKeywords =
        [
            "whey", "creatine", "bcaa", "eaa", "pre-workout", "preworkout", "mass", "protein",
            "supplement", "thuc pham bo sung", "shaker", "binh lac", "vot", "cau long",
            "pickleball", "tennis", "bong da", "bong ro", "bong chuyen", "gym", "yoga", "ta tay"
        ];

        var candidates = await db.Items.IgnoreQueryFilters()
            .Where(i => i.CategoryId == beautyCat.Id)
            .ToListAsync();

        var changed = false;
        foreach (var item in candidates)
        {
            var titleNorm = (item.TitleNormalized ?? string.Empty).ToLowerInvariant();
            var isSports = item.ItemCode.StartsWith("SP", StringComparison.OrdinalIgnoreCase) ||
                           sportsKeywords.Any(kw => titleNorm.Contains(kw, StringComparison.Ordinal));
            if (isSports)
            {
                item.CategoryId = sportsCat.Id;
                changed = true;
            }
        }

        if (changed)
            await db.SaveChangesAsync();
    }

    private static async Task MigrateCategoryAsync(
        AppDbContext db,
        string legacySlug,
        string targetSlug,
        string targetName,
        int targetOrder)
    {
        var targetCat = await db.Category.FirstOrDefaultAsync(c => c.Slug == targetSlug);

        if (!string.Equals(legacySlug, targetSlug, StringComparison.OrdinalIgnoreCase))
        {
            var legacyCat = await db.Category.FirstOrDefaultAsync(c => c.Slug == legacySlug);
            if (legacyCat is not null)
            {
                if (targetCat is null)
                {
                    legacyCat.Name = targetName;
                    legacyCat.Slug = targetSlug;
                    legacyCat.Order = targetOrder;
                    await db.SaveChangesAsync();
                    return;
                }

                var legacyItems = await db.Items.IgnoreQueryFilters()
                    .Where(i => i.CategoryId == legacyCat.Id)
                    .ToListAsync();
                if (legacyItems.Count > 0)
                {
                    foreach (var item in legacyItems)
                    {
                        item.CategoryId = targetCat.Id;
                        item.Category = targetCat;
                    }
                    await db.SaveChangesAsync();
                }

                db.Category.Remove(legacyCat);
                await db.SaveChangesAsync();
            }
        }

        if (targetCat is not null && (targetCat.Name != targetName || targetCat.Order != targetOrder))
        {
            targetCat.Name = targetName;
            targetCat.Order = targetOrder;
            await db.SaveChangesAsync();
        }
    }
}
