using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuizBattle.Application.Admin;
using QuizBattle.Application.Common;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Transaction khóa/mở khóa trên Postgres thật, gọi service và repository trực tiếp (không qua xác thực HTTP): nhật ký cùng
/// transaction, RequestId, thứ tự khóa. Đồng bộ bằng barrier/hook hoặc pg_blocking_pids, không chờ theo thời gian.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminUserTransactionTests(DatabaseFixture fixture, ITestOutputHelper output)
{
    private const int Rounds = ConcurrencyTestSupport.Rounds;

    private readonly DeadlockCounter _deadlocks = new();

    // ---- Nhật ký cùng transaction ----

    [RequiresDatabaseFact]
    public async Task Write_FailsBeforeCommit_LeavesNoActionAndNoChange()
    {
        foreach (var unlock in new[] { false, true })
        {
            var (admin, target) = (await SeedUserAsync(UserRole.Admin), await SeedUserAsync(locked: unlock));
            var requestId = Guid.NewGuid();
            var wroteBeforeFailing = false;

            await using var db = ConcurrencyTestSupport.CreateContext(fixture, _deadlocks);
            var repository = new AdminRepository(db)
            {
                BeforeCommit = async () =>
                {
                    // Chứng minh lỗi xảy ra SAU khi đã ghi: trong transaction này nhật ký đã có mặt.
                    wroteBeforeFailing = await db.AdminActions.AnyAsync(a => a.RequestId == requestId);
                    throw new InvalidOperationException("giả lập lỗi trước commit");
                },
            };

            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(repository, admin, target, requestId, unlock));

            Assert.True(wroteBeforeFailing);
            Assert.Equal(0, await CountActionsAsync(requestId));
            await AssertUnchangedAsync(target);
        }
    }

    // ---- RequestId ----

    [RequiresDatabaseFact]
    public async Task Lock_SameRequestId_ReturnsDuplicateRequest()
    {
        var (admin, target) = (await SeedUserAsync(UserRole.Admin), await SeedUserAsync());
        var requestId = Guid.NewGuid();

        Assert.Null(await TryAsync(admin, target, requestId));
        AssertConflict("duplicate_request", await TryAsync(admin, target, requestId)); // không phải already_locked

        // Cùng RequestId cho thao tác khác hoặc tài khoản không tồn tại vẫn là trùng, không phải not_locked hay 404.
        AssertConflict("duplicate_request", await TryAsync(admin, target, requestId, unlock: true));
        AssertConflict("duplicate_request", await TryAsync(admin, new User { Id = Guid.NewGuid(), Email = "", PasswordHash = "", DisplayName = "" }, requestId));

        Assert.Equal(1, await CountActionsAsync(requestId));
        await AssertLockedOnceAsync(target);
    }

    [RequiresDatabaseFact]
    public async Task Lock_SameRequestIdConcurrently_OneAppliedOneDuplicateRequest()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (admin, target) = (await SeedUserAsync(UserRole.Admin), await SeedUserAsync());
            var requestId = Guid.NewGuid();

            // Giữ khóa tới khi CẢ HAI đang chờ: chắc chắn chúng chạy chồng nhau chứ không nối tiếp.
            await using var holder = await UserRowHolder.LockAsync(fixture, admin.Id, target.Id);
            var first = TryAsync(admin, target, requestId);
            var second = TryAsync(admin, target, requestId);
            await holder.WaitUntilBlockingAsync(2, first, second);
            await holder.ReleaseAsync();
            var outcomes = await Task.WhenAll(first, second);

            Assert.Single(outcomes, e => e is null);
            AssertConflict("duplicate_request", outcomes.Single(e => e is not null));
            Assert.Equal(1, await CountActionsAsync(requestId));
            await AssertLockedOnceAsync(target);
        }

        ReportNoDeadlock(Rounds);
    }

    [RequiresDatabaseFact]
    public async Task DuplicateRequestId_TwoAdminsDifferentTargets_OneSucceedsOne409()
    {
        for (var round = 0; round < Rounds; round++)
        {
            User[] admins = [await SeedUserAsync(UserRole.Admin), await SeedUserAsync(UserRole.Admin)];
            User[] targets = [await SeedUserAsync(), await SeedUserAsync()];
            var requestId = Guid.NewGuid();

            // Không chung dòng nào nên cả hai cùng qua bước kiểm RequestId và gặp nhau ngay trước khi ghi.
            using var barrier = new Barrier(2);
            var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
                Task.Run(() => TryAsync(admins[i], targets[i], requestId, r => r.BeforeWrite = ConcurrencyTestSupport.MeetAt(barrier)))));

            Assert.Equal(1, await CountActionsAsync(requestId));
            var loser = Array.FindIndex(outcomes, e => e is not null);
            Assert.Single(outcomes, e => e is null);
            await AssertUnchangedAsync(targets[loser]); // bên thua không được đổi dữ liệu
            await AssertLockedOnceAsync(targets[1 - loser]);
            AssertConflict("duplicate_request", outcomes[loser]);
        }

        ReportNoDeadlock(Rounds);
    }

    [RequiresDatabaseFact]
    public async Task FailedRequest_DoesNotConsumeRequestId()
    {
        var (admin, target) = (await SeedUserAsync(UserRole.Admin), await SeedUserAsync());
        var requestId = Guid.NewGuid();

        AssertConflict("not_locked", await TryAsync(admin, target, requestId, unlock: true));
        Assert.Equal(0, await CountActionsAsync(requestId));

        Assert.Null(await TryAsync(admin, target, requestId));
        Assert.Equal(1, await CountActionsAsync(requestId));
    }

    // ---- Thứ tự khóa ----

    [RequiresDatabaseFact]
    public async Task CrossAdmins_ManyRounds_NoDeadlock()
    {
        const int crossRounds = 50;
        var (a, b) = (await SeedUserAsync(UserRole.Admin), await SeedUserAsync(UserRole.Admin));
        for (var round = 0; round < crossRounds; round++)
        {
            await ResetAsync(a, b);

            // Barrier chỉ để xuất phát cùng lúc. Không đặt barrier sau câu khóa được: có khóa thì hai bên không thể cùng tới đó.
            using var start = new Barrier(2);
            Task<Exception?> LockFromStart(User actor, User target) => Task.Run(async () =>
            {
                await ConcurrencyTestSupport.MeetAt(start)();
                return await TryAsync(actor, target, Guid.NewGuid());
            });
            var outcomes = await Task.WhenAll(LockFromStart(a, b), LockFromStart(b, a));

            _deadlocks.AssertNone(round);
            Assert.Single(outcomes, e => e is null);
            Assert.Equal("admin_revoked", Assert.IsType<ForbiddenException>(outcomes.Single(e => e is not null)).Code);
        }

        ReportNoDeadlock(crossRounds);
    }

    [RequiresDatabaseFact]
    public async Task CrossAdmins_TargetOnlyLock_Deadlocks()
    {
        // Độ nhạy (M6): chỉ khóa dòng đích thì hai bên cùng giữ dòng của nhau, rồi FK của nhật ký chờ chéo. Test này đỏ nghĩa
        // là kịch bản không còn ép được deadlock, hoặc DeadlockCounter không bắt được 40P01 và con số 0 ở các test khác vô nghĩa.
        var (a, b) = (await SeedUserAsync(UserRole.Admin), await SeedUserAsync(UserRole.Admin));
        using var barrier = new Barrier(2);
        void TargetOnly(AdminRepository repository)
        {
            repository.LockAdminRow = false;
            repository.BeforeWrite = ConcurrencyTestSupport.MeetAt(barrier);
        }

        var outcomes = await Task.WhenAll(
            Task.Run(() => TryAsync(a, b, Guid.NewGuid(), TargetOnly)),
            Task.Run(() => TryAsync(b, a, Guid.NewGuid(), TargetOnly)));

        output.WriteLine($"Mutation M6: số vòng = 1, số lần 40P01 = {_deadlocks.Count}");
        Assert.Equal(1, _deadlocks.Count);
        Assert.Single(outcomes, e => e is null);
        Assert.Contains(Chain(outcomes.Single(e => e is not null)!), e => e is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected });
    }

    // ---- Hỗ trợ ----

    private void ReportNoDeadlock(int rounds)
    {
        output.WriteLine($"Số vòng = {rounds}, số lần 40P01 = {_deadlocks.Count}");
        Assert.Equal(0, _deadlocks.Count);
    }

    private static Task RunAsync(AdminRepository repository, User admin, User target, Guid requestId, bool unlock)
    {
        var service = new AdminService(repository, TimeProvider.System);
        var actor = new AdminActor(admin.Id, TokenVersion: 0);
        var request = new AdminWriteRequest(requestId);
        return unlock
            ? service.UnlockUserAsync(actor, target.Id, request, CancellationToken.None)
            : service.LockUserAsync(actor, target.Id, request, CancellationToken.None);
    }

    private Task<Exception?> TryAsync(User admin, User target, Guid requestId, bool unlock = false) =>
        TryAsync(admin, target, requestId, _ => { }, unlock);

    /// <summary>Mỗi lần gọi dùng DbContext riêng, như một request riêng. Trả lỗi (nếu có) thay vì ném.</summary>
    private async Task<Exception?> TryAsync(User admin, User target, Guid requestId, Action<AdminRepository> configure, bool unlock = false)
    {
        await using var db = ConcurrencyTestSupport.CreateContext(fixture, _deadlocks);
        var repository = new AdminRepository(db);
        configure(repository);
        try
        {
            await RunAsync(repository, admin, target, requestId, unlock);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static void AssertConflict(string code, Exception? exception) =>
        Assert.Equal(code, Assert.IsType<ConflictException>(exception).Code);

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }

    private async Task<int> CountActionsAsync(Guid requestId)
    {
        await using var db = fixture.CreateContext();
        return await db.AdminActions.CountAsync(a => a.RequestId == requestId);
    }

    private async Task AssertUnchangedAsync(User seeded)
    {
        await using var db = fixture.CreateContext();
        var current = await db.Users.AsNoTracking().SingleAsync(u => u.Id == seeded.Id);
        Assert.Equal(seeded.LockedAt, current.LockedAt);
        Assert.Equal(seeded.TokenVersion, current.TokenVersion);
    }

    private async Task AssertLockedOnceAsync(User user)
    {
        await using var db = fixture.CreateContext();
        var current = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.NotNull(current.LockedAt);
        Assert.Equal(1, current.TokenVersion);
    }

    private async Task ResetAsync(params User[] users)
    {
        var ids = users.Select(u => u.Id).ToArray();
        await using var db = fixture.CreateContext();
        await db.Users.Where(u => ids.Contains(u.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockedAt, (DateTimeOffset?)null).SetProperty(u => u.TokenVersion, 0));
    }

    private async Task<User> SeedUserAsync(UserRole role = UserRole.User, bool locked = false)
    {
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id, Email = $"{id:N}@test.local", PasswordHash = "h", DisplayName = "Tester", Role = role,
            CreatedAt = DateTimeOffset.UtcNow,
            LockedAt = locked ? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) : null,
            TokenVersion = locked ? 1 : 0,
        };
        await using var db = fixture.CreateContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }
}
