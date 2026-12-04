using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using QuizBattle.Application.Admin;
using QuizBattle.Application.AiQuota;
using QuizBattle.Application.Auth;
using QuizBattle.Application.Common;
using QuizBattle.Domain;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Infrastructure.Persistence;

public sealed class AdminRepository(AppDbContext db) : IAdminRepository
{
    private const string LikeEscape = "\\";

    // CHỈ DÀNH CHO TEST (internal, qua InternalsVisibleTo), mặc định không làm gì; mã production không bao giờ đặt.
    // UseRowLocks = false bỏ FOR UPDATE; LockAdminRow = false chỉ khóa dòng đích; BeforeWrite chạy ngay trước SaveChanges,
    // BeforeCommit chạy sau SaveChanges và trước khi commit. LockAffectedUsers = false: xóa phòng chỉ khóa dòng admin (M21).
    internal bool UseRowLocks { get; set; } = true;

    internal bool LockAdminRow { get; set; } = true;

    internal bool LockAffectedUsers { get; set; } = true;

    internal Func<Task>? BeforeWrite { get; set; }

    internal Func<Task>? BeforeCommit { get; set; }

    public async Task<AdminStatsDto> GetStatsAsync(AdminStatsWindow window, CancellationToken cancellationToken)
    {
        // GROUP BY không trả dòng cho trạng thái có 0 phòng nên đọc bằng GetValueOrDefault.
        var rooms = await db.Rooms
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

        var finishedLast7Days = db.Rooms.Where(r =>
            r.Status == RoomStatus.Finished && r.EndedAt >= window.Last7DaysStart && r.EndedAt < window.TodayEnd);

        return new AdminStatsDto(
            await db.Users.CountAsync(cancellationToken),
            new AdminRoomCounts(
                Draft: rooms.GetValueOrDefault(RoomStatus.Draft),
                Lobby: rooms.GetValueOrDefault(RoomStatus.Lobby),
                InProgress: rooms.GetValueOrDefault(RoomStatus.InProgress),
                Finished: rooms.GetValueOrDefault(RoomStatus.Finished)),
            await finishedLast7Days.CountAsync(r => r.EndedAt >= window.TodayStart, cancellationToken),
            await finishedLast7Days.CountAsync(cancellationToken),
            await db.AiUsages
                .Where(u => u.Day == window.Today && u.Scope == AiQuotaScopes.Global)
                .Select(u => u.Count)
                .SingleOrDefaultAsync(cancellationToken),
            await db.PracticeXpDailies.Where(d => d.Day == window.Today).SumAsync(d => d.Xp, cancellationToken));
    }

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

    public async Task<User> ExecuteOnUserAsync(
        AdminActor actor, Guid targetUserId, Guid requestId, Func<User, AdminUserChange> work, CancellationToken cancellationToken)
    {
        EnsureNotTracked(actor.UserId, targetUserId);

        // READ COMMITTED tường minh: câu kiểm RequestId chạy sau khi hết chờ khóa phải thấy dòng mà request trước vừa commit.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        var users = await LoadUsersAsync(actor.UserId, targetUserId, cancellationToken);
        EnsureStillAdmin(users.SingleOrDefault(u => u.Id == actor.UserId), actor.TokenVersion);

        await EnsureNewRequestAsync(requestId, cancellationToken);

        var target = users.SingleOrDefault(u => u.Id == targetUserId)
            ?? throw new NotFoundException("Không tìm thấy tài khoản.", "user_not_found");
        var change = work(target); // ném exception -> rollback khi transaction Dispose, không lưu gì
        db.AdminActions.Add(change.Action);
        if (change.CoinTransaction is not null)
        {
            db.CoinTransactions.Add(change.CoinTransaction);
        }

        if (change.XpAdjustment is not null)
        {
            db.XpAdjustments.Add(change.XpAdjustment);
        }

        await SaveAndCommitAsync(transaction, cancellationToken);
        return target;
    }

    public Task<AdminRoomDto?> FindRoomAsync(string code, CancellationToken cancellationToken) =>
        db.Rooms.AsNoTracking()
            .Where(r => r.Code == code)
            .Select(r => new AdminRoomDto(
                r.Code, r.Topic, r.Status.ToString(), r.HostUser!.DisplayName, r.Players.Count, r.CreatedAt))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<Room> DeleteRoomAsync(
        AdminActor actor, string code, Guid requestId, Func<Room, AdminAction> work, CancellationToken cancellationToken)
    {
        // READ COMMITTED tường minh: mỗi câu sau khi hết chờ khóa phải thấy dữ liệu vừa commit (danh sách khóa, RequestId).
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        var (lockedRoom, users) = await db.LockRoomForDeletionAsync(code, actor.UserId, cancellationToken, LockAffectedUsers);
        EnsureStillAdmin(users.SingleOrDefault(u => u.Id == actor.UserId), actor.TokenVersion);
        await EnsureNewRequestAsync(requestId, cancellationToken);

        var room = lockedRoom ?? throw new NotFoundException("Không tìm thấy phòng.", "room_not_found");
        db.AdminActions.Add(work(room)); // ném exception -> rollback khi transaction Dispose, không xóa gì
        await db.Rooms.Where(r => r.Id == room.Id).ExecuteDeleteAsync(cancellationToken);

        await SaveAndCommitAsync(transaction, cancellationToken);
        return room;
    }

    public async Task<PagedResult<AdminActionDto>> GetActionsAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        var totalCount = await db.AdminActions.CountAsync(cancellationToken);
        var rows = await db.AdminActions.AsNoTracking()
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Join(db.Users, a => a.AdminUserId, u => u.Id, (a, u) => new { Action = a, u.DisplayName })
            // LEFT JOIN: TargetUserId không có FK, tài khoản đích có thể đã bị xóa (hoặc là dòng xóa phòng) → tên null.
            .GroupJoin(db.Users, x => x.Action.TargetUserId, u => (Guid?)u.Id, (x, targets) => new { x, targets })
            .SelectMany(g => g.targets.DefaultIfEmpty(), (g, t) => new
            {
                g.x.Action, g.x.DisplayName, TargetDisplayName = t == null ? null : t.DisplayName,
            })
            .OrderByDescending(x => x.Action.CreatedAt).ThenByDescending(x => x.Action.Id) // JOIN không bảo đảm giữ thứ tự của trang
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(x => new AdminActionDto(
                x.Action.Id, x.Action.AdminUserId, x.DisplayName, x.Action.Action.ToCode(), x.Action.TargetUserId,
                x.TargetDisplayName, x.Action.TargetRoomCode, x.Action.Amount, x.Action.Note, x.Action.CreatedAt))
            .ToList();
        return new PagedResult<AdminActionDto>(items, page, pageSize, totalCount);
    }

    /// <summary>
    /// Nếu DbContext đã theo dõi User từ trước, EF giữ giá trị CŨ dù câu FOR UPDATE đọc bản mới nhất. Khi đó kiểm quyền và
    /// số dư đều sai mà không báo lỗi. Đây là lỗi lập trình nên dừng ngay (500) trước khi khóa hay ghi gì.
    /// </summary>
    private void EnsureNotTracked(Guid adminId, Guid targetId)
    {
        if (db.ChangeTracker.Entries<User>().Any(e => e.Entity.Id == adminId || e.Entity.Id == targetId))
        {
            throw new InvalidOperationException("User đã được DbContext theo dõi trước khi khóa dòng; dữ liệu đọc sau khi khóa sẽ là bản cũ.");
        }
    }

    /// <summary>
    /// Khóa dòng admin và dòng đích bằng MỘT câu theo thứ tự Id. Phải khóa cả dòng admin: thêm AdminActions khiến FK lấy
    /// KEY SHARE trên dòng đó, xung đột với FOR UPDATE, nên hai admin thao tác lên nhau mà chỉ khóa đích sẽ deadlock.
    /// </summary>
    private async Task<List<User>> LoadUsersAsync(Guid adminId, Guid targetId, CancellationToken cancellationToken)
    {
        if (UseRowLocks)
        {
            Guid[] ids = LockAdminRow ? [adminId, targetId] : [targetId];
            var locked = await db.Users
                .FromSqlInterpolated($"SELECT * FROM \"Users\" WHERE \"Id\" = ANY({ids}) ORDER BY \"Id\" FOR UPDATE")
                .ToListAsync(cancellationToken);
            if (LockAdminRow)
            {
                return locked;
            }
        }

        return await db.Users.Where(u => u.Id == adminId || u.Id == targetId).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Chống chạy đua, không thay policy: policy đọc quyền TRƯỚC khi request chờ khóa, nên lúc lấy được khóa admin có thể đã
    /// bị khóa, bị thu quyền hoặc đổi phiên bản token. Dùng đúng dòng vừa khóa vì nó là bản mới nhất.
    /// </summary>
    private static void EnsureStillAdmin(User? admin, int tokenVersion)
    {
        if (admin is not { Role: UserRole.Admin } || !new AccountAccess(admin.LockedAt, admin.TokenVersion, admin.Role).Accepts(tokenVersion))
        {
            throw new ForbiddenException("Quyền quản trị của bạn không còn hiệu lực.", "admin_revoked");
        }
    }

    /// <summary>
    /// Kiểm trước 404 và nghiệp vụ: gửi lại một lệnh đã thành công phải ra duplicate_request, không phải already_locked hay
    /// room_not_found.
    /// </summary>
    private async Task EnsureNewRequestAsync(Guid requestId, CancellationToken cancellationToken)
    {
        if (await db.AdminActions.AnyAsync(a => a.RequestId == requestId, cancellationToken))
        {
            throw DuplicateRequest();
        }
    }

    /// <summary>Lưu thay đổi, nhật ký và dòng sổ cái (nếu có) trong cùng transaction rồi commit.</summary>
    private async Task SaveAndCommitAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        if (BeforeWrite is { } beforeWrite)
        {
            await beforeWrite();
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_AdminActions_RequestId" })
        {
            // Hai admin khác nhau, hai đích khác nhau, cùng RequestId: không chung khóa dòng nào nên chỉ unique index chặn được.
            throw DuplicateRequest();
        }

        if (BeforeCommit is { } beforeCommit)
        {
            await beforeCommit();
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static ConflictException DuplicateRequest() => new("Yêu cầu này đã được ghi nhận.", "duplicate_request");
}
