import type { AdminRoom } from '../../types/admin'
import { ROOM_STATUS_LABEL } from '../../types/room'
import { formatDateTime } from './adminFormat'

export function RoomDetails({ room, disabled, onDelete }: { room: AdminRoom; disabled: boolean; onDelete: () => void }) {
  return (
    <div className="mt-4 grid min-w-0 gap-1">
      <p className="flex min-w-0 items-baseline gap-3">
        <span className="shrink-0 font-semibold tabular-nums text-accent">{room.code}</span>
        <span className="name-wrap font-semibold">{room.topic}</span>
      </p>
      <p className="name-truncate text-muted" title={room.hostDisplayName}>
        Chủ phòng: {room.hostDisplayName}
      </p>
      <p className="tabular-nums text-muted">
        {ROOM_STATUS_LABEL[room.status]}, {room.playerCount} người chơi, tạo lúc {formatDateTime(room.createdAt)}
      </p>
      {room.status === 'InProgress' ? (
        <p className="mt-2 text-muted">Phòng đang thi đấu nên chưa xóa được.</p>
      ) : (
        <button className="btn btn-ghost mt-2 justify-self-start" type="button" disabled={disabled} onClick={onDelete}>
          Xóa phòng
        </button>
      )}
    </div>
  )
}
