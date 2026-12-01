using Microsoft.EntityFrameworkCore;
using QuizBattle.Application.Admin;
using QuizBattle.Application.AiQuota;
using QuizBattle.Domain.AiQuota;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using QuizBattle.Tests.TestHelpers;

namespace QuizBattle.Tests.Integration;

/// <summary>
/// Thống kê trên Postgres thật. DB tạm dùng chung cả lần chạy nên mỗi test dùng một ngày riêng trong năm 2031 (không test nào
/// khác có dữ liệu ở đó), còn số liệu không theo ngày thì so chênh lệch trước/sau.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AdminStatsTests(DatabaseFixture fixture)
{
    private static readonly TimeSpan Microsecond = TimeSpan.FromMicroseconds(1); // độ chính xác của timestamptz

    [RequiresDatabaseFact]
    public async Task Stats_FinishedToday_UsesVietnamMidnightBoundaries()
    {
        // Ngày 10/03 giờ VN là từ 17:00 UTC ngày 09/03 đến trước 17:00 UTC ngày 10/03.
        var start = new DateTimeOffset(2031, 3, 9, 17, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(1);
        await SeedRoomsAsync(
            (RoomStatus.Finished, start - Microsecond), // ngày 09/03
            (RoomStatus.Finished, start),
            (RoomStatus.Finished, end - Microsecond),
            (RoomStatus.Finished, end)); // ngày 11/03

        Assert.Equal(1, (await GetStatsAsync(start - Microsecond)).FinishedMatchesToday);
        Assert.Equal(2, (await GetStatsAsync(start)).FinishedMatchesToday);
        Assert.Equal(2, (await GetStatsAsync(end - Microsecond)).FinishedMatchesToday);
        Assert.Equal(1, (await GetStatsAsync(end)).FinishedMatchesToday);
    }

    [RequiresDatabaseFact]
    public async Task Stats_Last7Days_IncludesTodayAndPreviousSix()
    {
        var today = new DateOnly(2031, 5, 20);
        var firstDayStart = VietnamDay.NextResetAt(today.AddDays(-7)).ToUniversalTime(); // 00:00 giờ VN ngày 14/05
        var tomorrowStart = VietnamDay.NextResetAt(today).ToUniversalTime();
        await SeedRoomsAsync(
        [
            .. Enumerable.Range(-8, 11).Select(offset => (RoomStatus.Finished, NoonOf(today.AddDays(offset)))), // 12/05 đến 22/05
            (RoomStatus.Finished, firstDayStart - Microsecond),
            (RoomStatus.Finished, firstDayStart),
            (RoomStatus.Finished, tomorrowStart),
        ]);

        var stats = await GetStatsAsync(NoonOf(today));

        Assert.Equal(7 + 1, stats.FinishedMatchesLast7Days); // 7 trận buổi trưa từ 14/05 đến 20/05, và trận đúng mốc đầu
        Assert.Equal(1, stats.FinishedMatchesToday);
    }

    [RequiresDatabaseFact]
    public async Task Stats_OnlyFinishedRoomsCountAsMatches()
    {
        var noon = NoonOf(new DateOnly(2031, 7, 15));
        await SeedRoomsAsync(Enum.GetValues<RoomStatus>().Select(status => (status, (DateTimeOffset?)noon)).ToArray());

        var stats = await GetStatsAsync(noon);

        Assert.Equal(1, stats.FinishedMatchesToday);
        Assert.Equal(1, stats.FinishedMatchesLast7Days);
    }

    [RequiresDatabaseFact]
    public async Task Stats_RoomsByStatus_AllFourPresent()
    {
        // Trạng thái có 0 phòng chỉ thử được khi bảng trống, nên xóa hết trong một transaction rồi rollback. An toàn vì mọi test
        // dùng DB nằm chung một collection, chạy lần lượt.
        await using var db = fixture.CreateContext();
        var before = await db.Rooms.CountAsync();
        await using (await db.Database.BeginTransactionAsync())
        {
            await db.Rooms.ExecuteDeleteAsync();
            Assert.Equal(new AdminRoomCounts(0, 0, 0, 0), (await GetStatsAsync(db, NoonOf(new DateOnly(2031, 8, 1)))).RoomsByStatus);

            AddRooms(db, (RoomStatus.Draft, null), (RoomStatus.Lobby, null), (RoomStatus.Lobby, null),
                (RoomStatus.Finished, null), (RoomStatus.Finished, null), (RoomStatus.Finished, null));
            await db.SaveChangesAsync();
            Assert.Equal(
                new AdminRoomCounts(Draft: 1, Lobby: 2, InProgress: 0, Finished: 3),
                (await GetStatsAsync(db, NoonOf(new DateOnly(2031, 8, 1)))).RoomsByStatus);
        }

        await using var check = fixture.CreateContext();
        Assert.Equal(before, await check.Rooms.CountAsync()); // đã rollback, không ảnh hưởng test khác
    }

    [RequiresDatabaseFact]
    public async Task Stats_UsersRoomsAiPractice_MatchSeededData()
    {
        var today = new DateOnly(2031, 9, 9);
        var now = NoonOf(today);
        var before = await GetStatsAsync(now);
        await SeedRoomsAsync((RoomStatus.Draft, null), (RoomStatus.Lobby, null), (RoomStatus.InProgress, null), (RoomStatus.InProgress, null));
        await using (var db = fixture.CreateContext())
        {
            User[] users = [NewUser(), NewUser()];
            db.Users.AddRange(users);
            db.AiUsages.AddRange(
                new AiUsage { Day = today, Scope = AiQuotaScopes.Global, Count = 7 },
                new AiUsage { Day = today, Scope = AiQuotaScopes.ForUser(users[0].Id), Count = 3 },
                new AiUsage { Day = today.AddDays(-1), Scope = AiQuotaScopes.Global, Count = 100 });
            db.PracticeXpDailies.AddRange(
                new PracticeXpDaily { UserId = users[0].Id, Day = today, Xp = 15 },
                new PracticeXpDaily { UserId = users[1].Id, Day = today, Xp = 20 },
                new PracticeXpDaily { UserId = users[0].Id, Day = today.AddDays(-1), Xp = 50 });
            await db.SaveChangesAsync();

            var after = await GetStatsAsync(now);

            Assert.Equal(before.TotalUsers + 1 + users.Length, after.TotalUsers); // thêm cả chủ phòng của 4 phòng trên
            Assert.Equal(
                new AdminRoomCounts(
                    before.RoomsByStatus.Draft + 1, before.RoomsByStatus.Lobby + 1,
                    before.RoomsByStatus.InProgress + 2, before.RoomsByStatus.Finished),
                after.RoomsByStatus);
            Assert.Equal(7, after.AiCallsToday); // chỉ "global" của hôm nay
            Assert.Equal(35, after.PracticeXpToday); // mọi người, chỉ hôm nay

            // Dọn dòng của user giả: bất biến bộ đếm ngày = tổng đáp án không áp dụng cho dữ liệu chèn tay này.
            await db.Users.Where(u => users.Select(x => x.Id).Contains(u.Id)).ExecuteDeleteAsync();
        }
    }

    [RequiresDatabaseFact]
    public async Task Stats_NoCountersForDay_ReturnsZero()
    {
        var stats = await GetStatsAsync(NoonOf(new DateOnly(2031, 11, 11)));

        Assert.Equal(0, stats.AiCallsToday);
        Assert.Equal(0, stats.PracticeXpToday);
        Assert.Equal(0, stats.FinishedMatchesToday);
        Assert.Equal(0, stats.FinishedMatchesLast7Days);
    }

    private static DateTimeOffset NoonOf(DateOnly vietnamDay) =>
        VietnamDay.NextResetAt(vietnamDay.AddDays(-1)).AddHours(12).ToUniversalTime();

    private async Task<AdminStatsDto> GetStatsAsync(DateTimeOffset now)
    {
        await using var db = fixture.CreateContext();
        return await GetStatsAsync(db, now);
    }

    private static Task<AdminStatsDto> GetStatsAsync(AppDbContext db, DateTimeOffset now) =>
        new AdminService(new AdminRepository(db), new FakeTimeProvider(now)).GetStatsAsync(CancellationToken.None);

    private async Task SeedRoomsAsync(params (RoomStatus Status, DateTimeOffset? EndedAt)[] rooms)
    {
        await using var db = fixture.CreateContext();
        AddRooms(db, rooms);
        await db.SaveChangesAsync();
    }

    private static void AddRooms(AppDbContext db, params (RoomStatus Status, DateTimeOffset? EndedAt)[] rooms)
    {
        var host = NewUser();
        db.Users.Add(host);
        db.Rooms.AddRange(rooms.Select(r => new Room
        {
            Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), HostUserId = host.Id,
            Topic = "Chủ đề", Status = r.Status, CreatedAt = host.CreatedAt, EndedAt = r.EndedAt,
        }));
    }

    private static User NewUser()
    {
        var id = Guid.NewGuid();
        return new User
        {
            Id = id, Email = $"{id:N}@test.local", PasswordHash = "h", DisplayName = "Tester",
            CreatedAt = new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero),
        };
    }
}
