namespace QuizBattle.Application.Rooms;

/// <summary>Kết quả chủ phòng xóa phòng. NotFound gồm cả phòng của người khác, để không lộ phòng đó tồn tại.</summary>
public enum RoomDeletionResult
{
    Deleted,
    NotFound,
    NotDeletable,
}
