namespace QuizBattle.Application.Admin;

/// <summary>Admin đang gọi và phiên bản token của request, để kiểm lại quyền sau khi đã khóa dòng trong transaction.</summary>
public sealed record AdminActor(Guid UserId, int TokenVersion);
