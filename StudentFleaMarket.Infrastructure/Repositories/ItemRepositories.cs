using Microsoft.EntityFrameworkCore;
using StudentFleaMarket.Application.Common.Helpers;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Items;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Infrastructure.Persistence;

namespace StudentFleaMarket.Infrastructure.Repositories;

public class ItemRepository : EfRepository<Item>, IItemRepository
{
    public ItemRepository(AppDbContext dbContext) : base(dbContext) { }

    public async Task<(List<Item> Items, int TotalCount)> SearchAsync(
        ItemSearchQueryDto query,
        bool includeAllStatuses = false,
        CancellationToken ct = default)
    {
        var q = DbSet.AsNoTracking();

        // ----- Lọc theo trạng thái (mặc định chỉ hiện tin đang bán) -----
        if (includeAllStatuses)
        {
            // Chủ tin thấy tin đang bán, đang giữ chỗ, chờ duyệt hoặc bị từ chối.
            // Tin đã gỡ (Removed / IsDeleted) bị ẩn hẳn và tin đã bán (Sold) nằm ở Lịch sử giao dịch.
            if (query.Statuses is { Count: > 0 })
                q = q.Where(i => query.Statuses.Contains(i.Status));
            else
                q = q.Where(i =>
                    i.Status != (int)Domain.Enums.ItemStatus.Removed &&
                    i.Status != (int)Domain.Enums.ItemStatus.Sold);
        }
        else if (query.Statuses is { Count: > 0 })
            q = q.Where(i => query.Statuses.Contains(i.Status));
        else
            q = q.Where(i => i.Status == (int)Domain.Enums.ItemStatus.Available);

        // ----- Lọc tin bị kiểm duyệt ẩn -----
        // Tin bị ẩn KHÔNG hiển thị công khai. Nhưng chủ tin vẫn phải thấy tin
        // của mình (để biết vì sao bị ẩn) — xử lý ở ItemService: nếu người
        // xem là chủ tin thì bỏ qua bộ lọc này.
        if (!includeAllStatuses)
            q = q.Where(i => !i.IsHidden);

        // ----- Tìm kiếm theo từ khóa tiêu đề -----
        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            // TitleNormalized đã bỏ dấu + chuyển chữ thường khi ghi vào DB,
            // nên "sach" khớp "Sách", "LAP TRINH" khớp "Lập trình".
            // Contains() -> dịch thành LIKE '%...%' trên Npgsql và chạy được
            // cả với InMemory provider (không dùng EF.Functions.ILike).
            var keyword = SlugHelper.NormalizeForSearch(query.Keyword);
            if (keyword.Length > 0)
                q = q.Where(i => i.TitleNormalized.Contains(keyword));
        }

        // ----- Lọc theo danh mục -----
        if (query.CategoryIds is { Count: > 0 })
            q = q.Where(i => query.CategoryIds.Contains(i.CategoryId));

        if (!string.IsNullOrWhiteSpace(query.CategorySlug))
        {
            var slug = query.CategorySlug.Trim();
            q = q.Where(i => i.Category.Slug == slug);
        }

        // ----- Lọc theo khoảng giá -----
        if (query.MinPrice.HasValue)
            q = q.Where(i => i.Price >= query.MinPrice.Value);

        if (query.MaxPrice.HasValue)
            q = q.Where(i => i.Price <= query.MaxPrice.Value);

        // ----- Lọc theo độ mới -----
        if (query.Conditions is { Count: > 0 })
            q = q.Where(i => query.Conditions.Contains(i.Condition));

        // ----- Lọc tin cho phép đổi đồ -----
        if (query.ExchangeOnly == true)
            q = q.Where(i => i.IsExchangeEnabled);

        // ----- Lọc theo địa điểm (chứa) -----
        if (!string.IsNullOrWhiteSpace(query.Location))
        {
            var location = query.Location.Trim().ToLower();
            q = q.Where(i => i.Location.ToLower().Contains(location));
        }

        // ----- Lọc theo người bán -----
        if (query.SellerId.HasValue)
            q = q.Where(i => i.SellerId == query.SellerId.Value);

        var total = await q.CountAsync(ct);

        // ----- Sắp xếp -----
        q = ApplySort(q, query.SortBy);

        // ----- Phân trang -----
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize switch
        {
            < 1 => 20,
            > 100 => 100,
            _ => query.PageSize
        };

        var items = await q
            .Include(i => i.Category)
            .Include(i => i.Seller)
            .Include(i => i.Images)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, total);
    }

    private static IQueryable<Item> ApplySort(IQueryable<Item> q, string? sortBy)
    {
        return sortBy?.ToLowerInvariant() switch
        {
            ItemSortOptions.Oldest => q.OrderBy(i => i.CreatedAt),
            ItemSortOptions.PriceAsc => q.OrderBy(i => i.Price).ThenBy(i => i.CreatedAt),
            ItemSortOptions.PriceDesc => q.OrderBy(i => i.Price).ThenBy(i => i.CreatedAt),
            ItemSortOptions.MostFavorited => q.OrderByDescending(i => i.Favorites.Count).ThenBy(i => i.CreatedAt),
            _ => q.OrderByDescending(i => i.CreatedAt)
        };
    }

    public Task<Item?> GetDetailAsync(Guid id, CancellationToken ct = default)
        => DbSet
            .AsNoTracking()
            .Include(i => i.Category)
            .Include(i => i.Seller)
            .Include(i => i.Images)
            .FirstOrDefaultAsync(i => i.Id == id, ct);

    public Task<Item?> GetBySlugAsync(string slug, CancellationToken ct = default)
        => DbSet
            .AsNoTracking()
            .Include(i => i.Category)
            .Include(i => i.Seller)
            .Include(i => i.Images)
            .FirstOrDefaultAsync(i => i.Slug == slug, ct);

    public Task<Item?> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        // Mã cũ (seed/demo) có thể chứa O/I/L mà Normalize() đổi thành 0/1,
        // nên so khớp cả dạng đã chuẩn hoá lẫn dạng gốc (chỉ viết hoa, bỏ '-').
        var normalized = ItemCodeHelper.Normalize(code);
        var raw = ItemCodeHelper.CleanRaw(code);

        return DbSet
            .AsNoTracking()
            .Include(i => i.Category)
            .Include(i => i.Seller)
            .Include(i => i.Images)
            .FirstOrDefaultAsync(i => i.ItemCode == normalized || i.ItemCode == raw, ct);
    }

    public Task<bool> ExistsByCodeAsync(string code, CancellationToken ct = default)
    {
        var normalized = ItemCodeHelper.Normalize(code);
        var raw = ItemCodeHelper.CleanRaw(code);
        return DbSet.AnyAsync(i => i.ItemCode == normalized || i.ItemCode == raw, ct);
    }

    public Task<int> CountByCategoryAsync(int categoryId, CancellationToken ct = default)
        => DbSet.CountAsync(i => i.CategoryId == categoryId, ct);

    public Task<int> CountBySellerAsync(Guid sellerId, CancellationToken ct = default)
        => DbSet.CountAsync(i => i.SellerId == sellerId, ct);

    /// <summary>
    /// Gỡ toàn bộ tin đăng của một người bán (soft delete hàng loạt).
    ///
    /// Dùng khi Admin thu hồi quyền bán / cấm tài khoản: toàn bộ tin của người
    /// bán đó phải biến mất khỏi sàn. Giữ lại record để không mất lịch sử.
    /// </summary>
    public async Task<int> RemoveAllBySellerAsync(Guid sellerId, CancellationToken ct = default)
    {
        var items = await DbSet
            .Where(i => i.SellerId == sellerId && !i.IsDeleted)
            .ToListAsync(ct);

        if (items.Count == 0)
            return 0;

        var now = DateTime.UtcNow;

        foreach (var item in items)
        {
            item.IsDeleted = true;
            item.Status = (int)Domain.Enums.ItemStatus.Removed;
            item.UpdatedAt = now;
        }

        DbContext.UpdateRange(items);
        await DbContext.SaveChangesAsync(ct);

        return items.Count;
    }

    /// <summary>
    /// Lấy ảnh theo itemId. KHÔNG dùng AsNoTracking vì cần theo dõi thay đổi
    /// (thêm/xóa ảnh) trước khi SaveChanges.
    /// </summary>
    public async Task<List<ItemImage>> GetImagesAsync(Guid itemId, CancellationToken ct = default)
    {
        return await DbContext.ItemImages
            .Where(img => img.ItemId == itemId)
            .OrderBy(img => img.Order)
            .ToListAsync(ct);
    }

    public async Task AddImageAsync(ItemImage image, CancellationToken ct = default)
    {
        await DbContext.ItemImages.AddAsync(image, ct);
    }

    public async Task RemoveImageAsync(ItemImage image, CancellationToken ct = default)
    {
        DbContext.ItemImages.Remove(image);
        await Task.CompletedTask;
    }

    // ---------------------------------------------------- KIỂM DUYỆT TIN ĐĂNG

    /// <summary>
    /// Ẩn tin đăng do vi phạm (IsHidden = true).
    ///
    /// KHÁC với RemoveAllBySellerAsync (soft delete): tin ẩn vẫn còn trong DB,
    /// chủ tin vẫn thấy được kèm lý do bị ẩn, và có thể bỏ ẩn nếu xử lý nhầm.
    /// </summary>
    public async Task<bool> HideAsync(
        Guid itemId,
        Guid staffUserId,
        string reason,
        CancellationToken ct = default)
    {
        var item = await DbSet.FirstOrDefaultAsync(i => i.Id == itemId, ct);

        if (item is null || item.IsHidden)
            return false;

        item.IsHidden = true;
        item.HiddenByUserId = staffUserId;
        item.HiddenReason = reason;
        item.HiddenAt = DateTime.UtcNow;
        item.UpdatedAt = DateTime.UtcNow;

        DbSet.Update(item);
        await SaveChangesAsync(ct);

        return true;
    }

    public async Task<bool> UnhideAsync(Guid itemId, CancellationToken ct = default)
    {
        var item = await DbSet.FirstOrDefaultAsync(i => i.Id == itemId, ct);

        if (item is null || !item.IsHidden)
            return false;

        item.IsHidden = false;
        item.HiddenByUserId = null;
        item.HiddenReason = null;
        item.HiddenAt = null;
        item.UpdatedAt = DateTime.UtcNow;

        DbSet.Update(item);
        await SaveChangesAsync(ct);

        return true;
    }

    public Task<int> CountHiddenAsync(CancellationToken ct = default)
        => DbSet.AsNoTracking().CountAsync(i => i.IsHidden, ct);

    public async Task<(List<Item> Items, int TotalCount)> ListForModerationQueueAsync(
        int? status,
        int? categoryId,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var q = DbSet.AsNoTracking().Where(i => !i.IsDeleted);

        if (status.HasValue)
            q = q.Where(i => i.Status == status.Value);

        if (categoryId.HasValue)
            q = q.Where(i => i.CategoryId == categoryId.Value);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var normalized = SlugHelper.NormalizeForSearch(keyword);
            if (normalized.Length > 0)
                q = q.Where(i => i.TitleNormalized.Contains(normalized) || i.ItemCode.Contains(keyword.Trim().ToUpper()));
        }

        var total = await q.CountAsync(ct);

        var pageNo = page < 1 ? 1 : page;
        var size = pageSize switch
        {
            < 1 => 20,
            > 100 => 100,
            _ => pageSize
        };

        var items = await q
            .Include(i => i.Category)
            .Include(i => i.Seller)
            .Include(i => i.Images)
            .Include(i => i.ReviewedBy)
            .OrderByDescending(i => i.Status == (int)Domain.Enums.ItemStatus.PendingApproval)
            .ThenByDescending(i => i.UpdatedAt)
            .Skip((pageNo - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<int> CountByStatusAsync(int status, CancellationToken ct = default)
        => DbSet.AsNoTracking().CountAsync(i => !i.IsDeleted && i.Status == status, ct);

    public Task<Item?> GetModerationDetailAsync(Guid id, CancellationToken ct = default)
        => DbSet
            .AsNoTracking()
            .Include(i => i.Category)
            .Include(i => i.Seller)
            .Include(i => i.Images)
            .Include(i => i.ReviewedBy)
            .FirstOrDefaultAsync(i => i.Id == id && !i.IsDeleted, ct);
}

public class CategoryRepository : EfRepository<Category>, ICategoryRepository
{
    public CategoryRepository(AppDbContext dbContext) : base(dbContext) { }

    public Task<Category?> GetByIdAsync(int id, CancellationToken ct = default)
        => DbSet.FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<List<(Category Category, int ItemCount)>> ListWithCountsAsync(CancellationToken ct = default)
    {
        var rows = await DbSet
            .AsNoTracking()
            .OrderBy(c => c.Order)
            .ThenBy(c => c.Name)
            .Select(c => new
            {
                Category = c,
                ItemCount = c.Items.Count(i => !i.IsDeleted && i.Status == (int)Domain.Enums.ItemStatus.Available)
            })
            .ToListAsync(ct);

        return rows.Select(x => (x.Category, x.ItemCount)).ToList();
    }

    public async Task<List<(Category Category, int ItemCount, int HiddenItemCount)>> ListForManagementAsync(
        CancellationToken ct = default)
    {
        var rows = await DbSet
            .AsNoTracking()
            .OrderBy(c => c.Order)
            .ThenBy(c => c.Name)
            .Select(c => new
            {
                Category = c,
                ItemCount = c.Items.Count(i => !i.IsDeleted && i.Status == (int)Domain.Enums.ItemStatus.Available),
                HiddenItemCount = c.Items.Count(i => i.IsHidden)
            })
            .ToListAsync(ct);
        return rows.Select(x => (x.Category, x.ItemCount, x.HiddenItemCount)).ToList();
    }

    public Task<int> CountItemsAsync(int categoryId, CancellationToken ct = default)
        => DbSet.AsNoTracking()
            .SelectMany(c => c.Items)
            .CountAsync(i => i.CategoryId == categoryId && !i.IsDeleted, ct);

    public Task<bool> ExistsBySlugAsync(string slug, CancellationToken ct = default)
        => DbSet.AsNoTracking().AnyAsync(c => c.Slug == slug, ct);

    public async Task<int> GetMaxOrderAsync(CancellationToken ct = default)
    {
        var max = await DbSet.AsNoTracking()
            .Select(c => (int?)c.Order)
            .MaxAsync(ct);

        return max ?? 0;
    }
}

public class FavoriteRepository : EfRepository<Favorite>, IFavoriteRepository
{
    public FavoriteRepository(AppDbContext dbContext) : base(dbContext) { }

    public async Task<(List<Favorite> Favorites, int TotalCount)> ListByUserAsync(
        Guid userId,
        FavoriteQueryDto query,
        CancellationToken ct = default)
    {
        var q = DbSet.AsNoTracking().Where(f => f.UserId == userId);

        var total = await q.CountAsync(ct);

        q = query.SortBy?.ToLowerInvariant() switch
        {
            "price_asc" => q.OrderBy(f => f.Item.Price),
            "price_desc" => q.OrderByDescending(f => f.Item.Price),
            _ => q.OrderByDescending(f => f.CreatedAt)
        };

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize switch
        {
            < 1 => 20,
            > 100 => 100,
            _ => query.PageSize
        };

        var favorites = await q
            .Include(f => f.Item)
                .ThenInclude(i => i.Category)
            .Include(f => f.Item)
                .ThenInclude(i => i.Seller)
            .Include(f => f.Item)
                .ThenInclude(i => i.Images)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (favorites, total);
    }

    public Task<bool> ExistsAsync(Guid userId, Guid itemId, CancellationToken ct = default)
        => DbSet.AnyAsync(f => f.UserId == userId && f.ItemId == itemId, ct);

    public Task<int> CountByItemAsync(Guid itemId, CancellationToken ct = default)
        => DbSet.CountAsync(f => f.ItemId == itemId, ct);

    public Task<List<Guid>> GetFavoriteItemIdsAsync(Guid userId, CancellationToken ct = default)
        => DbSet
            .Where(f => f.UserId == userId)
            .Select(f => f.ItemId)
            .ToListAsync(ct);

    public async Task<Dictionary<Guid, int>> GetFavoriteCountsAsync(
        IEnumerable<Guid> itemIds,
        CancellationToken ct = default)
    {
        var ids = itemIds.Distinct().ToList();

        if (ids.Count == 0)
            return new Dictionary<Guid, int>();

        // 1 query duy nhất, group by để đếm số lượt yêu thích từng tin.
        var rows = await DbSet
            .Where(f => ids.Contains(f.ItemId))
            .GroupBy(f => f.ItemId)
            .Select(g => new { ItemId = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.ItemId, r => r.Count);
    }
}
