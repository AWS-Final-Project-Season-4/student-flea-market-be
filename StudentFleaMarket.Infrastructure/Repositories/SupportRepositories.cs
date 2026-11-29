using Microsoft.EntityFrameworkCore;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Domain.Enums;
using StudentFleaMarket.Infrastructure.Persistence;

namespace StudentFleaMarket.Infrastructure.Repositories;

public class SupportRepository : EfRepository<SupportThread>, ISupportRepository
{
    private readonly DbSet<SupportMessage> _messages;

    public SupportRepository(AppDbContext dbContext) : base(dbContext)
    {
        _messages = dbContext.Set<SupportMessage>();
    }

    public Task<SupportThread?> GetDetailAsync(Guid id, CancellationToken ct = default)
        => DbSet
            .AsNoTracking()
            .Include(s => s.Customer)
            .Include(s => s.AssignedStaff)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<(List<SupportThread> Threads, int TotalCount)> ListByCustomerAsync(
        Guid customerId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var q = DbSet
            .AsNoTracking()
            .Where(s => s.CustomerId == customerId);

        var total = await q.CountAsync(ct);
        var (p, size) = NormalizePage(page, pageSize);

        var items = await q
            .Include(s => s.Customer)
            .Include(s => s.AssignedStaff)
            .OrderByDescending(s => s.LastMessageAt ?? s.UpdatedAt)
            .Skip((p - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<(List<SupportThread> Threads, int TotalCount)> ListForStaffAsync(
        Guid staffUserId,
        int? status,
        bool onlyMine,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var q = DbSet.AsNoTracking();

        if (status.HasValue)
            q = q.Where(s => s.Status == status.Value);

        if (onlyMine)
            q = q.Where(s => s.AssignedStaffId == staffUserId);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var term = keyword.Trim().ToLower();
            q = q.Where(s =>
                s.Subject.ToLower().Contains(term) ||
                s.Customer.FullName.ToLower().Contains(term) ||
                s.Customer.Email.ToLower().Contains(term));
        }

        var total = await q.CountAsync(ct);
        var (p, size) = NormalizePage(page, pageSize);

        var items = await q
            .Include(s => s.Customer)
            .Include(s => s.AssignedStaff)
            .OrderBy(s => s.Status == (int)SupportThreadStatus.Resolved ? 1 : 0)
            .ThenByDescending(s => s.LastMessageAt ?? s.UpdatedAt)
            .Skip((p - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return (items, total);
    }

    public Task<List<SupportMessage>> ListMessagesAsync(Guid threadId, CancellationToken ct = default)
        => _messages
            .AsNoTracking()
            .Include(m => m.Sender)
            .Where(m => m.SupportThreadId == threadId)
            .OrderBy(m => m.SentAt)
            .ToListAsync(ct);

    public async Task AddMessageAsync(SupportMessage message, CancellationToken ct = default)
        => await _messages.AddAsync(message, ct);

    public async Task MarkReadAsync(Guid threadId, bool readerIsStaff, CancellationToken ct = default)
    {
        await _messages
            .Where(m => m.SupportThreadId == threadId && m.IsFromStaff != readerIsStaff && !m.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.IsRead, true), ct);

        if (readerIsStaff)
        {
            await DbSet
                .Where(t => t.Id == threadId && t.StaffUnreadCount > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.StaffUnreadCount, 0), ct);
        }
        else
        {
            await DbSet
                .Where(t => t.Id == threadId && t.CustomerUnreadCount > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CustomerUnreadCount, 0), ct);
        }
    }

    public Task<int> CountByStatusAsync(int status, CancellationToken ct = default)
        => DbSet.AsNoTracking().CountAsync(s => s.Status == status, ct);

    public Task<int> CountAssignedActiveAsync(Guid staffUserId, CancellationToken ct = default)
        => DbSet.AsNoTracking().CountAsync(
            s => s.AssignedStaffId == staffUserId && s.Status != (int)SupportThreadStatus.Resolved,
            ct);

    private static (int Page, int PageSize) NormalizePage(int page, int pageSize)
    {
        var p = page < 1 ? 1 : page;
        var size = pageSize switch
        {
            < 1 => 20,
            > 100 => 100,
            _ => pageSize
        };
        return (p, size);
    }
}
