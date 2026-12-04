using QuizBattle.Application.Common;
using QuizBattle.Application.Game;
using QuizBattle.Domain.Entities;
using QuizBattle.Domain.Enums;
using QuizBattle.Tests.TestHelpers;

namespace QuizBattle.Tests.Game;

public sealed class GameServiceTests
{
    private static readonly Guid HostUserId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OpenRoom_NoApprovedQuestions_Conflict()
    {
        var room = NewRoom(RoomStatus.Draft);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, QuestionReviewStatus.Pending));
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() => service.OpenRoomAsync(HostUserId, room.Code, CancellationToken.None));
    }

    [Fact]
    public async Task JoinRoom_NotLobby_Conflict()
    {
        var room = NewRoom(RoomStatus.Draft);
        var repository = new FakeGameRepository { Room = room };
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreatePlayerAsync(room.Code, null, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None));
    }

    [Fact]
    public async Task JoinRoom_RoomFull_Conflict()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        for (var i = 0; i < Room.MAX_PLAYERS; i++)
        {
            repository.Players.Add(NewPlayer(room.Id, $"Player{i}", $"hash{i}"));
        }

        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreatePlayerAsync(room.Code, null, new CreatePlayerRequest { DisplayName = "Người mới" }, CancellationToken.None));
    }

    [Fact]
    public async Task JoinRoom_DuplicateName_Conflict()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        repository.Players.Add(NewPlayer(room.Id, "Alice"));
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreatePlayerAsync(room.Code, null, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None));
    }

    [Fact]
    public async Task JoinRoom_DuplicateNameDifferentCase_Conflict()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        repository.Players.Add(NewPlayer(room.Id, "An"));
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreatePlayerAsync(room.Code, null, new CreatePlayerRequest { DisplayName = "an" }, CancellationToken.None));
    }

    [Fact]
    public async Task JoinRoom_SameNameInAnotherRoom_Succeeds()
    {
        var otherRoom = NewRoom(RoomStatus.Lobby);
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        repository.Players.Add(NewPlayer(otherRoom.Id, "An"));
        var service = CreateService(repository);

        var response = await service.CreatePlayerAsync(room.Code, null, new CreatePlayerRequest { DisplayName = "an" }, CancellationToken.None);

        Assert.Equal(room.Code, response.RoomCode);
    }

    [Fact]
    public async Task JoinAsPlayer_Reconnect_KeepsScore()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var player = NewPlayer(room.Id, "Alice", SessionTokenHasher.Hash("real-token"), score: 750);
        var repository = new FakeGameRepository { Room = room };
        repository.Players.Add(player);
        var service = CreateService(repository);

        var (state, _, _) = await service.JoinAsPlayerAsync(room.Code, "real-token", CancellationToken.None);

        Assert.Equal(750, state.Players.Single(p => p.PlayerId == player.Id).Score);
        Assert.Single(repository.Players); // vào lại không tạo thêm Player mới
        Assert.Equal(Now, state.ServerTime);
    }

    [Fact]
    public async Task StartGame_NotHost_Rejected()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0));
        var service = CreateService(repository);

        await Assert.ThrowsAsync<UnauthorizedException>(() =>
            service.StartGameAsync(Guid.NewGuid(), room.Code, CancellationToken.None));
    }

    [Fact]
    public async Task NextQuestion_BeforeEnd_Rejected()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now));
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None));
    }

    [Fact]
    public async Task NextQuestion_LastQuestion_FinishesGame()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(20)));
        var service = CreateService(repository);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Null(outcome.NextQuestion);
        Assert.NotNull(outcome.GameEnded);
        Assert.Equal(RoomStatus.Finished, room.Status);
    }

    [Fact]
    public async Task NextQuestion_AfterFinished_Conflict()
    {
        var room = NewRoom(RoomStatus.Finished);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(20)));
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None));
    }

    [Fact]
    public async Task SubmitAnswer_AfterDeadline_Rejected()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var player = NewPlayer(room.Id, "Alice");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(player);
        var service = CreateService(repository, Now.AddSeconds(21));

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.SubmitAnswerAsync(player.Id, "hash", question.Id, 0, CancellationToken.None));

        Assert.Equal(0, player.Score);
    }

    [Fact]
    public async Task SubmitAnswer_Twice_Rejected()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var player = NewPlayer(room.Id, "Alice");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(player);
        var service = CreateService(repository, Now.AddSeconds(2));

        await service.SubmitAnswerAsync(player.Id, "hash", question.Id, 0, CancellationToken.None);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.SubmitAnswerAsync(player.Id, "hash", question.Id, 0, CancellationToken.None));
    }

    [Fact]
    public async Task SubmitAnswer_WrongQuestion_Rejected()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now); // câu đang chạy thật
        var player = NewPlayer(room.Id, "Alice");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(player);
        var service = CreateService(repository, Now.AddSeconds(2));

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.SubmitAnswerAsync(player.Id, "hash", Guid.NewGuid(), 0, CancellationToken.None));
    }

    [Fact]
    public async Task SubmitAnswer_AfterQuestionEnded_RejectedAndNoScoreChange()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(5)); // host đã EndQuestion
        var player = NewPlayer(room.Id, "Alice");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(player);
        var service = CreateService(repository, Now.AddSeconds(2));

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.SubmitAnswerAsync(player.Id, "hash", question.Id, 0, CancellationToken.None));

        Assert.Equal(0, player.Score);
    }

    [Fact]
    public async Task HostEndQuestion_BeforeDeadline_Allowed()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(NewPlayer(room.Id, "Alice")); // chưa ai trả lời, chưa hết giờ
        var service = CreateService(repository, Now.AddSeconds(2));

        var (ended, _) = await service.EndQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(Now.AddSeconds(2), question.EndedAt);
        Assert.Equal(Now.AddSeconds(2 + Room.RESULT_DISPLAY_SECONDS), ended.NextQuestionAt);
    }

    [Fact]
    public async Task TryAutoEndQuestion_PastDeadline_EndsQuestion()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(NewPlayer(room.Id, "Alice"));
        var service = CreateService(repository, Now.AddSeconds(20));

        var result = await service.TryAutoEndQuestionAsync(room.Id, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(Now.AddSeconds(20), question.EndedAt);
    }

    [Fact]
    public async Task TryAutoEndQuestion_AlreadyEnded_ReturnsNullNoChange()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var endedAt = Now.AddSeconds(5); // chủ phòng đã kết thúc trước
        var question = NewQuestion(room.Id, 0, startedAt: Now, endedAt: endedAt);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        var service = CreateService(repository, Now.AddSeconds(30));

        var result = await service.TryAutoEndQuestionAsync(room.Id, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(endedAt, question.EndedAt);
    }

    [Fact]
    public async Task TryAutoAdvance_BeforeDisplayTime_ReturnsNull()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(10)));
        repository.Questions.Add(NewQuestion(room.Id, 1));
        var service = CreateService(repository, Now.AddSeconds(10 + Room.RESULT_DISPLAY_SECONDS - 1));

        Assert.Null(await service.TryAutoAdvanceAsync(room.Id, CancellationToken.None));
        Assert.Null(repository.Questions[1].StartedAt);
    }

    [Fact]
    public async Task TryAutoAdvance_LastQuestion_FinishesGame()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(10)));
        var service = CreateService(repository, Now.AddSeconds(10 + Room.RESULT_DISPLAY_SECONDS));

        var outcome = await service.TryAutoAdvanceAsync(room.Id, CancellationToken.None);

        Assert.NotNull(outcome?.GameEnded);
        Assert.Equal(RoomStatus.Finished, room.Status);
    }

    [Fact]
    public async Task SubmitAnswer_LastPlayer_EndsQuestionImmediately()
    {
        var room = NewRoom(RoomStatus.InProgress, timeLimitSeconds: 20);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var alice = NewPlayer(room.Id, "Alice");
        var bob = NewPlayer(room.Id, "Bob");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.AddRange([alice, bob]);
        var service = CreateService(repository, Now.AddSeconds(2));

        await service.SubmitAnswerAsync(alice.Id, "hash", question.Id, 0, CancellationToken.None);
        Assert.Null(await service.TryAutoEndQuestionAsync(room.Id, CancellationToken.None)); // còn Bob chưa trả lời

        var (_, progress, roomId) = await service.SubmitAnswerAsync(bob.Id, "hash", question.Id, 1, CancellationToken.None);
        var result = await service.TryAutoEndQuestionAsync(roomId, CancellationToken.None);

        Assert.Equal(progress.TotalPlayers, progress.AnsweredCount);
        Assert.NotNull(result);
        Assert.Equal(Now.AddSeconds(2), question.EndedAt);
    }

    // ---- Lớp học: ai đã trả lời / ai trả lời đúng / thứ tự chỗ ngồi ----

    [Theory]
    [InlineData(RoomStatus.Lobby)]
    [InlineData(RoomStatus.InProgress)]
    [InlineData(RoomStatus.Finished)]
    public async Task RoomState_ForPlayer_NeverContainsAnsweredPlayerIds(RoomStatus status)
    {
        var room = NewRoom(status);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var alice = NewPlayer(room.Id, "Alice", SessionTokenHasher.Hash("alice-token"));
        var bob = NewPlayer(room.Id, "Bob");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.AddRange([alice, bob]);
        repository.Answers.Add(NewAnswer(bob, question, isCorrect: true));
        var service = CreateService(repository);

        var (state, _, _) = await service.JoinAsPlayerAsync(room.Code, "alice-token", CancellationToken.None);

        Assert.Null(state.AnsweredPlayerIds); // chủ phòng mới được biết ai đã giơ tay
    }

    [Fact]
    public async Task EndQuestion_CorrectWrongAndNoAnswer_OnlyCorrectPlayersListed()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now); // CorrectIndex = 0
        var (alice, bob, carol) = (NewPlayer(room.Id, "Alice"), NewPlayer(room.Id, "Bob"), NewPlayer(room.Id, "Carol"));
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.AddRange([alice, bob, carol]);
        var service = CreateService(repository, Now.AddSeconds(3));
        await service.SubmitAnswerAsync(alice.Id, "hash", question.Id, 0, CancellationToken.None); // đúng
        await service.SubmitAnswerAsync(bob.Id, "hash", question.Id, 2, CancellationToken.None);   // sai; Carol không trả lời

        var (ended, _) = await service.EndQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal([alice.Id], ended.CorrectPlayerIds);
    }

    [Fact]
    public async Task EndQuestion_CorrectPlayerLeftRoom_StillListed()
    {
        // LeaveRoom/rớt mạng chỉ phát PlayerLeft (GameHub), không xóa Player: người đó vẫn nằm trong trận và vẫn nhận ✓.
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var (alice, bob) = (NewPlayer(room.Id, "Alice"), NewPlayer(room.Id, "Bob"));
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.AddRange([alice, bob]);
        var service = CreateService(repository, Now.AddSeconds(3));
        await service.SubmitAnswerAsync(alice.Id, "hash", question.Id, 0, CancellationToken.None);

        var (ended, _) = await service.EndQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Contains(alice.Id, ended.CorrectPlayerIds);
        Assert.Contains(alice, repository.Players);
    }

    [Fact]
    public async Task EndQuestion_CorrectAnswersOfPreviousQuestion_NotListed()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var previous = NewQuestion(room.Id, 0, startedAt: Now.AddSeconds(-60), endedAt: Now.AddSeconds(-30));
        var current = NewQuestion(room.Id, 1, startedAt: Now);
        var (alice, bob) = (NewPlayer(room.Id, "Alice"), NewPlayer(room.Id, "Bob"));
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.AddRange([previous, current]);
        repository.Players.AddRange([alice, bob]);
        repository.Answers.Add(NewAnswer(alice, previous, isCorrect: true)); // đúng ở câu trước
        var service = CreateService(repository, Now.AddSeconds(3));
        await service.SubmitAnswerAsync(bob.Id, "hash", current.Id, 0, CancellationToken.None);

        var (ended, _) = await service.EndQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal([bob.Id], ended.CorrectPlayerIds);
    }

    [Fact]
    public async Task RoomState_ForHostMidQuestion_ListsPlayersWhoAnswered()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var (alice, bob) = (NewPlayer(room.Id, "Alice"), NewPlayer(room.Id, "Bob"));
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.AddRange([alice, bob]);
        var service = CreateService(repository, Now.AddSeconds(3));
        await service.SubmitAnswerAsync(alice.Id, "hash", question.Id, 1, CancellationToken.None); // đáp án sai vẫn tính là đã trả lời

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None); // chủ phòng kết nối lại giữa câu

        Assert.Equal([alice.Id], state.AnsweredPlayerIds);
    }

    [Fact]
    public async Task RoomState_ForHostAfterQuestionEnded_AnsweredPlayerIdsIsNull()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var alice = NewPlayer(room.Id, "Alice");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(alice);
        var service = CreateService(repository, Now.AddSeconds(3));
        await service.SubmitAnswerAsync(alice.Id, "hash", question.Id, 0, CancellationToken.None);
        await service.EndQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Null(state.AnsweredPlayerIds); // đã chốt: vào lại đúng 6 giây kết quả không có tay giơ / ✓✗
    }

    [Fact]
    public async Task SubmitAnswer_Sequential_ProgressListGrowsAndIncludesSubmitter()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var (alice, bob, carol) = (NewPlayer(room.Id, "Alice"), NewPlayer(room.Id, "Bob"), NewPlayer(room.Id, "Carol"));
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.AddRange([alice, bob, carol]);
        var service = CreateService(repository, Now.AddSeconds(3));

        var (_, first, _) = await service.SubmitAnswerAsync(alice.Id, "hash", question.Id, 0, CancellationToken.None);
        var (_, second, _) = await service.SubmitAnswerAsync(bob.Id, "hash", question.Id, 3, CancellationToken.None);

        Assert.Equal([alice.Id], first.AnsweredPlayerIds);
        Assert.Equal(1, first.AnsweredCount);
        Assert.Equal([alice.Id, bob.Id], second.AnsweredPlayerIds);
        Assert.Equal(2, second.AnsweredCount);
        Assert.Equal(3, second.TotalPlayers);
    }

    [Fact]
    public async Task RoomState_PlayersInScrambledOrder_AreSortedByJoinedAtThenId()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var first = NewPlayer(room.Id, "First", SessionTokenHasher.Hash("first-token"));
        var tieLowId = NewPlayer(room.Id, "TieLow");
        var tieHighId = NewPlayer(room.Id, "TieHigh");
        var last = NewPlayer(room.Id, "Last");
        first.JoinedAt = Now;
        (tieLowId.JoinedAt, tieHighId.JoinedAt) = (Now.AddSeconds(1), Now.AddSeconds(1)); // cùng thời điểm: phân định bằng Id
        (tieLowId.Id, tieHighId.Id) = (new Guid("00000000-0000-0000-0000-000000000001"), new Guid("00000000-0000-0000-0000-000000000002"));
        last.JoinedAt = Now.AddSeconds(2);
        last.Score = 900; // điểm cao nhất nhưng vẫn ngồi cuối: chỗ ngồi không phụ thuộc điểm
        var repository = new FakeGameRepository { Room = room };
        repository.Players.AddRange([last, tieHighId, first, tieLowId]); // thứ tự nạp lộn xộn
        var service = CreateService(repository);
        string[] expected = ["First", "TieLow", "TieHigh", "Last"];

        var hostState = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);
        var (playerState, _, _) = await service.JoinAsPlayerAsync(room.Code, "first-token", CancellationToken.None);
        first.Score = 5000; // điểm đổi giữa chừng không làm đổi chỗ
        var afterScoreChange = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(expected, hostState.Players.Select(p => p.DisplayName));
        Assert.Equal(expected, playerState.Players.Select(p => p.DisplayName));
        Assert.Equal(expected, afterScoreChange.Players.Select(p => p.DisplayName));
    }

    // ---- Gắn tài khoản khi vào phòng (US2) ----

    [Fact]
    public async Task CreatePlayer_LoggedInUser_SetsUserId()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var user = NewUser("Alice");
        repository.Users.Add(user);
        var service = CreateService(repository);

        await service.CreatePlayerAsync(room.Code, user.Id, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None);

        Assert.Equal(user.Id, Assert.Single(repository.Players).UserId);
    }

    [Fact]
    public async Task CreatePlayer_GuestWithoutToken_UserIdNull()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var service = CreateService(repository);

        await service.CreatePlayerAsync(room.Code, null, new CreatePlayerRequest { DisplayName = "Khách" }, CancellationToken.None);

        Assert.Null(Assert.Single(repository.Players).UserId);
    }

    [Fact]
    public async Task CreatePlayer_SameAccountAgain_ReusesPlayerAndRotatesToken()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var user = NewUser("Alice");
        repository.Users.Add(user);
        var service = new GameService(repository, new SequenceTokenGenerator("t1", "t2"), new FakeTimeProvider(Now));
        var request = new CreatePlayerRequest { DisplayName = "Alice" };

        var first = await service.CreatePlayerAsync(room.Code, user.Id, request, CancellationToken.None);
        var second = await service.CreatePlayerAsync(room.Code, user.Id, request, CancellationToken.None);

        var player = Assert.Single(repository.Players);
        Assert.Equal(first.PlayerId, second.PlayerId);
        Assert.Equal(SessionTokenHasher.Hash("t2"), player.SessionTokenHash);
        Assert.Null(await repository.FindPlayerByTokenHashAsync(SessionTokenHasher.Hash("t1"), CancellationToken.None)); // token cũ vô hiệu
    }

    [Fact]
    public async Task CreatePlayer_RejoinWithDifferentName_KeepsOriginalName()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var user = NewUser("Alice");
        repository.Users.Add(user);
        repository.Players.Add(NewPlayer(room.Id, "Bob", tokenHash: "bob-hash"));
        var service = CreateService(repository);
        await service.CreatePlayerAsync(room.Code, user.Id, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None);

        // Tên gửi lên khi vào lại bị bỏ qua - kể cả khi trùng tên người khác (không đụng index tên, không 409).
        await service.CreatePlayerAsync(room.Code, user.Id, new CreatePlayerRequest { DisplayName = "Bob" }, CancellationToken.None);

        Assert.Equal(2, repository.Players.Count);
        Assert.Equal("Alice", repository.Players.Single(p => p.UserId == user.Id).DisplayName);
    }

    [Fact]
    public async Task CreatePlayer_RejoinDuringInProgress_Allowed()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        var user = NewUser("Alice");
        repository.Users.Add(user);
        var existing = NewPlayer(room.Id, "Alice", tokenHash: "old");
        existing.UserId = user.Id;
        repository.Players.Add(existing);
        var service = CreateService(repository);

        var response = await service.CreatePlayerAsync(room.Code, user.Id, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None);

        Assert.Equal(existing.Id, response.PlayerId);
        Assert.NotEqual("old", existing.SessionTokenHash);
    }

    [Fact]
    public async Task CreatePlayer_NewAccountDuringInProgress_Conflict()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        var user = NewUser("Alice");
        repository.Users.Add(user);
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreatePlayerAsync(room.Code, user.Id, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None));
    }

    [Fact]
    public async Task CreatePlayer_RejoinWhenFinished_Conflict()
    {
        var room = NewRoom(RoomStatus.Finished);
        var repository = new FakeGameRepository { Room = room };
        var user = NewUser("Alice");
        repository.Users.Add(user);
        var existing = NewPlayer(room.Id, "Alice");
        existing.UserId = user.Id;
        repository.Players.Add(existing);
        var service = CreateService(repository);

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreatePlayerAsync(room.Code, user.Id, new CreatePlayerRequest { DisplayName = "Alice" }, CancellationToken.None));
    }

    [Fact]
    public async Task CreatePlayer_UserNoLongerExists_ThrowsTokenInvalid()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var service = CreateService(new FakeGameRepository { Room = room });

        var ex = await Assert.ThrowsAsync<UnauthorizedException>(() =>
            service.CreatePlayerAsync(room.Code, Guid.NewGuid(), new CreatePlayerRequest { DisplayName = "Ma" }, CancellationToken.None));

        Assert.Equal("token_invalid", ex.Code);
    }

    // ---- Đổi thiết bị (FR-020) ----

    [Fact]
    public async Task SubmitAnswer_StaleSessionHash_ThrowsSessionReplaced()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var player = NewPlayer(room.Id, "Alice", tokenHash: "new-hash"); // thiết bị mới đã xoay token
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(player);
        var service = CreateService(repository, Now.AddSeconds(2));

        await Assert.ThrowsAsync<SessionReplacedException>(() =>
            service.SubmitAnswerAsync(player.Id, "old-hash", question.Id, 0, CancellationToken.None));

        Assert.Empty(repository.Answers);
        Assert.Equal(0, player.Score);
    }

    [Fact]
    public async Task SubmitAnswer_CurrentSessionHash_Works()
    {
        var room = NewRoom(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        var player = NewPlayer(room.Id, "Alice", tokenHash: "current-hash");
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(question);
        repository.Players.Add(player);
        var service = CreateService(repository, Now.AddSeconds(2));

        var (ack, _, _) = await service.SubmitAnswerAsync(player.Id, "current-hash", question.Id, 0, CancellationToken.None);

        Assert.True(ack.Received);
        Assert.Single(repository.Answers);
    }

    [Fact]
    public async Task JoinAsPlayer_ReturnsCurrentTokenHash()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        repository.Players.Add(NewPlayer(room.Id, "Alice", tokenHash: SessionTokenHasher.Hash("real-token")));
        var service = CreateService(repository);

        var (_, _, hash) = await service.JoinAsPlayerAsync(room.Code, "real-token", CancellationToken.None);

        Assert.Equal(SessionTokenHasher.Hash("real-token"), hash);
    }

    // ---- Tài khoản bị khóa (trang quản trị) ----

    [Fact]
    public async Task SubmitAnswer_LockedAccount_ThrowsAccountRejected()
    {
        var (repository, room, player, user) = RoomWithAccountPlayer(RoomStatus.InProgress);
        var question = NewQuestion(room.Id, 0, startedAt: Now);
        repository.Questions.Add(question);
        user.LockedAt = Now;
        var service = CreateService(repository, Now.AddSeconds(2));

        await Assert.ThrowsAsync<AccountRejectedException>(() =>
            service.SubmitAnswerAsync(player.Id, player.SessionTokenHash, question.Id, 0, CancellationToken.None));

        Assert.Empty(repository.Answers);
        Assert.Equal(0, player.Score);
    }

    [Fact]
    public async Task JoinAsPlayer_LockedAccount_ThrowsAccountRejected()
    {
        var (repository, room, _, user) = RoomWithAccountPlayer(RoomStatus.Lobby);
        var service = CreateService(repository);
        await service.JoinAsPlayerAsync(room.Code, "real-token", CancellationToken.None); // đối chứng: chưa khóa thì vào được

        user.LockedAt = Now;

        await Assert.ThrowsAsync<AccountRejectedException>(() =>
            service.JoinAsPlayerAsync(room.Code, "real-token", CancellationToken.None));
    }

    private static (FakeGameRepository Repository, Room Room, Player Player, User User) RoomWithAccountPlayer(RoomStatus status)
    {
        var room = NewRoom(status);
        var user = new User { Id = Guid.NewGuid(), Email = "a@x.com", PasswordHash = "h", DisplayName = "Alice", CreatedAt = Now };
        var player = NewPlayer(room.Id, "Alice", tokenHash: SessionTokenHasher.Hash("real-token"));
        player.UserId = user.Id;
        var repository = new FakeGameRepository { Room = room };
        repository.Users.Add(user);
        repository.Players.Add(player);
        return (repository, room, player, user);
    }

    // ---- Quy tắc trận hợp lệ và chủ phòng (US3) ----

    [Fact]
    public async Task GameEnded_InvalidMatch_AllRewardsHaveReason()
    {
        var repository = FinalQuestionRoom(out var room);
        var (lonely, userLonely) = AddAccount(repository, room, "Lonely", score: 700);
        var guest = AddGuest(repository, room, "Khách", score: 900);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.All(outcome.GameEnded!.Rewards, r =>
        {
            Assert.False(r.Awarded);
            Assert.NotNull(r.NotAwardedReason);
        });
        Assert.Equal("not_enough_accounts", RewardOf(outcome, lonely).NotAwardedReason);
        Assert.Equal("guest", RewardOf(outcome, guest).NotAwardedReason);
        Assert.Equal(0, userLonely.TotalXp);
        Assert.Equal(0, userLonely.CoinBalance);
        Assert.Empty(repository.CoinTransactions);
    }

    [Fact]
    public async Task GameEnded_HostAsPlayer_HostRewardNotAwarded()
    {
        var repository = FinalQuestionRoom(out var room);
        var (host, userHost) = AddAccount(repository, room, "Host", score: 950, userId: HostUserId); // chủ phòng tự chơi, đứng nhất
        var (a, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var hostReward = RewardOf(outcome, host);
        Assert.False(hostReward.Awarded);
        Assert.Equal("host", hostReward.NotAwardedReason);
        Assert.Equal(1, hostReward.RewardRank); // chiếm hạng 1 nhưng không nhận
        Assert.Equal(0, userHost.TotalXp);
        var hostRow = repository.MatchRewards.Single(r => r.PlayerId == host.Id);
        Assert.Equal(RewardStatus.NotAwarded, hostRow.Status);
        Assert.Equal(RewardDenialReason.Host, hostRow.DenialReason);
        Assert.True(RewardOf(outcome, a).Awarded);
        Assert.Equal(80, userA.TotalXp);
        Assert.Equal(2, RewardOf(outcome, a).RewardRank); // chủ phòng chiếm hạng 1 nên A hạng 2
    }

    [Fact]
    public async Task GameEnded_OneAccountAndManyGuests_NoOneRewarded()
    {
        var repository = FinalQuestionRoom(out var room);
        AddAccount(repository, room, "Solo", score: 500);
        AddGuest(repository, room, "G1", score: 900);
        AddGuest(repository, room, "G2", score: 800);
        AddGuest(repository, room, "G3", score: 700);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.All(outcome.GameEnded!.Rewards, r => Assert.False(r.Awarded));
        Assert.All(repository.MatchRewards, r => Assert.Equal(RewardStatus.NotAwarded, r.Status));
        Assert.Empty(repository.CoinTransactions);
    }

    [Fact]
    public async Task GameEnded_GuestFirstAccountSecond_AccountGetsRank2Bonus()
    {
        var repository = FinalQuestionRoom(out var room);
        AddGuest(repository, room, "Khách", score: 900);
        var (a, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var ra = RewardOf(outcome, a);
        Assert.Equal(2, ra.RewardRank);
        Assert.Equal(20, ra.RankBonus);
        Assert.Equal(8 + 20, userA.CoinBalance);
    }

    [Fact]
    public async Task GameEnded_GuestPlayer_NoMatchRewardRow()
    {
        var repository = FinalQuestionRoom(out var room);
        var guest = AddGuest(repository, room, "Khách", score: 900);
        AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.DoesNotContain(repository.MatchRewards, r => r.PlayerId == guest.Id);
        Assert.Equal(2, repository.MatchRewards.Count); // chỉ hai tài khoản
        var guestReward = RewardOf(outcome, guest); // nhưng DTO vẫn có phần tử cho khách
        Assert.False(guestReward.Awarded);
        Assert.Equal("guest", guestReward.NotAwardedReason);
    }

    [Fact]
    public async Task GameEnded_AccountNeverAnswered_DeniedWithNoAnswers()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var (silent, userSilent) = AddAccount(repository, room, "Silent", score: 0, answered: false);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var rs = RewardOf(outcome, silent);
        Assert.False(rs.Awarded);
        Assert.Equal("no_answers", rs.NotAwardedReason);
        Assert.Equal(0, userSilent.TotalXp);
        Assert.Equal(RewardDenialReason.NoAnswers, repository.MatchRewards.Single(r => r.PlayerId == silent.Id).DenialReason);
        Assert.True(RewardOf(outcome, a).Awarded); // hai người đã trả lời vẫn nhận
        Assert.Equal(80, userA.TotalXp);
    }

    // ---- Thưởng cuối trận (US1) ----

    [Fact]
    public async Task AdvanceToFinished_AwardsEachEligiblePlayerOnce()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, userA) = AddAccount(repository, room, "A", score: 800);
        var (b, userB) = AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(RoomStatus.Finished, room.Status);
        Assert.Equal(2, repository.MatchRewards.Count);
        Assert.All(repository.MatchRewards, r => Assert.Equal(RewardStatus.Awarded, r.Status));
        Assert.Equal(80, userA.TotalXp);
        Assert.Equal(60, userB.TotalXp);
        Assert.Contains(repository.MatchRewards, r => r.PlayerId == a.Id);
        Assert.Contains(repository.MatchRewards, r => r.PlayerId == b.Id);
    }

    [Fact]
    public async Task NextQuestion_CalledTwiceAtEnd_SecondConflictAndNoDoubleReward()
    {
        var repository = FinalQuestionRoom(out var room);
        var (_, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None));

        Assert.Equal(2, repository.MatchRewards.Count);
        Assert.Equal(2, repository.CoinTransactions.Count);
        Assert.Equal(80, userA.TotalXp);
    }

    [Fact]
    public async Task TryAutoAdvance_AfterHostFinished_ReturnsNullAndNoDoubleReward()
    {
        var repository = FinalQuestionRoom(out var room);
        var (_, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);
        var auto = await service.TryAutoAdvanceAsync(room.Id, CancellationToken.None);

        Assert.Null(auto);
        Assert.Equal(2, repository.MatchRewards.Count);
        Assert.Equal(80, userA.TotalXp);
    }

    [Fact]
    public async Task AdvanceToFinished_RewardsAndStatusPersistedTogether()
    {
        var repository = FinalQuestionRoom(out var room);
        var (_, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);
        repository.FailBeforeCommit = () => throw new InvalidOperationException("SaveChanges lỗi");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None));

        Assert.Equal(RoomStatus.InProgress, room.Status);
        Assert.Equal(0, userA.TotalXp);
        Assert.Empty(repository.MatchRewards);
        Assert.Empty(repository.CoinTransactions);

        repository.FailBeforeCommit = null; // thử lại sau lỗi tạm thời: vẫn thưởng đầy đủ, đúng một lần
        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);
        Assert.Equal(2, repository.MatchRewards.Count);
        Assert.Equal(80, userA.TotalXp);
    }

    [Fact]
    public async Task NextQuestionAndAutoAdvance_RunConcurrently_RewardedExactlyOnce()
    {
        var repository = FinalQuestionRoom(out var room);
        var (_, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        var host = Capture(() => service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None));
        var timer = Capture(() => service.TryAutoAdvanceAsync(room.Id, CancellationToken.None));
        await Task.WhenAll(host, timer);

        Assert.Equal(2, repository.MatchRewards.Count);
        Assert.Equal(2, repository.CoinTransactions.Count);
        Assert.Equal(80, userA.TotalXp);
    }

    [Fact]
    public async Task GameEnded_RewardsMatchFormula()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, userA) = AddAccount(repository, room, "A", score: 999);
        var (b, userB) = AddAccount(repository, room, "B", score: 250);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var ra = RewardOf(outcome, a);
        var rb = RewardOf(outcome, b);
        Assert.True(ra.Awarded);
        Assert.Equal((99, 9, 30, 1), (ra.Xp, ra.Coins, ra.RankBonus, ra.RewardRank));
        Assert.Equal((25, 2, 20, 2), (rb.Xp, rb.Coins, rb.RankBonus, rb.RewardRank));
        Assert.Equal(99, userA.TotalXp);
        Assert.Equal(9 + 30, userA.CoinBalance);
        Assert.Equal(25, userB.TotalXp);
        Assert.Equal(2 + 20, userB.CoinBalance);
        Assert.Equal(99, ra.TotalXp);
    }

    [Fact]
    public async Task GameEnded_LevelUp_FlagsLeveledUp()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, _) = AddAccount(repository, room, "A", score: 800, totalXp: 190); // 190 + 80 = 270 -> cấp 2
        var (b, _) = AddAccount(repository, room, "B", score: 600, totalXp: 0);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var ra = RewardOf(outcome, a);
        Assert.True(ra.LeveledUp);
        Assert.Equal(1, ra.LevelBefore);
        Assert.Equal(2, ra.LevelAfter);
        Assert.Equal(270, ra.TotalXp);
        Assert.False(RewardOf(outcome, b).LeveledUp);
    }

    [Fact]
    public async Task GameEnded_CoinTransactionHasReasonAmountRoom()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var reward = repository.MatchRewards.Single(r => r.PlayerId == a.Id);
        var transaction = repository.CoinTransactions.Single(c => c.UserId == userA.Id);
        Assert.Equal(CoinTransactionReason.MatchReward, transaction.Reason);
        Assert.Equal(8 + 30, transaction.Amount);
        Assert.Equal(room.Id, transaction.RoomId);
        Assert.Equal(reward.Id, transaction.MatchRewardId);
        Assert.Equal(FinishAt, transaction.CreatedAt);
    }

    [Fact]
    public async Task GameEnded_ZeroCoins_NoCoinTransactionCreated()
    {
        var repository = FinalQuestionRoom(out var room);
        AddAccount(repository, room, "A", score: 0);
        AddAccount(repository, room, "B", score: 0);
        var service = CreateService(repository, FinishAt);

        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(2, repository.MatchRewards.Count); // vẫn có dòng thưởng (Awarded, 0/0/0)
        Assert.Empty(repository.CoinTransactions);
    }

    [Fact]
    public async Task GameEnded_ZeroScoreTopRank_NoRankBonusReasonZeroScore()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, _) = AddAccount(repository, room, "A", score: 0);
        AddAccount(repository, room, "B", score: 0);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var ra = RewardOf(outcome, a);
        Assert.True(ra.Awarded);
        Assert.Equal(0, ra.RankBonus);
        Assert.Equal("zero_score", ra.NoRankBonusReason);
    }

    [Fact]
    public async Task GameEnded_RewardRowsCopyRoomCodeTopicFinishedAt()
    {
        var repository = FinalQuestionRoom(out var room);
        AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.All(repository.MatchRewards, r =>
        {
            Assert.Equal(room.Code, r.RoomCode);
            Assert.Equal(room.Topic, r.RoomTopic);
            Assert.Equal(room.EndedAt, r.FinishedAt);
            Assert.Equal(room.Id, r.RoomId);
        });
    }

    [Fact]
    public async Task GameEnded_PlayerLeftAfterAnswering_StillRewarded()
    {
        // LeaveRoom chỉ phát PlayerLeft, không xóa Player: người đã trả lời rồi rời đi vẫn nằm trong snapshot.
        var repository = FinalQuestionRoom(out var room);
        var (leaver, userLeaver) = AddAccount(repository, room, "Leaver", score: 120);
        AddAccount(repository, room, "Stayer", score: 600);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.True(RewardOf(outcome, leaver).Awarded);
        Assert.Equal(12, userLeaver.TotalXp);
    }

    [Fact]
    public async Task Finished_OldRoomWithoutRewards_NotRewardedOnRoomState()
    {
        var room = NewRoom(RoomStatus.Finished);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(20)));
        repository.Players.Add(NewPlayer(room.Id, "Cũ 1", tokenHash: "h1", score: 900));
        repository.Players.Add(NewPlayer(room.Id, "Cũ 2", tokenHash: "h2", score: 800));
        var service = CreateService(repository);

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.NotNull(state.Rewards);
        Assert.Equal(2, state.Rewards.Count);
        Assert.All(state.Rewards, r =>
        {
            Assert.False(r.Awarded);
            Assert.Equal("guest", r.NotAwardedReason);
        });
        Assert.Empty(repository.MatchRewards);
    }

    [Fact]
    public async Task RoomState_Finished_ReturnsStoredRewards()
    {
        var repository = FinalQuestionRoom(out var room);
        var (a, _) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        var guest = NewPlayer(room.Id, "Khách", tokenHash: "guest", score: 900);
        repository.Players.Add(guest);
        var service = CreateService(repository, FinishAt);
        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.NotNull(state.Rewards);
        Assert.Equal(3, state.Rewards.Count);
        var stored = state.Rewards.Single(r => r.PlayerId == a.Id);
        var live = RewardOf(outcome, a);
        Assert.Equal((live.Awarded, live.Xp, live.Coins, live.RankBonus, live.RewardRank), (stored.Awarded, stored.Xp, stored.Coins, stored.RankBonus, stored.RewardRank));
        Assert.Equal("guest", state.Rewards.Single(r => r.PlayerId == guest.Id).NotAwardedReason);
    }

    [Fact]
    public async Task RoomState_Finished_AccountGainedMoreXpSince_LevelAndTotalXpAreNull()
    {
        // Vào lại phòng cũ sau khi người chơi đã có thêm XP từ trận khác: không được suy lên cấp từ TotalXp hiện tại.
        var repository = FinalQuestionRoom(out var room);
        var (a, userA) = AddAccount(repository, room, "A", score: 800, totalXp: 190); // trận này: 190 -> 270, lên cấp 2
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);
        var live = RewardOf(await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None), a);
        Assert.True(live.LeveledUp); // lúc kết thúc thì vẫn báo đúng
        userA.TotalXp += 5000; // trận khác sau đó

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        var stored = Assert.Single(state.Rewards!, r => r.PlayerId == a.Id);
        Assert.True(stored.Awarded);
        Assert.Equal(80, stored.Xp);
        Assert.Null(stored.TotalXp);
        Assert.Null(stored.LevelBefore);
        Assert.Null(stored.LevelAfter);
        Assert.Null(stored.LeveledUp);
    }

    [Fact]
    public async Task AdvanceToFinished_NotFinalAdvanceSnapshot_ThrowsAndRollsBack()
    {
        // Users nạp AsNoTracking (không phải lượt cuối) thì XP tính ra sẽ không được lưu: phải dừng thay vì im lặng.
        var repository = FinalQuestionRoom(out var room);
        var (_, userA) = AddAccount(repository, room, "A", score: 800);
        AddAccount(repository, room, "B", score: 600);
        repository.ForceIsFinalAdvance = false;
        var service = CreateService(repository, FinishAt);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None));

        Assert.Equal(RoomStatus.InProgress, room.Status);
        Assert.Equal(0, userA.TotalXp);
        Assert.Empty(repository.MatchRewards);
    }

    [Fact]
    public async Task RoomState_NotFinished_RewardsIsNull()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var service = CreateService(new FakeGameRepository { Room = room });

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Null(state.Rewards);
    }

    [Fact]
    public async Task RoomState_AccountPlayer_HasLevel()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var (player, _) = AddAccount(repository, room, "Alice", score: 0, totalXp: 250, answered: false);
        var service = CreateService(repository);

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(2, state.Players.Single(p => p.PlayerId == player.Id).Level);
        Assert.Equal(2, state.Leaderboard.Single(e => e.PlayerId == player.Id).Level);
    }

    [Fact]
    public async Task RoomState_Guest_LevelNull()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var guest = NewPlayer(room.Id, "Khách");
        repository.Players.Add(guest);
        var service = CreateService(repository);

        var state = await service.JoinAsHostAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Null(state.Players.Single().Level);
        Assert.Null(state.Leaderboard.Single().Level);
    }

    [Fact]
    public async Task PlayerJoined_AccountPlayer_HasLevel()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        var (player, _) = AddAccount(repository, room, "Alice", score: 0, totalXp: 640, answered: false);
        player.SessionTokenHash = SessionTokenHasher.Hash("real-token");
        var service = CreateService(repository);

        var (_, broadcast, _) = await service.JoinAsPlayerAsync(room.Code, "real-token", CancellationToken.None);

        Assert.Equal(3, broadcast.Level);
    }

    [Fact]
    public async Task PlayerJoined_Guest_LevelNull()
    {
        var room = NewRoom(RoomStatus.Lobby);
        var repository = new FakeGameRepository { Room = room };
        repository.Players.Add(NewPlayer(room.Id, "Khách", SessionTokenHasher.Hash("real-token")));
        var service = CreateService(repository);

        var (_, broadcast, _) = await service.JoinAsPlayerAsync(room.Code, "real-token", CancellationToken.None);

        Assert.Null(broadcast.Level);
    }

    [Fact]
    public async Task Leaderboard_EntriesCarryLevel()
    {
        var repository = FinalQuestionRoom(out var room);
        repository.Questions[0].EndedAt = null; // câu đang chạy; chủ phòng kết thúc câu để nhận LeaderboardUpdated
        var (account, _) = AddAccount(repository, room, "Alice", score: 500, totalXp: 250);
        var guest = AddGuest(repository, room, "Khách", score: 100);
        var service = CreateService(repository, Now.AddSeconds(5));

        var (_, leaderboard) = await service.EndQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(2, leaderboard.Leaderboard.Single(e => e.PlayerId == account.Id).Level);
        Assert.Null(leaderboard.Leaderboard.Single(e => e.PlayerId == guest.Id).Level);
    }

    [Fact]
    public async Task GameEnded_LeaderboardLevel_ReflectsAwardedXp()
    {
        var repository = FinalQuestionRoom(out var room);
        // 150 XP = cấp 1; trận này cho 100 XP (điểm 1000) nên 250 XP = cấp 2. Cần ≥ 2 tài khoản để trận hợp lệ.
        var (a, userA) = AddAccount(repository, room, "A", score: 1000, totalXp: 150);
        AddAccount(repository, room, "B", score: 600);
        var service = CreateService(repository, FinishAt);

        var outcome = await service.NextQuestionAsync(HostUserId, room.Code, CancellationToken.None);

        Assert.Equal(250, userA.TotalXp);
        var entry = outcome.GameEnded!.FinalLeaderboard.Single(e => e.PlayerId == a.Id);
        Assert.Equal(2, entry.Level);
        Assert.Equal(2, RewardOf(outcome, a).LevelAfter); // khớp khối thưởng "lên cấp"
    }

    [Fact]
    public void QuestionStartedDto_DoesNotExposeCorrectIndex()
    {
        Assert.Null(typeof(QuestionStartedDto).GetProperty("CorrectIndex"));
    }

    // Câu cuối đã kết thúc lúc Now + 10s; FinishAt đủ muộn để cả chủ phòng lẫn timer chuyển sang Finished.
    private static readonly DateTimeOffset FinishAt = Now.AddSeconds(10 + Room.RESULT_DISPLAY_SECONDS + 1);

    private static FakeGameRepository FinalQuestionRoom(out Room room)
    {
        room = NewRoom(RoomStatus.InProgress);
        var repository = new FakeGameRepository { Room = room };
        repository.Questions.Add(NewQuestion(room.Id, 0, startedAt: Now, endedAt: Now.AddSeconds(10)));
        return repository;
    }

    // Người chơi có tài khoản, đã trả lời câu duy nhất của phòng (AnsweredCount = 1).
    private static (Player Player, User User) AddAccount(
        FakeGameRepository repository, Room room, string name, int score, int totalXp = 0, bool answered = true, Guid? userId = null)
    {
        var user = new User
        {
            Id = userId ?? Guid.NewGuid(), Email = $"{name}@test.local", PasswordHash = "h", DisplayName = name, CreatedAt = Now, TotalXp = totalXp,
        };
        var player = NewPlayer(room.Id, name, tokenHash: $"hash-{name}", score: score);
        player.UserId = user.Id;
        repository.Users.Add(user);
        repository.Players.Add(player);
        if (answered)
        {
            AddAnswer(repository, player, score);
        }

        return (player, user);
    }

    // Khách (UserId null) đã trả lời câu duy nhất của phòng.
    private static Player AddGuest(FakeGameRepository repository, Room room, string name, int score)
    {
        var player = NewPlayer(room.Id, name, tokenHash: $"hash-{name}", score: score);
        repository.Players.Add(player);
        AddAnswer(repository, player, score);
        return player;
    }

    private static void AddAnswer(FakeGameRepository repository, Player player, int score) =>
        repository.Answers.Add(new Answer
        {
            Id = Guid.NewGuid(), PlayerId = player.Id, QuestionId = repository.Questions[0].Id, SelectedIndex = 0,
            AnsweredAt = Now.AddSeconds(1), IsCorrect = score > 0, PointsAwarded = score,
        });

    private static User NewUser(string name) => new()
    {
        Id = Guid.NewGuid(), Email = $"{name}@test.local", PasswordHash = "h", DisplayName = name, CreatedAt = Now,
    };

    private sealed class SequenceTokenGenerator(params string[] tokens) : ISessionTokenGenerator
    {
        private int _next;

        public string Generate() => tokens[_next++];
    }

    private static PlayerRewardDto RewardOf(NextQuestionOutcome outcome, Player player) =>
        Assert.Single(outcome.GameEnded!.Rewards, r => r.PlayerId == player.Id);

    private static async Task Capture(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (ConflictException)
        {
            // Người đến sau bị từ chối vì trận đã kết thúc: đúng hành vi mong đợi.
        }
    }

    private static Room NewRoom(RoomStatus status, int timeLimitSeconds = 20) => new()
    {
        Id = Guid.NewGuid(),
        Code = "ABCDEF",
        HostUserId = HostUserId,
        Topic = "Java OOP",
        Status = status,
        QuestionTimeLimitSeconds = timeLimitSeconds,
        CreatedAt = Now,
    };

    private static Question NewQuestion(
        Guid roomId, int orderIndex, QuestionReviewStatus review = QuestionReviewStatus.Approved,
        DateTimeOffset? startedAt = null, DateTimeOffset? endedAt = null) => new()
    {
        Id = Guid.NewGuid(),
        RoomId = roomId,
        OrderIndex = orderIndex,
        Text = $"Câu {orderIndex}",
        Options = ["A", "B", "C", "D"],
        CorrectIndex = 0,
        ReviewStatus = review,
        StartedAt = startedAt,
        EndedAt = endedAt,
    };

    private static Player NewPlayer(Guid roomId, string name, string tokenHash = "hash", int score = 0) => new()
    {
        Id = Guid.NewGuid(),
        RoomId = roomId,
        DisplayName = name,
        SessionTokenHash = tokenHash,
        Score = score,
        JoinedAt = Now,
    };

    private static Answer NewAnswer(Player player, Question question, bool isCorrect) => new()
    {
        Id = Guid.NewGuid(),
        PlayerId = player.Id,
        QuestionId = question.Id,
        SelectedIndex = isCorrect ? question.CorrectIndex : (question.CorrectIndex + 1) % Question.OPTION_COUNT,
        AnsweredAt = Now,
        IsCorrect = isCorrect,
        PointsAwarded = isCorrect ? 1000 : 0,
    };

    private static GameService CreateService(FakeGameRepository repository, DateTimeOffset? now = null) =>
        new(repository, new FakeSessionTokenGenerator(), new FakeTimeProvider(now ?? Now));

    private sealed class FakeSessionTokenGenerator(string token = "fake-token") : ISessionTokenGenerator
    {
        public string Generate() => token;
    }
}
