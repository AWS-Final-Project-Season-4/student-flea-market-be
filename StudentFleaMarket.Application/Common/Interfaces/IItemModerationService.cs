using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.DTOs.Moderator;

namespace StudentFleaMarket.Application.Common.Interfaces;

public interface IItemModerationService
{
    Task<ModeratorDashboardDto> GetDashboardAsync(Guid staffUserId, CancellationToken ct = default);

    Task<PagedResult<ModerationQueueItemDto>> ListItemsAsync(
        int? status,
        int? categoryId,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<ModerationQueueItemDto> GetItemAsync(Guid itemId, CancellationToken ct = default);

    Task<ModerationQueueItemDto> ApproveAsync(Guid staffUserId, Guid itemId, CancellationToken ct = default);

    Task<ModerationQueueItemDto> RejectAsync(
        Guid staffUserId,
        Guid itemId,
        string reason,
        CancellationToken ct = default);
}
