using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.DTOs.Support;

namespace StudentFleaMarket.Application.Common.Interfaces;

public interface ISupportService
{
    Task<SupportThreadDto> CreateThreadAsync(
        Guid customerId,
        CreateSupportThreadRequestDto request,
        CancellationToken ct = default);

    Task<PagedResult<SupportThreadDto>> ListMyThreadsAsync(
        Guid customerId,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<PagedResult<SupportThreadDto>> ListForStaffAsync(
        Guid staffUserId,
        int? status,
        bool onlyMine,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<SupportThreadDto> GetThreadAsync(
        Guid viewerId,
        Guid threadId,
        CancellationToken ct = default);

    Task<List<SupportMessageDto>> ListMessagesAsync(
        Guid viewerId,
        Guid threadId,
        CancellationToken ct = default);

    Task<SupportThreadDto> ClaimThreadAsync(
        Guid staffUserId,
        Guid threadId,
        CancellationToken ct = default);

    Task<SupportMessageDto> SendMessageAsync(
        Guid senderId,
        Guid threadId,
        string content,
        CancellationToken ct = default);

    Task MarkReadAsync(Guid readerId, Guid threadId, CancellationToken ct = default);

    Task<SupportThreadDto> ResolveThreadAsync(
        Guid actorId,
        Guid threadId,
        CancellationToken ct = default);
}
