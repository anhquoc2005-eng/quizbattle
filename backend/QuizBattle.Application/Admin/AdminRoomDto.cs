namespace QuizBattle.Application.Admin;

/// <summary>Thông tin phòng để admin xác nhận trước khi xóa. Không có câu hỏi hay đáp án.</summary>
public sealed record AdminRoomDto(
    string Code,
    string Topic,
    string Status,
    string HostDisplayName,
    int PlayerCount,
    DateTimeOffset CreatedAt);

/// <summary>Kết quả xóa phòng. WasLobby = true thì phải báo cho những người đang ở phòng chờ.</summary>
public sealed record AdminRoomDeletion(string Code, bool WasLobby);
