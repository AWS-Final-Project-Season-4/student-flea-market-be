using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.Common.Exceptions;
using StudentFleaMarket.Application.Common.Helpers;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Items;
using StudentFleaMarket.Application.DTOs.Moderator;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Application.Services;

public class ItemModerationService : IItemModerationService
{
    private readonly IItemRepository _itemRepo;
    private readonly IUserRepository _userRepo;
    private readonly ISupportRepository _supportRepo;
    private readonly IChatRealtimeNotifier _chatNotifier;

    public ItemModerationService(
        IItemRepository itemRepo,
        IUserRepository userRepo,
        ISupportRepository supportRepo,
        IChatRealtimeNotifier chatNotifier)
    {
        _itemRepo = itemRepo;
        _userRepo = userRepo;
        _supportRepo = supportRepo;
        _chatNotifier = chatNotifier;
    }

    public async Task<ModeratorDashboardDto> GetDashboardAsync(
        Guid staffUserId,
        CancellationToken ct = default)
    {
        await EnsureReviewerAsync(staffUserId, ct);

        var pendingItems = await _itemRepo.CountByStatusAsync((int)ItemStatus.PendingApproval, ct);
        var approvedItems = await _itemRepo.CountByStatusAsync((int)ItemStatus.Available, ct);
        var rejectedItems = await _itemRepo.CountByStatusAsync((int)ItemStatus.Rejected, ct);
        var (_, pendingSellers) = await _userRepo.ListSellerRequestsAsync((int)SellerStatus.Pending, 1, 1, ct);
        var openSupport = await _supportRepo.CountByStatusAsync((int)SupportThreadStatus.Open, ct);
        var inProgressSupport = await _supportRepo.CountByStatusAsync((int)SupportThreadStatus.InProgress, ct);
        var mySupport = await _supportRepo.CountAssignedActiveAsync(staffUserId, ct);

        return new ModeratorDashboardDto
        {
            PendingItemsCount = pendingItems,
            ApprovedItemsCount = approvedItems,
            RejectedItemsCount = rejectedItems,
            PendingSellersCount = pendingSellers,
            OpenSupportThreadsCount = openSupport,
            InProgressSupportThreadsCount = inProgressSupport,
            MyAssignedSupportCount = mySupport
        };
    }

    public async Task<PagedResult<ModerationQueueItemDto>> ListItemsAsync(
        int? status,
        int? categoryId,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var (items, total) = await _itemRepo.ListForModerationQueueAsync(
            status, categoryId, keyword, page, pageSize, ct);

        return new PagedResult<ModerationQueueItemDto>
        {
            Items = items.Select(MapQueueItem).ToList(),
            TotalCount = total,
            Page = page < 1 ? 1 : page,
            PageSize = pageSize switch
            {
                < 1 => 20,
                > 100 => 100,
                _ => pageSize
            }
        };
    }

    public async Task<ModerationQueueItemDto> GetItemAsync(Guid itemId, CancellationToken ct = default)
    {
        var item = await _itemRepo.GetModerationDetailAsync(itemId, ct)
            ?? throw new NotFoundException("Không tìm thấy tin đăng.", "ITEM_NOT_FOUND");

        return MapQueueItem(item);
    }

    public async Task<ModerationQueueItemDto> ApproveAsync(
        Guid staffUserId,
        Guid itemId,
        CancellationToken ct = default)
    {
        await EnsureReviewerAsync(staffUserId, ct);

        var item = await _itemRepo.GetByIdAsync(itemId, ct)
            ?? throw new NotFoundException("Không tìm thấy tin đăng.", "ITEM_NOT_FOUND");

        if (item.IsDeleted)
            throw new ValidationException("Tin đăng này đã bị chủ tin gỡ bỏ.", "ITEM_DELETED");

        if (item.Status == (int)ItemStatus.Sold || item.Status == (int)ItemStatus.Reserved)
            throw new ValidationException("Không thể duyệt lại tin đã đặt trước hoặc đã bán.", "ITEM_ALREADY_FINALIZED");

        item.Status = (int)ItemStatus.Available;
        item.IsHidden = false;
        item.HiddenReason = null;
        item.HiddenByUserId = null;
        item.HiddenAt = null;
        item.RejectionReason = null;
        item.ReviewedByUserId = staffUserId;
        item.ReviewedAt = DateTime.UtcNow;
        item.UpdatedAt = DateTime.UtcNow;

        _itemRepo.Update(item);
        await _itemRepo.SaveChangesAsync(ct);

        await BroadcastItemResolvedAsync(ct);

        var updated = await _itemRepo.GetModerationDetailAsync(item.Id, ct) ?? item;
        return MapQueueItem(updated);
    }

    public async Task<ModerationQueueItemDto> RejectAsync(
        Guid staffUserId,
        Guid itemId,
        string reason,
        CancellationToken ct = default)
    {
        await EnsureReviewerAsync(staffUserId, ct);

        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length < 5)
            throw new ValidationException("Lý do từ chối phải có ít nhất 5 ký tự.", "INVALID_REJECTION_REASON");

        var item = await _itemRepo.GetByIdAsync(itemId, ct)
            ?? throw new NotFoundException("Không tìm thấy tin đăng.", "ITEM_NOT_FOUND");

        if (item.IsDeleted)
            throw new ValidationException("Tin đăng này đã bị chủ tin gỡ bỏ.", "ITEM_DELETED");

        if (item.Status == (int)ItemStatus.Sold)
            throw new ValidationException("Không thể từ chối tin đã bán.", "ITEM_ALREADY_SOLD");

        item.Status = (int)ItemStatus.Rejected;
        item.RejectionReason = trimmed;
        item.ReviewedByUserId = staffUserId;
        item.ReviewedAt = DateTime.UtcNow;
        item.UpdatedAt = DateTime.UtcNow;

        _itemRepo.Update(item);
        await _itemRepo.SaveChangesAsync(ct);

        await BroadcastItemResolvedAsync(ct);

        var updated = await _itemRepo.GetModerationDetailAsync(item.Id, ct) ?? item;
        return MapQueueItem(updated);
    }

    private async Task EnsureReviewerAsync(Guid staffUserId, CancellationToken ct)
    {
        var user = await _userRepo.GetByIdAsync(staffUserId, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản.", "USER_NOT_FOUND");

        if (!StaffPermission.CanReviewItems(user))
            throw new ForbiddenException("Chỉ Moderator hoặc Admin mới có quyền duyệt sản phẩm.", "FORBIDDEN");
    }

    private async Task BroadcastItemResolvedAsync(CancellationToken ct)
    {
        try
        {
            var pendingItems = await _itemRepo.CountByStatusAsync((int)ItemStatus.PendingApproval, ct);
            var (_, pendingSellers) = await _userRepo.ListSellerRequestsAsync((int)SellerStatus.Pending, 1, 1, ct);

            await _chatNotifier.BroadcastStaffAlertAsync(
                new StaffQueueAlertEvent(
                    Kind: "item_resolved",
                    Title: string.Empty,
                    Message: string.Empty,
                    PendingItemsCount: pendingItems,
                    PendingSellersCount: pendingSellers,
                    TimestampUtc: DateTime.UtcNow),
                ct);
        }
        catch (Exception)
        {
            // Bỏ qua nếu broadcast thất bại.
        }
    }

    private static ModerationQueueItemDto MapQueueItem(Domain.Entities.Item item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Slug = item.Slug,
        ItemCode = item.ItemCode,
        Description = item.Description,
        Color = item.Color,
        Quantity = item.Quantity,
        Price = item.Price,
        Condition = item.Condition,
        ConditionName = ItemEnumLabels.ConditionName(item.Condition),
        IsExchangeEnabled = item.IsExchangeEnabled,
        Location = item.Location,
        Status = item.Status,
        StatusName = ItemEnumLabels.StatusName(item.Status),
        CategoryId = item.CategoryId,
        CategoryName = item.Category?.Name ?? "",
        CategorySlug = item.Category?.Slug ?? "",
        SellerId = item.SellerId,
        SellerName = item.Seller?.FullName ?? "",
        SellerEmail = item.Seller?.Email,
        SellerSchool = item.Seller?.SchoolName,
        Images = item.Images
            .OrderBy(i => i.IsPrimary ? 0 : 1)
            .ThenBy(i => i.Order)
            .Select(i => new ItemImageDto
            {
                Id = i.Id,
                ImageUrl = i.ImageUrl,
                IsPrimary = i.IsPrimary,
                Order = i.Order
            })
            .ToList(),
        RejectionReason = item.RejectionReason,
        ReviewedByUserId = item.ReviewedByUserId,
        ReviewedByName = item.ReviewedBy?.FullName,
        ReviewedAt = item.ReviewedAt,
        CreatedAt = item.CreatedAt,
        UpdatedAt = item.UpdatedAt
    };
}
