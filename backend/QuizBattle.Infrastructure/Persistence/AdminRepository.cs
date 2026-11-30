using Microsoft.EntityFrameworkCore;
using QuizBattle.Application.Admin;
using QuizBattle.Application.Common;
using QuizBattle.Domain;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Infrastructure.Persistence;

public sealed class AdminRepository(AppDbContext db) : IAdminRepository
{
    private const string LikeEscape = "\\";

    public async Task<PagedResult<AdminUserDto>> GetUsersAsync(string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Users.AsNoTracking();
        if (search is not null)
        {
            // Escape "\" trước tiên, nếu không sẽ escape luôn dấu "\" vừa thêm cho % và _.
            var pattern = $"%{search.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_")}%";
            query = query.Where(u => EF.Functions.ILike(u.Email, pattern, LikeEscape) || EF.Functions.ILike(u.DisplayName, pattern, LikeEscape));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new { u.Id, u.Email, u.DisplayName, u.Role, u.LockedAt, u.TotalXp, u.CoinBalance, u.CreatedAt })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(u => new AdminUserDto(
                u.Id, u.Email, u.DisplayName, u.Role.ToCode(), u.LockedAt is not null, u.LockedAt,
                LevelCalculator.FromXp(u.TotalXp), u.TotalXp, u.CoinBalance, u.CreatedAt))
            .ToList();
        return new PagedResult<AdminUserDto>(items, page, pageSize, totalCount);
    }

    public async Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var totalCount = await db.AdminActions.CountAsync(cancellationToken);
        var rows = await db.AdminActions.AsNoTracking()
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Join(db.Users, a => a.AdminUserId, u => u.Id, (a, u) => new { Action = a, u.DisplayName })
            .OrderByDescending(x => x.Action.CreatedAt).ThenByDescending(x => x.Action.Id) // JOIN không bảo đảm giữ thứ tự của trang
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(x => new AdminActionDto(
                x.Action.Id, x.Action.AdminUserId, x.DisplayName, x.Action.Action.ToCode(), x.Action.TargetUserId,
                x.Action.TargetRoomCode, x.Action.Amount, x.Action.Note, x.Action.CreatedAt))
            .ToList();
        return new PagedResult<AdminActionDto>(items, page, pageSize, totalCount);
    }
}
