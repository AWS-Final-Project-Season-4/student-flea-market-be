using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.Common.Exceptions;
using StudentFleaMarket.Application.Common.Helpers;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Support;
using StudentFleaMarket.Domain.Common;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Application.Services;

public class SupportService : ISupportService
{
    private const int MaxPreviewLength = 150;

    private readonly ISupportRepository _supportRepo;
    private readonly IUserRepository _userRepo;

    public SupportService(ISupportRepository supportRepo, IUserRepository userRepo)
    {
        _supportRepo = supportRepo;
        _userRepo = userRepo;
    }

    public async Task<SupportThreadDto> CreateThreadAsync(
        Guid customerId,
        CreateSupportThreadRequestDto request,
        CancellationToken ct = default)
    {
        var customer = await GetActiveUserAsync(customerId, ct);

        var now = DateTime.UtcNow;
        var cleanMessage = request.InitialMessage.Trim();

        var thread = new SupportThread
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.Id,
            Subject = request.Subject.Trim(),
            Category = string.IsNullOrWhiteSpace(request.Category) ? "general" : request.Category.Trim().ToLowerInvariant(),
            Status = (int)SupportThreadStatus.Open,
            LastMessage = BuildPreview(cleanMessage),
            LastMessageAt = now,
            CustomerUnreadCount = 0,
            StaffUnreadCount = 1,
            CreatedAt = now,
            UpdatedAt = now
        };

        await _supportRepo.AddAsync(thread, ct);
        await _supportRepo.AddMessageAsync(new SupportMessage
        {
            Id = Guid.NewGuid(),
            SupportThreadId = thread.Id,
            SenderId = customer.Id,
            Content = cleanMessage,
            IsFromStaff = false,
            IsRead = false,
            SentAt = now
        }, ct);

        await _supportRepo.SaveChangesAsync(ct);

        var created = await _supportRepo.GetDetailAsync(thread.Id, ct) ?? thread;
        return MapThread(created);
    }

    public async Task<PagedResult<SupportThreadDto>> ListMyThreadsAsync(
        Guid customerId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var (threads, total) = await _supportRepo.ListByCustomerAsync(customerId, page, pageSize, ct);
        return new PagedResult<SupportThreadDto>
        {
            Items = threads.Select(MapThread).ToList(),
            TotalCount = total,
            Page = page < 1 ? 1 : page,
            PageSize = NormalizePageSize(pageSize)
        };
    }

    public async Task<PagedResult<SupportThreadDto>> ListForStaffAsync(
        Guid staffUserId,
        int? status,
        bool onlyMine,
        string? keyword,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        await EnsureStaffAsync(staffUserId, ct);

        var (threads, total) = await _supportRepo.ListForStaffAsync(
            staffUserId, status, onlyMine, keyword, page, pageSize, ct);

        return new PagedResult<SupportThreadDto>
        {
            Items = threads.Select(MapThread).ToList(),
            TotalCount = total,
            Page = page < 1 ? 1 : page,
            PageSize = NormalizePageSize(pageSize)
        };
    }

    public async Task<SupportThreadDto> GetThreadAsync(
        Guid viewerId,
        Guid threadId,
        CancellationToken ct = default)
    {
        var viewer = await GetActiveUserAsync(viewerId, ct);
        var thread = await GetThreadOrThrowAsync(threadId, ct);
        EnsureCanAccessThread(thread, viewer);
        return MapThread(thread);
    }

    public async Task<List<SupportMessageDto>> ListMessagesAsync(
        Guid viewerId,
        Guid threadId,
        CancellationToken ct = default)
    {
        var viewer = await GetActiveUserAsync(viewerId, ct);
        var thread = await GetThreadOrThrowAsync(threadId, ct);
        EnsureCanAccessThread(thread, viewer);

        var messages = await _supportRepo.ListMessagesAsync(threadId, ct);
        return messages.Select(MapMessage).ToList();
    }

    public async Task<SupportThreadDto> ClaimThreadAsync(
        Guid staffUserId,
        Guid threadId,
        CancellationToken ct = default)
    {
        var staff = await EnsureStaffAsync(staffUserId, ct);
        var tracked = await _supportRepo.GetByIdAsync(threadId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiên hỗ trợ.", "SUPPORT_THREAD_NOT_FOUND");

        if (tracked.Status == (int)SupportThreadStatus.Resolved)
            throw new ValidationException("Phiên hỗ trợ này đã được đóng.", "SUPPORT_THREAD_RESOLVED");

        tracked.AssignedStaffId = staff.Id;
        tracked.Status = (int)SupportThreadStatus.InProgress;
        tracked.UpdatedAt = DateTime.UtcNow;

        _supportRepo.Update(tracked);
        await _supportRepo.SaveChangesAsync(ct);

        var updated = await _supportRepo.GetDetailAsync(threadId, ct) ?? tracked;
        return MapThread(updated);
    }

    public async Task<SupportMessageDto> SendMessageAsync(
        Guid senderId,
        Guid threadId,
        string content,
        CancellationToken ct = default)
    {
        var sender = await GetActiveUserAsync(senderId, ct);
        var tracked = await _supportRepo.GetByIdAsync(threadId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiên hỗ trợ.", "SUPPORT_THREAD_NOT_FOUND");

        var isStaff = StaffPermission.CanSupportCustomers(sender);
        if (!isStaff && tracked.CustomerId != sender.Id)
            throw new ForbiddenException("Bạn không có quyền truy cập phiên hỗ trợ này.", "FORBIDDEN");

        var trimmed = content?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new ValidationException("Nội dung tin nhắn không được để trống.", "MESSAGE_CONTENT_EMPTY");

        var now = DateTime.UtcNow;
        var message = new SupportMessage
        {
            Id = Guid.NewGuid(),
            SupportThreadId = tracked.Id,
            SenderId = sender.Id,
            Content = trimmed,
            IsFromStaff = isStaff,
            IsRead = false,
            SentAt = now
        };

        await _supportRepo.AddMessageAsync(message, ct);

        if (isStaff)
        {
            tracked.AssignedStaffId ??= sender.Id;
            if (tracked.Status == (int)SupportThreadStatus.Open)
                tracked.Status = (int)SupportThreadStatus.InProgress;
            tracked.CustomerUnreadCount += 1;
        }
        else
        {
            if (tracked.Status == (int)SupportThreadStatus.Resolved)
            {
                tracked.Status = (int)SupportThreadStatus.InProgress;
                tracked.ResolvedAt = null;
            }
            tracked.StaffUnreadCount += 1;
        }

        tracked.LastMessage = BuildPreview(trimmed);
        tracked.LastMessageAt = now;
        tracked.UpdatedAt = now;

        _supportRepo.Update(tracked);
        await _supportRepo.SaveChangesAsync(ct);

        message.Sender = sender;
        return MapMessage(message);
    }

    public async Task MarkReadAsync(Guid readerId, Guid threadId, CancellationToken ct = default)
    {
        var reader = await GetActiveUserAsync(readerId, ct);
        var thread = await GetThreadOrThrowAsync(threadId, ct);
        EnsureCanAccessThread(thread, reader);

        var readerIsStaff = StaffPermission.CanSupportCustomers(reader);
        await _supportRepo.MarkReadAsync(threadId, readerIsStaff, ct);
    }

    public async Task<SupportThreadDto> ResolveThreadAsync(
        Guid actorId,
        Guid threadId,
        CancellationToken ct = default)
    {
        var actor = await GetActiveUserAsync(actorId, ct);
        var tracked = await _supportRepo.GetByIdAsync(threadId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiên hỗ trợ.", "SUPPORT_THREAD_NOT_FOUND");

        var isStaff = StaffPermission.CanSupportCustomers(actor);
        if (!isStaff && tracked.CustomerId != actor.Id)
            throw new ForbiddenException("Bạn không có quyền đóng phiên hỗ trợ này.", "FORBIDDEN");

        tracked.Status = (int)SupportThreadStatus.Resolved;
        tracked.ResolvedAt = DateTime.UtcNow;
        tracked.UpdatedAt = DateTime.UtcNow;
        if (isStaff && tracked.AssignedStaffId is null)
            tracked.AssignedStaffId = actor.Id;

        _supportRepo.Update(tracked);
        await _supportRepo.SaveChangesAsync(ct);

        var updated = await _supportRepo.GetDetailAsync(threadId, ct) ?? tracked;
        return MapThread(updated);
    }

    private async Task<ApplicationUser> GetActiveUserAsync(Guid userId, CancellationToken ct)
    {
        var user = await _userRepo.GetByIdAsync(userId, ct)
            ?? throw new NotFoundException("Không tìm thấy tài khoản.", "USER_NOT_FOUND");

        if (user.Status == (int)UserStatus.Banned)
            throw new ForbiddenException("Tài khoản đã bị cấm.", "ACCOUNT_BANNED");

        return user;
    }

    private async Task<ApplicationUser> EnsureStaffAsync(Guid userId, CancellationToken ct)
    {
        var user = await GetActiveUserAsync(userId, ct);
        if (!StaffPermission.CanSupportCustomers(user))
            throw new ForbiddenException("Chỉ Moderator hoặc Admin mới có quyền tư vấn hỗ trợ.", "FORBIDDEN");
        return user;
    }

    private async Task<SupportThread> GetThreadOrThrowAsync(Guid threadId, CancellationToken ct)
        => await _supportRepo.GetDetailAsync(threadId, ct)
            ?? throw new NotFoundException("Không tìm thấy phiên hỗ trợ.", "SUPPORT_THREAD_NOT_FOUND");

    private static void EnsureCanAccessThread(SupportThread thread, ApplicationUser viewer)
    {
        if (StaffPermission.CanSupportCustomers(viewer) || thread.CustomerId == viewer.Id)
            return;

        throw new ForbiddenException("Bạn không có quyền xem phiên hỗ trợ này.", "FORBIDDEN");
    }

    private static string BuildPreview(string content)
        => content.Length <= MaxPreviewLength ? content : string.Concat(content.AsSpan(0, MaxPreviewLength), "...");

    private static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => 20,
        > 100 => 100,
        _ => pageSize
    };

    private static SupportThreadDto MapThread(SupportThread t) => new()
    {
        Id = t.Id,
        Subject = t.Subject,
        Category = t.Category,
        Status = t.Status,
        StatusName = (SupportThreadStatus)t.Status switch
        {
            SupportThreadStatus.Open => "Open",
            SupportThreadStatus.InProgress => "InProgress",
            SupportThreadStatus.Resolved => "Resolved",
            _ => "Unknown"
        },
        Customer = new SupportPartyDto
        {
            Id = t.Customer.Id,
            FullName = t.Customer.FullName,
            Email = t.Customer.Email,
            AvatarUrl = t.Customer.AvatarUrl,
            RoleName = RoleNames.Of(t.Customer.Role)
        },
        AssignedStaff = t.AssignedStaff is null
            ? null
            : new SupportPartyDto
            {
                Id = t.AssignedStaff.Id,
                FullName = t.AssignedStaff.FullName,
                Email = t.AssignedStaff.Email,
                AvatarUrl = t.AssignedStaff.AvatarUrl,
                RoleName = RoleNames.Of(t.AssignedStaff.Role)
            },
        LastMessage = t.LastMessage,
        LastMessageAt = t.LastMessageAt,
        CustomerUnreadCount = t.CustomerUnreadCount,
        StaffUnreadCount = t.StaffUnreadCount,
        CreatedAt = t.CreatedAt,
        UpdatedAt = t.UpdatedAt,
        ResolvedAt = t.ResolvedAt
    };

    private static SupportMessageDto MapMessage(SupportMessage m) => new()
    {
        Id = m.Id,
        SupportThreadId = m.SupportThreadId,
        SenderId = m.SenderId,
        SenderName = m.Sender?.FullName ?? "",
        SenderAvatarUrl = m.Sender?.AvatarUrl,
        Content = m.Content,
        IsFromStaff = m.IsFromStaff,
        IsRead = m.IsRead,
        SentAt = m.SentAt
    };
}
