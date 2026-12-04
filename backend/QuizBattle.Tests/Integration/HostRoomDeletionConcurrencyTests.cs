using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuizBattle.Domain.Enums;
using QuizBattle.Tests.Integration.Http;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Chủ phòng xóa phòng (DELETE /api/rooms/{code}) chạy chồng với luồng khác. Cùng cách ép thứ tự như
/// <see cref="AdminRoomDeletionConcurrencyTests"/>: mỗi ca 40 vòng chia đều hai thứ tự, sau mỗi vòng kiểm 40P01, mã trả về,
/// dữ liệu, bất biến XP và Xu. Ca chủ phòng × admin xóa cùng phòng nằm ở AdminRoomDeletionConcurrencyTests.DeleteVsHostDeletesSameRoom.
/// <para>Hai test *_WithoutAffectedUserLocks_Deadlocks là ca đối chứng: tắt bước khóa Users bị ảnh hưởng thì phải đếm được 40P01.</para>
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class HostRoomDeletionConcurrencyTests(DatabaseFixture fixture, ITestOutputHelper output) : AdminRoomTestBase(fixture)
{
    private const int CaseRounds = 40;
    private const string Low = "10000000";
    private const string Middle = "50000000";
    private const string High = "e0000000";

    private readonly MatchTestData _matches = new(fixture);

    // ---- Nộp ôn tập trên chính phòng bị xóa ----

    [RequiresDatabaseFact]
    public Task HostDeleteVsPracticeSubmit_PlayerWithReward() => PracticeCaseAsync(practicerIsHost: false);

    /// <summary>Chủ phòng tự ôn phòng của mình, không có MatchReward: ca từng ra 23503 → 500.</summary>
    [RequiresDatabaseFact]
    public Task HostDeleteVsPracticeSubmit_HostWithoutReward() => PracticeCaseAsync(practicerIsHost: true);

    private async Task PracticeCaseAsync(bool practicerIsHost)
    {
        using var deadlocks = new DeadlockCounter();
        for (var round = 0; round < CaseRounds; round++)
        {
            var deleteFirst = round % 2 == 0;
            var setup = await SeedPracticeAsync(practicerIsHost);

            var (delete, submit) = await RunPracticeRoundAsync(setup, setup.Host, deleteFirst);

            deadlocks.AssertNone(round);
            AssertStatus(round, deleteFirst, HttpStatusCode.NoContent, delete);
            AssertStatus(round, deleteFirst, deleteFirst ? HttpStatusCode.NotFound : HttpStatusCode.OK, submit);
            Assert.Null(await GetStatusAsync(setup.Match.RoomId));
            await using (var db = Fixture.CreateContext())
            {
                var answers = await db.PracticeAnswers.AsNoTracking().Where(a => a.SessionId == setup.SessionId).ToListAsync();
                Assert.Equal(deleteFirst ? 0 : 5, answers.Sum(a => a.XpAwarded));
                Assert.Null((await db.PracticeSessions.AsNoTracking().SingleAsync(s => s.Id == setup.SessionId)).RoomId);
            }

            await _matches.AssertInvariantsAsync(setup.UserIds);
        }

        Report(deadlocks);
    }

    [RequiresDatabaseFact]
    public async Task HostDeleteVsPracticeSubmit_WithoutAffectedUserLocks_Deadlocks()
    {
        var factory = Factory.WithRoomRepository(r => r.LockAffectedUsers = false);
        foreach (var deleteFirst in new[] { true, false })
        {
            using var deadlocks = new DeadlockCounter();
            var setup = await SeedPracticeAsync(practicerIsHost: false);

            var (delete, submit) = await RunPracticeRoundAsync(setup, ClientFor(factory, setup.Host), deleteFirst);

            output.WriteLine($"Đối chứng (ôn tập, {OrderName(deleteFirst)}): 40P01 = {deadlocks.Count}, xóa = {(int)delete.StatusCode}, nộp = {(int)submit.StatusCode}");
            Assert.Equal(1, deadlocks.Count);
            Assert.Single(new[] { delete, submit }, r => r.StatusCode == HttpStatusCode.InternalServerError);
            await _matches.AssertInvariantsAsync(setup.UserIds);
        }
    }

    private sealed record PracticeSetup(SeededMatch Match, HttpClient Host, HttpClient Practicer, Guid SessionId, Guid[] UserIds);

    private async Task<PracticeSetup> SeedPracticeAsync(bool practicerIsHost)
    {
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var (practicerId, practicer) = practicerIsHost ? (hostId, host) : await Factory.CreateUserClientAsync(Fixture);
        var (other, another) = (await _matches.UserAsync(), await _matches.UserAsync());
        var match = await _matches.FinishedMatchAsync(hostId, practicerIsHost ? [other, another] : [practicerId, another]);
        await using (var db = Fixture.CreateContext())
        {
            Assert.Equal(!practicerIsHost, await db.MatchRewards.AnyAsync(r => r.UserId == practicerId && r.PlayerId != null));
        }

        var started = await practicer.PostAsJsonAsync("/api/practice/sessions", new { roomCode = match.Code });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var sessionId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        return new PracticeSetup(match, host, practicer, sessionId, [hostId, practicerId, other, another]);
    }

    private async Task<(HttpResponseMessage Delete, HttpResponseMessage Submit)> RunPracticeRoundAsync(
        PracticeSetup setup, HttpClient host, bool deleteFirst)
    {
        // Xóa trước: FOR SHARE trên lượt ôn dừng lệnh xóa ở bước cascade CUỐI, sau khi đã xóa Questions.
        // Nộp trước: FOR UPDATE dừng bên nộp ở FK tới lượt ôn, khi đang giữ Users nhưng chưa chạm Questions.
        await using var holder = await UserRowHolder.LockRowsAsync(
            Fixture, "PracticeSessions", deleteFirst ? "FOR SHARE" : "FOR UPDATE", setup.SessionId);
        return await RunOrderedAsync(
            holder,
            deleteFirst,
            () => host.DeleteAsync($"/api/rooms/{setup.Match.Code}"),
            () => setup.Practicer.PostAsJsonAsync(
                $"/api/practice/sessions/{setup.SessionId}/answers",
                new { questionId = setup.Match.QuestionIds[0], selectedIndex = PracticeTestData.Correct }));
    }

    // ---- Chốt thưởng trận KHÁC có chung người chơi ----

    [RequiresDatabaseFact]
    public async Task HostDeleteVsSettlementOfAnotherRoomWithSharedPlayers()
    {
        using var deadlocks = new DeadlockCounter();
        for (var round = 0; round < CaseRounds; round++)
        {
            var deleteFirst = round % 2 == 0;
            var setup = await SeedSettlementAsync(hostPlays: round / 2 % 2 == 0); // chủ phòng bị xóa có chơi trận kia và không chơi

            var (delete, settlement) = await RunSettlementRoundAsync(setup, setup.Host, deleteFirst);

            deadlocks.AssertNone(round);
            Assert.Null(settlement);
            AssertStatus(round, deleteFirst, HttpStatusCode.NoContent, delete);
            Assert.Null(await GetStatusAsync(setup.Deleted.RoomId));
            await using (var db = Fixture.CreateContext())
            {
                Assert.Equal(RoomStatus.Finished, (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == setup.Settling.RoomId)).Status);
                Assert.Equal(setup.Settling.PlayerUserIds.Length, await db.MatchRewards.CountAsync(r => r.RoomId == setup.Settling.RoomId));
                Assert.Equal(2, await db.MatchRewards.CountAsync(r => r.RoomCode == setup.Deleted.Code && r.RoomId == null && r.PlayerId == null));
            }

            await _matches.AssertInvariantsAsync(setup.UserIds);
        }

        Report(deadlocks);
    }

    [RequiresDatabaseFact]
    public async Task HostDeleteVsSettlement_WithoutAffectedUserLocks_Deadlocks()
    {
        var factory = Factory.WithRoomRepository(r => r.LockAffectedUsers = false);
        foreach (var deleteFirst in new[] { true, false })
        {
            using var deadlocks = new DeadlockCounter();
            var setup = await SeedSettlementAsync(hostPlays: true);

            var (delete, settlement) = await RunSettlementRoundAsync(setup, ClientFor(factory, setup.Host), deleteFirst);

            output.WriteLine($"Đối chứng (chốt thưởng, {OrderName(deleteFirst)}): 40P01 = {deadlocks.Count}, xóa = {(int)delete.StatusCode}, chốt thưởng = {settlement?.GetType().Name ?? "thành công"}");
            Assert.Equal(1, deadlocks.Count);
            Assert.True(
                delete.StatusCode == HttpStatusCode.InternalServerError ^ settlement is not null,
                "đúng một bên bị hủy");
            await _matches.AssertInvariantsAsync(setup.UserIds);
        }
    }

    private sealed record SettlementSetup(SeededMatch Deleted, SeededMatch Settling, HttpClient Host, Guid LastPlayerId, Guid[] UserIds);

    /// <summary>Hai người chơi chung ở cả hai phòng. Khi chủ phòng bị xóa cũng chơi trận đang chốt, người đó có Id lớn nhất.</summary>
    private async Task<SettlementSetup> SeedSettlementAsync(bool hostPlays)
    {
        var (low, middle, settlingHost) = (await _matches.UserAsync(Low), await _matches.UserAsync(Middle), await _matches.UserAsync());
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture, High);
        var deleted = await _matches.FinishedMatchAsync(hostId, [low, middle]);
        var settling = await _matches.FinalMatchAsync(settlingHost, hostPlays ? [low, middle, hostId] : [low, middle]);
        return new SettlementSetup(deleted, settling, host, hostPlays ? hostId : middle, [low, middle, settlingHost, hostId]);
    }

    private async Task<(HttpResponseMessage Delete, Exception? Settlement)> RunSettlementRoundAsync(
        SettlementSetup setup, HttpClient host, bool deleteFirst)
    {
        // Xóa trước: giữ một câu hỏi để dừng lệnh xóa sau khi đã khóa Users nhưng TRƯỚC lần sửa MatchRewards thứ hai.
        // Chốt thưởng trước: FOR SHARE trên người có Id lớn nhất; chốt thưởng đã giữ các Id nhỏ hơn rồi mới dừng ở đó.
        await using var holder = deleteFirst
            ? await UserRowHolder.LockRowsAsync(Fixture, "Questions", "FOR UPDATE", setup.Deleted.QuestionIds[0])
            : await UserRowHolder.LockRowsAsync(Fixture, "Users", "FOR SHARE", setup.LastPlayerId);
        return await RunOrderedAsync(
            holder,
            deleteFirst,
            () => host.DeleteAsync($"/api/rooms/{setup.Deleted.Code}"),
            () => Record.ExceptionAsync(() => _matches.SettleAsync(setup.Settling)));
    }

    // ---- Chính chủ phòng mở phòng Draft -> Lobby ----

    [RequiresDatabaseFact]
    public async Task HostDeleteDraftVsHostOpensRoom_NeverDeletesLobbyRoom()
    {
        using var deadlocks = new DeadlockCounter();
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        for (var round = 0; round < CaseRounds; round++)
        {
            var deleteFirst = round % 2 == 0;
            var room = await SeedRoomAsync(hostId, RoomStatus.Draft);

            // Cả hai khóa Rooms FOR UPDATE trước tiên: giữ dòng phòng để bên thứ nhất xếp hàng trước bên thứ hai.
            HttpResponseMessage delete, open;
            await using (var holder = await UserRowHolder.LockRowsAsync(Fixture, "Rooms", "FOR UPDATE", room.Id))
            {
                (delete, open) = await RunOrderedAsync(
                    holder,
                    deleteFirst,
                    () => host.DeleteAsync($"/api/rooms/{room.Code}"),
                    () => host.PostAsync($"/api/rooms/{room.Code}/open", null));
            }

            deadlocks.AssertNone(round);
            var status = await GetStatusAsync(room.Id);
            Assert.True(
                delete.StatusCode == HttpStatusCode.NoContent
                    ? status is null && open.StatusCode == HttpStatusCode.NotFound
                    : delete.StatusCode == HttpStatusCode.Conflict && status == RoomStatus.Lobby && open.StatusCode == HttpStatusCode.OK,
                $"Vòng {round + 1} ({OrderName(deleteFirst)}): xóa = {(int)delete.StatusCode}, mở = {(int)open.StatusCode}, phòng = {status?.ToString() ?? "đã xóa"}");
            AssertStatus(round, deleteFirst, deleteFirst ? HttpStatusCode.NoContent : HttpStatusCode.Conflict, delete);
            await _matches.AssertInvariantsAsync(hostId);
        }

        Report(deadlocks);
    }

    private void Report(DeadlockCounter deadlocks)
    {
        output.WriteLine($"Số vòng = {CaseRounds} ({CaseRounds / 2} xóa trước, {CaseRounds / 2} xóa sau), số lần 40P01 = {deadlocks.Count}");
        Assert.Equal(0, deadlocks.Count);
    }
}
