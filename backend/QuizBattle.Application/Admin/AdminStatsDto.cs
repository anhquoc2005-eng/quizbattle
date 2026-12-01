namespace QuizBattle.Application.Admin;

/// <summary>
/// Thống kê chỉ đọc. "Hôm nay" theo giờ Việt Nam; 7 ngày gồm hôm nay và 6 ngày trước. Số trận chỉ đếm phòng còn lưu. Lượt AI
/// là bộ đếm toàn hệ thống, gồm cả lượt gọi lỗi.
/// </summary>
public sealed record AdminStatsDto(
    int TotalUsers,
    AdminRoomCounts RoomsByStatus,
    int FinishedMatchesToday,
    int FinishedMatchesLast7Days,
    int AiCallsToday,
    int PracticeXpToday);

/// <summary>Luôn đủ 4 trạng thái, kể cả trạng thái không có phòng nào.</summary>
public sealed record AdminRoomCounts(int Draft, int Lobby, int InProgress, int Finished);

/// <summary>Các mốc để thống kê, tính từ ngày VN và đổi sang UTC. Cận dưới lấy cả mốc, cận trên không lấy.</summary>
public sealed record AdminStatsWindow(DateOnly Today, DateTimeOffset TodayStart, DateTimeOffset TodayEnd, DateTimeOffset Last7DaysStart);
