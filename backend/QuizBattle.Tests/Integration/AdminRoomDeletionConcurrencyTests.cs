using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuizBattle.Domain.Enums;
using QuizBattle.Tests.Integration.Http;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Admin xóa phòng chạy chồng với luồng khác, qua HTTP thật (riêng chốt thưởng gọi GameService thật). Mỗi ca 40 vòng, chia đều
/// hai thứ tự, và thứ tự bị ép: test giữ một dòng khiến bên thứ nhất dừng giữa transaction, chờ pg_blocking_pids xác nhận
/// bên thứ hai cũng đang chờ, rồi mới nhả. Sau mỗi vòng kiểm theo thứ tự: 40P01, mã trả về, dữ liệu, bất biến XP và Xu.
/// <para>Hai test *_AdminRowOnlyLock_Deadlocks là ca đối chứng: cùng kịch bản nhưng khóa kiểu cũ (M21) thì phải đếm được 40P01.</para>
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminRoomDeletionConcurrencyTests(DatabaseFixture fixture, ITestOutputHelper output) : AdminRoomTestBase(fixture)
{
    private const int CaseRounds = 40;
    private const string Low = "10000000";
    private const string Middle = "50000000";
    private const string High = "e0000000";

    private readonly MatchTestData _matches = new(fixture);

    // ---- Nộp ôn tập trên chính phòng bị xóa ----

    [RequiresDatabaseFact]
    public Task DeleteVsPracticeSubmit_PlayerWithReward() => PracticeCaseAsync(practicerIsHost: false);

    /// <summary>Chủ phòng không chơi nên không có MatchReward: chỉ được khóa nhờ PracticeSessions. M22 phải làm test này ra 500.</summary>
    [RequiresDatabaseFact]
    public Task DeleteVsPracticeSubmit_HostWithoutReward() => PracticeCaseAsync(practicerIsHost: true);

    private async Task PracticeCaseAsync(bool practicerIsHost)
    {
        using var deadlocks = new DeadlockCounter();
        for (var round = 0; round < CaseRounds; round++)
        {
            var deleteFirst = round % 2 == 0;
            var setup = await SeedPracticeAsync(practicerIsHost);

            var (delete, submit) = await RunPracticeRoundAsync(setup, setup.Admin, deleteFirst);

            deadlocks.AssertNone(round);
            AssertStatus(round, deleteFirst, HttpStatusCode.NoContent, delete);
            AssertStatus(round, deleteFirst, deleteFirst ? HttpStatusCode.NotFound : HttpStatusCode.OK, submit);
            if (deleteFirst)
            {
                Assert.Equal("not_found", CodeOf(await AssertProblemAsync(submit, HttpStatusCode.NotFound)));
            }

            await AssertDeletedWithOneActionAsync(setup.Match, setup.RequestId);
            await using (var db = Fixture.CreateContext())
            {
                var answers = await db.PracticeAnswers.AsNoTracking().Where(a => a.SessionId == setup.SessionId).ToListAsync();
                Assert.Equal(deleteFirst ? 0 : 5, answers.Sum(a => a.XpAwarded));
                Assert.All(answers, a => Assert.Null(a.QuestionId));
                Assert.Null((await db.PracticeSessions.AsNoTracking().SingleAsync(s => s.Id == setup.SessionId)).RoomId);
            }

            await _matches.AssertInvariantsAsync(setup.UserIds);
        }

        Report(deadlocks);
    }

    [RequiresDatabaseFact]
    public async Task DeleteVsPracticeSubmit_AdminRowOnlyLock_Deadlocks()
    {
        var host = Factory.WithAdminRepository(r => r.LockAffectedUsers = false);
        foreach (var deleteFirst in new[] { true, false })
        {
            using var deadlocks = new DeadlockCounter();
            var setup = await SeedPracticeAsync(practicerIsHost: false);

            var (delete, submit) = await RunPracticeRoundAsync(setup, ClientFor(host, setup.Admin), deleteFirst);

            output.WriteLine($"Đối chứng M21 (ôn tập, {OrderName(deleteFirst)}): 40P01 = {deadlocks.Count}, xóa = {(int)delete.StatusCode}, nộp = {(int)submit.StatusCode}");
            Assert.Equal(1, deadlocks.Count);
            Assert.Single(new[] { delete, submit }, r => r.StatusCode == HttpStatusCode.InternalServerError);
            await _matches.AssertInvariantsAsync(setup.UserIds); // bên bị hủy rollback trọn vẹn
        }
    }

    private sealed record PracticeSetup(
        SeededMatch Match, HttpClient Admin, HttpClient Practicer, Guid SessionId, Guid RequestId, Guid[] UserIds);

    private async Task<PracticeSetup> SeedPracticeAsync(bool practicerIsHost)
    {
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var (practicerId, practicer) = await Factory.CreateUserClientAsync(Fixture);
        var (other, another) = (await _matches.UserAsync(), await _matches.UserAsync());
        var match = practicerIsHost
            ? await _matches.FinishedMatchAsync(practicerId, [other, another])
            : await _matches.FinishedMatchAsync(other, [practicerId, another]);
        await using (var db = Fixture.CreateContext())
        {
            Assert.Equal(!practicerIsHost, await db.MatchRewards.AnyAsync(r => r.UserId == practicerId && r.PlayerId != null));
        }

        var started = await practicer.PostAsJsonAsync("/api/practice/sessions", new { roomCode = match.Code });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var sessionId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessionId").GetGuid();
        return new PracticeSetup(match, admin, practicer, sessionId, Guid.NewGuid(), [adminId, practicerId, other, another]);
    }

    private async Task<(HttpResponseMessage Delete, HttpResponseMessage Submit)> RunPracticeRoundAsync(
        PracticeSetup setup, HttpClient admin, bool deleteFirst)
    {
        // Xóa trước: FOR SHARE trên lượt ôn dừng lệnh xóa ở bước cascade CUỐI, sau khi đã xóa Questions.
        // Nộp trước: FOR UPDATE dừng bên nộp ở FK tới lượt ôn, khi đang giữ Users nhưng chưa chạm Questions.
        await using var holder = await UserRowHolder.LockRowsAsync(
            Fixture, "PracticeSessions", deleteFirst ? "FOR SHARE" : "FOR UPDATE", setup.SessionId);
        return await RunOrderedAsync(
            holder,
            deleteFirst,
            () => DeleteRoomAsync(admin, setup.Match.Code, setup.RequestId),
            () => setup.Practicer.PostAsJsonAsync(
                $"/api/practice/sessions/{setup.SessionId}/answers",
                new { questionId = setup.Match.QuestionIds[0], selectedIndex = PracticeTestData.Correct }));
    }

    // ---- Chốt thưởng trận KHÁC có chung người chơi ----

    [RequiresDatabaseFact]
    public async Task DeleteVsSettlementOfAnotherRoomWithSharedPlayers()
    {
        using var deadlocks = new DeadlockCounter();
        for (var round = 0; round < CaseRounds; round++)
        {
            var deleteFirst = round % 2 == 0;
            var setup = await SeedSettlementAsync(adminPlays: round / 2 % 2 == 0); // admin có chơi trận kia và không chơi

            var (delete, settlement) = await RunSettlementRoundAsync(setup, setup.Admin, deleteFirst);

            deadlocks.AssertNone(round);
            Assert.Null(settlement);
            AssertStatus(round, deleteFirst, HttpStatusCode.NoContent, delete);
            await AssertDeletedWithOneActionAsync(setup.Deleted, setup.RequestId);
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
    public async Task DeleteVsSettlement_AdminRowOnlyLock_Deadlocks()
    {
        var host = Factory.WithAdminRepository(r => r.LockAffectedUsers = false);
        foreach (var deleteFirst in new[] { true, false })
        {
            using var deadlocks = new DeadlockCounter();
            var setup = await SeedSettlementAsync(adminPlays: true);

            var (delete, settlement) = await RunSettlementRoundAsync(setup, ClientFor(host, setup.Admin), deleteFirst);

            output.WriteLine($"Đối chứng M21 (chốt thưởng, {OrderName(deleteFirst)}): 40P01 = {deadlocks.Count}, xóa = {(int)delete.StatusCode}, chốt thưởng = {settlement?.GetType().Name ?? "thành công"}");
            Assert.Equal(1, deadlocks.Count);
            Assert.True(
                delete.StatusCode == HttpStatusCode.InternalServerError ^ settlement is not null,
                "đúng một bên bị hủy");
            await _matches.AssertInvariantsAsync(setup.UserIds);
        }
    }

    private sealed record SettlementSetup(
        SeededMatch Deleted, SeededMatch Settling, HttpClient Admin, Guid RequestId, Guid LastPlayerId, Guid[] UserIds);

    /// <summary>Hai người chơi chung ở cả hai phòng. Khi admin cũng chơi trận đang chốt, admin có Id lớn nhất.</summary>
    private async Task<SettlementSetup> SeedSettlementAsync(bool adminPlays)
    {
        var (low, middle, host) = (await _matches.UserAsync(Low), await _matches.UserAsync(Middle), await _matches.UserAsync());
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture, High);
        var deleted = await _matches.FinishedMatchAsync(host, [low, middle]);
        var settling = await _matches.FinalMatchAsync(host, adminPlays ? [low, middle, adminId] : [low, middle]);
        return new SettlementSetup(deleted, settling, admin, Guid.NewGuid(), adminPlays ? adminId : middle, [low, middle, host, adminId]);
    }

    private async Task<(HttpResponseMessage Delete, Exception? Settlement)> RunSettlementRoundAsync(
        SettlementSetup setup, HttpClient admin, bool deleteFirst)
    {
        // Xóa trước: giữ một câu hỏi để dừng lệnh xóa sau khi đã khóa Users nhưng TRƯỚC lần sửa MatchRewards thứ hai.
        // Chốt thưởng trước: FOR SHARE trên người có Id lớn nhất; chốt thưởng đã giữ các Id nhỏ hơn rồi mới dừng ở đó.
        await using var holder = deleteFirst
            ? await UserRowHolder.LockRowsAsync(Fixture, "Questions", "FOR UPDATE", setup.Deleted.QuestionIds[0])
            : await UserRowHolder.LockRowsAsync(Fixture, "Users", "FOR SHARE", setup.LastPlayerId);
        return await RunOrderedAsync(
            holder,
            deleteFirst,
            () => DeleteRoomAsync(admin, setup.Deleted.Code, setup.RequestId),
            () => Record.ExceptionAsync(() => _matches.SettleAsync(setup.Settling)));
    }

    // ---- Vào phòng chờ ----

    [RequiresDatabaseFact]
    public async Task DeleteVsJoinLobby()
    {
        using var deadlocks = new DeadlockCounter();
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        for (var round = 0; round < CaseRounds; round++)
        {
            var deleteFirst = round % 2 == 0;
            var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
            var (joinerId, joiner) = round / 2 % 2 == 0 ? (adminId, admin) : await Factory.CreateUserClientAsync(Fixture);
            var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
            var requestId = Guid.NewGuid();

            // Cả hai đều khóa phòng trước rồi mới chạm Users: bên thứ nhất dừng ở Users khi đang giữ phòng, bên thứ hai chờ phòng.
            HttpResponseMessage delete, join;
            await using (var holder = await UserRowHolder.LockAsync(Fixture, deleteFirst ? adminId : joinerId))
            {
                (delete, join) = await RunOrderedAsync(
                    holder,
                    deleteFirst,
                    () => DeleteRoomAsync(admin, room.Code, requestId),
                    () => joiner.PostAsJsonAsync($"/api/rooms/{room.Code}/players", new { displayName = "Người chơi" }));
            }

            deadlocks.AssertNone(round);
            AssertStatus(round, deleteFirst, HttpStatusCode.NoContent, delete);
            AssertStatus(round, deleteFirst, deleteFirst ? HttpStatusCode.NotFound : HttpStatusCode.Created, join);
            Assert.Null(await GetStatusAsync(room.Id));
            Assert.Single(await GetActionsAsync(requestId));
            await using (var db = Fixture.CreateContext())
            {
                Assert.False(await db.Players.AnyAsync(p => p.RoomId == room.Id));
            }

            await _matches.AssertInvariantsAsync(adminId, joinerId, hostId);
        }

        Report(deadlocks);
    }

    // ---- Chủ phòng xóa cùng phòng ----

    [RequiresDatabaseFact]
    public async Task DeleteVsHostDeletesSameRoom()
    {
        using var deadlocks = new DeadlockCounter();
        for (var round = 0; round < CaseRounds; round++)
        {
            var adminFirst = round % 2 == 0;
            var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
            var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
            Guid[] players = [await _matches.UserAsync(), await _matches.UserAsync()];
            var match = await _matches.FinishedMatchAsync(hostId, players);
            var requestId = Guid.NewGuid();

            // Giữ một câu hỏi: bên thứ nhất dừng giữa cascade khi đang giữ phòng, bên thứ hai chờ phòng.
            HttpResponseMessage adminDelete, hostDelete;
            await using (var holder = await UserRowHolder.LockRowsAsync(Fixture, "Questions", "FOR UPDATE", match.QuestionIds[0]))
            {
                (adminDelete, hostDelete) = await RunOrderedAsync(
                    holder,
                    adminFirst,
                    () => DeleteRoomAsync(admin, match.Code, requestId),
                    () => host.DeleteAsync($"/api/rooms/{match.Code}"));
            }

            deadlocks.AssertNone(round);
            AssertStatus(round, adminFirst, adminFirst ? HttpStatusCode.NoContent : HttpStatusCode.NotFound, adminDelete);
            AssertStatus(round, adminFirst, adminFirst ? HttpStatusCode.NotFound : HttpStatusCode.NoContent, hostDelete);
            if (!adminFirst)
            {
                Assert.Equal("room_not_found", CodeOf(await AssertProblemAsync(adminDelete, HttpStatusCode.NotFound)));
            }

            Assert.Null(await GetStatusAsync(match.RoomId));
            Assert.Equal(adminFirst ? 1 : 0, (await GetActionsAsync(requestId)).Count); // chỉ bên xóa được mới có nhật ký
            await _matches.AssertInvariantsAsync([adminId, hostId, .. players]);
        }

        Report(deadlocks);
    }

    // ---- Hỗ trợ ----

    /// <summary>
    /// Chạy bên thứ nhất tới khi nó bị holder chặn, rồi bên thứ hai tới khi cả hai đều bị chặn, rồi nhả. Trả kết quả theo thứ
    /// tự (lệnh xóa của admin, luồng kia), không phụ thuộc bên nào chạy trước.
    /// </summary>
    private static async Task<(HttpResponseMessage Delete, T Other)> RunOrderedAsync<T>(
        UserRowHolder holder, bool deleteFirst, Func<Task<HttpResponseMessage>> delete, Func<Task<T>> other)
    {
        Task<HttpResponseMessage> deleting;
        Task<T> otherRunning;
        if (deleteFirst)
        {
            deleting = Task.Run(delete);
            await holder.WaitUntilBlockingAsync(1, deleting);
            otherRunning = Task.Run(other);
        }
        else
        {
            otherRunning = Task.Run(other);
            await holder.WaitUntilBlockingAsync(1, otherRunning);
            deleting = Task.Run(delete);
        }

        await holder.WaitUntilBlockingAsync(2, deleting, otherRunning);
        await holder.ReleaseAsync();
        return (await deleting, await otherRunning);
    }

    private async Task AssertDeletedWithOneActionAsync(SeededMatch match, Guid requestId)
    {
        Assert.Null(await GetStatusAsync(match.RoomId));
        Assert.Equal(match.Code, Assert.Single(await GetActionsAsync(requestId)).TargetRoomCode);
    }

    private static string OrderName(bool deleteFirst) => deleteFirst ? "xóa trước" : "xóa sau";

    private static void AssertStatus(int round, bool deleteFirst, HttpStatusCode expected, HttpResponseMessage response) =>
        Assert.True(
            response.StatusCode == expected,
            $"Vòng {round + 1} ({OrderName(deleteFirst)}), {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}: cần {(int)expected}, nhận {(int)response.StatusCode}");

    private void Report(DeadlockCounter deadlocks)
    {
        output.WriteLine($"Số vòng = {CaseRounds} ({CaseRounds / 2} xóa trước, {CaseRounds / 2} xóa sau), số lần 40P01 = {deadlocks.Count}");
        Assert.Equal(0, deadlocks.Count);
    }
}
