using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QuizBattle.Api.Hubs;
using QuizBattle.Application.Game;

namespace QuizBattle.Tests.Game;

public sealed class GameBroadcasterTests
{
    [Fact]
    public async Task TryEndIfAllAnswered_ServiceThrows_DoesNotPropagate()
    {
        // Hub gọi hàm này sau khi đã có ack; lỗi ở đây mà thoát ra ngoài sẽ biến câu trả lời đã lưu thành lỗi cho người chơi.
        var services = new ServiceCollection().AddSingleton<IGameService, ThrowingGameService>().BuildServiceProvider();
        var broadcaster = new GameBroadcaster(new UnusedHubContext(), services.GetRequiredService<IServiceScopeFactory>(), NullLogger<GameBroadcaster>.Instance);

        await broadcaster.TryEndIfAllAnsweredAsync(Guid.NewGuid(), "ABCDEF");
    }

    [Fact]
    public async Task RoomDeleted_SendsJoinRoomNotFoundToRoomGroup()
    {
        var group = new RecordingGroup();

        await CreateBroadcaster(group).RoomDeletedAsync("ABCDEF");

        Assert.Equal("ABCDEF", group.Name);
        Assert.Equal(GameHubEvents.ERROR, group.Method);
        var error = Assert.IsType<GameErrorDto>(Assert.Single(group.Args!));
        Assert.Equal(new GameErrorDto("JoinRoom", "not_found", "Phòng đã bị quản trị viên xóa."), error);
    }

    [Fact]
    public async Task RoomDeleted_SendFails_DoesNotThrow()
    {
        // Phòng đã xóa xong: lỗi gửi mà thoát ra thì admin nhận 500 cho một lệnh đã thành công.
        var group = new RecordingGroup { Failure = new InvalidOperationException("mất kết nối") };

        await CreateBroadcaster(group).RoomDeletedAsync("ABCDEF");

        Assert.Equal(GameHubEvents.ERROR, group.Method); // đã thử gửi
    }

    private static GameBroadcaster CreateBroadcaster(RecordingGroup group) => new(
        group, new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<GameBroadcaster>.Instance);

    /// <summary>Chỉ cho gửi tới group; gửi tới đích khác là lỗi. Ghi lại lần gửi, và có thể giả lập lỗi gửi.</summary>
    private sealed class RecordingGroup : IHubContext<GameHub>, IHubClients, IClientProxy
    {
        public Exception? Failure { get; init; }

        public string? Name { get; private set; }

        public string? Method { get; private set; }

        public object?[]? Args { get; private set; }

        IHubClients IHubContext<GameHub>.Clients => this;

        IGroupManager IHubContext<GameHub>.Groups => throw new NotSupportedException();

        public IClientProxy Group(string groupName)
        {
            Name = groupName;
            return this;
        }

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            (Method, Args) = (method, args);
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }

        public IClientProxy All => throw new NotSupportedException();

        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();

        public IClientProxy Client(string connectionId) => throw new NotSupportedException();

        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();

        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();

        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();

        public IClientProxy User(string userId) => throw new NotSupportedException();

        public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
    }

    private sealed class UnusedHubContext : IHubContext<GameHub>
    {
        public IHubClients Clients => throw new NotSupportedException();

        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class ThrowingGameService : IGameService
    {
        public Task<(QuestionEndedDto Ended, LeaderboardUpdatedDto Leaderboard)?> TryAutoEndQuestionAsync(Guid roomId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("DB chập chờn");

        public Task<QuizBattle.Application.Rooms.RoomResponse> OpenRoomAsync(Guid hostUserId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CreatePlayerResponse> CreatePlayerAsync(string code, Guid? userId, CreatePlayerRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RoomStateDto> JoinAsHostAsync(Guid hostUserId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(RoomStateDto State, PlayerJoinedDto Broadcast, string SessionTokenHash)> JoinAsPlayerAsync(string code, string sessionToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<QuestionStartedDto> StartGameAsync(Guid hostUserId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(QuestionEndedDto Ended, LeaderboardUpdatedDto Leaderboard)> EndQuestionAsync(Guid hostUserId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<NextQuestionOutcome> NextQuestionAsync(Guid hostUserId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(AnswerAckDto Ack, AnswerProgressDto Progress, Guid RoomId)> SubmitAnswerAsync(Guid playerId, string sessionTokenHash, Guid questionId, int selectedIndex, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<NextQuestionOutcome?> TryAutoAdvanceAsync(Guid roomId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DueRoom>> FindDueRoomsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
