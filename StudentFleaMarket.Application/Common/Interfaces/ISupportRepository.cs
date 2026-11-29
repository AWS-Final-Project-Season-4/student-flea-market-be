using StudentFleaMarket.Domain.Entities;

namespace StudentFleaMarket.Application.Common.Interfaces;

public interface ISupportRepository : IRepository<SupportThread>
{
    Task<SupportThread?> GetDetailAsync(Guid id, CancellationToken ct = default);

    Task<(List<SupportThread> Threads, int TotalCount)> ListByCustomerAsync(
        Guid customerId,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<(List<SupportThread> Threads, int TotalCount)> ListForStaffAsync(
        Guid staffUserId,
        int? status,
        bool onlyMine,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<List<SupportMessage>> ListMessagesAsync(Guid threadId, CancellationToken ct = default);

    Task AddMessageAsync(SupportMessage message, CancellationToken ct = default);

    Task MarkReadAsync(Guid threadId, bool readerIsStaff, CancellationToken ct = default);

    Task<int> CountByStatusAsync(int status, CancellationToken ct = default);

    Task<int> CountAssignedActiveAsync(Guid staffUserId, CancellationToken ct = default);
}
