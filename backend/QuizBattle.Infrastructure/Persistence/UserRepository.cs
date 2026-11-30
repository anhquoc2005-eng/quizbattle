using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuizBattle.Application.Auth;
using QuizBattle.Application.Common;
using QuizBattle.Application.Profile;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Infrastructure.Persistence;

public sealed class UserRepository(AppDbContext db) : IUserRepository
{
    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == email, cancellationToken);

    public Task<User?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, cancellationToken);

    public Task<AccountAccess?> GetAccessAsync(Guid id, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new AccountAccess(u.LockedAt, u.TokenVersion, u.Role))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task AddAsync(User user, CancellationToken cancellationToken)
    {
        db.Users.Add(user);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Hai request đăng ký cùng email cùng lúc: cả hai qua được bước kiểm tra trước, DB chặn ở đây.
            throw new ConflictException("Email đã được sử dụng.");
        }
    }

    public async Task<IReadOnlyList<RewardHistoryItemDto>> GetRewardHistoryAsync(Guid userId, int limit, CancellationToken cancellationToken) =>
        await db.MatchRewards.AsNoTracking()
            .Where(r => r.UserId == userId && r.Status == RewardStatus.Awarded)
            .OrderByDescending(r => r.FinishedAt)
            .Take(limit)
            .Select(r => new RewardHistoryItemDto(r.RoomCode, r.RoomTopic, r.FinishedAt, r.Score, r.RewardRank, r.Xp, r.Coins, r.RankBonus))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<XpRankRow>> GetTopByXpAsync(int count, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking()
            .Where(u => u.TotalXp > 0)
            .OrderByDescending(u => u.TotalXp).ThenBy(u => u.CreatedAt).ThenBy(u => u.Id)
            .Take(count)
            .Select(u => new XpRankRow(u.Id, u.DisplayName, u.TotalXp, db.UserAvatars.FirstOrDefault(a => a.UserId == u.Id)))
            .ToListAsync(cancellationToken);
}
