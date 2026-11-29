using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using StudentFleaMarket.API.Hubs;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Moderator;
using StudentFleaMarket.Application.DTOs.Support;

namespace StudentFleaMarket.API.Controllers;

/// <summary>
/// CỔNG MODERATOR (Admin & Moderator dùng chung; Admin có toàn bộ quyền này).
/// Phạm vi:
///   1. Kiểm duyệt tin đăng mới trước khi lên sàn (tiền kiểm policy).
///   2. Tư vấn & hỗ trợ khách hàng realtime.
/// (Duyệt Seller dùng /api/Admin/seller-requests vốn đã mở cho Admin, Moderator.)
/// </summary>
[ApiController]
[Route("api/Moderator")]
[Authorize(Roles = "Admin, Moderator")]
[Produces("application/json")]
public class ModeratorController : ControllerBase
{
    private readonly IItemModerationService _itemModerationService;
    private readonly ISupportService _supportService;
    private readonly IHubContext<ChatHub> _hubContext;

    public ModeratorController(
        IItemModerationService itemModerationService,
        ISupportService supportService,
        IHubContext<ChatHub> hubContext)
    {
        _itemModerationService = itemModerationService;
        _supportService = supportService;
        _hubContext = hubContext;
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(CancellationToken ct)
    {
        var result = await _itemModerationService.GetDashboardAsync(GetUserId(), ct);
        return Ok(result);
    }

    [HttpGet("items")]
    public async Task<IActionResult> ListItems(
        [FromQuery] int? status,
        [FromQuery] int? categoryId,
        [FromQuery] string? keyword,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var result = await _itemModerationService.ListItemsAsync(status, categoryId, keyword, page, pageSize, ct);
        return Ok(result);
    }

    [HttpGet("items/{id:guid}")]
    public async Task<IActionResult> GetItem(Guid id, CancellationToken ct)
    {
        var result = await _itemModerationService.GetItemAsync(id, ct);
        return Ok(result);
    }

    [HttpPost("items/{id:guid}/approve")]
    public async Task<IActionResult> ApproveItem(Guid id, CancellationToken ct)
    {
        var result = await _itemModerationService.ApproveAsync(GetUserId(), id, ct);
        return Ok(result);
    }

    [HttpPost("items/{id:guid}/reject")]
    public async Task<IActionResult> RejectItem(
        Guid id,
        [FromBody] RejectItemRequestDto request,
        CancellationToken ct)
    {
        var result = await _itemModerationService.RejectAsync(GetUserId(), id, request.Reason, ct);
        return Ok(result);
    }

    [HttpGet("support/threads")]
    public async Task<IActionResult> ListSupportThreads(
        [FromQuery] int? status,
        [FromQuery] bool onlyMine = false,
        [FromQuery] string? keyword = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 30,
        CancellationToken ct = default)
    {
        var result = await _supportService.ListForStaffAsync(
            GetUserId(), status, onlyMine, keyword, page, pageSize, ct);
        return Ok(result);
    }

    [HttpGet("support/threads/{id:guid}")]
    public async Task<IActionResult> GetSupportThread(Guid id, CancellationToken ct)
    {
        var result = await _supportService.GetThreadAsync(GetUserId(), id, ct);
        return Ok(result);
    }

    [HttpGet("support/threads/{id:guid}/messages")]
    public async Task<IActionResult> ListSupportMessages(Guid id, CancellationToken ct)
    {
        var result = await _supportService.ListMessagesAsync(GetUserId(), id, ct);
        return Ok(result);
    }

    [HttpPost("support/threads/{id:guid}/claim")]
    public async Task<IActionResult> ClaimSupportThread(Guid id, CancellationToken ct)
    {
        var thread = await _supportService.ClaimThreadAsync(GetUserId(), id, ct);
        await BroadcastSupportThreadUpdatedAsync(thread, ct);
        return Ok(thread);
    }

    [HttpPost("support/threads/{id:guid}/messages")]
    public async Task<IActionResult> SendSupportMessage(
        Guid id,
        [FromBody] SendSupportMessageRequestDto request,
        CancellationToken ct)
    {
        var userId = GetUserId();
        var message = await _supportService.SendMessageAsync(userId, id, request.Content, ct);
        var thread = await _supportService.GetThreadAsync(userId, id, ct);

        await _hubContext.Clients.Group($"support:{id}").SendAsync("ReceiveSupportMessage", message, ct);
        await BroadcastSupportThreadUpdatedAsync(thread, ct);

        return Ok(message);
    }

    [HttpPost("support/threads/{id:guid}/read")]
    public async Task<IActionResult> MarkSupportRead(Guid id, CancellationToken ct)
    {
        await _supportService.MarkReadAsync(GetUserId(), id, ct);
        return Ok(new { message = "Marked as read." });
    }

    [HttpPost("support/threads/{id:guid}/resolve")]
    public async Task<IActionResult> ResolveSupportThread(Guid id, CancellationToken ct)
    {
        var thread = await _supportService.ResolveThreadAsync(GetUserId(), id, ct);
        await BroadcastSupportThreadUpdatedAsync(thread, ct);
        return Ok(thread);
    }

    private async Task BroadcastSupportThreadUpdatedAsync(SupportThreadDto thread, CancellationToken ct)
    {
        await _hubContext.Clients.Group("support:staff").SendAsync("SupportThreadUpdated", thread, ct);
        await _hubContext.Clients.Group($"user:{thread.Customer.Id}").SendAsync("SupportThreadUpdated", thread, ct);
    }

    private Guid GetUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");

        if (!Guid.TryParse(raw, out var userId))
            throw new UnauthorizedAccessException("Token không hợp lệ.");

        return userId;
    }
}
