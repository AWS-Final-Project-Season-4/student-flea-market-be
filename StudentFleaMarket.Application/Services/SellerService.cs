using Microsoft.EntityFrameworkCore;
using StudentFleaMarket.Application.Common;
using StudentFleaMarket.Application.Common.Exceptions;
using StudentFleaMarket.Application.Common.Helpers;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Seller;
using StudentFleaMarket.Application.DTOs.Trust;
using StudentFleaMarket.Domain.Entities;
using StudentFleaMarket.Domain.Enums;

namespace StudentFleaMarket.Application.Services;

/// <summary>
/// Xử lý năng lực bán hàng (Seller).
///
/// Người bán vẫn giữ UserRole = User, nên mọi quyền mua / yêu thích /
/// xem hồ sơ của user thường vẫn hoạt động bình thường.
/// Chỉ chức năng ĐĂNG TIN BÁN mới bị khoá cho tới khi Admin duyệt.
///
/// Admin và Moderator (kiểm duyệt viên) đều có sẵn quyền đăng tin và đều
/// duyệt / từ chối / thu hồi quyền bán được.
/// </summary>
public class SellerService : ISellerService
{
    private readonly IUserRepository _userRepo;
    private readonly IItemRepository _itemRepo;
    private readonly ITrustService _trustService;
    private readonly IReviewRepository _reviewRepo;
    private readonly IUserFollowRepository _followRepo;
    private readonly IEmailSender _emailSender;
    private readonly IChatRealtimeNotifier _chatNotifier;

    public SellerService(
        IUserRepository userRepo,
        IItemRepository itemRepo,
        ITrustService trustService,
        IReviewRepository reviewRepo,
        IUserFollowRepository followRepo,
        IEmailSender emailSender,
        IChatRealtimeNotifier chatNotifier)
    {
        _userRepo = userRepo;
        _itemRepo = itemRepo;
        _trustService = trustService;
        _reviewRepo = reviewRepo;
        _followRepo = followRepo;
        _emailSender = emailSender;
        _chatNotifier = chatNotifier;
    }

    // =====================================================================
    // PHÍA NGƯỜI DÙNG
    // =====================================================================

    public async Task<SellerStatusDto> GetStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await GetUserAsync(userId, ct);
        return MapStatus(user);
    }

    public async Task<SellerStatusDto> RequestAsync(
        Guid userId,
        SellerRequestDto request,
        CancellationToken ct = default)
    {
        var user = await GetUserAsync(userId, ct);

        // Admin / Moderator không cần xin quyền bán — đã có sẵn toàn bộ quyền.
        if (StaffPermission.IsStaff(user))
            throw new ValidationException(
                StaffPermission.IsAdmin(user)
                    ? "Tài khoản quản trị viên đã có đầy đủ quyền đăng bán."
                    : "Tài khoản kiểm duyệt viên đã có đầy đủ quyền đăng bán.",
                "ADMIN_ALREADY_CAN_SELL");

        switch ((SellerStatus)user.SellerStatus)
        {
            case SellerStatus.Pending:
                throw new ConflictException(
                    "Yêu cầu đang chờ Admin duyệt. Vui lòng đợi kết quả.",
                    "SELLER_REQUEST_PENDING");

            case SellerStatus.Approved:
                throw new ConflictException(
                    "Tài khoản của bạn đã được cấp quyền bán hàng.",
                    "SELLER_ALREADY_APPROVED");
        }

        // None hoặc Rejected -> gửi lại yêu cầu (cho phép gửi lại sau khi bị từ chối).
        user.SellerStatus = (int)SellerStatus.Pending;
        user.SellerRequestedAt = DateTime.UtcNow;
        user.SellerApprovedAt = null;
        user.SellerApprovedByUserId = null;
        user.SellerRejectionReason = null;
        user.UpdatedAt = DateTime.UtcNow;

        _userRepo.Update(user);
        await _userRepo.SaveChangesAsync(ct);

        await NotifyAdminsAsync(
            user,
            $"Yêu cầu trở thành người bán mới: {user.FullName}",
            BuildAdminNotificationBody(user, request.Note),
            ct);

        await BroadcastSellerQueueAsync(
            "seller_request",
            "Đơn đăng ký Seller mới",
            $"{user.FullName} vừa gửi yêu cầu xin cấp quyền bán hàng.",
            ct);

        return MapStatus(user);
    }

    public async Task<SellerStatusDto> CancelRequestAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await GetUserAsync(userId, ct);

        if ((SellerStatus)user.SellerStatus != SellerStatus.Pending)
            throw new ValidationException(
                "Không có yêu cầu nào đang chờ duyệt để hủy.",
                "SELLER_NO_PENDING_REQUEST");

        user.SellerStatus = (int)SellerStatus.None;
        user.SellerRequestedAt = null;
        user.SellerRejectionReason = null;
        user.UpdatedAt = DateTime.UtcNow;

        _userRepo.Update(user);
        await _userRepo.SaveChangesAsync(ct);

        await BroadcastSellerQueueAsync("seller_resolved", string.Empty, string.Empty, ct);

        return MapStatus(user);
    }

    // =====================================================================
    // PHÍA ADMIN
    // =====================================================================

    public async Task<PagedResult<AdminSellerRequestDto>> ListRequestsAsync(
        int? status,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var (users, total) = await _userRepo.ListSellerRequestsAsync(status, page, pageSize, ct);

        var result = new List<AdminSellerRequestDto>(users.Count);
        foreach (var u in users)
        {
            var itemCount = await _itemRepo.CountBySellerAsync(u.Id, ct);
            result.Add(MapAdminRequest(u, itemCount));
        }

        return new PagedResult<AdminSellerRequestDto>
        {
            Items = result,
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

    public async Task<AdminSellerRequestDto> ApproveAsync(
        Guid adminUserId,
        Guid targetUserId,
        CancellationToken ct = default)
    {
        // Người thực hiện phải là nhân viên (Admin hoặc Moderator).
        var actor = await GetUserAsync(adminUserId, ct);
        EnsureCanManageSeller(actor);

        var target = await GetUserAsync(targetUserId, ct);

        if ((SellerStatus)target.SellerStatus == SellerStatus.Approved)
            throw new ConflictException(
                "Tài khoản này đã được cấp quyền bán hàng.",
                "SELLER_ALREADY_APPROVED");

        if (target.Role == (int)UserRole.Admin)
            throw new ValidationException(
                "Tài khoản quản trị viên không cần cấp quyền bán.",
                "ADMIN_ALREADY_CAN_SELL");

        // Moderator đã có sẵn quyền bán (xem SellerPermission) -> không cần cấp.
        if (target.Role == (int)UserRole.Moderator)
            throw new ValidationException(
                "Tài khoản kiểm duyệt viên đã có sẵn quyền đăng bán.",
                "MODERATOR_ALREADY_CAN_SELL");

        // Tài khoản đang bị cấm thì không cấp quyền bán được — tránh tạo ra
        // tài khoản "được duyệt bán" nhưng không thể dùng do đã bị khoá.
        if (target.Status == (int)UserStatus.Banned)
            throw new ValidationException(
                "Không thể cấp quyền bán cho tài khoản đang bị cấm. Hãy gỡ cấm trước.",
                "BANNED_USER_CANNOT_BE_SELLER");

        target.SellerStatus = (int)SellerStatus.Approved;
        target.SellerApprovedAt = DateTime.UtcNow;
        target.SellerApprovedByUserId = adminUserId;
        target.SellerRejectionReason = null;
        target.UpdatedAt = DateTime.UtcNow;

        _userRepo.Update(target);
        await _userRepo.SaveChangesAsync(ct);

        var itemCount = await _itemRepo.CountBySellerAsync(target.Id, ct);

        QueueMailSafe(
            target.Email,
            target.FullName,
            "Yêu cầu trở thành người bán đã được duyệt",
            $@"<p>Chào <b>{System.Net.WebUtility.HtmlEncode(target.FullName)}</b>,</p>
                <p>Yêu cầu trở thành người bán của bạn đã được <b>duyệt</b>.</p>
                <p>Bạn đã có thể đăng tin bán đồ cũ trên Campus Thrift &amp; Exchange Hub.</p>");

        await BroadcastSellerQueueAsync("seller_resolved", string.Empty, string.Empty, ct);

        return MapAdminRequest(target, itemCount);
    }

    public async Task<AdminSellerRequestDto> RejectAsync(
        Guid adminUserId,
        Guid targetUserId,
        string? reason,
        CancellationToken ct = default)
    {
        var actor = await GetUserAsync(adminUserId, ct);
        EnsureCanManageSeller(actor);

        var target = await GetUserAsync(targetUserId, ct);

        if (target.Role == (int)UserRole.Admin)
            throw new ValidationException(
                "Không thể từ chối quyền bán của tài khoản quản trị viên.",
                "ADMIN_CANNOT_REJECT");

        // Moderator luôn có quyền bán -> không có "yêu cầu" để từ chối.
        if (target.Role == (int)UserRole.Moderator)
            throw new ValidationException(
                "Không thể từ chối quyền bán của tài khoản kiểm duyệt viên.",
                "MODERATOR_CANNOT_REJECT");

        if ((SellerStatus)target.SellerStatus == SellerStatus.Rejected)
            throw new ConflictException(
                "Yêu cầu này đã bị từ chối trước đó.",
                "SELLER_ALREADY_REJECTED");

        // Đang ĐƯỢC duyệt rồi thì phải dùng "revoke" (thu hồi quyền bán),
        // không phải "reject" (từ chối yêu cầu). Nếu không chặn, sẽ tạo ra
        // trạng thái mâu thuẫn: vừa "được duyệt" vừa "bị từ chối".
        if ((SellerStatus)target.SellerStatus == SellerStatus.Approved)
            throw new ValidationException(
                "Tài khoản này đang có quyền bán. " +
                "Hãy dùng thao tác thu hồi quyền bán thay vì từ chối.",
                "SELLER_USE_REVOKE_INSTEAD");

        target.SellerStatus = (int)SellerStatus.Rejected;
        target.SellerRejectionReason = string.IsNullOrWhiteSpace(reason)
            ? null
            : reason.Trim();
        target.SellerApprovedAt = null;
        target.SellerApprovedByUserId = null;
        target.UpdatedAt = DateTime.UtcNow;

        _userRepo.Update(target);
        await _userRepo.SaveChangesAsync(ct);

        // ---------------------------------------------------------------
        // Từ chối / mất quyền bán -> GỠ TOÀN BỘ tin đăng của tài khoản.
        // Nếu không, tin vẫn hiển thị công khai dù chủ tin không còn quyền
        // đăng -> vi phạm kỳ vọng của người mua.
        // ---------------------------------------------------------------
        var removedCount = await _itemRepo.RemoveAllBySellerAsync(target.Id, ct);

        var itemCount = await _itemRepo.CountBySellerAsync(target.Id, ct);

        var reasonHtml = target.SellerRejectionReason is null
            ? string.Empty
            : $"<p>Lý do: <i>{System.Net.WebUtility.HtmlEncode(target.SellerRejectionReason)}</i></p>";

        var removedHtml = removedCount > 0
            ? $"<p><b>{removedCount}</b> tin đăng của bạn đã được gỡ khỏi sàn khi quyền bán bị thu hồi.</p>"
            : string.Empty;

        QueueMailSafe(
            target.Email,
            target.FullName,
            "Yêu cầu trở thành người bán chưa được duyệt",
            $@"<p>Chào <b>{System.Net.WebUtility.HtmlEncode(target.FullName)}</b>,</p>
                <p>Yêu cầu trở thành người bán của bạn chưa được duyệt.</p>
                {reasonHtml}
                {removedHtml}
                <p>Bạn có thể gửi lại yêu cầu bất cứ lúc nào.</p>");

        await BroadcastSellerQueueAsync("seller_resolved", string.Empty, string.Empty, ct);

        return MapAdminRequest(target, itemCount);
    }

    public async Task<AdminSellerRequestDto> RevokeAsync(
        Guid adminUserId,
        Guid targetUserId,
        CancellationToken ct = default)
    {
        var actor = await GetUserAsync(adminUserId, ct);
        EnsureCanManageSeller(actor);

        var target = await GetUserAsync(targetUserId, ct);

        if (target.Role == (int)UserRole.Admin)
            throw new ValidationException(
                "Không thể thu hồi quyền bán của tài khoản quản trị viên.",
                "ADMIN_CANNOT_REVOKE");

        // Moderator luôn có quyền bán -> không có quyền bán để thu hồi.
        if (target.Role == (int)UserRole.Moderator)
            throw new ValidationException(
                "Không thể thu hồi quyền bán của tài khoản kiểm duyệt viên.",
                "MODERATOR_CANNOT_REVOKE");

        if ((SellerStatus)target.SellerStatus != SellerStatus.Approved)
            throw new ValidationException(
                "Tài khoản này hiện không có quyền bán để thu hồi.",
                "SELLER_NOT_APPROVED");

        target.SellerStatus = (int)SellerStatus.None;
        target.SellerApprovedAt = null;
        target.SellerApprovedByUserId = null;
        target.SellerRejectionReason = null;
        target.UpdatedAt = DateTime.UtcNow;

        _userRepo.Update(target);
        await _userRepo.SaveChangesAsync(ct);

        // ---------------------------------------------------------------
        // Thu hồi quyền bán -> GỠ TOÀN BỘ tin đăng của người bán.
        // Nếu không, tin vẫn hiển thị công khai dù người bán không còn
        // quyền đăng tin -> vi phạm kỳ vọng của người mua.
        // ---------------------------------------------------------------
        var removedCount = await _itemRepo.RemoveAllBySellerAsync(target.Id, ct);

        var itemCount = await _itemRepo.CountBySellerAsync(target.Id, ct);

        var removedHtml = removedCount > 0
            ? $"<p><b>{removedCount}</b> tin đăng của bạn đã được gỡ khỏi sàn khi quyền bán bị thu hồi.</p>"
            : string.Empty;

        QueueMailSafe(
            target.Email,
            target.FullName,
            "Quyền đăng bán đã bị thu hồi",
            $@"<p>Chào <b>{System.Net.WebUtility.HtmlEncode(target.FullName)}</b>,</p>
                <p>Quyền đăng bán của bạn đã bị thu hồi. Bạn vẫn có thể mua, yêu thích và tham gia bình thường.</p>
                {removedHtml}");

        return MapAdminRequest(target, itemCount);
    }

    // =====================================================================
    // HỒ SƠ NĂNG LỰC BÁN HÀNG (public)
    // =====================================================================

    public async Task<SellerProfileDto> GetSellerProfileAsync(
        Guid sellerId,
        Guid? viewerId,
        CancellationToken ct = default)
    {
        var seller = await _userRepo.GetByIdAsync(sellerId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        // Tài khoản dịch vụ AI không có hồ sơ bán hàng cho người dùng xem.
        if (seller.Role == (int)UserRole.AiService)
            throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        // Tín hiệu uy tín (badge + điểm + số giao dịch + số vi phạm).
        var trust = await _trustService.GetMetricsAsync(sellerId, ct);

        // Số tin đăng đang bán.
        var activeItemCount = await _itemRepo.CountBySellerAsync(sellerId, ct);

        // Đánh giá gần đây (tối đa 10, chỉ đánh giá hợp lệ).
        var (reviews, _) = await _reviewRepo.ListReceivedByUserAsync(
            sellerId, 1, 10, includeVoided: false, ct);

        var recentReviews = new List<ReviewDto>(reviews.Count);
        var hasViewerReviewed = false;

        foreach (var r in reviews)
        {
            if (viewerId.HasValue && r.ReviewerId == viewerId.Value)
                hasViewerReviewed = true;

            recentReviews.Add(new ReviewDto
            {
                Id = r.Id,
                Rating = r.Rating,
                Comment = r.Comment,
                ReviewerName = r.Reviewer?.FullName ?? "Người dùng",
                ReviewerAvatarUrl = r.Reviewer?.AvatarUrl,
                ItemTitle = r.Transaction?.Item?.Title ?? "",
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt,
                CanEdit = false
            });
        }

        // Số lượt theo dõi & trạng thái người xem đang theo dõi.
        var followersCount = await _followRepo.CountFollowersAsync(sellerId, ct);
        var followingCount = await _followRepo.CountFollowingAsync(sellerId, ct);
        var isFollowedByViewer = viewerId.HasValue && viewerId.Value != sellerId
            && await _followRepo.IsFollowingAsync(viewerId.Value, sellerId, ct);

        return new SellerProfileDto
        {
            Id = seller.Id,
            FullName = seller.FullName,
            Username = seller.Username,
            AvatarUrl = seller.AvatarUrl,
            CoverUrl = seller.CoverUrl,
            Bio = seller.Bio,
            SchoolName = seller.SchoolName,
            StudentCode = seller.StudentCode,
            CommonArea = seller.CommonArea,
            Dormitory = seller.Dormitory,
            IsEmailVerified = seller.IsEmailVerified,
            SellerStatus = seller.SellerStatus,
            CanSell = SellerPermission.CanSell(seller),
            FollowersCount = followersCount,
            FollowingCount = followingCount,
            IsFollowedByViewer = isFollowedByViewer,
            MemberSince = seller.CreatedAt,
            SellerApprovedAt = seller.SellerApprovedAt,
            ActiveItemCount = activeItemCount,
            Trust = trust,
            RecentReviews = recentReviews,
            HasViewerReviewed = hasViewerReviewed
        };
    }

    public async Task<FollowToggleResultDto> FollowUserAsync(
        Guid followerId,
        Guid targetUserId,
        CancellationToken ct = default)
    {
        if (followerId == targetUserId)
            throw new ValidationException("Bạn không thể tự theo dõi chính mình.", "CANNOT_FOLLOW_SELF");

        var target = await _userRepo.GetByIdAsync(targetUserId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");
        if (target.Role == (int)UserRole.AiService)
            throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        var exists = await _followRepo.IsFollowingAsync(followerId, targetUserId, ct);
        if (!exists)
        {
            await _followRepo.AddAsync(new UserFollow
            {
                FollowerId = followerId,
                FollowingId = targetUserId,
                CreatedAt = DateTime.UtcNow
            }, ct);
            await _followRepo.SaveChangesAsync(ct);
        }

        var count = await _followRepo.CountFollowersAsync(targetUserId, ct);
        return new FollowToggleResultDto
        {
            TargetUserId = targetUserId,
            IsFollowing = true,
            FollowersCount = count
        };
    }

    public async Task<FollowToggleResultDto> UnfollowUserAsync(
        Guid followerId,
        Guid targetUserId,
        CancellationToken ct = default)
    {
        var follow = await _followRepo.FirstOrDefaultAsync(
            f => f.FollowerId == followerId && f.FollowingId == targetUserId, ct);
        if (follow is not null)
        {
            _followRepo.Remove(follow);
            await _followRepo.SaveChangesAsync(ct);
        }

        var count = await _followRepo.CountFollowersAsync(targetUserId, ct);
        return new FollowToggleResultDto
        {
            TargetUserId = targetUserId,
            IsFollowing = false,
            FollowersCount = count
        };
    }

    public async Task<PagedResult<FollowUserDto>> ListFollowersAsync(
        Guid targetUserId,
        Guid? viewerId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var target = await _userRepo.GetByIdAsync(targetUserId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");
        if (target.Role == (int)UserRole.AiService)
            throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        var (users, total) = await _followRepo.ListFollowersAsync(targetUserId, page, pageSize, ct);
        return await MapFollowPageAsync(users, total, page, pageSize, viewerId, ct);
    }

    public async Task<PagedResult<FollowUserDto>> ListFollowingAsync(
        Guid targetUserId,
        Guid? viewerId,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var target = await _userRepo.GetByIdAsync(targetUserId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");
        if (target.Role == (int)UserRole.AiService)
            throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");

        var (users, total) = await _followRepo.ListFollowingAsync(targetUserId, page, pageSize, ct);
        return await MapFollowPageAsync(users, total, page, pageSize, viewerId, ct);
    }

    private async Task<PagedResult<FollowUserDto>> MapFollowPageAsync(
        List<ApplicationUser> users,
        int total,
        int page,
        int pageSize,
        Guid? viewerId,
        CancellationToken ct)
    {
        var pageNo = page < 1 ? 1 : page;
        var size = pageSize is < 1 or > 50 ? 20 : pageSize;

        if (users.Count == 0)
            return new PagedResult<FollowUserDto> { Items = [], TotalCount = total, Page = pageNo, PageSize = size };

        var userIds = users.Select(u => u.Id).ToList();
        var trustByUser = await _trustService.GetMetricsBatchAsync(userIds, ct);
        var viewerFollowing = viewerId.HasValue
            ? await _followRepo.GetFollowingIdsAsync(viewerId.Value, userIds, ct)
            : [];

        var items = users.Select(u =>
        {
            trustByUser.TryGetValue(u.Id, out var trust);
            return new FollowUserDto
            {
                Id = u.Id,
                FullName = u.FullName,
                Username = u.Username,
                AvatarUrl = u.AvatarUrl,
                SchoolName = u.SchoolName,
                IsEmailVerified = u.IsEmailVerified,
                CanSell = SellerPermission.CanSell(u),
                TrustPoints = trust?.TrustPoints ?? 0,
                RankName = trust?.RankName ?? "Người bán mới",
                HasVerifiedBadge = trust?.HasVerifiedBadge ?? false,
                IsFollowedByViewer = viewerFollowing.Contains(u.Id)
            };
        }).ToList();

        return new PagedResult<FollowUserDto>
        {
            Items = items,
            TotalCount = total,
            Page = pageNo,
            PageSize = size
        };
    }

    // =====================================================================
    // HELPERS
    // =====================================================================

    private async Task<ApplicationUser> GetUserAsync(Guid userId, CancellationToken ct)
    {
        return await _userRepo.GetByIdAsync(userId, ct)
            ?? throw new NotFoundException("Không tìm thấy người dùng.", "USER_NOT_FOUND");
    }

    /// <summary>
    /// Kiểm tra người thực hiện có quyền duyệt / từ chối / thu hồi quyền bán không.
    /// Admin và Moderator đều được (Moderator chia sẻ công việc khi Admin bận).
    ///
    /// Lưu ý: ngoài lớp [Authorize(Roles = ...)] ở API, tầng service vẫn phải
    /// tự kiểm tra — đây là lớp phòng thủ cuối cùng cho logic nghiệp vụ.
    /// </summary>
    private static void EnsureCanManageSeller(ApplicationUser actor)
    {
        if (!StaffPermission.CanApproveSeller(actor))
            throw new ForbiddenException(
                "Bạn không có quyền duyệt quyền bán.",
                "FORBIDDEN");
    }

    private static SellerStatusDto MapStatus(ApplicationUser user) => new()
    {
        SellerStatus = user.SellerStatus,
        SellerStatusName = StatusNameOf(user.SellerStatus),
        CanSell = SellerPermission.CanSell(user),
        RequestedAt = user.SellerRequestedAt,
        ApprovedAt = user.SellerApprovedAt,
        RejectionReason = user.SellerRejectionReason
    };

    private static AdminSellerRequestDto MapAdminRequest(ApplicationUser user, int itemCount) => new()
    {
        UserId = user.Id,
        FullName = user.FullName,
        Email = user.Email,
        Username = user.Username,
        SchoolName = user.SchoolName,
        StudentCode = user.StudentCode,
        PhoneNumber = user.PhoneNumber,
        SellerStatus = user.SellerStatus,
        SellerStatusName = StatusNameOf(user.SellerStatus),
        RequestedAt = user.SellerRequestedAt,
        ApprovedAt = user.SellerApprovedAt,
        RejectionReason = user.SellerRejectionReason,
        ItemCount = itemCount
    };

    /// <summary>
    /// Tên trạng thái dễ đọc cho frontend.
    /// </summary>
    public static string StatusNameOf(int status) => status switch
    {
        (int)SellerStatus.Pending => "Đang chờ duyệt",
        (int)SellerStatus.Approved => "Đã được duyệt",
        (int)SellerStatus.Rejected => "Bị từ chối",
        _ => "Chưa đăng ký bán"
    };

    private static string BuildAdminNotificationBody(ApplicationUser user, string? note)
    {
        var noteHtml = string.IsNullOrWhiteSpace(note)
            ? string.Empty
            : $"<p><b>Ghi chú:</b> {System.Net.WebUtility.HtmlEncode(note.Trim())}</p>";

        return $@"<p>Có tài khoản mới yêu cầu trở thành người bán.</p>
            <ul>
                <li><b>Họ tên:</b> {System.Net.WebUtility.HtmlEncode(user.FullName)}</li>
                <li><b>Email:</b> {System.Net.WebUtility.HtmlEncode(user.Email)}</li>
                <li><b>Trường:</b> {System.Net.WebUtility.HtmlEncode(user.SchoolName ?? "-")}</li>
                <li><b>Mã SV:</b> {System.Net.WebUtility.HtmlEncode(user.StudentCode ?? "-")}</li>
            </ul>
            {noteHtml}";
    }

    /// <summary>
    /// Gửi mail cho tất cả nhân viên (Admin + Moderator) để họ biết có yêu cầu mới.
    /// Moderator duyệt bán được (chia sẻ công việc với Admin khi Admin bận).
    /// Không để lỗi gửi mail làm hỏng luồng nghiệp vụ.
    /// </summary>
    private async Task NotifyAdminsAsync(
        ApplicationUser requester,
        string subject,
        string body,
        CancellationToken ct)
    {
        var staff = await _userRepo.ListAsync(
            u => u.Role == (int)UserRole.Admin || u.Role == (int)UserRole.Moderator, ct);

        foreach (var member in staff)
        {
            QueueMailSafe(member.Email, member.FullName, subject, body);
        }
    }

    private async Task BroadcastSellerQueueAsync(
        string kind,
        string title,
        string message,
        CancellationToken ct)
    {
        try
        {
            var pendingItems = await _itemRepo.CountByStatusAsync((int)ItemStatus.PendingApproval, ct);
            var (_, pendingSellers) = await _userRepo.ListSellerRequestsAsync((int)SellerStatus.Pending, 1, 1, ct);

            await _chatNotifier.BroadcastStaffAlertAsync(
                new StaffQueueAlertEvent(
                    Kind: kind,
                    Title: title,
                    Message: message,
                    PendingItemsCount: pendingItems,
                    PendingSellersCount: pendingSellers,
                    TimestampUtc: DateTime.UtcNow),
                ct);
        }
        catch (Exception)
        {
            // Không để lỗi đẩy SignalR làm hỏng luồng đăng ký / duyệt Seller.
        }
    }

    /// <summary>
    /// Đưa email vào hàng đợi chạy nền và bỏ qua lỗi — không chặn HTTP request khi SMTP chậm.
    /// </summary>
    private void QueueMailSafe(
        string to,
        string fullName,
        string subject,
        string body)
    {
        try
        {
            _emailSender.Enqueue(to, subject, body, true);
        }
        catch (Exception)
        {
            // Bỏ qua — nghiệp vụ chính đã được ghi nhận vào DB.
        }
    }
}
