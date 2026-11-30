using Microsoft.EntityFrameworkCore;
using QuizBattle.Application.Admin;
using QuizBattle.Application.Common;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Infrastructure.Persistence;

public sealed class AdminRepository(AppDbContext db) : IAdminRepository
{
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
