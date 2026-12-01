using System.Net;
using Microsoft.EntityFrameworkCore;
using QuizBattle.Application.Admin;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using QuizBattle.Tests.Integration.Http;
using Xunit.Abstractions;

namespace QuizBattle.Tests.Integration;

/// <summary>Xóa phòng trên Postgres thật: giữ bất biến XP/Xu, nhật ký cùng transaction, và kiểm lại sau khi chờ khóa (M15, M16).</summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminRoomDeletionTests(DatabaseFixture fixture, ITestOutputHelper output) : AdminRoomTestBase(fixture)
{
    private const int Rounds = ConcurrencyTestSupport.Rounds;

    /// <summary>Ba cách admin mất quyền, mỗi cách chỉ đổi ĐÚNG MỘT cột để mỗi điều kiện kiểm lại đều bị thử riêng.</summary>
    private static readonly (string Name, string Sql)[] Revocations =
    [
        ("thu quyền", "UPDATE \"Users\" SET \"Role\" = 'user' WHERE \"Id\" = @id"),
        ("chỉ đặt LockedAt", "UPDATE \"Users\" SET \"LockedAt\" = now() WHERE \"Id\" = @id"),
        ("chỉ đổi TokenVersion", "UPDATE \"Users\" SET \"TokenVersion\" = \"TokenVersion\" + 1 WHERE \"Id\" = @id"),
    ];

    private readonly MatchTestData _matches = new(fixture);
    private readonly PracticeTestData _practice = new(fixture);

    [RequiresDatabaseFact]
    public async Task DeleteFinishedRoom_WithRewardsAndPractice_KeepsInvariants()
    {
        var host = await _matches.UserAsync();
        Guid[] players = [await _matches.UserAsync(), await _matches.UserAsync()];
        var match = await _matches.FinishedMatchAsync(host, players, questions: 2);
        var sessionId = await PracticeAsync(players[0], match);
        var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
        Guid[] everyone = [host, adminId, .. players];
        var before = await SnapshotAsync(everyone);
        Assert.True(before is { Rewards: 2, Sessions: 1, Answers: 1 } && before.CoinRows > 0, $"thiếu dữ liệu mẫu: {before}");
        Assert.Equal(5, before.PracticeXp);
        await _matches.AssertInvariantsAsync(everyone);
        var requestId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteRoomAsync(admin, match.Code, requestId)).StatusCode);

        Assert.Equal(before, await SnapshotAsync(everyone)); // đủ dòng, đủ XP/Xu, số dư không đổi
        await _matches.AssertInvariantsAsync(everyone);
        await using var db = Fixture.CreateContext();
        Assert.False(await db.Questions.AnyAsync(q => q.RoomId == match.RoomId));
        Assert.False(await db.Players.AnyAsync(p => p.RoomId == match.RoomId));
        Assert.All(await db.MatchRewards.AsNoTracking().Where(r => players.Contains(r.UserId)).ToListAsync(), r =>
        {
            Assert.Null(r.RoomId);
            Assert.Null(r.PlayerId);
            Assert.Equal(match.Code, r.RoomCode);
        });
        Assert.All(await db.CoinTransactions.AsNoTracking().Where(c => players.Contains(c.UserId)).ToListAsync(), c => Assert.Null(c.RoomId));
        Assert.Null((await db.PracticeSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId)).RoomId);
        Assert.Null((await db.PracticeAnswers.AsNoTracking().SingleAsync(a => a.SessionId == sessionId)).QuestionId);
        Assert.Equal(match.Code, Assert.Single(await GetActionsAsync(requestId)).TargetRoomCode);
    }

    [RequiresDatabaseFact]
    public async Task DeleteRoom_BecomesInProgressWhileWaiting_Returns409()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
        var requestId = Guid.NewGuid();

        await using var holder = await UserRowHolder.LockRowsAsync(Fixture, "Rooms", "FOR UPDATE", room.Id);
        var request = DeleteRoomAsync(admin, room.Code, requestId);
        await holder.WaitUntilBlockingAsync(1, request);
        await holder.ExecuteAsync("UPDATE \"Rooms\" SET \"Status\" = 'InProgress' WHERE \"Id\" = @id", room.Id);
        await holder.ReleaseAsync();

        Assert.Equal("room_live", CodeOf(await AssertProblemAsync(await request, HttpStatusCode.Conflict)));
        Assert.Equal(RoomStatus.InProgress, await GetStatusAsync(room.Id));
        Assert.Empty(await GetActionsAsync(requestId));
    }

    /// <summary>Danh sách tài khoản cần khóa phải đọc SAU khi khóa phòng: lượt ôn vừa commit trong lúc chờ phòng cũng phải có (M24).</summary>
    [RequiresDatabaseFact]
    public async Task DeleteRoom_SessionCreatedWhileWaitingForRoom_AlsoLocksThatUser()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (_, admin) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Finished);

        // Như lúc bắt đầu lượt ôn: chưa commit, giữ KEY SHARE trên phòng nên lệnh xóa phải chờ.
        await using var starting = await UserRowHolder.LockRowsAsync(Fixture, "Rooms", "FOR KEY SHARE", room.Id);
        await starting.ExecuteAsync("""
            INSERT INTO "PracticeSessions" ("Id", "UserId", "RoomId", "RoomCode", "RoomTopic", "QuestionIds", "StartedAt")
            SELECT gen_random_uuid(), @id, "Id", "Code", "Topic", '{}', now() FROM "Rooms" WHERE "HostUserId" = @id
            """, hostId);

        // NO KEY UPDATE chặn FOR SHARE của lệnh xóa nhưng không xung đột với KEY SHARE mà INSERT ở trên đang giữ.
        await using var practicer = await UserRowHolder.LockRowsAsync(Fixture, "Users", "FOR NO KEY UPDATE", hostId);
        var request = DeleteRoomAsync(admin, room.Code);
        await starting.WaitUntilBlockingAsync(1, request);
        await starting.ReleaseAsync();

        await practicer.WaitUntilBlockingAsync(1, request); // danh sách đọc sớm thì lệnh xóa không chờ ở đây mà chạy xong luôn
        await practicer.ReleaseAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await request).StatusCode);
    }

    [RequiresDatabaseFact]
    public async Task DeleteRoom_FailsBeforeCommit_KeepsRoomAndNoAction()
    {
        var (hostId, _) = await Factory.CreateUserClientAsync(Fixture);
        var (adminId, _) = await Factory.CreateAdminClientAsync(Fixture);
        var room = await SeedRoomAsync(hostId, RoomStatus.Finished);
        var requestId = Guid.NewGuid();
        var (wroteAction, deletedRoom) = (false, false);

        await using var db = Fixture.CreateContext();
        var repository = new AdminRepository(db)
        {
            BeforeCommit = async () =>
            {
                // Chứng minh lỗi xảy ra SAU khi đã xóa và đã ghi: trong transaction này thấy được cả hai.
                wroteAction = await db.AdminActions.AnyAsync(a => a.RequestId == requestId);
                deletedRoom = !await db.Rooms.AnyAsync(r => r.Id == room.Id);
                throw new TimeoutException("giả lập lỗi trước commit");
            },
        };
        await Assert.ThrowsAsync<TimeoutException>(() => new AdminService(repository, TimeProvider.System)
            .DeleteRoomAsync(new AdminActor(adminId, 0), room.Code, requestId, CancellationToken.None));

        Assert.Equal(RoomStatus.Finished, await GetStatusAsync(room.Id));
        Assert.Empty(await GetActionsAsync(requestId));
        await using var check = Fixture.CreateContext();
        Assert.True(await check.Questions.AnyAsync(q => q.Id == room.QuestionId));
        Assert.True(wroteAction && deletedRoom, $"lỗi phải xảy ra sau khi ghi: nhật ký = {wroteAction}, đã xóa = {deletedRoom}");
    }

    [RequiresDatabaseFact]
    public async Task DeleteRoom_AdminRevokedWhileWaiting_Returns403AdminRevoked()
    {
        using var deadlocks = new DeadlockCounter();
        var (hostId, host) = await Factory.CreateUserClientAsync(Fixture);
        var rounds = 0;

        foreach (var (name, sql) in Revocations)
        {
            foreach (var waitOnRoom in new[] { true, false })
            {
                for (var round = 0; round < Rounds; round++, rounds++)
                {
                    var (adminId, admin) = await Factory.CreateAdminClientAsync(Fixture);
                    var room = await SeedRoomAsync(hostId, RoomStatus.Lobby);
                    var requestId = Guid.NewGuid();
                    await using var listener = round == 0 ? await HubTestClient.ConnectAsync(Factory, TokenOf(host)) : null;
                    if (listener is not null)
                    {
                        await listener.JoinAsync(room.Code);
                    }

                    // Thay đổi quyền nằm trong transaction đang giữ khóa, nên lúc xác thực request vẫn thấy quyền cũ.
                    await using var holder = waitOnRoom
                        ? await UserRowHolder.LockRowsAsync(Fixture, "Rooms", "FOR UPDATE", room.Id)
                        : await UserRowHolder.LockAsync(Fixture, adminId);
                    var request = DeleteRoomAsync(admin, room.Code, requestId);
                    await holder.WaitUntilBlockingAsync(1, request);
                    await holder.ExecuteAsync(sql, adminId);
                    await holder.ReleaseAsync();
                    var response = await request;

                    deadlocks.AssertNone(rounds);
                    Assert.True(
                        response.StatusCode == HttpStatusCode.Forbidden,
                        $"'{name}', chờ {(waitOnRoom ? "phòng" : "dòng admin")}: cần 403, nhận {(int)response.StatusCode}");
                    Assert.Equal("admin_revoked", CodeOf(await AssertProblemAsync(response, HttpStatusCode.Forbidden)));
                    Assert.Equal(RoomStatus.Lobby, await GetStatusAsync(room.Id));
                    Assert.Empty(await GetActionsAsync(requestId));
                    if (listener is not null)
                    {
                        await AssertNoErrorSentAsync(Factory, room.Code, listener);
                    }
                }
            }
        }

        output.WriteLine($"Số vòng = {rounds}, số lần 40P01 = {deadlocks.Count}");
    }

    // ---- Hỗ trợ ----

    private async Task<Guid> PracticeAsync(Guid userId, SeededMatch match)
    {
        await using var db = Fixture.CreateContext();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        var session = await PracticeTestData.Service(db, PracticeTestData.Noon)
            .StartSessionAsync(userId, new(match.Code), CancellationToken.None);
        await _practice.AnswerCurrentAsync(user, session.Session.SessionId, PracticeTestData.Correct);
        return session.Session.SessionId;
    }

    private sealed record LedgerSnapshot(
        int Rewards, int MatchXp, int CoinRows, int Coins, int Sessions, int Answers, int PracticeXp, int TotalXp, int CoinBalance);

    private async Task<LedgerSnapshot> SnapshotAsync(Guid[] userIds)
    {
        await using var db = Fixture.CreateContext();
        var rewards = db.MatchRewards.Where(r => userIds.Contains(r.UserId));
        var coins = db.CoinTransactions.Where(c => userIds.Contains(c.UserId));
        var answers = db.PracticeAnswers.Where(a => userIds.Contains(a.UserId));
        var users = db.Users.Where(u => userIds.Contains(u.Id));
        return new LedgerSnapshot(
            await rewards.CountAsync(), await rewards.SumAsync(r => r.Xp),
            await coins.CountAsync(), await coins.SumAsync(c => c.Amount),
            await db.PracticeSessions.CountAsync(s => userIds.Contains(s.UserId)),
            await answers.CountAsync(), await answers.SumAsync(a => a.XpAwarded),
            await users.SumAsync(u => u.TotalXp), await users.SumAsync(u => u.CoinBalance));
    }
}
