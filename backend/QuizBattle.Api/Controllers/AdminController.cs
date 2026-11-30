using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using QuizBattle.Api.Extensions;
using QuizBattle.Application.Admin;
using QuizBattle.Application.Common;

namespace QuizBattle.Api.Controllers;

/// <summary>
/// Policy và rate limit đặt ở cấp lớp để endpoint thêm sau không bị sót. Policy chạy trước rate limiter nên người không
/// phải admin luôn nhận 403 và không bị tính lượt.
/// </summary>
[ApiController]
[Authorize(Policy = AccountAccessItems.AdminPolicy)]
[EnableRateLimiting(RateLimitRejection.AdminPolicy)]
[Route("api/admin")]
public sealed class AdminController(IAdminService adminService) : ControllerBase
{
    [HttpGet("users")]
    [ProducesResponseType<PagedResult<AdminUserDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<AdminUserDto>>> GetUsers(
        [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        Ok(await adminService.GetUsersAsync(search, page, pageSize, cancellationToken));

    [HttpPost("users/{id:guid}/lock")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> LockUser(Guid id, AdminWriteRequest request, CancellationToken cancellationToken)
    {
        await adminService.LockUserAsync(GetActor(), id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("users/{id:guid}/unlock")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UnlockUser(Guid id, AdminWriteRequest request, CancellationToken cancellationToken)
    {
        await adminService.UnlockUserAsync(GetActor(), id, request, cancellationToken);
        return NoContent();
    }

    [HttpPost("users/{id:guid}/coin-adjustments")]
    [ProducesResponseType<CoinAdjustmentResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CoinAdjustmentResult>> AdjustCoins(Guid id, AdminAdjustmentRequest request, CancellationToken cancellationToken) =>
        Ok(await adminService.AdjustCoinsAsync(GetActor(), id, request, cancellationToken));

    [HttpPost("users/{id:guid}/xp-adjustments")]
    [ProducesResponseType<XpAdjustmentResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<XpAdjustmentResult>> AdjustXp(Guid id, AdminAdjustmentRequest request, CancellationToken cancellationToken) =>
        Ok(await adminService.AdjustXpAsync(GetActor(), id, request, cancellationToken));

    [HttpGet("actions")]
    [ProducesResponseType<PagedResult<AdminActionDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<AdminActionDto>>> GetActions(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        Ok(await adminService.GetActionsAsync(page, pageSize, cancellationToken));

    private AdminActor GetActor() => User.TryGetAccount(out var userId, out var tokenVersion)
        ? new AdminActor(userId, tokenVersion)
        : throw new UnauthorizedException("Phiên đăng nhập không hợp lệ.");
}
