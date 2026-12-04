using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuizBattle.Application.Auth;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Cổng vào /api/admin: policy đọc role từ DB, đứng trước rate limit; API nhật ký; role trong UserDto.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminAccessHttpTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private const string ActionsUrl = "/api/admin/actions";
    private const int AdminLimitPerMinute = 60;

    // ---- Quyền ----

    [RequiresDatabaseFact]
    public async Task Actions_Anonymous401_User403_Admin200()
    {
        var (_, user) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        await AssertProblemAsync(await Factory.CreateClient().GetAsync(ActionsUrl), HttpStatusCode.Unauthorized);
        var forbidden = await AssertProblemAsync(await user.GetAsync(ActionsUrl), HttpStatusCode.Forbidden);
        Assert.Null(CodeOf(forbidden)); // 403 của policy không có code, để phân biệt với admin_revoked
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(ActionsUrl)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task SameToken_RoleGrantedThenRevokedBySql_Returns200Then403()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ActionsUrl)).StatusCode);

        await SetRoleAsync(userId, "admin");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ActionsUrl)).StatusCode);

        await SetRoleAsync(userId, "user");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ActionsUrl)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task TokenIssuedToAdmin_RoleRevokedBySql_Returns403()
    {
        // Token phát hành LÚC ĐANG LÀ admin: nếu role nằm trong claim thì thu quyền bằng SQL sẽ không có tác dụng.
        var (adminId, client) = await Factory.CreateAdminClientAsync(Fixture);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(ActionsUrl)).StatusCode);

        await SetRoleAsync(adminId, "user");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(ActionsUrl)).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task LockedAdmin_Returns401()
    {
        var (adminId, client) = await Factory.CreateAdminClientAsync(Fixture);
        await ExecuteAsync($"""UPDATE "Users" SET "LockedAt" = now() WHERE "Id" = {adminId}""");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(ActionsUrl)).StatusCode);
    }

    // ---- Thứ tự policy và rate limit ----

    [RequiresDatabaseFact]
    public async Task NonAdmin_61RequestsInOneMinute_All403No429()
    {
        var (_, client) = await Factory.CreateUserClientAsync(Fixture);
        var statuses = new List<HttpStatusCode>();

        // Gửi nối tiếp nhanh nhất có thể, không chờ: cả 61 request phải nằm trong một cửa sổ 1 phút.
        var elapsed = Stopwatch.StartNew();
        for (var i = 0; i < AdminLimitPerMinute + 1; i++)
        {
            statuses.Add((await client.GetAsync(ActionsUrl)).StatusCode);
        }

        AssertWithinOneWindow(elapsed);
        AssertAllForbidden(statuses);
    }

    [RequiresDatabaseFact]
    public async Task NonAdmin_61ConcurrentRequests_All403No429()
    {
        var (_, client) = await Factory.CreateUserClientAsync(Fixture);

        var elapsed = Stopwatch.StartNew();
        var responses = await Task.WhenAll(Enumerable.Range(0, AdminLimitPerMinute + 1).Select(_ => client.GetAsync(ActionsUrl)));

        AssertWithinOneWindow(elapsed);
        AssertAllForbidden(responses.Select(r => r.StatusCode));
    }

    [RequiresDatabaseFact]
    public async Task Admin_61stRequest_Returns429AdminRateLimit_AndEachAdminHasOwnWindow()
    {
        // Đối chứng cho hai test trên: rate limit thật sự đang bật ở đúng mức 60.
        var (_, first) = await Factory.CreateAdminClientAsync(Fixture);
        var (_, second) = await Factory.CreateAdminClientAsync(Fixture);

        var elapsed = Stopwatch.StartNew();
        for (var i = 0; i < AdminLimitPerMinute; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await first.GetAsync(ActionsUrl)).StatusCode);
        }

        var limited = await AssertProblemAsync(await first.GetAsync(ActionsUrl), HttpStatusCode.TooManyRequests);
        AssertWithinOneWindow(elapsed);
        Assert.Equal("ADMIN_RATE_LIMIT", CodeOf(limited));
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync(ActionsUrl)).StatusCode);
    }

    // ---- API nhật ký ----

    [RequiresDatabaseFact]
    public async Task Actions_InvalidPage_Returns400InvalidPage()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var query in new[] { "page=0", "page=-1", "pageSize=0", "pageSize=51", $"page={int.MaxValue}&pageSize=50" })
        {
            var problem = await AssertProblemAsync(await admin.GetAsync($"{ActionsUrl}?{query}"), HttpStatusCode.BadRequest);
            Assert.Equal("invalid_page", CodeOf(problem));
        }

        // Giá trị lớn nhất còn hợp lệ: trang rỗng chứ không phải lỗi tràn số.
        var last = await GetPageAsync(admin, page: int.MaxValue, pageSize: 1);
        Assert.Empty(last.GetProperty("items").EnumerateArray());
    }

    [RequiresDatabaseFact]
    public async Task Actions_AreNewestFirstAndPaged()
    {
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var target = Guid.NewGuid();

        // Mốc năm 2999 để các dòng này luôn đứng đầu dù DB tạm có nhật ký của test khác. Ba dòng giữa trùng thời điểm.
        var start = new DateTimeOffset(2999, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AdminAction[] seeded =
        [
            NewAction(adminId, AdminActionType.LockUser, start, targetUserId: target),
            NewAction(adminId, AdminActionType.UnlockUser, start.AddMinutes(1), targetUserId: target),
            NewAction(adminId, AdminActionType.DeleteRoom, start.AddMinutes(1), roomCode: "ABC123"),
            NewAction(adminId, AdminActionType.AdjustXp, start.AddMinutes(1), targetUserId: target, amount: -25, note: "Trừ XP"),
            NewAction(adminId, AdminActionType.AdjustCoins, start.AddMinutes(2), targetUserId: target, amount: 40, note: "Bù Xu"),
        ];
        await using (var db = Fixture.CreateContext())
        {
            db.AdminActions.AddRange(seeded);
            await db.SaveChangesAsync();
        }

        var pages = new List<JsonElement>();
        for (var page = 1; page <= 3; page++)
        {
            pages.Add(await GetPageAsync(admin, page, pageSize: 2));
        }

        // Postgres so uuid theo byte, đúng bằng thứ tự chuỗi hex (khác Guid.CompareTo của .NET).
        var expected = seeded
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id.ToString("N"), StringComparer.Ordinal)
            .Select(a => a.Id);
        var items = pages.SelectMany(p => p.GetProperty("items").EnumerateArray()).Take(seeded.Length).ToList();
        Assert.Equal(expected, items.Select(i => i.GetProperty("id").GetGuid()));

        Assert.Equal(1, pages[0].GetProperty("page").GetInt32());
        Assert.Equal(2, pages[0].GetProperty("pageSize").GetInt32());
        await using var check = Fixture.CreateContext();
        Assert.Equal(await check.AdminActions.CountAsync(), pages[0].GetProperty("totalCount").GetInt32());

        var coins = items[0];
        Assert.Equal("adjust_coins", coins.GetProperty("action").GetString());
        Assert.Equal(adminId, coins.GetProperty("adminUserId").GetGuid());
        Assert.Equal("Tester", coins.GetProperty("adminDisplayName").GetString());
        Assert.Equal(target, coins.GetProperty("targetUserId").GetGuid());
        Assert.Equal(40, coins.GetProperty("amount").GetInt32());
        Assert.Equal("Bù Xu", coins.GetProperty("note").GetString());
        var room = items.Single(i => i.GetProperty("action").GetString() == "delete_room");
        Assert.Equal("ABC123", room.GetProperty("targetRoomCode").GetString());
    }

    [RequiresDatabaseFact]
    public async Task Actions_TargetDisplayName_NameWhenUserExists_NullWhenDeletedOrRoom()
    {
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var existingId = Guid.NewGuid();
        var deletedId = Guid.NewGuid();
        // 2998: dưới các dòng 2999 của Actions_AreNewestFirstAndPaged (cùng DB) nhưng vẫn trên mọi dòng thời gian thật.
        var start = new DateTimeOffset(2998, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var existing = NewAction(adminId, AdminActionType.LockUser, start, targetUserId: existingId);
        var deleted = NewAction(adminId, AdminActionType.AdjustCoins, start, targetUserId: deletedId, amount: 5, note: "Bù Xu");
        var room = NewAction(adminId, AdminActionType.DeleteRoom, start, roomCode: "DEL123");

        await using (var db = Fixture.CreateContext())
        {
            foreach (var (id, name) in new[] { (existingId, "Người nhận"), (deletedId, "Sẽ bị xóa") })
            {
                db.Users.Add(new User
                {
                    Id = id, Email = $"{id:N}@test.local", DisplayName = name, CreatedAt = DateTimeOffset.UtcNow, PasswordHash = "unused",
                });
            }
            db.AdminActions.AddRange(existing, deleted, room);
            await db.SaveChangesAsync();
        }
        // Không có FK từ nhật ký tới Users nên xóa được tài khoản đích; nhật ký vẫn còn.
        await ExecuteAsync($"""DELETE FROM "Users" WHERE "Id" = {deletedId}""");

        var items = (await GetPageAsync(admin, page: 1, pageSize: 50)).GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("id").GetGuid());

        Assert.Equal("Người nhận", items[existing.Id].GetProperty("targetDisplayName").GetString());
        Assert.Equal(JsonValueKind.Null, items[deleted.Id].GetProperty("targetDisplayName").ValueKind);
        Assert.Equal(deletedId, items[deleted.Id].GetProperty("targetUserId").GetGuid());
        Assert.Equal(JsonValueKind.Null, items[room.Id].GetProperty("targetDisplayName").ValueKind);
    }

    // ---- Role trong UserDto ----

    [RequiresDatabaseFact]
    public async Task LoginRegisterMe_ReturnRoleFromDatabase()
    {
        var client = Factory.CreateClient();
        var email = $"{Guid.NewGuid():N}@test.local";
        var registered = await ReadAuthAsync(await client.PostAsJsonAsync("/api/auth/register",
            new { email, password = "password123", displayName = "Tester" }));
        Assert.Equal("user", RoleOf(registered.GetProperty("user")));
        var userId = registered.GetProperty("user").GetProperty("id").GetGuid();
        client.DefaultRequestHeaders.Authorization = new("Bearer", registered.GetProperty("token").GetString());

        // Token vẫn là token lúc đăng ký (role user); /me và login phải theo DB ở cả hai chiều cấp và thu quyền.
        foreach (var role in new[] { "admin", "user" })
        {
            await SetRoleAsync(userId, role);

            var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
            Assert.Equal(role, RoleOf(me));
            var login = await ReadAuthAsync(await client.PostAsJsonAsync("/api/auth/login", new { email, password = "password123" }));
            Assert.Equal(role, RoleOf(login.GetProperty("user")));
        }
    }

    [RequiresDatabaseFact]
    public async Task Login_RoleChangedWhileVerifyingPassword_ReturnsCurrentRole()
    {
        using var scope = Factory.Services.CreateScope();
        var id = Guid.NewGuid();
        var email = $"{id:N}@test.local";
        await using (var db = Fixture.CreateContext())
        {
            db.Users.Add(new User
            {
                Id = id, Email = email, DisplayName = "Tester", CreatedAt = DateTimeOffset.UtcNow, Role = UserRole.Admin,
                PasswordHash = "unused",
            });
            await db.SaveChangesAsync();
        }

        // Kiểm mật khẩu chạy SAU khi đã đọc user: thu quyền đúng lúc đó thì response vẫn phải là role mới trong DB.
        var hasher = new RevokingPasswordHasher(() => SetRoleAsync(id, "user").GetAwaiter().GetResult());
        var service = new AuthService(
            scope.ServiceProvider.GetRequiredService<IUserRepository>(), hasher,
            scope.ServiceProvider.GetRequiredService<ITokenService>(), TimeProvider.System);

        var response = await service.LoginAsync(new LoginRequest { Email = email, Password = "bất kỳ" }, CancellationToken.None);

        Assert.True(hasher.Called);
        Assert.Equal("user", response.User.Role);
    }

    // ---- Hỗ trợ ----

    private static void AssertWithinOneWindow(Stopwatch elapsed) =>
        Assert.True(elapsed.Elapsed < TimeSpan.FromMinutes(1),
            $"Mất {elapsed.Elapsed.TotalSeconds:F0} giây, vượt một cửa sổ nên test không chứng minh được gì");

    private static void AssertAllForbidden(IEnumerable<HttpStatusCode> statuses)
    {
        var byStatus = statuses.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<HttpStatusCode, int> { [HttpStatusCode.Forbidden] = AdminLimitPerMinute + 1 }, byStatus);
    }

    private static string? RoleOf(JsonElement user) => user.GetProperty("role").GetString();

    private static async Task<JsonElement> ReadAuthAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"Nhận {(int)response.StatusCode}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> GetPageAsync(HttpClient client, int page, int pageSize)
    {
        var response = await client.GetAsync($"{ActionsUrl}?page={page}&pageSize={pageSize}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private Task SetRoleAsync(Guid userId, string role) =>
        ExecuteAsync($"""UPDATE "Users" SET "Role" = {role} WHERE "Id" = {userId}""");

    private async Task ExecuteAsync(FormattableString sql)
    {
        await using var db = Fixture.CreateContext();
        Assert.Equal(1, await db.Database.ExecuteSqlAsync(sql));
    }

    private static AdminAction NewAction(
        Guid adminId, AdminActionType type, DateTimeOffset createdAt,
        Guid? targetUserId = null, string? roomCode = null, int? amount = null, string? note = null) => new()
    {
        Id = Guid.NewGuid(), RequestId = Guid.NewGuid(), AdminUserId = adminId, Action = type, CreatedAt = createdAt,
        TargetUserId = targetUserId, TargetRoomId = roomCode is null ? null : Guid.NewGuid(), TargetRoomCode = roomCode,
        Amount = amount, Note = note,
    };

    private sealed class RevokingPasswordHasher(Action onVerify) : IPasswordHasher
    {
        public bool Called { get; private set; }

        public string Hash(string password) => throw new NotSupportedException();

        public bool Verify(string hash, string password)
        {
            onVerify();
            Called = true;
            return true;
        }
    }
}
