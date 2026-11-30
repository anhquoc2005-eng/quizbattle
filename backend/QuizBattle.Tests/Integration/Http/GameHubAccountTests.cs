using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using QuizBattle.Api.BackgroundServices;
using QuizBattle.Api.Hubs;
using QuizBattle.Application.Game;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Tài khoản bị khóa trong SignalR, qua kết nối WebSocket thật (xem <see cref="HubTestClient"/>).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class GameHubAccountTests(DatabaseFixture fixture) : HttpTestBase(fixture)
{
    private const string HostRejectedMessage = "Tài khoản đã bị khóa hoặc phiên đăng nhập không còn hiệu lực.";
    private const string PlayerRejectedMessage = "Tài khoản đã bị khóa.";

    // ---- Kết nối ----

    [RequiresDatabaseFact]
    public async Task Connect_ActiveHost_CanJoinAndStart()
    {
        // Đối chứng cho mọi test từ chối bên dưới: cùng cách kết nối, tài khoản bình thường thì dùng được.
        var (hostId, token) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);

        await using var client = await HubTestClient.ConnectAsync(Factory, token);
        await client.JoinAsync(room.Code);
        await client.InvokeAsync("StartGame");

        Assert.Equal(0, (await client.WaitForAsync(GameHubEvents.QUESTION_STARTED)).GetProperty("index").GetInt32());
        Assert.False(client.HasPending(GameHubEvents.ERROR));
    }

    /// <summary>Mỗi cách chỉ đổi một thứ; dòng đầu là khóa thật (như API khóa).</summary>
    private static readonly (string Name, string Sql)[] AccountRejections =
    [
        ("khóa như API", "UPDATE \"Users\" SET \"LockedAt\" = now(), \"TokenVersion\" = \"TokenVersion\" + 1 WHERE \"Id\" = {0}"),
        ("chỉ LockedAt", "UPDATE \"Users\" SET \"LockedAt\" = now() WHERE \"Id\" = {0}"),
        ("chỉ TokenVersion", "UPDATE \"Users\" SET \"TokenVersion\" = \"TokenVersion\" + 1 WHERE \"Id\" = {0}"),
        ("tài khoản đã xóa", "DELETE FROM \"Users\" WHERE \"Id\" = {0}"),
    ];

    // Đường của trình duyệt: gọi negotiate trước.
    [RequiresDatabaseFact]
    public async Task Connect_LockedOrStaleVersion_NegotiateReturns401()
    {
        foreach (var (name, sql) in AccountRejections)
        {
            var (hostId, token) = await CreateHostAsync();
            Assert.Equal(HttpStatusCode.OK, await NegotiateAsync(token));

            await ExecuteAsync(sql, hostId);

            Assert.True(await NegotiateAsync(token) == HttpStatusCode.Unauthorized, $"{name}: negotiate đáng lẽ trả 401");
        }
    }

    // Đường bỏ qua negotiate: chỉ có request nâng cấp WebSocket, nên test này không thể xanh nhờ negotiate.
    [RequiresDatabaseFact]
    public async Task Connect_LockedOrStaleVersion_WebSocketUpgradeReturns401()
    {
        foreach (var (name, sql) in AccountRejections)
        {
            var (hostId, token) = await CreateHostAsync();
            await using (await HubTestClient.ConnectAsync(Factory, token))
            {
                // Trước khi đổi trạng thái thì kết nối được.
            }

            await ExecuteAsync(sql, hostId);

            var error = await Record.ExceptionAsync(() => HubTestClient.ConnectAsync(Factory, token));
            Assert.True(error is not null, $"{name}: StartAsync đáng lẽ thất bại");
            Assert.Contains("status code: 401", error.ToString());
        }
    }

    [RequiresDatabaseFact]
    public async Task Connect_Anonymous_Accepted()
    {
        var (hostId, _) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        var session = await SeedPlayerAsync(room.Id, userId: null);

        Assert.Equal(HttpStatusCode.OK, await NegotiateAsync(token: null));
        await using var client = await HubTestClient.ConnectAsync(Factory);
        await client.JoinAsync(room.Code, session.Token);

        Assert.False(client.HasPending(GameHubEvents.ERROR));
    }

    [RequiresDatabaseFact]
    public async Task Connect_ExpiredToken_KeepsCurrentBehavior()
    {
        var (hostId, _) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);

        // JWT hết hạn vẫn kết nối được như ẩn danh. JoinRoom chỉ gửi Error, lời gọi KHÔNG thất bại (không phải tài khoản bị từ chối).
        await using var client = await HubTestClient.ConnectAsync(Factory, ExpiredToken(hostId));
        await client.InvokeAsync("JoinRoom", room.Code, null);

        await AssertErrorEventAsync(client, "JoinRoom", "Cần đăng nhập để vào phòng với vai trò chủ phòng.");
    }

    // ---- Chủ phòng ----

    [RequiresDatabaseFact]
    public async Task Host_LockedAfterConnect_JoinRoomRejected()
    {
        var (hostId, token) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        await using var client = await HubTestClient.ConnectAsync(Factory, token);

        await LockAsync(hostId);

        await AssertRejectedAsync(client, "JoinRoom", () => client.InvokeAsync("JoinRoom", room.Code, null), HostRejectedMessage);
        Assert.False(client.HasPending(GameHubEvents.ROOM_STATE));
    }

    [RequiresDatabaseFact]
    public async Task Host_LockedAfterJoin_StartEndNextRejected()
    {
        foreach (var method in new[] { "StartGame", "EndQuestion", "NextQuestion" })
        {
            // Phòng ở đúng trạng thái để method đáng lẽ thành công; lượt không khóa chứng minh điều đó.
            foreach (var locked in new[] { false, true })
            {
                var (hostId, token) = await CreateHostAsync();
                var room = await SeedRoomForAsync(hostId, method);
                await using var client = await HubTestClient.ConnectAsync(Factory, token);
                await client.JoinAsync(room.Code); // vào phòng TRƯỚC khi bị khóa
                var before = await ReadStateAsync(room.Id);

                if (!locked)
                {
                    await client.InvokeAsync(method);
                    Assert.NotEqual(before, await ReadStateAsync(room.Id));
                    continue;
                }

                await LockAsync(hostId);

                await AssertRejectedAsync(client, method, () => client.InvokeAsync(method), HostRejectedMessage);
                Assert.Equal(before, await ReadStateAsync(room.Id));
            }
        }
    }

    [RequiresDatabaseFact]
    public async Task Host_LockedThenUnlocked_OldConnectionStillRejected()
    {
        var (hostId, token) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        await using var client = await HubTestClient.ConnectAsync(Factory, token);
        await client.JoinAsync(room.Code);

        await LockAsync(hostId);
        await UnlockAsync(hostId);

        // LockedAt đã là null: chỉ phiên bản token của kết nối cũ mới chặn được.
        await AssertRejectedAsync(client, "StartGame", () => client.InvokeAsync("StartGame"), HostRejectedMessage);
    }

    /// <summary>
    /// Chốt hành vi đã chấp nhận (spec, mục Hạn chế): khóa chủ phòng giữa trận KHÔNG dừng trận. Chạy GameTimerService thật với
    /// đồng hồ giả: server vẫn tự kết thúc câu, tự chuyển câu và tự kết thúc trận; kết nối cũ của chủ phòng vẫn nhận sự kiện.
    /// </summary>
    [RequiresDatabaseFact]
    public async Task Host_LockedMidMatch_TimerStillAdvancesQuestionsAndFinishesMatch()
    {
        var time = new AdjustableTime(DateTimeOffset.UtcNow);
        using var host = Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(time);
        }));
        var (hostId, token) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        var guest = await SeedPlayerAsync(room.Id, userId: null);
        await using var hostClient = await HubTestClient.ConnectAsync(host, token);
        await hostClient.JoinAsync(room.Code);
        await using var guestClient = await HubTestClient.ConnectAsync(host);
        await guestClient.JoinAsync(room.Code, guest.Token);
        HubTestClient[] clients = [hostClient, guestClient];

        await hostClient.InvokeAsync("StartGame");
        await AssertQuestionStartedAsync(clients, expectedIndex: 0);

        await LockAsync(hostId);
        await AssertRejectedAsync(hostClient, "EndQuestion", () => hostClient.InvokeAsync("EndQuestion"), HostRejectedMessage);

        using var timer = ActivatorUtilities.CreateInstance<GameTimerService>(host.Services);
        await timer.StartAsync(CancellationToken.None);
        try
        {
            time.Advance(TimeSpan.FromSeconds(21)); // quá hạn 20 giây của câu 1
            await WaitAllAsync(clients, GameHubEvents.QUESTION_ENDED);

            time.Advance(TimeSpan.FromSeconds(Room.RESULT_DISPLAY_SECONDS + 1));
            await AssertQuestionStartedAsync(clients, expectedIndex: 1); // server tự sang câu 2

            time.Advance(TimeSpan.FromSeconds(21));
            await WaitAllAsync(clients, GameHubEvents.QUESTION_ENDED);

            time.Advance(TimeSpan.FromSeconds(Room.RESULT_DISPLAY_SECONDS + 1));
            await WaitAllAsync(clients, GameHubEvents.GAME_ENDED);
        }
        finally
        {
            await timer.StopAsync(CancellationToken.None);
        }

        await using var db = Fixture.CreateContext();
        Assert.Equal(RoomStatus.Finished, (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == room.Id)).Status);
    }

    // ---- Người chơi ----

    [RequiresDatabaseFact]
    public async Task Player_LockedAfterJoin_SubmitRejected_GuestStillAccepted()
    {
        var (hostId, _) = await CreateHostAsync();
        var (userId, _) = await CreateHostAsync();
        var room = await SeedRoomForAsync(hostId, "EndQuestion"); // câu 1 đang chạy
        var account = await SeedPlayerAsync(room.Id, userId);
        var guest = await SeedPlayerAsync(room.Id, userId: null);
        await using var accountClient = await HubTestClient.ConnectAsync(Factory);
        await accountClient.JoinAsync(room.Code, account.Token); // vào phòng TRƯỚC khi bị khóa
        await using var guestClient = await HubTestClient.ConnectAsync(Factory);
        await guestClient.JoinAsync(room.Code, guest.Token);

        await LockAsync(userId);

        await AssertRejectedAsync(
            accountClient, "SubmitAnswer", () => accountClient.InvokeWithResultAsync("SubmitAnswer", room.FirstQuestionId, 0), PlayerRejectedMessage);
        var ack = await guestClient.InvokeWithResultAsync("SubmitAnswer", room.FirstQuestionId, 0);
        Assert.True(ack.GetProperty("received").GetBoolean());

        await using var db = Fixture.CreateContext();
        Assert.Equal([guest.Id], await db.Answers.Where(a => a.QuestionId == room.FirstQuestionId).Select(a => a.PlayerId).ToListAsync());
        Assert.Equal(0, (await db.Players.AsNoTracking().SingleAsync(p => p.Id == account.Id)).Score);
    }

    [RequiresDatabaseFact]
    public async Task Player_Locked_RejoinRejected()
    {
        var (hostId, _) = await CreateHostAsync();
        var (userId, _) = await CreateHostAsync();
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        var account = await SeedPlayerAsync(room.Id, userId);
        await LockAsync(userId);

        await using var client = await HubTestClient.ConnectAsync(Factory);

        await AssertRejectedAsync(client, "JoinRoom", () => client.InvokeAsync("JoinRoom", room.Code, account.Token), PlayerRejectedMessage);
        Assert.False(client.HasPending(GameHubEvents.ROOM_STATE));
    }

    [RequiresDatabaseFact]
    public async Task Player_Unlocked_SessionWorksAgain()
    {
        var (hostId, _) = await CreateHostAsync();
        var (userId, _) = await CreateHostAsync();
        var room = await SeedRoomForAsync(hostId, "EndQuestion");
        var account = await SeedPlayerAsync(room.Id, userId);
        await SeedPlayerAsync(room.Id, userId: null); // còn người chưa trả lời nên câu không tự kết thúc

        await LockAsync(userId);
        await UnlockAsync(userId);

        // Token phiên không có phiên bản nên dùng lại được sau khi mở khóa (hạn chế đã ghi trong spec).
        await using var client = await HubTestClient.ConnectAsync(Factory);
        await client.JoinAsync(room.Code, account.Token);
        var ack = await client.InvokeWithResultAsync("SubmitAnswer", room.FirstQuestionId, 0);
        Assert.True(ack.GetProperty("received").GetBoolean());
    }

    // ---- Hỗ trợ ----

    /// <summary>
    /// Client phải nhận cả hai: HubException với mã cố định (lời gọi thất bại) và sự kiện Error như quy ước chung. So khớp
    /// TOÀN BỘ chuỗi: câu mở đầu do SignalR thêm, phần phân biệt được là "HubException: ACCOUNT_REJECTED" ở cuối.
    /// </summary>
    private static async Task AssertRejectedAsync(HubTestClient client, string method, Func<Task> invoke, string message)
    {
        var error = await Assert.ThrowsAsync<HubException>(invoke);
        Assert.Equal($"An unexpected error occurred invoking '{method}' on the server. HubException: ACCOUNT_REJECTED", error.Message);
        await AssertErrorEventAsync(client, method, message);
    }

    private static async Task AssertErrorEventAsync(HubTestClient client, string method, string message)
    {
        var payload = await client.WaitForAsync(GameHubEvents.ERROR);
        Assert.Equal(method, payload.GetProperty("method").GetString());
        Assert.Equal("unauthorized", payload.GetProperty("code").GetString());
        Assert.Equal(message, payload.GetProperty("message").GetString());
    }

    private static Task WaitAllAsync(HubTestClient[] clients, string eventName) =>
        Task.WhenAll(clients.Select(c => c.WaitForAsync(eventName)));

    private static async Task AssertQuestionStartedAsync(HubTestClient[] clients, int expectedIndex)
    {
        foreach (var client in clients)
        {
            var started = await client.WaitForAsync(GameHubEvents.QUESTION_STARTED);
            Assert.Equal(expectedIndex, started.GetProperty("index").GetInt32());
        }
    }

    private async Task<HttpStatusCode> NegotiateAsync(string? token)
    {
        var client = Factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }

        return (await client.PostAsync("/hubs/game/negotiate?negotiateVersion=1", content: null)).StatusCode;
    }

    private async Task<(Guid UserId, string Token)> CreateHostAsync()
    {
        var (userId, client) = await Factory.CreateUserClientAsync(Fixture);
        return (userId, client.DefaultRequestHeaders.Authorization!.Parameter!);
    }

    private static string ExpiredToken(Guid userId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiFactory.JwtKey));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "quizbattle-test",
            audience: "quizbattle-test",
            claims: [new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()), new Claim("tv", "0")],
            notBefore: DateTime.UtcNow.AddHours(-2),
            expires: DateTime.UtcNow.AddHours(-1),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    private async Task ExecuteAsync(string sql, Guid userId)
    {
        await using var db = Fixture.CreateContext();
        Assert.Equal(1, await db.Database.ExecuteSqlRawAsync(sql, userId));
    }

    private Task LockAsync(Guid userId) =>
        ExecuteAsync("UPDATE \"Users\" SET \"LockedAt\" = now(), \"TokenVersion\" = \"TokenVersion\" + 1 WHERE \"Id\" = {0}", userId);

    private Task UnlockAsync(Guid userId) => ExecuteAsync("UPDATE \"Users\" SET \"LockedAt\" = NULL WHERE \"Id\" = {0}", userId);

    private sealed record SeededRoom(Guid Id, string Code, Guid FirstQuestionId);

    /// <summary>Phòng ở đúng trạng thái để <paramref name="hostMethod"/> thành công khi chủ phòng không bị khóa.</summary>
    private Task<SeededRoom> SeedRoomForAsync(Guid hostId, string hostMethod) => hostMethod switch
    {
        "StartGame" => SeedRoomAsync(hostId, RoomStatus.Lobby),
        "EndQuestion" => SeedRoomAsync(hostId, RoomStatus.InProgress, firstStarted: true),
        "NextQuestion" => SeedRoomAsync(hostId, RoomStatus.InProgress, firstStarted: true, firstEnded: true),
        _ => throw new ArgumentOutOfRangeException(nameof(hostMethod), hostMethod, null),
    };

    // Hai câu đã duyệt, 20 giây mỗi câu.
    private async Task<SeededRoom> SeedRoomAsync(Guid hostId, RoomStatus status, bool firstStarted = false, bool firstEnded = false)
    {
        var now = DateTimeOffset.UtcNow;
        var room = new Room
        {
            Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), HostUserId = hostId,
            Topic = "Chủ đề", Status = status, CreatedAt = now, StartedAt = status == RoomStatus.InProgress ? now : null,
        };
        var questions = Enumerable.Range(0, 2).Select(i => new Question
        {
            Id = Guid.NewGuid(), RoomId = room.Id, OrderIndex = i, Text = $"Câu {i}", Options = ["A", "B", "C", "D"],
            CorrectIndex = 0, ReviewStatus = QuestionReviewStatus.Approved,
            StartedAt = i == 0 && firstStarted ? now : null,
            EndedAt = i == 0 && firstEnded ? now : null,
        }).ToList();
        await using var db = Fixture.CreateContext();
        db.Rooms.Add(room);
        db.Questions.AddRange(questions);
        await db.SaveChangesAsync();
        return new SeededRoom(room.Id, room.Code, questions[0].Id);
    }

    private async Task<(Guid Id, string Token)> SeedPlayerAsync(Guid roomId, Guid? userId)
    {
        var token = Guid.NewGuid().ToString("N");
        var player = new Player
        {
            Id = Guid.NewGuid(), RoomId = roomId, UserId = userId, DisplayName = $"P{token[..10]}",
            SessionTokenHash = SessionTokenHasher.Hash(token), JoinedAt = DateTimeOffset.UtcNow,
        };
        await using var db = Fixture.CreateContext();
        db.Players.Add(player);
        await db.SaveChangesAsync();
        return (player.Id, token);
    }

    /// <summary>Trạng thái phòng và mốc thời gian mọi câu, gộp thành chuỗi để so trước/sau.</summary>
    private async Task<string> ReadStateAsync(Guid roomId)
    {
        await using var db = Fixture.CreateContext();
        var status = (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == roomId)).Status;
        var questions = await db.Questions.AsNoTracking().Where(q => q.RoomId == roomId).OrderBy(q => q.OrderIndex)
            .Select(q => new { q.StartedAt, q.EndedAt }).ToListAsync();
        return $"{status}: {string.Join("; ", questions.Select(q => $"{q.StartedAt:O}..{q.EndedAt:O}"))}";
    }

    private sealed class AdjustableTime(DateTimeOffset start) : TimeProvider
    {
        private long _offsetTicks;

        public void Advance(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

        public override DateTimeOffset GetUtcNow() => start.AddTicks(Interlocked.Read(ref _offsetTicks));
    }
}
