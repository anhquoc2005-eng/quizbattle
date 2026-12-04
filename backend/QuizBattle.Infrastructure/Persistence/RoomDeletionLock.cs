using Microsoft.EntityFrameworkCore;
using QuizBattle.Domain.Entities;

namespace QuizBattle.Infrastructure.Persistence;

/// <summary>
/// Khóa trước khi xóa phòng, dùng chung cho mọi luồng xóa phòng: admin (AdminRepository) và chủ phòng (RoomRepository).
/// </summary>
internal static class RoomDeletionLock
{
    /// <summary>
    /// Gọi trong transaction READ COMMITTED đang mở, trước khi xóa. Khóa phòng, rồi khóa mọi dòng Users liên quan bằng MỘT câu
    /// theo thứ tự Id: actor, người có thưởng và người có lượt ôn của phòng. Phòng không tồn tại thì chỉ khóa actor.
    /// <para>
    /// Vì sao phải khóa người khác: cascade sửa mỗi dòng MatchRewards HAI lần (PlayerId rồi RoomId về NULL). Lần hai Postgres
    /// kiểm lại MỌI FK của dòng nên lấy KEY SHARE trên Users, không theo thứ tự Id và sau khi đã xóa Questions: deadlock với
    /// chốt thưởng và nộp ôn tập. Người ôn không có thưởng (chủ phòng tự ôn) thì gặp 23503. Giữ sẵn khóa thì cả hai bên xếp
    /// hàng ở Users. AdminRoomDeletionForeignKeyTests buộc xem lại danh sách này khi thêm FK mới.
    /// </para>
    /// <para>
    /// FOR SHARE chứ không FOR UPDATE: bắt đầu lượt ôn có thể giữ KEY SHARE trên Users rồi chờ Rooms, FOR UPDATE sẽ tạo vòng
    /// chờ mới. Trả entity KHÔNG theo dõi, nên luôn là dữ liệu mới nhất sau khi có khóa.
    /// </para>
    /// </summary>
    /// <param name="lockAffectedUsers">CHỈ DÀNH CHO TEST đặt false, để chứng minh thiếu bước khóa này thì deadlock.</param>
    /// <param name="requiredHostUserId">
    /// Luồng chủ phòng truyền Id của mình. Phòng của người khác thì coi như không tồn tại (trả Room = null) và KHÔNG khóa Users
    /// của người khác: kiểm ngay sau khi khóa phòng, trước khi đọc danh sách người bị ảnh hưởng.
    /// </param>
    public static async Task<(Room? Room, List<User> Users)> LockRoomForDeletionAsync(
        this AppDbContext db, string code, Guid actorUserId, CancellationToken cancellationToken, bool lockAffectedUsers = true,
        Guid? requiredHostUserId = null)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Phải mở transaction trước khi khóa phòng để xóa, nếu không khóa được nhả ngay.");
        }

        var room = await db.Rooms
            .FromSqlInterpolated($"SELECT * FROM \"Rooms\" WHERE \"Code\" = {code} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);
        if (room is not null && requiredHostUserId is not null && room.HostUserId != requiredHostUserId)
        {
            room = null;
        }

        // Phải đọc SAU khi khóa phòng: thêm thưởng hay lượt ôn mới đều cần KEY SHARE trên phòng, nên từ đây danh sách không tăng.
        Guid[] userIds = [actorUserId];
        if (room is not null && lockAffectedUsers)
        {
            var affected = await db.MatchRewards.Where(r => r.RoomId == room.Id).Select(r => r.UserId)
                .Union(db.PracticeSessions.Where(s => s.RoomId == room.Id).Select(s => s.UserId))
                .ToListAsync(cancellationToken);
            userIds = [actorUserId, .. affected];
        }

        var users = await db.Users
            .FromSqlInterpolated($"SELECT * FROM \"Users\" WHERE \"Id\" = ANY({userIds}) ORDER BY \"Id\" FOR SHARE")
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return (room, users);
    }
}
