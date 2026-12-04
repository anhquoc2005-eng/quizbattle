using QuizBattle.Domain.Entities;

namespace QuizBattle.Application.Game;

/// <summary>Player là entity đang được EF theo dõi (IGameRepository.SubmitAnswerAsync) - Service sửa Score trực tiếp lên nó.</summary>
public sealed class SubmitAnswerSnapshot
{
    public required Player Player { get; init; }

    public required Room Room { get; init; }

    /// <summary>Câu đang chạy của phòng này (StartedAt có giá trị, EndedAt chưa có) - null nếu không có câu nào đang chạy.</summary>
    public Question? Question { get; init; }

    /// <summary>Người đã trả lời CÂU ĐANG CHẠY (answer đã commit) - rỗng nếu không có câu đang chạy. Số đã trả lời = .Count.</summary>
    public required IReadOnlyList<Guid> AnsweredPlayerIds { get; init; }

    public int TotalPlayers { get; init; }

    /// <summary>Tài khoản của người chơi đang bị khóa; luôn false với khách.</summary>
    public bool IsAccountLocked { get; init; }
}
