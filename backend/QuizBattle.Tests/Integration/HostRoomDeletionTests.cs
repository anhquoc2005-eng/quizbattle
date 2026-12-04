using System.Net;
using Microsoft.EntityFrameworkCore;
using QuizBattle.Domain.Enums;
using QuizBattle.Tests.Integration.Http;

namespace QuizBattle.Tests.Integration;

/// <summary>Chủ phòng xóa phòng (DELETE /api/rooms/{code}) trên Postgres thật: mã trả về, quyền chủ phòng, kiểm SAU khi khóa.</summary>
[Collection(DatabaseCollection.Name)]
public sealed class HostRoomDeletionTests(DatabaseFixture fixture) : AdminRoomTestBase(fixture)
{
    private static readonly TimeSpan NoWaitLimit = TimeSpan.FromSeconds(10);

    private readonly MatchTestData _matches = new(fixture);

    [RequiresDatabaseFact]
    public async Task Delete_FinishedRoomWithRewards_DeletesAndKeepsXpAndCoins()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        Guid[] players = [await _matches.UserAsync(), await _matches.UserAsync()];
        var match = await _matches.FinishedMatchAsync(hostId, players);
        var before = await BalancesAsync(players);

        Assert.Equal(HttpStatusCode.NoContent, (await host.DeleteAsync($"/api/rooms/{match.Code.ToLowerInvariant()}")).StatusCode);

        Assert.Null(await GetStatusAsync(match.RoomId));
        Assert.Equal(before, await BalancesAsync(players));
        await _matches.AssertInvariantsAsync([hostId, .. players]);
    }

    [RequiresDatabaseFact]
    public async Task Delete_DraftRoom_Returns204()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Draft);

        Assert.Equal(HttpStatusCode.NoContent, (await host.DeleteAsync($"/api/rooms/{room.Code}")).StatusCode);
        Assert.Null(await GetStatusAsync(room.Id));
    }

    [RequiresDatabaseFact]
    public async Task Delete_OtherHostsRoom_Returns404AndKeepsRoom()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, stranger) = await Factory.CreateUserClientAsync(Fixture);
        var match = await _matches.FinishedMatchAsync(hostId, [await _matches.UserAsync(), await _matches.UserAsync()]);

        var response = await stranger.DeleteAsync($"/api/rooms/{match.Code}");

        Assert.Equal("Không tìm thấy phòng.", (await AssertProblemAsync(response, HttpStatusCode.NotFound)).GetProperty("title").GetString());
        Assert.Equal(RoomStatus.Finished, await GetStatusAsync(match.RoomId));
    }

    [RequiresDatabaseFact]
    public async Task Delete_MissingRoom_Returns404()
    {
        var (_, host) = await Factory.CreateUserClientAsync(Fixture);

        var response = await host.DeleteAsync("/api/rooms/ZZZZZZ");

        Assert.Equal("Không tìm thấy phòng.", (await AssertProblemAsync(response, HttpStatusCode.NotFound)).GetProperty("title").GetString());
    }

    [RequiresDatabaseFact]
    public async Task Delete_LobbyOrInProgressRoom_Returns409AndKeepsRoom()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        foreach (var status in new[] { RoomStatus.Lobby, RoomStatus.InProgress })
        {
            var room = await SeedRoomAsync(hostId, status);

            var response = await host.DeleteAsync($"/api/rooms/{room.Code}");

            Assert.Equal(
                "Chỉ xóa được phòng ở trạng thái Draft hoặc Finished.",
                (await AssertProblemAsync(response, HttpStatusCode.Conflict)).GetProperty("title").GetString());
            Assert.Equal(status, await GetStatusAsync(room.Id));
        }
    }

    /// <summary>Trạng thái phải kiểm SAU khi khóa phòng: phòng vừa được mở sang Lobby trong lúc chờ thì không được xóa.</summary>
    [RequiresDatabaseFact]
    public async Task DeleteDraft_OpenCommitsWhileWaitingForRoom_Returns409AndKeepsLobby()
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Draft);

        // Như luồng mở phòng: giữ Rooms FOR UPDATE và đổi sang Lobby, chưa commit.
        await using var opening = await UserRowHolder.LockRowsAsync(Fixture, "Rooms", "FOR UPDATE", room.Id);
        await opening.ExecuteAsync("UPDATE \"Rooms\" SET \"Status\" = 'Lobby' WHERE \"Id\" = @id", room.Id);
        var request = host.DeleteAsync($"/api/rooms/{room.Code}");
        await opening.WaitUntilBlockingAsync(1, request);
        await opening.ReleaseAsync();

        await AssertProblemAsync(await request, HttpStatusCode.Conflict);
        Assert.Equal(RoomStatus.Lobby, await GetStatusAsync(room.Id));
    }

    /// <summary>
    /// Người không phải chủ phòng không được khóa Users của người khác: dòng của người chơi đang bị giữ FOR UPDATE mà lệnh xóa
    /// vẫn phải trả 404 ngay, không đứng chờ.
    /// </summary>
    [RequiresDatabaseFact]
    public async Task Delete_OtherHostsRoom_DoesNotWaitForAffectedUserLocks()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, stranger) = await Factory.CreateUserClientAsync(Fixture);
        var player = await _matches.UserAsync();
        var match = await _matches.FinishedMatchAsync(hostId, [player, await _matches.UserAsync()]);

        await using var playerRow = await UserRowHolder.LockAsync(Fixture, player);
        var request = stranger.DeleteAsync($"/api/rooms/{match.Code}");
        var finished = await Task.WhenAny(request, Task.Delay(NoWaitLimit));
        await playerRow.ReleaseAsync(); // nhả trước khi kiểm, để request bị chặn (nếu có) không treo test

        Assert.True(finished == request, "Lệnh xóa của người không phải chủ phòng đã chờ khóa dòng Users của người chơi.");
        await AssertProblemAsync(await request, HttpStatusCode.NotFound);
        Assert.Equal(RoomStatus.Finished, await GetStatusAsync(match.RoomId));
    }

    private async Task<List<(Guid Id, int Xp, int Coins)>> BalancesAsync(Guid[] userIds)
    {
        await using var db = Fixture.CreateContext();
        var rows = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).OrderBy(u => u.Id)
            .Select(u => new { u.Id, u.TotalXp, u.CoinBalance }).ToListAsync();
        Assert.All(rows, r => Assert.True(r.TotalXp > 0, "thiếu dữ liệu mẫu: người chơi chưa có thưởng"));
        return rows.Select(r => (r.Id, r.TotalXp, r.CoinBalance)).ToList();
    }
}
