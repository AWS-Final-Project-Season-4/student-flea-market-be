using System.Linq.Expressions;
using StudentFleaMarket.Application.DTOs.Items;
using StudentFleaMarket.Domain.Entities;

namespace StudentFleaMarket.Application.Common.Interfaces;

/// <summary>
/// Repository riêng cho Item — cần truy vấn tìm kiếm & lọc nâng cao.
/// </summary>
public interface IItemRepository : IRepository<Item>
{
    /// <summary>
    /// Tìm kiếm & lọc tin đăng. Trả về danh sách đã phân trang + tổng số bản ghi.
    /// </summary>
    /// <param name="includeAllStatuses">
    /// true = bỏ qua bộ lọc trạng thái (dùng cho trang "Tin đăng của tôi" —
    /// chủ tin cần thấy cả tin đã gỡ / đã bán).
    /// </param>
    Task<(List<Item> Items, int TotalCount)> SearchAsync(
        ItemSearchQueryDto query,
        bool includeAllStatuses = false,
        CancellationToken ct = default);

    /// <summary>
    /// Lấy chi tiết tin đăng kèm các quan hệ (Seller, Category, Images) đã load.
    /// </summary>
    Task<Item?> GetDetailAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Lấy tin đăng theo slug (dùng cho URL thân thiện).
    /// </summary>
    Task<Item?> GetBySlugAsync(string slug, CancellationToken ct = default);

    /// <summary>
    /// Lấy tin đăng theo mã hàng (<c>ItemCode</c>) — mà người dùng nhập tay.
    ///
    /// Mã được chuẩn hóa (trim + uppercase) trước khi truy vấn để user gõ
    /// "ab12cd34" vẫn khớp với "AB12CD34" đã lưu.
    /// </summary>
    Task<Item?> GetByCodeAsync(string code, CancellationToken ct = default);

    /// <summary>
    /// Kiểm tra mã hàng đã tồn tại chưa (dùng khi sinh mã mới để tránh trùng).
    /// </summary>
    Task<bool> ExistsByCodeAsync(string code, CancellationToken ct = default);

    /// <summary>
    /// Lấy ảnh của tin đăng (tracked) — dùng khi cần cập nhật / xóa ảnh.
    /// </summary>
    Task<List<ItemImage>> GetImagesAsync(Guid itemId, CancellationToken ct = default);

    /// <summary>
    /// Thêm một ảnh vào tin đăng.
    /// </summary>
    Task AddImageAsync(ItemImage image, CancellationToken ct = default);

    /// <summary>
    /// Xóa một ảnh khỏi tin đăng.
    /// </summary>
    Task RemoveImageAsync(ItemImage image, CancellationToken ct = default);

    /// <summary>
    /// Đếm số tin đăng theo danh mục — dùng cho màn hình danh mục.
    /// </summary>
    Task<int> CountByCategoryAsync(int categoryId, CancellationToken ct = default);

    /// <summary>
    /// Đếm số tin đăng của một người bán (bỏ qua tin đã gỡ / soft delete).
    /// Dùng cho màn hình Admin duyệt người bán.
    /// </summary>
    Task<int> CountBySellerAsync(Guid sellerId, CancellationToken ct = default);

    /// <summary>
    /// Gỡ (soft delete) TOÀN BỘ tin đăng của một người bán.
    ///
    /// Dùng khi Admin thu hồi quyền bán hoặc cấm tài khoản — tin của người bán
    /// đó không được tiếp tục hiển thị công khai trên sàn.
    ///
    /// Soft delete (không xóa vật lý) để giữ lịch sử giao dịch / lượt yêu thích.
    /// Trả về số tin đăng đã gỡ.
    /// </summary>
    Task<int> RemoveAllBySellerAsync(Guid sellerId, CancellationToken ct = default);

    /// <summary>
    /// ẨN tin đăng do vi phạm (IsHidden = true) — KHÁC với soft delete.
    ///
    /// Tin bị ẩn vẫn còn trong DB và chủ tin vẫn thấy được (kèm lý do bị ẩn),
    /// nhưng bị loại khỏi mọi màn hình công khai của sàn.
    ///
    /// Trả về true nếu thực sự ẩn (trước đó chưa ẩn).
    /// </summary>
    Task<bool> HideAsync(
        Guid itemId,
        Guid staffUserId,
        string reason,
        CancellationToken ct = default);

    /// <summary>
    /// Bỏ ẩn tin đăng (sau khi xử lý nhầm).
    /// </summary>
    Task<bool> UnhideAsync(Guid itemId, CancellationToken ct = default);

    /// <summary>
    /// Đếm số tin đăng đang bị ẩn do kiểm duyệt.
    /// </summary>
    Task<int> CountHiddenAsync(CancellationToken ct = default);

    /// <summary>
    /// Danh sách tin đăng cho hàng đợi kiểm duyệt của Moderator / Admin.
    /// </summary>
    Task<(List<Item> Items, int TotalCount)> ListForModerationQueueAsync(
        int? status,
        int? categoryId,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default);

    /// <summary>
    /// Đếm số lượng tin đăng theo trạng thái cụ thể (bỏ qua tin đã xoá mềm).
    /// </summary>
    Task<int> CountByStatusAsync(int status, CancellationToken ct = default);

    /// <summary>
    /// Lấy chi tiết tin đăng kèm Category, Seller, Images và ReviewedBy.
    /// </summary>
    Task<Item?> GetModerationDetailAsync(Guid id, CancellationToken ct = default);
}

/// <summary>
/// Repository riêng cho Category.
/// Lưu ý: Category dùng khóa int (khác các entity khác dùng Guid),
/// nên cần overload GetByIdAsync(int).
/// </summary>
public interface ICategoryRepository : IRepository<Category>
{
    /// <summary>
    /// Lấy danh mục theo khóa int.
    /// </summary>
    Task<Category?> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Lấy tất cả danh mục (kèm số lượng tin đăng) sắp xếp theo Order.
    /// </summary>
    Task<List<(Category Category, int ItemCount)>> ListWithCountsAsync(CancellationToken ct = default);

    /// <summary>
    /// Lấy danh mục kèm số tin đăng đang bán VÀ số tin đang bị ẩn do kiểm duyệt.
    /// Dùng cho bảng quản lý danh mục của Admin / Moderator.
    /// </summary>
    Task<List<(Category Category, int ItemCount, int HiddenItemCount)>> ListForManagementAsync(
        CancellationToken ct = default);

    /// <summary>
    /// Đếm số tin đăng (chưa gỡ) của một danh mục — dùng để chặn xoá danh
    /// mục còn tin.
    /// </summary>
    Task<int> CountItemsAsync(int categoryId, CancellationToken ct = default);

    /// <summary>
    /// Kiểm tra slug đã tồn tại chưa (dùng khi tạo / đổi tên danh mục).
    /// </summary>
    Task<bool> ExistsBySlugAsync(string slug, CancellationToken ct = default);

    /// <summary>
    /// Lấy giá trị Order lớn nhất hiện tại — dùng để đặt danh mục mới
    /// xuống cuối danh sách.
    /// </summary>
    Task<int> GetMaxOrderAsync(CancellationToken ct = default);
}

/// <summary>
/// Repository riêng cho Favorite (Wishlist).
/// </summary>
public interface IFavoriteRepository : IRepository<Favorite>
{
    /// <summary>
    /// Lấy danh sách yêu thích của người dùng (phân trang).
    /// </summary>
    Task<(List<Favorite> Favorites, int TotalCount)> ListByUserAsync(
        Guid userId,
        FavoriteQueryDto query,
        CancellationToken ct = default);

    /// <summary>
    /// Kiểm tra người dùng đã yêu thích món đồ này chưa.
    /// </summary>
    Task<bool> ExistsAsync(Guid userId, Guid itemId, CancellationToken ct = default);

    /// <summary>
    /// Đếm số người đã yêu thích một món đồ.
    /// </summary>
    Task<int> CountByItemAsync(Guid itemId, CancellationToken ct = default);

    /// <summary>
    /// Lấy danh sách Id món đồ đã yêu thích của người dùng — dùng để đánh dấu
    /// IsFavorited khi trả về danh sách tin đăng.
    /// </summary>
    Task<List<Guid>> GetFavoriteItemIdsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Đếm số lượt yêu thích cho NHIỀU món đồ cùng lúc (1 query, tránh N+1).
    /// Trả về dictionary: itemId -> số lượt yêu thích.
    /// </summary>
    Task<Dictionary<Guid, int>> GetFavoriteCountsAsync(IEnumerable<Guid> itemIds, CancellationToken ct = default);
}
