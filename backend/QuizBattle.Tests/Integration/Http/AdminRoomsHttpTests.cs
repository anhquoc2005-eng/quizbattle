using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using QuizBattle.Api.Hubs;
using QuizBattle.Application.Game;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration.Http;

/// <summary>Tra cứu và xóa phòng qua HTTP, gồm thông báo tới người đang ở phòng chờ (WebSocket thật).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminRoomsHttpTests(DatabaseFixture fixture, ITestOutputHelper output) : AdminRoomTestBase(fixture)
{
    // ---- Quyền và tra cứu ----

    [RequiresDatabaseFact]
    public async Task LookupAndDelete_Anonymous401_User403_AdminSuccess()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture); // chủ phòng cũng chỉ là user thường
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        var anonymous = Factory.CreateClient();

        await AssertProblemAsync(await anonymous.GetAsync($"/api/admin/rooms/{room.Code}"), HttpStatusCode.Unauthorized);
        await AssertProblemAsync(await DeleteRoomAsync(anonymous, room.Code), HttpStatusCode.Unauthorized);
        Assert.Null(CodeOf(await AssertProblemAsync(await host.GetAsync($"/api/admin/rooms/{room.Code}"), HttpStatusCode.Forbidden)));
        Assert.Null(CodeOf(await AssertProblemAsync(await DeleteRoomAsync(host, room.Code), HttpStatusCode.Forbidden)));
        Assert.Equal(RoomStatus.Lobby, await GetStatusAsync(room.Id));

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/admin/rooms/{room.Code}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteRoomAsync(admin, room.Code)).StatusCode);
        Assert.Null(await GetStatusAsync(room.Id));
    }

    [RequiresDatabaseFact]
    public async Task Lookup_UnknownRoom_Returns404()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        var problem = await AssertProblemAsync(await admin.GetAsync("/api/admin/rooms/ZZZZZZ"), HttpStatusCode.NotFound);

        Assert.Equal("room_not_found", CodeOf(problem));
    }

    [RequiresDatabaseFact]
    public async Task Lookup_LowercaseCode_Works()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        await SeedGuestAsync(room.Id);

        var response = await admin.GetAsync($"/api/admin/rooms/{room.Code.ToLowerInvariant()}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            ["code", "createdAt", "hostDisplayName", "playerCount", "status", "topic"],
            json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)); // không có câu hỏi, đáp án
        Assert.Equal(room.Code, json.GetProperty("code").GetString());
        Assert.Equal("Chủ đề", json.GetProperty("topic").GetString());
        Assert.Equal("Lobby", json.GetProperty("status").GetString());
        Assert.Equal("Tester", json.GetProperty("hostDisplayName").GetString());
        Assert.Equal(1, json.GetProperty("playerCount").GetInt32());
    }

    // ---- Xóa ----

    [RequiresDatabaseFact]
    public async Task Delete_DraftLobbyFinished_Returns204AndWritesAction()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var status in new[] { RoomStatus.Draft, RoomStatus.Lobby, RoomStatus.Finished })
        {
            var room = await SeedRoomAsync(hostId, status);
            var requestId = Guid.NewGuid();

            var response = await DeleteRoomAsync(admin, room.Code.ToLowerInvariant(), requestId);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Null(await GetStatusAsync(room.Id));
            var action = Assert.Single(await GetActionsAsync(requestId));
            Assert.Equal(AdminActionType.DeleteRoom, action.Action);
            Assert.Equal(adminId, action.AdminUserId);
            Assert.Equal(room.Id, action.TargetRoomId);
            Assert.Equal(room.Code, action.TargetRoomCode);
        }
    }

    [RequiresDatabaseFact]
    public async Task Delete_InProgress_Returns409RoomLiveWithoutAction()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.InProgress);
        var requestId = Guid.NewGuid();

        var problem = await AssertProblemAsync(await DeleteRoomAsync(admin, room.Code, requestId), HttpStatusCode.Conflict);

        Assert.Equal("room_live", CodeOf(problem));
        Assert.Equal(RoomStatus.InProgress, await GetStatusAsync(room.Id));
        Assert.Empty(await GetActionsAsync(requestId));
    }

    [RequiresDatabaseFact]
    public async Task Delete_UnknownRoom_Returns404()
    {
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var requestId = Guid.NewGuid();

        var problem = await AssertProblemAsync(await DeleteRoomAsync(admin, "ZZZZZZ", requestId), HttpStatusCode.NotFound);

        Assert.Equal("room_not_found", CodeOf(problem));
        Assert.Empty(await GetActionsAsync(requestId));
    }

    [RequiresDatabaseFact]
    public async Task Delete_MissingOrEmptyRequestId_Returns400()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Draft);

        foreach (var query in new[] { "", "?requestId=", $"?requestId={Guid.Empty}" })
        {
            var response = await admin.DeleteAsync($"/api/admin/rooms/{room.Code}{query}");
            Assert.Equal("invalid_request_id", CodeOf(await AssertProblemAsync(response, HttpStatusCode.BadRequest)));
        }

        // Không phải uuid: lỗi 400 mặc định của ASP.NET, không có code (cùng quy ước với JSON sai kiểu).
        var malformed = await admin.DeleteAsync($"/api/admin/rooms/{room.Code}?requestId=abc");
        Assert.Null(CodeOf(await AssertProblemAsync(malformed, HttpStatusCode.BadRequest)));
        Assert.Equal(RoomStatus.Draft, await GetStatusAsync(room.Id));
    }

    // ---- RequestId ----

    [RequiresDatabaseFact]
    public async Task DeleteRoom_SameRequestId_ReturnsDuplicateRequest()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var (room, other) = (await SeedRoomAsync(hostId, RoomStatus.Draft), await SeedRoomAsync(hostId, RoomStatus.InProgress));
        var requestId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteRoomAsync(admin, room.Code, requestId)).StatusCode);

        // Ưu tiên hơn cả room_not_found (phòng đã mất) lẫn room_live (phòng khác đang diễn ra).
        foreach (var code in new[] { room.Code, other.Code })
        {
            Assert.Equal("duplicate_request", CodeOf(await AssertProblemAsync(
                await DeleteRoomAsync(admin, code, requestId), HttpStatusCode.Conflict)));
        }

        Assert.Single(await GetActionsAsync(requestId));
    }

    [RequiresDatabaseFact]
    public async Task DeleteRoom_SameRequestIdConcurrently_OneAppliedOneDuplicateRequest()
    {
        using var deadlocks = new DeadlockCounter();
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);

        for (var round = 0; round < ConcurrencyTestSupport.Rounds; round++)
        {
            var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
            var room = await SeedRoomAsync(hostId, RoomStatus.Finished);
            var requestId = Guid.NewGuid();

            // Một request giữ phòng và chờ dòng admin, request kia chờ phòng: chắc chắn chồng nhau.
            await using var holder = await UserRowHolder.LockAsync(Fixture, adminId);
            Task<HttpResponseMessage>[] requests = [DeleteRoomAsync(admin, room.Code, requestId), DeleteRoomAsync(admin, room.Code, requestId)];
            await holder.WaitUntilBlockingAsync(2, requests);
            await holder.ReleaseAsync();
            var responses = await Task.WhenAll(requests);

            deadlocks.AssertNone(round);
            Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
            var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
            Assert.Equal("duplicate_request", CodeOf(await AssertProblemAsync(loser, HttpStatusCode.Conflict)));
            Assert.Single(await GetActionsAsync(requestId));
        }

        output.WriteLine($"Số vòng = {ConcurrencyTestSupport.Rounds}, số lần 40P01 = {deadlocks.Count}");
    }

    // ---- Thông báo tới phòng chờ ----

    [RequiresDatabaseFact]
    public async Task DeleteLobby_ConnectedHostAndPlayer_ReceiveJoinRoomNotFound()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        var playerToken = await SeedGuestAsync(room.Id);
        await using var hostConnection = await HubTestClient.ConnectAsync(Factory, TokenOf(host));
        await hostConnection.JoinAsync(room.Code);
        await using var playerConnection = await HubTestClient.ConnectAsync(Factory);
        await playerConnection.JoinAsync(room.Code, playerToken);

        // Mã chữ thường: thông báo vẫn phải tới đúng group (group dùng mã chữ hoa).
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteRoomAsync(admin, room.Code.ToLowerInvariant())).StatusCode);

        AssertRoomDeletedEvent(await hostConnection.WaitForAsync(GameHubEvents.ERROR));
        AssertRoomDeletedEvent(await playerConnection.WaitForAsync(GameHubEvents.ERROR));
    }

    [RequiresDatabaseFact]
    public async Task DeleteDraftOrFinished_DoesNotBroadcast()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        foreach (var status in new[] { RoomStatus.Draft, RoomStatus.Finished })
        {
            var room = await SeedRoomAsync(hostId, status);
            await using var listener = await HubTestClient.ConnectAsync(Factory, TokenOf(host));
            await listener.JoinAsync(room.Code);

            Assert.Equal(HttpStatusCode.NoContent, (await DeleteRoomAsync(admin, room.Code)).StatusCode);

            await AssertNoErrorSentAsync(Factory, room.Code, listener);
        }
    }

    [RequiresDatabaseFact]
    public async Task DeleteFailed_DoesNotBroadcast()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);

        // Bị từ chối vì nghiệp vụ.
        var live = await SeedRoomAsync(hostId, RoomStatus.InProgress);
        await using (var listener = await HubTestClient.ConnectAsync(Factory, TokenOf(host)))
        {
            await listener.JoinAsync(live.Code);
            Assert.Equal(HttpStatusCode.Conflict, (await DeleteRoomAsync(admin, live.Code)).StatusCode);
            await AssertNoErrorSentAsync(Factory, live.Code, listener);
        }

        // Phòng chờ, lỗi ngay trước khi commit: nếu gửi trước commit thì người chơi bị đuổi khỏi phòng vẫn còn tồn tại.
        var failing = Factory.WithAdminRepository(r => r.BeforeCommit = () => throw new TimeoutException("giả lập lỗi trước commit"));
        var lobby = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        await using (var listener = await HubTestClient.ConnectAsync(failing, TokenOf(host)))
        {
            await listener.JoinAsync(lobby.Code);
            await AssertProblemAsync(await DeleteRoomAsync(ClientFor(failing, admin), lobby.Code), HttpStatusCode.InternalServerError);
            await AssertNoErrorSentAsync(failing, lobby.Code, listener);
        }

        Assert.Equal(RoomStatus.Lobby, await GetStatusAsync(lobby.Id));
    }

    private async Task<string> SeedGuestAsync(Guid roomId)
    {
        var token = Guid.NewGuid().ToString("N");
        await using var db = Fixture.CreateContext();
        db.Players.Add(new Player
        {
            Id = Guid.NewGuid(), RoomId = roomId, DisplayName = "Khách", SessionTokenHash = SessionTokenHasher.Hash(token),
            JoinedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return token;
    }
}
