using Microsoft.EntityFrameworkCore;
using QuizBattle.Application.Game;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Infrastructure.Persistence;
using QuizBattle.Infrastructure.Security;
using QuizBattle.Tests.TestHelpers;

namespace QuizBattle.Tests.Integration;

public sealed record SeededMatch(Guid RoomId, string Code, Guid HostId, Guid[] QuestionIds, Guid[] PlayerUserIds);

/// <summary>
/// Trận để test xóa phòng. Thưởng luôn đến từ chốt thưởng THẬT nên MatchRewards có PlayerId như dữ liệu thật; thiếu cột này
/// thì xóa phòng chỉ sửa mỗi dòng thưởng một lần, không chạm Users và test che mất deadlock.
/// </summary>
public sealed class MatchTestData(DatabaseFixture fixture)
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FinishAt = Start.AddSeconds(10 + Room.RESULT_DISPLAY_SECONDS + 1);

    /// <summary>Tạo user. idPrefix (8 ký tự hex) định trước thứ tự Id: Postgres so uuid theo byte, bằng thứ tự chuỗi hex.</summary>
    public async Task<Guid> UserAsync(string? idPrefix = null)
    {
        var hex = Guid.NewGuid().ToString("N");
        var id = Guid.Parse(idPrefix is null ? hex : idPrefix + hex[8..]);
        await using var db = fixture.CreateContext();
        db.Users.Add(new User { Id = id, Email = $"{id:N}@test.local", PasswordHash = "h", DisplayName = "Tester", CreatedAt = Start });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>Trận InProgress, mọi câu đã kết thúc và mọi người chơi đã trả lời: lần chuyển câu kế tiếp sẽ chốt thưởng.</summary>
    public async Task<SeededMatch> FinalMatchAsync(Guid hostId, Guid[] playerUserIds, int questions = 1)
    {
        var room = new Room
        {
            Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), HostUserId = hostId,
            Topic = "Chủ đề", Status = RoomStatus.InProgress, CreatedAt = Start, StartedAt = Start,
        };
        var seededQuestions = Enumerable.Range(0, questions).Select(i => new Question
        {
            Id = Guid.NewGuid(), RoomId = room.Id, OrderIndex = i, Text = $"Câu {i}", Options = ["A", "B", "C", "D"],
            CorrectIndex = PracticeTestData.Correct, ReviewStatus = QuestionReviewStatus.Approved,
            StartedAt = Start.AddMilliseconds(i), EndedAt = Start.AddSeconds(10),
        }).ToArray();
        await using var db = fixture.CreateContext();
        db.Rooms.Add(room);
        db.Questions.AddRange(seededQuestions);
        for (var i = 0; i < playerUserIds.Length; i++)
        {
            var player = new Player
            {
                Id = Guid.NewGuid(), RoomId = room.Id, UserId = playerUserIds[i], DisplayName = $"P{i}",
                SessionTokenHash = Guid.NewGuid().ToString("N"), Score = 900 - i * 100, JoinedAt = Start,
            };
            db.Players.Add(player);
            db.Answers.AddRange(seededQuestions.Select(q => new Answer
            {
                Id = Guid.NewGuid(), PlayerId = player.Id, QuestionId = q.Id, SelectedIndex = PracticeTestData.Correct,
                AnsweredAt = Start.AddSeconds(2), IsCorrect = true, PointsAwarded = player.Score,
            }));
        }

        await db.SaveChangesAsync();
        return new SeededMatch(room.Id, room.Code, hostId, seededQuestions.Select(q => q.Id).ToArray(), playerUserIds);
    }

    /// <summary>Chốt thưởng bằng GameService thật, như khi chủ phòng bấm chuyển câu sau câu cuối.</summary>
    public async Task SettleAsync(SeededMatch match)
    {
        await using var db = fixture.CreateContext();
        await new GameService(new GameRepository(db), new SessionTokenGenerator(), new FakeTimeProvider(FinishAt))
            .NextQuestionAsync(match.HostId, match.Code, CancellationToken.None);
    }

    /// <summary>Phòng Finished đã chốt thưởng thật; ôn tập được.</summary>
    public async Task<SeededMatch> FinishedMatchAsync(Guid hostId, Guid[] playerUserIds, int questions = 1)
    {
        var match = await FinalMatchAsync(hostId, playerUserIds, questions);
        await SettleAsync(match);

        await using var db = fixture.CreateContext();
        Assert.Equal(playerUserIds.Length, await db.MatchRewards.CountAsync(r =>
            r.RoomId == match.RoomId && r.PlayerId != null && r.Status == RewardStatus.Awarded && r.Xp > 0));
        return match;
    }

    /// <summary>Cả bất biến XP ba nguồn lẫn bất biến Xu (xem <see cref="XpInvariant"/>).</summary>
    public async Task AssertInvariantsAsync(params Guid[] userIds)
    {
        await using var db = fixture.CreateContext();
        await XpInvariant.AssertAsync(db, userIds.Distinct());
    }
}
