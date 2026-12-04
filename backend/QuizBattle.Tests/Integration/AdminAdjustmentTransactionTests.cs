using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuizBattle.Application.Admin;
using QuizBattle.Application.Common;
using QuizBattle.Application.Game;
using QuizBattle.Application.Practice;
using QuizBattle.Application.Shop;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using QuizBattle.Tests.TestHelpers;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Chỉnh Xu/XP trên Postgres thật, chạy chồng với chính nó và với mọi luồng khác có ghi Users. Sau MỖI vòng: không có
/// 40P01 rồi mới kiểm kết quả, cuối cùng kiểm cả bất biến Xu và bất biến XP ba nguồn bằng <see cref="XpInvariant"/>.
/// Đồng bộ bằng khóa dòng + pg_blocking_pids hoặc barrier, không chờ theo thời gian.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminAdjustmentTransactionTests(DatabaseFixture fixture, ITestOutputHelper output) : IDisposable
{
    private const int Rounds = ConcurrencyTestSupport.Rounds;

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FinishAt = Start.AddSeconds(10 + Room.RESULT_DISPLAY_SECONDS + 1);

    private readonly DeadlockCounter _deadlocks = new();

    public void Dispose() => _deadlocks.Dispose();

    public enum Kind
    {
        Coins,
        Xp,
    }

    private static readonly Kind[] Kinds = [Kind.Coins, Kind.Xp];

    // ---- Hai lần chỉnh cùng lúc ----

    [RequiresDatabaseFact]
    public Task TwoCoinDebits_OnlyOneFits_OneSucceedsOne409() => TwoDebitsAsync(Kind.Coins, "insufficient_balance");

    [RequiresDatabaseFact]
    public Task TwoXpDebits_OnlyOneFits_OneSucceedsOne409() => TwoDebitsAsync(Kind.Xp, "insufficient_xp");

    private async Task TwoDebitsAsync(Kind kind, string code)
    {
        for (var round = 0; round < Rounds; round++)
        {
            User[] admins = [await SeedAdminAsync(), await SeedAdminAsync()];
            var target = await SeedUserAsync(coins: 100, xp: 100);
            Guid[] requestIds = [Guid.NewGuid(), Guid.NewGuid()];

            var outcomes = await RunOverlappingAsync(
                round,
                [target.Id],
                () => TryAdjustAsync(kind, admins[0], target, -80, requestIds[0]),
                () => TryAdjustAsync(kind, admins[1], target, -80, requestIds[1]));

            Assert.Single(outcomes, e => e is null);
            AssertConflict(code, outcomes.Single(e => e is not null));
            Assert.Equal(20, await ReadAsync(kind, target));
            Assert.Equal(1, await CountActionsAsync(requestIds));
            await AssertInvariantsAsync(target, admins[0], admins[1]);
        }

        Report(Rounds);
    }

    [RequiresDatabaseFact]
    public async Task TwoCredits_NoLostUpdate()
    {
        (Kind First, Kind Second)[] pairs = [(Kind.Coins, Kind.Coins), (Kind.Xp, Kind.Xp), (Kind.Coins, Kind.Xp)];
        foreach (var (first, second) in pairs)
        {
            for (var round = 0; round < Rounds; round++)
            {
                User[] admins = [await SeedAdminAsync(), await SeedAdminAsync()];
                var target = await SeedUserAsync(coins: 5, xp: 5);

                var outcomes = await RunOverlappingAsync(
                    round,
                    [target.Id],
                    () => TryAdjustAsync(first, admins[0], target, 10),
                    () => TryAdjustAsync(second, admins[1], target, 20));

                Assert.All(outcomes, Assert.Null);
                Assert.Equal(5 + (first == Kind.Coins ? 10 : 0) + (second == Kind.Coins ? 20 : 0), await ReadAsync(Kind.Coins, target));
                Assert.Equal(5 + (first == Kind.Xp ? 10 : 0) + (second == Kind.Xp ? 20 : 0), await ReadAsync(Kind.Xp, target));
                await AssertInvariantsAsync(target, admins[0], admins[1]);
            }
        }

        Report(Rounds * pairs.Length);
    }

    [RequiresDatabaseFact]
    public async Task TwoAdminsAdjustEachOther_BothSucceed()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var kind = Kinds[round % 2];
            User[] admins = [await SeedAdminAsync(), await SeedAdminAsync()];

            var outcomes = await RunOverlappingAsync(
                round,
                [admins[0].Id, admins[1].Id],
                () => TryAdjustAsync(kind, admins[0], admins[1], 10),
                () => TryAdjustAsync(kind, admins[1], admins[0], 20));

            Assert.All(outcomes, Assert.Null);
            Assert.Equal(20, await ReadAsync(kind, admins[0]));
            Assert.Equal(10, await ReadAsync(kind, admins[1]));
            await AssertInvariantsAsync(admins);
        }

        Report(Rounds);
    }

    // ---- RequestId ----

    [RequiresDatabaseFact]
    public async Task SameRequestId_Concurrent_OneAppliedOneDuplicateRequest()
    {
        foreach (var kind in Kinds)
        {
            for (var round = 0; round < Rounds; round++)
            {
                var (admin, target) = (await SeedAdminAsync(), await SeedUserAsync(coins: 5, xp: 5));
                var requestId = Guid.NewGuid();

                var outcomes = await RunOverlappingAsync(
                    round,
                    [admin.Id, target.Id],
                    () => TryAdjustAsync(kind, admin, target, 10, requestId),
                    () => TryAdjustAsync(kind, admin, target, 10, requestId));

                Assert.Single(outcomes, e => e is null);
                AssertConflict("duplicate_request", outcomes.Single(e => e is not null));
                Assert.Equal(15, await ReadAsync(kind, target));
                Assert.Equal(1, await CountActionsAsync(requestId));
                await AssertInvariantsAsync(target, admin);
            }
        }

        Report(Rounds * Kinds.Length);
    }

    [RequiresDatabaseFact]
    public async Task SameRequestIdDifferentDelta_ReturnsDuplicateAndDoesNotApply()
    {
        var (admin, target) = (await SeedAdminAsync(), await SeedUserAsync(coins: 5, xp: 5));
        var requestId = Guid.NewGuid();

        Assert.Null(await TryAdjustAsync(Kind.Coins, admin, target, 10, requestId));
        AssertConflict("duplicate_request", await TryAdjustAsync(Kind.Coins, admin, target, 999, requestId));
        AssertConflict("duplicate_request", await TryAdjustAsync(Kind.Xp, admin, target, 999, requestId)); // đổi cả loại thao tác
        AssertConflict("duplicate_request", await TryAdjustAsync(Kind.Coins, admin, target, -9999, requestId)); // ưu tiên hơn insufficient_balance

        Assert.Equal(15, await ReadAsync(Kind.Coins, target));
        Assert.Equal(5, await ReadAsync(Kind.Xp, target));
        Assert.Equal(1, await CountActionsAsync(requestId));
        await AssertInvariantsAsync(target);
    }

    // ---- Chồng với luồng khác có ghi Users ----

    [RequiresDatabaseFact]
    public async Task AdjustVsShopPurchase_KeepsInvariant()
    {
        for (var round = 0; round < Rounds; round++)
        {
            // 60 Xu: trừ 20 và mua món 50 thì chỉ một bên đủ tiền.
            var (admin, target) = (await SeedAdminAsync(), await SeedUserAsync(coins: 60));

            var outcomes = await RunOverlappingAsync(
                round,
                [target.Id],
                () => TryAdjustAsync(Kind.Coins, admin, target, -20),
                () => TryAsync(db => new ShopService(new AvatarRepository(db), TimeProvider.System)
                    .PurchaseAsync(target.Id, "hair.variant03", CancellationToken.None)));

            Assert.Single(outcomes, e => e is null);
            var adjusted = outcomes[0] is null;
            AssertConflict(adjusted ? "insufficient_coins" : "insufficient_balance", outcomes[adjusted ? 1 : 0]);
            Assert.Equal(adjusted ? 40 : 10, await ReadAsync(Kind.Coins, target));
            await AssertInvariantsAsync(target, admin);
        }

        Report(Rounds);
    }

    [RequiresDatabaseFact]
    public async Task AdjustVsPracticeSubmit_KeepsInvariant()
    {
        var data = new PracticeTestData(fixture);
        for (var round = 0; round < Rounds; round++)
        {
            var admin = await SeedAdminAsync();
            var target = await data.UserAsync("target");
            var room = await data.FinishedRoomAsync(await data.UserAsync("host"), [target, await data.UserAsync()], questions: 1);
            var sessionId = await data.StartAsync(target, room);
            var answer = new SubmitPracticeAnswerRequest(room.Questions[0].Id, PracticeTestData.Correct);

            var outcomes = await RunOverlappingAsync(
                round,
                [target.Id],
                () => TryAdjustAsync(Kind.Xp, admin, target, 30),
                () => TryAsync(db => PracticeTestData.Service(db, PracticeTestData.Noon)
                    .SubmitAnswerAsync(target.Id, sessionId, answer, CancellationToken.None)));

            Assert.All(outcomes, Assert.Null);
            Assert.Equal(30 + 5, await ReadAsync(Kind.Xp, target));
            await AssertInvariantsAsync(target, admin);
        }

        Report(Rounds);
    }

    /// <summary>
    /// Cặp nguy hiểm nhất: chốt thưởng khóa NHIỀU dòng Users, trong đó có cả admin lẫn người bị chỉnh. Deadlock (nếu thứ tự
    /// khóa sai) phụ thuộc ai có Id nhỏ hơn, nên chạy đủ cả hai thứ tự, hai loại chỉnh và hai cách xếp hàng.
    /// </summary>
    [RequiresDatabaseFact]
    public async Task AdjustVsMatchSettlementContainingAdminAndTarget_NoDeadlockAndKeepsInvariant()
    {
        const int settlementRounds = 40;
        for (var round = 0; round < settlementRounds; round++)
        {
            var adminFirst = round % 2 == 0;
            var kind = Kinds[round / 2 % 2];
            var holdTargetOnly = round / 4 % 2 == 0;
            var (admin, target) = await SeedOrderedPairAsync(adminFirst);
            var match = await SeedFinalMatchAsync(admin, target);

            // Chỉ giữ dòng đích: một bên có thể đã cầm dòng admin rồi mới phải chờ, đúng dạng chờ chéo cần thử.
            var outcomes = await RunOverlappingAsync(
                round,
                holdTargetOnly ? [target.Id] : [admin.Id, target.Id],
                () => TryAdjustAsync(kind, admin, target, 25),
                () => TrySettleAsync(match));

            Assert.All(outcomes, Assert.Null);
            await AssertSettledAsync(match);
            Assert.Equal(
                await MatchRewardTotalAsync(kind, target) + 25,
                await ReadAsync(kind, target)); // thưởng trận và phần chỉnh đều còn
            Assert.True(await MatchRewardTotalAsync(kind, target) > 0, "trận phải có thưởng thì test mới có ý nghĩa");
            await AssertInvariantsAsync(match.Players);
        }

        Report(settlementRounds);
    }

    /// <summary>
    /// Độ nhạy của test trên (M6): chỉ khóa dòng đích thì PHẢI deadlock. Thứ tự bị ép: lần chỉnh giữ dòng đích; chốt thưởng
    /// giữ dòng admin (Id nhỏ hơn) và chờ dòng đích; rồi FK của nhật ký chờ dòng admin.
    /// </summary>
    [RequiresDatabaseFact]
    public async Task AdjustVsMatchSettlement_TargetOnlyLock_Deadlocks()
    {
        var (admin, target) = await SeedOrderedPairAsync(adminFirst: true);
        var match = await SeedFinalMatchAsync(admin, target);
        await using var observer = new NpgsqlConnection(fixture.ConnectionString);
        await observer.OpenAsync();
        Task<Exception?>? settlement = null;

        var adjustment = await TryAdjustAsync(Kind.Coins, admin, target, 25, Guid.NewGuid(), (repository, db) =>
        {
            repository.LockAdminRow = false;
            repository.BeforeWrite = async () =>
            {
                var adjustmentPid = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
                settlement = Task.Run(() => TrySettleAsync(match));
                await UserRowHolder.WaitUntilBlockedByAsync(observer, adjustmentPid, 1, settlement);
            };
        });
        Exception?[] outcomes = [adjustment, await settlement!];

        output.WriteLine($"Mutation M6 (chốt thưởng): số vòng = 1, số lần 40P01 = {_deadlocks.Count}");
        Assert.Equal(1, _deadlocks.Count);
        Assert.Single(outcomes, e => e is null);
        await AssertInvariantsAsync(match.Players); // bên bị hủy rollback trọn vẹn
    }

    // ---- Độ nhạy: bỏ FOR UPDATE (M3) ----

    [RequiresDatabaseFact]
    public Task AdjustCoins_WithoutRowLocks_LosesUpdate() => WithoutRowLocksAsync(Kind.Coins);

    [RequiresDatabaseFact]
    public Task AdjustXp_WithoutRowLocks_LosesUpdate() => WithoutRowLocksAsync(Kind.Xp);

    private async Task WithoutRowLocksAsync(Kind kind)
    {
        User[] admins = [await SeedAdminAsync(), await SeedAdminAsync()];
        var target = await SeedUserAsync();
        using var barrier = new Barrier(2);
        Task<Exception?> Adjust(User admin, int delta) => Task.Run(() => TryAdjustAsync(kind, admin, target, delta, Guid.NewGuid(), (repository, _) =>
        {
            repository.UseRowLocks = false;
            repository.BeforeWrite = ConcurrencyTestSupport.MeetAt(barrier); // cả hai đã đọc số dư 0 rồi mới ghi
        }));

        var outcomes = await Task.WhenAll(Adjust(admins[0], 10), Adjust(admins[1], 20));

        Assert.All(outcomes, Assert.Null); // cả hai đều báo thành công...
        var balance = await ReadAsync(kind, target);
        output.WriteLine($"Mutation M3 ({kind}): số dư = {balance}, tổng sổ cái = 30");
        Assert.Contains(balance, new[] { 10, 20 }); // ...nhưng mất một lần cộng
        await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() => AssertInvariantsAsync(target));
    }

    // ---- Nhật ký và sổ cái cùng transaction ----

    [RequiresDatabaseFact]
    public async Task Write_FailsBeforeCommit_LeavesNoActionLedgerOrChange()
    {
        foreach (var kind in Kinds)
        {
            var (admin, target) = (await SeedAdminAsync(), await SeedUserAsync(coins: 5, xp: 5));
            var requestId = Guid.NewGuid();
            var wroteBeforeFailing = false;

            var outcome = await TryAdjustAsync(kind, admin, target, 10, requestId, (repository, db) =>
                repository.BeforeCommit = async () =>
                {
                    wroteBeforeFailing = await db.AdminActions.AnyAsync(a => a.RequestId == requestId);
                    throw new TimeoutException("giả lập lỗi trước commit");
                });

            Assert.IsType<TimeoutException>(outcome);
            Assert.True(wroteBeforeFailing);
            Assert.Equal(0, await CountActionsAsync(requestId));
            Assert.Equal(5, await ReadAsync(kind, target));
            await using var db = fixture.CreateContext();
            Assert.False(await db.XpAdjustments.AnyAsync(x => x.UserId == target.Id));
            Assert.False(await db.CoinTransactions.AnyAsync(c => c.UserId == target.Id && c.Reason == CoinTransactionReason.AdminAdjustment));
            await AssertInvariantsAsync(target);
        }
    }

    // ---- Guard: User đã được DbContext theo dõi trước khi khóa ----

    [RequiresDatabaseFact]
    public async Task TrackedAdmin_ThrowsInsteadOfUsingStaleRole()
    {
        var (admin, target) = (await SeedAdminAsync(), await SeedUserAsync(coins: 5));
        await using var db = fixture.CreateContext();
        await db.Users.SingleAsync(u => u.Id == admin.Id); // theo dõi bản cũ, khi còn là admin
        await ExecuteAsync($"""UPDATE "Users" SET "Role" = 'user' WHERE "Id" = {admin.Id}""");

        // Không có guard thì EF giữ Role cũ và thao tác thành công dù quyền đã bị thu.
        await AssertGuardStopsAsync(db, admin, target);
        Assert.Equal(5, await ReadAsync(Kind.Coins, target));
    }

    [RequiresDatabaseFact]
    public async Task TrackedTarget_ThrowsInsteadOfUsingStaleBalance()
    {
        var (admin, target) = (await SeedAdminAsync(), await SeedUserAsync(coins: 5));
        await using var db = fixture.CreateContext();
        await db.Users.SingleAsync(u => u.Id == target.Id); // theo dõi bản cũ, số dư 5
        Assert.Null(await TryAdjustAsync(Kind.Coins, admin, target, 100)); // request khác đưa số dư lên 105

        // Không có guard thì lần chỉnh này tính từ 5 và ghi đè mất 100 Xu.
        await AssertGuardStopsAsync(db, admin, target);
        Assert.Equal(105, await ReadAsync(Kind.Coins, target));
        await AssertInvariantsAsync(target);
    }

    [RequiresDatabaseFact]
    public async Task TrackedUnrelatedUser_IsAllowed()
    {
        var (admin, target, other) = (await SeedAdminAsync(), await SeedUserAsync(coins: 5), await SeedUserAsync());
        await using var db = fixture.CreateContext();
        await db.Users.SingleAsync(u => u.Id == other.Id);

        var result = await new AdminService(new AdminRepository(db), TimeProvider.System).AdjustCoinsAsync(
            new AdminActor(admin.Id, 0), target.Id, new AdminAdjustmentRequest(Guid.NewGuid(), 10, "Ghi chú"), CancellationToken.None);

        Assert.Equal(15, result.CoinBalance);
    }

    private static async Task AssertGuardStopsAsync(AppDbContext db, User admin, User target)
    {
        var requestId = Guid.NewGuid();
        var service = new AdminService(new AdminRepository(db), TimeProvider.System);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdjustCoinsAsync(
            new AdminActor(admin.Id, 0), target.Id, new AdminAdjustmentRequest(requestId, 10, "Ghi chú"), CancellationToken.None));

        Assert.StartsWith("User đã được DbContext theo dõi", error.Message);
        Assert.Null(db.Database.CurrentTransaction); // dừng trước cả khi mở transaction
        Assert.False(await db.AdminActions.AnyAsync(a => a.RequestId == requestId));
    }

    // ---- Hỗ trợ: chạy chồng nhau ----

    /// <summary>
    /// Giữ các dòng cho tới khi MỌI thao tác đều đang chờ khóa (chắc chắn chồng nhau), nhả khóa rồi đợi kết quả. Kiểm 40P01
    /// ngay tại đây, trước khi test xét kết quả, để deadlock báo ra đúng là deadlock.
    /// </summary>
    private async Task<Exception?[]> RunOverlappingAsync(int round, Guid[] heldUserIds, params Func<Task<Exception?>>[] operations)
    {
        await using var holder = await UserRowHolder.LockAsync(fixture, heldUserIds);
        var running = operations.Select(operation => Task.Run(operation)).ToArray();
        await holder.WaitUntilBlockingAsync(operations.Length, running);
        await holder.ReleaseAsync();
        var outcomes = await Task.WhenAll(running);
        _deadlocks.AssertNone(round);
        return outcomes;
    }

    private void Report(int rounds)
    {
        output.WriteLine($"Số vòng = {rounds}, số lần 40P01 = {_deadlocks.Count}");
        Assert.Equal(0, _deadlocks.Count);
    }

    /// <summary>Mỗi thao tác một DbContext riêng, như một request riêng. Trả lỗi (nếu có) thay vì ném.</summary>
    private async Task<Exception?> TryAsync(Func<AppDbContext, Task> operation)
    {
        await using var db = fixture.CreateContext();
        try
        {
            await operation(db);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private Task<Exception?> TryAdjustAsync(
        Kind kind, User admin, User target, int delta, Guid? requestId = null, Action<AdminRepository, AppDbContext>? configure = null) =>
        TryAsync(async db =>
        {
            var repository = new AdminRepository(db);
            configure?.Invoke(repository, db);
            var service = new AdminService(repository, TimeProvider.System);
            var actor = new AdminActor(admin.Id, TokenVersion: 0);
            var request = new AdminAdjustmentRequest(requestId ?? Guid.NewGuid(), delta, "Ghi chú");
            if (kind == Kind.Coins)
            {
                await service.AdjustCoinsAsync(actor, target.Id, request, CancellationToken.None);
            }
            else
            {
                await service.AdjustXpAsync(actor, target.Id, request, CancellationToken.None);
            }
        });

    private Task<Exception?> TrySettleAsync(FinalMatch match) => TryAsync(db =>
        new GameService(new GameRepository(db), new UnusedTokenGenerator(), new FakeTimeProvider(FinishAt))
            .NextQuestionAsync(match.HostId, match.Code, CancellationToken.None));

    // ---- Hỗ trợ: kiểm kết quả ----

    private static void AssertConflict(string code, Exception? exception) =>
        Assert.Equal(code, Assert.IsType<ConflictException>(exception).Code);

    /// <summary>Cả hai bất biến: CoinBalance = tổng sổ cái Xu, và TotalXp = tổng ba nguồn XP.</summary>
    private async Task AssertInvariantsAsync(params User[] users)
    {
        await using var db = fixture.CreateContext();
        await XpInvariant.AssertAsync(db, users.Select(u => u.Id));
    }

    private async Task<int> ReadAsync(Kind kind, User user)
    {
        await using var db = fixture.CreateContext();
        var current = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        return kind == Kind.Coins ? current.CoinBalance : current.TotalXp;
    }

    private async Task<int> MatchRewardTotalAsync(Kind kind, User user)
    {
        await using var db = fixture.CreateContext();
        return await db.MatchRewards.Where(r => r.UserId == user.Id)
            .SumAsync(r => kind == Kind.Coins ? r.Coins + r.RankBonus : r.Xp);
    }

    private async Task AssertSettledAsync(FinalMatch match)
    {
        await using var db = fixture.CreateContext();
        Assert.Equal(RoomStatus.Finished, (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == match.RoomId)).Status);
        Assert.Equal(match.Players.Length, await db.MatchRewards.CountAsync(r => r.RoomId == match.RoomId && r.Status == RewardStatus.Awarded));
    }

    private async Task<int> CountActionsAsync(params Guid[] requestIds)
    {
        await using var db = fixture.CreateContext();
        return await db.AdminActions.CountAsync(a => requestIds.Contains(a.RequestId));
    }

    private async Task ExecuteAsync(FormattableString sql)
    {
        await using var db = fixture.CreateContext();
        Assert.Equal(1, await db.Database.ExecuteSqlAsync(sql));
    }

    // ---- Hỗ trợ: dữ liệu mẫu ----

    private sealed record FinalMatch(Guid RoomId, string Code, Guid HostId, User[] Players);

    private Task<User> SeedAdminAsync() => SeedUserAsync(role: UserRole.Admin);

    /// <summary>Admin và người bị chỉnh với thứ tự Id định trước (Postgres so uuid theo byte, bằng thứ tự chuỗi hex).</summary>
    private async Task<(User Admin, User Target)> SeedOrderedPairAsync(bool adminFirst)
    {
        var low = Guid.Parse("10000000" + Guid.NewGuid().ToString("N")[8..]);
        var high = Guid.Parse("e0000000" + Guid.NewGuid().ToString("N")[8..]);
        return (
            await SeedUserAsync(role: UserRole.Admin, id: adminFirst ? low : high),
            await SeedUserAsync(id: adminFirst ? high : low));
    }

    /// <summary>Người dùng có số dư đầu kèm dòng sổ cái tương ứng, để cả hai bất biến đúng ngay từ đầu.</summary>
    private async Task<User> SeedUserAsync(int coins = 0, int xp = 0, UserRole role = UserRole.User, Guid? id = null)
    {
        var userId = id ?? Guid.NewGuid();
        var user = new User
        {
            Id = userId, Email = $"{userId:N}@test.local", PasswordHash = "h", DisplayName = "Tester", Role = role,
            CreatedAt = Start, CoinBalance = coins, TotalXp = xp,
        };
        await using var db = fixture.CreateContext();
        db.Users.Add(user);
        if (coins > 0)
        {
            db.CoinTransactions.Add(new CoinTransaction
            {
                Id = Guid.NewGuid(), UserId = userId, Amount = coins, Reason = CoinTransactionReason.MatchReward, CreatedAt = Start,
            });
        }

        if (xp > 0)
        {
            db.MatchRewards.Add(new MatchReward
            {
                Id = Guid.NewGuid(), UserId = userId, RoomCode = "ABC123", RoomTopic = "Chủ đề", FinishedAt = Start,
                Status = RewardStatus.Awarded, RewardRank = 1, Xp = xp,
            });
        }

        await db.SaveChangesAsync();
        return user;
    }

    /// <summary>Trận ở câu cuối đã kết thúc, 6 tài khoản (admin, người bị chỉnh và 4 người khác) đều đã trả lời.</summary>
    private async Task<FinalMatch> SeedFinalMatchAsync(User admin, User target)
    {
        var host = await SeedUserAsync();
        User[] players = [admin, target, await SeedUserAsync(), await SeedUserAsync(), await SeedUserAsync(), await SeedUserAsync()];
        var room = new Room
        {
            Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), HostUserId = host.Id,
            Topic = "Chủ đề", Status = RoomStatus.InProgress, CreatedAt = Start, StartedAt = Start,
        };
        var question = new Question
        {
            Id = Guid.NewGuid(), RoomId = room.Id, OrderIndex = 0, Text = "Câu 1", Options = ["A", "B", "C", "D"],
            CorrectIndex = 0, ReviewStatus = QuestionReviewStatus.Approved, StartedAt = Start, EndedAt = Start.AddSeconds(10),
        };
        await using var db = fixture.CreateContext();
        db.Rooms.Add(room);
        db.Questions.Add(question);
        for (var i = 0; i < players.Length; i++)
        {
            var player = new Player
            {
                Id = Guid.NewGuid(), RoomId = room.Id, UserId = players[i].Id, DisplayName = $"P{i}",
                SessionTokenHash = Guid.NewGuid().ToString("N"), Score = 900 - i * 100, JoinedAt = Start,
            };
            db.Players.Add(player);
            db.Answers.Add(new Answer
            {
                Id = Guid.NewGuid(), PlayerId = player.Id, QuestionId = question.Id, SelectedIndex = 0,
                AnsweredAt = Start.AddSeconds(2), IsCorrect = true, PointsAwarded = player.Score,
            });
        }

        await db.SaveChangesAsync();
        return new FinalMatch(room.Id, room.Code, host.Id, players);
    }

    private sealed class UnusedTokenGenerator : ISessionTokenGenerator
    {
        public string Generate() => throw new NotSupportedException();
    }
}
