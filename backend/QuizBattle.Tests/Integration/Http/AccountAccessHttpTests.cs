using System.Collections.Concurrent;
using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using QuizBattle.Application.Auth;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>
/// Khóa tài khoản có hiệu lực ngay ở request kế tiếp. Đợt này chưa có API khóa nên test đổi trạng thái bằng SQL, đúng như
/// API sẽ làm: khóa = đặt LockedAt và tăng TokenVersion; mở khóa = xóa LockedAt, giữ nguyên TokenVersion.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AccountAccessHttpTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private const string Password = "password123";

    // ---- Phiên bản token và trạng thái khóa ----

    [RequiresDatabaseFact]
    public async Task OldToken_AfterLock_Returns401OnNextRequest()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(client));

        await LockAsync(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(client));
    }

    [RequiresDatabaseFact]
    public async Task OldToken_AfterLockThenUnlock_Returns401()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(client));

        await LockAsync(userId);
        await UnlockAsync(userId);

        // LockedAt đã là null nên chỉ phiên bản token mới chặn được request này.
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(client));
    }

    [RequiresDatabaseFact]
    public async Task NewToken_AfterUnlock_Returns200()
    {
        var user = await SeedUserWithPasswordAsync();
        await LockAsync(user.Id);
        await UnlockAsync(user.Id);

        var login = await LoginAsync(user.Email, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;

        Assert.Equal(HttpStatusCode.OK, await MeAsync(ClientWith(token)));
    }

    [RequiresDatabaseFact]
    public async Task LockedAtSetBySqlOnly_Returns401()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);

        // Giữ nguyên TokenVersion: chỉ phép kiểm LockedAt mới chặn được.
        await ExecuteAsync($"""UPDATE "Users" SET "LockedAt" = now() WHERE "Id" = {userId}""");

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(client));
    }

    [RequiresDatabaseFact]
    public async Task TokenVersionChangedOnly_Returns401()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);

        await ExecuteAsync($"""UPDATE "Users" SET "TokenVersion" = "TokenVersion" + 1 WHERE "Id" = {userId}""");

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(client));
    }

    // ---- Token không có hoặc có claim phiên bản sai ----

    [RequiresDatabaseFact]
    public async Task TokenWithoutVersion_ActiveUserVersionZero_Returns200()
    {
        var (userId, _) = await Factory.CreateUserClientAsync(Fixture);

        Assert.Equal(HttpStatusCode.OK, await MeAsync(ClientWith(SignToken(userId.ToString()))));
    }

    [RequiresDatabaseFact]
    public async Task TokenWithoutVersion_LockedUser_Returns401()
    {
        var (userId, _) = await Factory.CreateUserClientAsync(Fixture);
        var client = ClientWith(SignToken(userId.ToString()));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(client));

        await LockAsync(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(client));
    }

    [RequiresDatabaseFact]
    public async Task TokenWithoutVersion_AfterLockThenUnlock_Returns401()
    {
        var (userId, _) = await Factory.CreateUserClientAsync(Fixture);
        var client = ClientWith(SignToken(userId.ToString()));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(client));

        await LockAsync(userId);
        await UnlockAsync(userId);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(client));
    }

    [RequiresDatabaseFact]
    public async Task TokenWithInvalidVersion_Returns401()
    {
        var (userId, _) = await Factory.CreateUserClientAsync(Fixture);

        // Đối chứng: cùng cách ký, claim hợp lệ thì được nhận.
        Assert.Equal(HttpStatusCode.OK, await MeAsync(ClientWith(SignToken(userId.ToString(), "0"))));

        foreach (var version in new[] { "abc", "", "-1", "1.5", " 0", "99999999999" })
        {
            Assert.True(
                await MeAsync(ClientWith(SignToken(userId.ToString(), version))) == HttpStatusCode.Unauthorized,
                $"tv = '{version}' đáng lẽ bị từ chối");
        }
    }

    [RequiresDatabaseFact]
    public async Task TokenWithInvalidSubject_Returns401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(ClientWith(SignToken("not-a-guid", "0"))));
    }

    [RequiresDatabaseFact]
    public async Task DeletedUserToken_Returns401()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(client));

        await ExecuteAsync($"""DELETE FROM "Users" WHERE "Id" = {userId}""");

        // /api/ai-quota không đọc bảng Users, nên chỉ bước xác thực mới phát hiện tài khoản đã mất.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/ai-quota")).StatusCode);
    }

    // ---- Đăng nhập ----

    [RequiresDatabaseFact]
    public async Task LoginLocked_CorrectPassword_Returns403AccountLocked()
    {
        var user = await SeedUserWithPasswordAsync();
        await LockAsync(user.Id);

        var problem = await AssertProblemAsync(await LoginAsync(user.Email, Password), HttpStatusCode.Forbidden);

        Assert.Equal("ACCOUNT_LOCKED", CodeOf(problem));
        Assert.False(problem.TryGetProperty("token", out _));
    }

    [RequiresDatabaseFact]
    public async Task LoginLocked_WrongPassword_Returns401WithoutLockInfo()
    {
        var user = await SeedUserWithPasswordAsync();
        await LockAsync(user.Id);

        var locked = await AssertProblemAsync(await LoginAsync(user.Email, "wrong-password"), HttpStatusCode.Unauthorized);
        var unknown = await AssertProblemAsync(
            await LoginAsync($"{Guid.NewGuid():N}@test.local", "wrong-password"), HttpStatusCode.Unauthorized);

        // Giống hệt email không tồn tại: không dò được tài khoản nào có thật hay đang bị khóa.
        Assert.Equal(unknown.GetProperty("title").GetString(), locked.GetProperty("title").GetString());
        Assert.Null(CodeOf(locked));
    }

    // ---- Endpoint ẩn danh, lỗi DB và số truy vấn ----

    [RequiresDatabaseFact]
    public async Task CreatePlayer_LockedToken_Returns401TokenInvalidAndCreatesNoPlayer()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);
        var room = await SeedLobbyAsync(hostId);
        await LockAsync(userId);

        var response = await client.PostAsJsonAsync($"/api/rooms/{room.Code}/players", new { displayName = "Bị khóa" });

        // Endpoint ẩn danh: token bị từ chối phải ra 401 token_invalid, không được âm thầm coi người dùng là khách.
        Assert.Equal("token_invalid", CodeOf(await AssertProblemAsync(response, HttpStatusCode.Unauthorized)));
        await using var db = Fixture.CreateContext();
        Assert.False(await db.Players.AnyAsync(p => p.RoomId == room.Id));

        // Đối chứng: phòng vào được bình thường, nên 401 ở trên là do tài khoản.
        var guest = await Factory.CreateClient().PostAsJsonAsync($"/api/rooms/{room.Code}/players", new { displayName = "Khách" });
        Assert.Equal(HttpStatusCode.Created, guest.StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task AccessCheckDatabaseError_Returns500Not401()
    {
        var (_, client) = await Factory.CreateUserClientAsync(Fixture);
        using var failing = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAccountAccessService>();
            services.AddScoped<IAccountAccessService, ThrowingAccessService>();
        }));
        var failingClient = failing.CreateClient();
        failingClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;

        var problem = await AssertProblemAsync(await failingClient.GetAsync("/api/ai-quota"), HttpStatusCode.InternalServerError);

        Assert.DoesNotContain(ThrowingAccessService.Message, problem.ToString()); // không lộ chi tiết lỗi
    }

    [RequiresDatabaseFact]
    public async Task AuthenticatedRequest_RunsExactlyOneAccessQueryEachTime()
    {
        var (_, client) = await Factory.CreateUserClientAsync(Fixture);
        var recorder = new AccessQueryRecorder();
        using var recording = WithRecorder(recorder);
        var recordingClient = recording.CreateClient();
        recordingClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;

        for (var request = 1; request <= 3; request++)
        {
            Assert.Equal(HttpStatusCode.OK, (await recordingClient.GetAsync("/api/ai-quota")).StatusCode);
            Assert.Equal(request, recorder.AccessQueries.Count); // đúng một truy vấn mỗi request: không thừa, cũng không cache
        }

        // Chỉ lấy ba cột cần dùng, không kéo theo hash mật khẩu.
        Assert.All(recorder.AccessQueries, sql => Assert.DoesNotContain("PasswordHash", sql));
    }

    [RequiresDatabaseFact]
    public async Task AnonymousRequest_RunsNoAccessQuery()
    {
        var recorder = new AccessQueryRecorder();
        using var recording = WithRecorder(recorder);

        Assert.Equal(HttpStatusCode.OK, (await recording.CreateClient().GetAsync("/api/shop/items")).StatusCode);

        Assert.Empty(recorder.AccessQueries);
        Assert.True(recorder.TotalCommands > 0, "Interceptor không ghi được lệnh nào nên test không chứng minh được gì");
    }

    // ---- Hỗ trợ ----

    private static async Task<HttpStatusCode> MeAsync(HttpClient client) => (await client.GetAsync("/api/auth/me")).StatusCode;

    private Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        Factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password });

    private HttpClient ClientWith(string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Tự ký token đúng khóa, issuer, audience và còn hạn; chỉ khác ở claim phiên bản (null = không có claim).</summary>
    private static string SignToken(string subject, string? version = null)
    {
        List<Claim> claims = [new(JwtRegisteredClaimNames.Sub, subject)];
        if (version is not null)
        {
            claims.Add(new Claim("tv", version));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.JwtKey));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "quizbattle-test",
            audience: "quizbattle-test",
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    private async Task ExecuteAsync(FormattableString sql)
    {
        await using var db = Fixture.CreateContext();
        Assert.Equal(1, await db.Database.ExecuteSqlAsync(sql));
    }

    private Task LockAsync(Guid userId) =>
        ExecuteAsync($"""UPDATE "Users" SET "LockedAt" = now(), "TokenVersion" = "TokenVersion" + 1 WHERE "Id" = {userId}""");

    private Task UnlockAsync(Guid userId) =>
        ExecuteAsync($"""UPDATE "Users" SET "LockedAt" = NULL WHERE "Id" = {userId}""");

    private async Task<User> SeedUserWithPasswordAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var id = Guid.NewGuid();
        var user = new User
        {
            Id = id, Email = $"{id:N}@test.local", DisplayName = "Tester", CreatedAt = DateTimeOffset.UtcNow,
            PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Password),
        };
        await using var db = Fixture.CreateContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<Room> SeedLobbyAsync(Guid hostId)
    {
        var room = new Room
        {
            Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), HostUserId = hostId,
            Topic = "Chủ đề", Status = RoomStatus.Lobby, CreatedAt = DateTimeOffset.UtcNow,
        };
        await using var db = Fixture.CreateContext();
        db.Rooms.Add(room);
        await db.SaveChangesAsync();
        return room;
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithRecorder(AccessQueryRecorder recorder) =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseNpgsql(Fixture.ConnectionString).AddInterceptors(recorder));
        }));

    private sealed class ThrowingAccessService : IAccountAccessService
    {
        public const string Message = "giả lập mất kết nối DB";

        public Task<AccountAccess?> GetAccessAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);

        public Task EnsureActiveAsync(Guid userId, int tokenVersion, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);
    }

    /// <summary>Ghi lệnh SQL thật. Truy vấn kiểm quyền nhận ra nhờ cột TokenVersion.</summary>
    private sealed class AccessQueryRecorder : DbCommandInterceptor
    {
        private int _total;

        public ConcurrentQueue<string> AccessQueries { get; } = new();

        public int TotalCommands => _total;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _total);
            if (command.CommandText.Contains("\"TokenVersion\""))
            {
                AccessQueries.Enqueue(command.CommandText);
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
