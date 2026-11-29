using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using StudentFleaMarket.API.Hubs;
using StudentFleaMarket.Application.Common.Interfaces;
using StudentFleaMarket.Application.DTOs.Support;

namespace StudentFleaMarket.API.Controllers;

/// <summary>
/// KÊNH TƯ VẤN / HỖ TRỢ KHÁCH HÀNG (dành cho mọi người dùng đã đăng nhập).
/// </summary>
[ApiController]
[Route("api/Support")]
[Authorize(Roles = "User, Admin, Moderator")]
[Produces("application/json")]
public class SupportController : ControllerBase
{
    private readonly ISupportService _supportService;
    private readonly IHubContext<ChatHub> _hubContext;

    public SupportController(ISupportService supportService, IHubContext<ChatHub> hubContext)
    {
        _supportService = supportService;
        _hubContext = hubContext;
    }

    [HttpPost("threads")]
    public async Task<IActionResult> CreateThread(
        [FromBody] CreateSupportThreadRequestDto request,
        CancellationToken ct)
    {
        var thread = await _supportService.CreateThreadAsync(GetUserId(), request, ct);
        await _hubContext.Clients.Group("support:staff").SendAsync("SupportThreadUpdated", thread, ct);
        return Ok(thread);
    }

    [HttpGet("threads/mine")]
    public async Task<IActionResult> ListMyThreads(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var result = await _supportService.ListMyThreadsAsync(GetUserId(), page, pageSize, ct);
        return Ok(result);
    }

    [HttpGet("threads/{id:guid}")]
    public async Task<IActionResult> GetThread(Guid id, CancellationToken ct)
    {
        var result = await _supportService.GetThreadAsync(GetUserId(), id, ct);
        return Ok(result);
    }

    [HttpGet("threads/{id:guid}/messages")]
    public async Task<IActionResult> ListMessages(Guid id, CancellationToken ct)
    {
        var result = await _supportService.ListMessagesAsync(GetUserId(), id, ct);
        return Ok(result);
    }

    [HttpPost("threads/{id:guid}/messages")]
    public async Task<IActionResult> SendMessage(
        Guid id,
        [FromBody] SendSupportMessageRequestDto request,
        CancellationToken ct)
    {
        var userId = GetUserId();
        var message = await _supportService.SendMessageAsync(userId, id, request.Content, ct);
        var thread = await _supportService.GetThreadAsync(userId, id, ct);

        await _hubContext.Clients.Group($"support:{id}").SendAsync("ReceiveSupportMessage", message, ct);
        await _hubContext.Clients.Group("support:staff").SendAsync("SupportThreadUpdated", thread, ct);
        await _hubContext.Clients.Group($"user:{thread.Customer.Id}").SendAsync("SupportThreadUpdated", thread, ct);

        return Ok(message);
    }

    [HttpPost("threads/{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        await _supportService.MarkReadAsync(GetUserId(), id, ct);
        return Ok(new { message = "Marked as read." });
    }

    [HttpPost("threads/{id:guid}/resolve")]
    public async Task<IActionResult> ResolveThread(Guid id, CancellationToken ct)
    {
        var thread = await _supportService.ResolveThreadAsync(GetUserId(), id, ct);
        await _hubContext.Clients.Group("support:staff").SendAsync("SupportThreadUpdated", thread, ct);
        await _hubContext.Clients.Group($"user:{thread.Customer.Id}").SendAsync("SupportThreadUpdated", thread, ct);
        return Ok(thread);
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
