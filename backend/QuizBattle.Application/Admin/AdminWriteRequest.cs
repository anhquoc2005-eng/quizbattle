namespace QuizBattle.Application.Admin;

/// <summary>RequestId do client sinh một lần cho mỗi hộp thoại. Nullable để service trả lỗi có code khi thiếu.</summary>
public sealed record AdminWriteRequest(Guid? RequestId);
