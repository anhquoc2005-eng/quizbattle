using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Khóa/mở khóa qua HTTP, gồm cả trường hợp admin mất quyền trong lúc request đang chờ khóa dòng (M16).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminLockHttpTests(DatabaseFixture fixture, ITestOutputHelper output) : HttpTestBase(fixture)
{
    private const int Rounds = ConcurrencyTestSupport.Rounds;

    /// <summary>Ba cách admin mất quyền, mỗi cách chỉ đổi ĐÚNG MỘT cột để mỗi điều kiện kiểm lại đều bị thử riêng.</summary>
    private static readonly (string Name, string Sql)[] Revocations =
    [
        ("thu quyền", "UPDATE \"Users\" SET \"Role\" = 'user' WHERE \"Id\" = @id"),
        ("chỉ đặt LockedAt", "UPDATE \"Users\" SET \"LockedAt\" = now() WHERE \"Id\" = @id"),
        ("chỉ đổi TokenVersion", "UPDATE \"Users\" SET \"TokenVersion\" = \"TokenVersion\" + 1 WHERE \"Id\" = @id"),
    ];

    // ---- Quyền và nghiệp vụ ----

    [RequiresDatabaseFact]
    public async Task LockUnlock_Anonymous401_User403_Admin204()
    {
        var (targetId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, user) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var action in new[] { "lock", "unlock" })
        {
            await AssertProblemAsync(await PostAsync(Factory.CreateClient(), targetId, action), HttpStatusCode.Unauthorized);
            Assert.Null(CodeOf(await AssertProblemAsync(await PostAsync(user, targetId, action), HttpStatusCode.Forbidden)));
            Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(admin, targetId, action)).StatusCode);
        }
    }

    [RequiresDatabaseFact]
    public async Task Lock_OldTokenRejectedOnNextRequest()
    {
        var (targetId, target) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        Assert.Equal(HttpStatusCode.OK, (await target.GetAsync("/api/auth/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(admin, targetId, "lock")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await target.GetAsync("/api/auth/me")).StatusCode);
        var locked = await GetUserAsync(targetId);
        Assert.NotNull(locked.LockedAt);
        Assert.Equal(1, locked.TokenVersion);
    }

    [RequiresDatabaseFact]
    public async Task Unlock_KeepsVersion_OldTokenStillRejected()
    {
        var (targetId, target) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        await PostAsync(admin, targetId, "lock");
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(admin, targetId, "unlock")).StatusCode);

        var unlocked = await GetUserAsync(targetId);
        Assert.Null(unlocked.LockedAt);
        Assert.Equal(1, unlocked.TokenVersion);
        Assert.Equal(HttpStatusCode.Unauthorized, (await target.GetAsync("/api/auth/me")).StatusCode);

        // Khóa lần hai tăng tiếp: version chỉ đi lên, không quay về giá trị của token đã phát hành.
        await PostAsync(admin, targetId, "lock");
        Assert.Equal(2, (await GetUserAsync(targetId)).TokenVersion);
    }

    [RequiresDatabaseFact]
    public async Task Lock_AnotherAdmin_Succeeds()
    {
        var (otherId, other) = await Factory.CreateAdminClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(admin, otherId, "lock")).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/admin/users")).StatusCode);
        Assert.Equal(UserRole.Admin, (await GetUserAsync(otherId)).Role); // khóa không đổi quyền
    }

    [RequiresDatabaseFact]
    public async Task Lock_Self_Returns409CannotTargetSelf()
    {
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var requestId = Guid.NewGuid();

        var problem = await AssertProblemAsync(await PostAsync(admin, adminId, "lock", requestId), HttpStatusCode.Conflict);

        Assert.Equal("cannot_target_self", CodeOf(problem));
        Assert.Null((await GetUserAsync(adminId)).LockedAt);
        Assert.Empty(await GetActionsAsync(requestId));
        Assert.Equal("not_locked", CodeOf(await AssertProblemAsync(await PostAsync(admin, adminId, "unlock"), HttpStatusCode.Conflict)));
    }

    [RequiresDatabaseFact]
    public async Task Lock_AlreadyLockedOrUnlock_NotLocked_Returns409WithoutActionOrVersionChange()
    {
        var (targetId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        var notLockedRequest = Guid.NewGuid();
        Assert.Equal("not_locked", CodeOf(await AssertProblemAsync(
            await PostAsync(admin, targetId, "unlock", notLockedRequest), HttpStatusCode.Conflict)));

        await PostAsync(admin, targetId, "lock");
        var before = await GetUserAsync(targetId);
        var alreadyLockedRequest = Guid.NewGuid();
        Assert.Equal("already_locked", CodeOf(await AssertProblemAsync(
            await PostAsync(admin, targetId, "lock", alreadyLockedRequest), HttpStatusCode.Conflict)));

        var after = await GetUserAsync(targetId);
        Assert.Equal(before.LockedAt, after.LockedAt);
        Assert.Equal(1, after.TokenVersion);
        Assert.Empty(await GetActionsAsync(notLockedRequest));
        Assert.Empty(await GetActionsAsync(alreadyLockedRequest));
    }

    [RequiresDatabaseFact]
    public async Task LockUnlock_UnknownUser_Returns404()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var action in new[] { "lock", "unlock" })
        {
            var requestId = Guid.NewGuid();
            var problem = await AssertProblemAsync(await PostAsync(admin, Guid.NewGuid(), action, requestId), HttpStatusCode.NotFound);
            Assert.Equal("user_not_found", CodeOf(problem));
            Assert.Empty(await GetActionsAsync(requestId));
        }
    }

    [RequiresDatabaseFact]
    public async Task LockUnlock_MissingOrEmptyRequestId_Returns400()
    {
        var (targetId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var action in new[] { "lock", "unlock" })
        {
            foreach (var body in new object[] { new { }, new { requestId = (Guid?)null }, new { requestId = Guid.Empty } })
            {
                var response = await admin.PostAsJsonAsync($"/api/admin/users/{targetId}/{action}", body);
                Assert.Equal("invalid_request_id", CodeOf(await AssertProblemAsync(response, HttpStatusCode.BadRequest)));
            }
        }

        Assert.Null((await GetUserAsync(targetId)).LockedAt);
    }

    [RequiresDatabaseFact]
    public async Task LockUnlock_Success_WritesOneAction()
    {
        var (targetId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var (path, type) in new[] { ("lock", AdminActionType.LockUser), ("unlock", AdminActionType.UnlockUser) })
        {
            var requestId = Guid.NewGuid();
            Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(admin, targetId, path, requestId)).StatusCode);

            var action = Assert.Single(await GetActionsAsync(requestId));
            Assert.Equal(type, action.Action);
            Assert.Equal(adminId, action.AdminUserId);
            Assert.Equal(targetId, action.TargetUserId);
        }

        await using var db = Fixture.CreateContext();
        Assert.Equal(2, await db.AdminActions.CountAsync(a => a.TargetUserId == targetId));
    }

    // ---- Mất quyền trong lúc chờ khóa (M16) ----

    [RequiresDatabaseFact]
    public async Task MutualLock_BothPastAuth_One204One403AdminRevoked()
    {
        var deadlocks = new DeadlockCounter();
        using var host = CreateCountingHost(deadlocks);

        for (var round = 0; round < Rounds; round++)
        {
            var (idA, a) = await CreateAdminAsync(host);
            var (idB, b) = await CreateAdminAsync(host);
            Guid[] requestIds = [Guid.NewGuid(), Guid.NewGuid()];

            // Chỉ nhả khóa khi CẢ HAI đã qua xác thực và policy và đang chờ ở câu khóa; nếu không, bên sau có thể nhận 401.
            await using var holder = await UserRowHolder.LockAsync(Fixture, idA, idB);
            var lockB = PostAsync(a, idB, "lock", requestIds[0]);
            var lockA = PostAsync(b, idA, "lock", requestIds[1]);
            await holder.WaitUntilBlockingAsync(2, lockA, lockB);
            await holder.ReleaseAsync();
            HttpResponseMessage[] responses = [await lockB, await lockA];

            deadlocks.AssertNone(round);
            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Forbidden], responses.Select(r => r.StatusCode).Order());
            var loser = Array.FindIndex(responses, r => r.StatusCode == HttpStatusCode.Forbidden);
            Assert.Equal("admin_revoked", CodeOf(await AssertProblemAsync(responses[loser], HttpStatusCode.Forbidden)));

            // Bên thua chính là người vừa bị khóa; bên thắng không bị ảnh hưởng.
            Guid[] actors = [idA, idB];
            var lockedUser = await GetUserAsync(actors[loser]);
            var winner = await GetUserAsync(actors[1 - loser]);
            Assert.NotNull(lockedUser.LockedAt);
            Assert.Equal(1, lockedUser.TokenVersion);
            Assert.Null(winner.LockedAt);
            Assert.Equal(0, winner.TokenVersion);
            Assert.Single(await GetActionsAsync(requestIds[1 - loser]));
            Assert.Empty(await GetActionsAsync(requestIds[loser]));
        }

        ReportNoDeadlock(deadlocks, Rounds);
    }

    [RequiresDatabaseFact]
    public async Task UserAction_AdminRevokedWhileWaiting_Returns403AdminRevoked()
    {
        var deadlocks = new DeadlockCounter();
        using var host = CreateCountingHost(deadlocks);

        foreach (var (name, sql) in Revocations)
        {
            for (var round = 0; round < Rounds; round++)
            {
                var (adminId, admin) = await CreateAdminAsync(host);
                var (targetId, _) = await Factory.CreateUserClientAsync(Fixture);
                var requestId = Guid.NewGuid();

                // Thay đổi nằm trong transaction đang giữ dòng admin, nên lúc xác thực request vẫn thấy quyền cũ.
                await using var holder = await UserRowHolder.LockAsync(Fixture, adminId);
                var request = PostAsync(admin, targetId, "lock", requestId);
                await holder.WaitUntilBlockingAsync(1, request);
                await holder.ExecuteAsync(sql, adminId);
                await holder.ReleaseAsync();

                await AssertRevokedAsync(name, await request, targetId, requestId);
            }
        }

        ReportNoDeadlock(deadlocks, Rounds * Revocations.Length);
    }

    [RequiresDatabaseFact]
    public async Task UserAction_AdminRevokedWhileWaitingOnTargetRow_Returns403AdminRevoked()
    {
        var deadlocks = new DeadlockCounter();
        using var host = CreateCountingHost(deadlocks);

        foreach (var (name, sql) in Revocations)
        {
            for (var round = 0; round < Rounds; round++)
            {
                // Id đích nhỏ hơn mọi Id ngẫu nhiên nên câu khóa dừng ở dòng đích TRƯỚC khi chạm dòng admin. Câu lệnh đã có
                // snapshot cũ; FOR UPDATE vẫn phải trả về bản mới nhất của dòng admin chứ không phải bản trong snapshot.
                var targetId = Guid.Parse("00000000" + Guid.NewGuid().ToString("N")[8..]);
                await SeedUserAsync(targetId);
                var (adminId, admin) = await CreateAdminAsync(host);
                var requestId = Guid.NewGuid();

                await using var holder = await UserRowHolder.LockAsync(Fixture, targetId);
                var request = PostAsync(admin, targetId, "lock", requestId);
                await holder.WaitUntilBlockingAsync(1, request);
                await using (var revoker = await UserRowHolder.LockAsync(Fixture, adminId)) // dòng admin chưa ai giữ nên không bị chờ
                {
                    await revoker.ExecuteAsync(sql, adminId);
                    await revoker.ReleaseAsync();
                }

                await holder.ReleaseAsync();

                await AssertRevokedAsync(name, await request, targetId, requestId);
            }
        }

        ReportNoDeadlock(deadlocks, Rounds * Revocations.Length);
    }

    // ---- Hỗ trợ ----

    private async Task AssertRevokedAsync(string name, HttpResponseMessage response, Guid targetId, Guid requestId)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"Trường hợp '{name}': cần 403, nhận {(int)response.StatusCode}");
        Assert.Equal("admin_revoked", CodeOf(await AssertProblemAsync(response, HttpStatusCode.Forbidden)));
        var target = await GetUserAsync(targetId);
        Assert.Null(target.LockedAt);
        Assert.Equal(0, target.TokenVersion);
        Assert.Empty(await GetActionsAsync(requestId));
    }

    private void ReportNoDeadlock(DeadlockCounter deadlocks, int rounds)
    {
        output.WriteLine($"Số vòng = {rounds}, số lần 40P01 = {deadlocks.Count}");
        Assert.Equal(0, deadlocks.Count);
    }

    /// <summary>Host thật của API, chỉ thêm bộ đếm 40P01 vào DbContext.</summary>
    private WebApplicationFactory<Program> CreateCountingHost(DeadlockCounter deadlocks) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseNpgsql(Fixture.ConnectionString).AddInterceptors(deadlocks));
        }));

    private async Task<(Guid Id, HttpClient Client)> CreateAdminAsync(WebApplicationFactory<Program> host)
    {
        var (id, original) = await Factory.CreateAdminClientAsync(Fixture);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = original.DefaultRequestHeaders.Authorization;
        return (id, client);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid userId, string action, Guid? requestId = null) =>
        client.PostAsJsonAsync($"/api/admin/users/{userId}/{action}", new { requestId = requestId ?? Guid.NewGuid() });

    private async Task SeedUserAsync(Guid id)
    {
        await using var db = Fixture.CreateContext();
        db.Users.Add(new User
        {
            Id = id, Email = $"{id:N}@test.local", PasswordHash = "h", DisplayName = "Đích", CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private async Task<User> GetUserAsync(Guid id)
    {
        await using var db = Fixture.CreateContext();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
    }

    private async Task<List<AdminAction>> GetActionsAsync(Guid requestId)
    {
        await using var db = Fixture.CreateContext();
        return await db.AdminActions.AsNoTracking().Where(a => a.RequestId == requestId).ToListAsync();
    }
}
