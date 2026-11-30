using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;

namespace QuizBattle.Tests.Integration;

/// <summary>Schema quản trị (migration AddAdmin) trên Postgres thật: mặc định, CHECK, unique, FK và RLS.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminSchemaTests(DatabaseFixture fixture)
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";

    [RequiresDatabaseFact]
    public async Task NewUser_DefaultsToUserRoleVersionZeroUnlocked()
    {
        // INSERT bằng SQL, không nêu ba cột mới: kiểm DEFAULT của DB chứ không phải giá trị mặc định của C#.
        var id = Guid.NewGuid();
        await using var db = fixture.CreateContext();
        await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO "Users" ("Id", "Email", "PasswordHash", "DisplayName", "CreatedAt") VALUES ({id}, {$"{id:N}@test.local"}, 'h', 'T', now())""");

        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);

        Assert.Equal(UserRole.User, user.Role);
        Assert.Equal(0, user.TokenVersion);
        Assert.Null(user.LockedAt);
    }

    [RequiresDatabaseFact]
    public async Task Users_AdminRole_IsStoredAsLowercaseCode()
    {
        var admin = await SeedUserAsync(UserRole.Admin);

        await using var db = fixture.CreateContext();
        var stored = await db.Database
            .SqlQuery<string>($"""SELECT "Role" AS "Value" FROM "Users" WHERE "Id" = {admin.Id}""")
            .SingleAsync();

        Assert.Equal("admin", stored);
        Assert.Equal(UserRole.Admin, (await db.Users.AsNoTracking().SingleAsync(u => u.Id == admin.Id)).Role);
    }

    [RequiresDatabaseFact]
    public async Task Users_InvalidRole_ViolatesCheck()
    {
        var user = await SeedUserAsync();
        await using var db = fixture.CreateContext();

        // "Admin" viết hoa cũng phải bị chặn: SQL cấp quyền gõ sai không được tạo ra quyền mà code không hiểu.
        foreach (var role in new[] { "Admin", "owner", "" })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlAsync($"""UPDATE "Users" SET "Role" = {role} WHERE "Id" = {user.Id}"""));
            Assert.Equal(CheckViolation, ex.SqlState);
            Assert.Equal("CK_Users_Role", ex.ConstraintName);
        }
    }

    [RequiresDatabaseFact]
    public async Task CoinTransaction_AdminAdjustment_PositiveAndNegativeAllowed()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        foreach (var amount in new[] { 100, -40 })
        {
            var action = NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, amount);
            db.AdminActions.Add(action);
            db.CoinTransactions.Add(NewCoins(target.Id, amount, CoinTransactionReason.AdminAdjustment, action.Id));
        }

        await db.SaveChangesAsync();

        Assert.Equal(60, await db.CoinTransactions.Where(c => c.UserId == target.Id).SumAsync(c => c.Amount));
    }

    [RequiresDatabaseFact]
    public async Task CoinTransaction_AdminAdjustmentWithoutAction_ViolatesCheck()
    {
        var target = await SeedUserAsync();
        await using var db = fixture.CreateContext();
        db.CoinTransactions.Add(NewCoins(target.Id, 100, CoinTransactionReason.AdminAdjustment, adminActionId: null));

        await AssertViolationAsync(db, CheckViolation, "CK_CoinTransactions_ReasonShape");
    }

    [RequiresDatabaseFact]
    public async Task CoinTransaction_MatchRewardWithAction_ViolatesCheck()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var action = NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, 100);
        db.AdminActions.Add(action);
        db.CoinTransactions.Add(NewCoins(target.Id, 100, CoinTransactionReason.MatchReward, action.Id));

        await AssertViolationAsync(db, CheckViolation, "CK_CoinTransactions_ReasonShape");
    }

    [RequiresDatabaseFact]
    public async Task CoinTransaction_AdminAdjustmentWithRoom_ViolatesCheck()
    {
        var (admin, target) = await SeedPairAsync();
        var room = new Room
        {
            Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), HostUserId = admin.Id,
            Topic = "Chủ đề", CreatedAt = DateTimeOffset.UtcNow,
        };
        await using var db = fixture.CreateContext();
        db.Rooms.Add(room);
        var action = NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, 100);
        db.AdminActions.Add(action);
        await db.SaveChangesAsync();
        var coins = NewCoins(target.Id, 100, CoinTransactionReason.AdminAdjustment, action.Id);
        coins.RoomId = room.Id;
        db.CoinTransactions.Add(coins);

        await AssertViolationAsync(db, CheckViolation, "CK_CoinTransactions_ReasonShape");
    }

    [RequiresDatabaseFact]
    public async Task CoinTransaction_TwoRowsForOneAction_ViolatesUnique()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var action = NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, 100);
        db.AdminActions.Add(action);
        db.CoinTransactions.Add(NewCoins(target.Id, 100, CoinTransactionReason.AdminAdjustment, action.Id));
        await db.SaveChangesAsync();
        db.CoinTransactions.Add(NewCoins(target.Id, 100, CoinTransactionReason.AdminAdjustment, action.Id));

        await AssertViolationAsync(db, UniqueViolation, "IX_CoinTransactions_AdminActionId");
    }

    [RequiresDatabaseFact]
    public async Task AdminAction_ValidShapes_Allowed()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        db.AdminActions.AddRange(
            NewAction(admin.Id, AdminActionType.LockUser, target.Id),
            NewAction(admin.Id, AdminActionType.UnlockUser, target.Id),
            NewAction(admin.Id, AdminActionType.DeleteRoom),
            NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, 5),
            NewAction(admin.Id, AdminActionType.AdjustXp, target.Id, -5));

        await db.SaveChangesAsync();

        // Đọc lại từ DB để kiểm cả chiều chuỗi → enum của converter.
        var stored = await db.AdminActions.AsNoTracking().Where(a => a.AdminUserId == admin.Id).Select(a => a.Action).ToListAsync();
        Assert.Equal(Enum.GetValues<AdminActionType>(), stored.Order());
    }

    [RequiresDatabaseFact]
    public async Task AdminAction_WrongShape_ViolatesCheck()
    {
        var (admin, target) = await SeedPairAsync();
        var roomId = Guid.NewGuid();

        // Mỗi dòng chỉ sai MỘT chỗ so với dạng hợp lệ, nên mỗi điều kiện của CHECK đều bị thử riêng.
        (AdminActionType Type, Action<AdminAction> Break)[] cases =
        [
            (AdminActionType.LockUser, a => a.TargetUserId = null),
            (AdminActionType.LockUser, a => a.TargetRoomId = roomId),
            (AdminActionType.LockUser, a => a.TargetRoomCode = "ABC123"),
            (AdminActionType.LockUser, a => a.Amount = 1),
            (AdminActionType.LockUser, a => a.Note = "thừa"),
            (AdminActionType.UnlockUser, a => a.TargetUserId = null),
            (AdminActionType.DeleteRoom, a => a.TargetUserId = target.Id),
            (AdminActionType.DeleteRoom, a => a.TargetRoomId = null),
            (AdminActionType.DeleteRoom, a => a.TargetRoomCode = null),
            (AdminActionType.DeleteRoom, a => a.Amount = 1),
            (AdminActionType.DeleteRoom, a => a.Note = "thừa"),
            (AdminActionType.AdjustCoins, a => a.TargetUserId = null),
            (AdminActionType.AdjustCoins, a => a.TargetRoomId = roomId),
            (AdminActionType.AdjustCoins, a => a.TargetRoomCode = "ABC123"),
            (AdminActionType.AdjustCoins, a => a.Amount = null),
            (AdminActionType.AdjustCoins, a => a.Amount = 0),
            (AdminActionType.AdjustCoins, a => a.Note = null),
            (AdminActionType.AdjustXp, a => a.Amount = null),
            (AdminActionType.AdjustXp, a => a.Note = null),
        ];

        foreach (var (type, breakShape) in cases)
        {
            await using var db = fixture.CreateContext();
            var action = NewAction(admin.Id, type, target.Id, 5);
            breakShape(action);
            db.AdminActions.Add(action);

            await AssertViolationAsync(db, CheckViolation, "CK_AdminActions_Shape");
        }
    }

    [RequiresDatabaseFact]
    public async Task AdminAction_UnknownAction_ViolatesCheck()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "AdminActions" ("Id", "RequestId", "AdminUserId", "Action", "TargetUserId", "CreatedAt")
            VALUES ({Guid.NewGuid()}, {Guid.NewGuid()}, {admin.Id}, 'grant_admin', {target.Id}, now())
            """));

        Assert.Equal(CheckViolation, ex.SqlState);
        Assert.Equal("CK_AdminActions_Shape", ex.ConstraintName);
    }

    [RequiresDatabaseFact]
    public async Task AdminAction_DuplicateRequestId_ViolatesUnique()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var first = NewAction(admin.Id, AdminActionType.LockUser, target.Id);
        db.AdminActions.Add(first);
        await db.SaveChangesAsync();

        // Khác admin và khác loại thao tác vẫn trùng: RequestId unique trên toàn bảng.
        var otherAdmin = await SeedUserAsync(UserRole.Admin);
        var second = NewAction(otherAdmin.Id, AdminActionType.UnlockUser, target.Id);
        second.RequestId = first.RequestId;
        db.AdminActions.Add(second);

        await AssertViolationAsync(db, UniqueViolation, "IX_AdminActions_RequestId");
    }

    [RequiresDatabaseFact]
    public async Task XpAdjustment_ZeroDelta_ViolatesCheck()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var action = NewAction(admin.Id, AdminActionType.AdjustXp, target.Id, 5);
        db.AdminActions.Add(action);
        db.XpAdjustments.Add(NewXp(target.Id, 0, action.Id));

        await AssertViolationAsync(db, CheckViolation, "CK_XpAdjustments_Delta_NonZero");
    }

    [RequiresDatabaseFact]
    public async Task XpAdjustment_TwoRowsForOneAction_ViolatesUnique()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var action = NewAction(admin.Id, AdminActionType.AdjustXp, target.Id, 5);
        db.AdminActions.Add(action);
        db.XpAdjustments.Add(NewXp(target.Id, 5, action.Id));
        await db.SaveChangesAsync();
        db.XpAdjustments.Add(NewXp(target.Id, 5, action.Id));

        await AssertViolationAsync(db, UniqueViolation, "IX_XpAdjustments_AdminActionId");
    }

    [RequiresDatabaseFact]
    public async Task DeleteAdminWithActions_IsRestricted()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        db.AdminActions.Add(NewAction(admin.Id, AdminActionType.LockUser, target.Id));
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<PostgresException>(() => db.Users.Where(u => u.Id == admin.Id).ExecuteDeleteAsync());

        Assert.Equal(ForeignKeyViolation, ex.SqlState);
        Assert.Equal("FK_AdminActions_Users_AdminUserId", ex.ConstraintName);
        Assert.True(await db.Users.AnyAsync(u => u.Id == admin.Id));
    }

    [RequiresDatabaseFact]
    public async Task DeleteTargetUser_KeepsAdminAction_CascadesLedgerRows()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var xpAction = NewAction(admin.Id, AdminActionType.AdjustXp, target.Id, 5);
        var coinAction = NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, 7);
        db.AdminActions.AddRange(xpAction, coinAction);
        db.XpAdjustments.Add(NewXp(target.Id, 5, xpAction.Id));
        db.CoinTransactions.Add(NewCoins(target.Id, 7, CoinTransactionReason.AdminAdjustment, coinAction.Id));
        await db.SaveChangesAsync();

        await db.Users.Where(u => u.Id == target.Id).ExecuteDeleteAsync();

        Assert.False(await db.XpAdjustments.AnyAsync(x => x.UserId == target.Id));
        Assert.False(await db.CoinTransactions.AnyAsync(c => c.UserId == target.Id));
        Assert.Equal(2, await db.AdminActions.CountAsync(a => a.TargetUserId == target.Id));
    }

    [RequiresDatabaseFact]
    public async Task DeleteActionWithLedgerRow_IsRestricted()
    {
        var (admin, target) = await SeedPairAsync();
        await using var db = fixture.CreateContext();
        var xpAction = NewAction(admin.Id, AdminActionType.AdjustXp, target.Id, 5);
        var coinAction = NewAction(admin.Id, AdminActionType.AdjustCoins, target.Id, 7);
        db.AdminActions.AddRange(xpAction, coinAction);
        db.XpAdjustments.Add(NewXp(target.Id, 5, xpAction.Id));
        db.CoinTransactions.Add(NewCoins(target.Id, 7, CoinTransactionReason.AdminAdjustment, coinAction.Id));
        await db.SaveChangesAsync();

        foreach (var (actionId, constraint) in new[]
        {
            (xpAction.Id, "FK_XpAdjustments_AdminActions_AdminActionId"),
            (coinAction.Id, "FK_CoinTransactions_AdminActions_AdminActionId"),
        })
        {
            var ex = await Assert.ThrowsAsync<PostgresException>(() =>
                db.AdminActions.Where(a => a.Id == actionId).ExecuteDeleteAsync());
            Assert.Equal(ForeignKeyViolation, ex.SqlState);
            Assert.Equal(constraint, ex.ConstraintName);
        }
    }

    [RequiresDatabaseFact]
    public async Task NewTables_HaveRlsEnabled()
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT relname, relrowsecurity FROM pg_class WHERE relname IN ('AdminActions', 'XpAdjustments')", connection);
        await using var reader = await command.ExecuteReaderAsync();

        var result = new Dictionary<string, bool>();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = reader.GetBoolean(1);
        }

        Assert.Equal(2, result.Count);
        Assert.All(result, kv => Assert.True(kv.Value, $"{kv.Key} chưa bật RLS"));
    }

    private static async Task AssertViolationAsync(AppDbContext db, string sqlState, string constraintName)
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(sqlState, pg.SqlState);
        Assert.Equal(constraintName, pg.ConstraintName);
    }

    private async Task<(User Admin, User Target)> SeedPairAsync() =>
        (await SeedUserAsync(UserRole.Admin), await SeedUserAsync());

    private async Task<User> SeedUserAsync(UserRole role = UserRole.User)
    {
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id, Email = $"{id:N}@test.local", PasswordHash = "h", DisplayName = "Tester",
            CreatedAt = DateTimeOffset.UtcNow, Role = role,
        };
        await using var db = fixture.CreateContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    // Dòng nhật ký có đúng bộ cột của loại thao tác; tham số không thuộc loại đó bị bỏ qua.
    private static AdminAction NewAction(Guid adminId, AdminActionType type, Guid? targetUserId = null, int? amount = null)
    {
        var isRoom = type == AdminActionType.DeleteRoom;
        var isAdjust = type is AdminActionType.AdjustCoins or AdminActionType.AdjustXp;
        return new AdminAction
        {
            Id = Guid.NewGuid(),
            RequestId = Guid.NewGuid(),
            AdminUserId = adminId,
            Action = type,
            TargetUserId = isRoom ? null : targetUserId,
            TargetRoomId = isRoom ? Guid.NewGuid() : null,
            TargetRoomCode = isRoom ? "ABC123" : null,
            Amount = isAdjust ? amount : null,
            Note = isAdjust ? "Ghi chú" : null,
            CreatedAt = DateTimeOffset.UtcNow,
        };
    }

    private static CoinTransaction NewCoins(Guid userId, int amount, CoinTransactionReason reason, Guid? adminActionId) => new()
    {
        Id = Guid.NewGuid(), UserId = userId, Amount = amount, Reason = reason, AdminActionId = adminActionId,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static XpAdjustment NewXp(Guid userId, int delta, Guid adminActionId) => new()
    {
        Id = Guid.NewGuid(), UserId = userId, Delta = delta, AdminActionId = adminActionId, CreatedAt = DateTimeOffset.UtcNow,
    };
}
