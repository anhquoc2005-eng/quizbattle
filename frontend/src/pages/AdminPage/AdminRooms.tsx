import { useState, type FormEvent } from 'react'
import { describeAdminError } from '../../api/adminErrors'
import { ApiError } from '../../api/apiError'
import { ErrorRetry } from '../../components/ErrorRetry'
import { FormField } from '../../components/FormField'
import { useAdminRoom } from '../../hooks/useAdmin'
import type { AdminRoom } from '../../types/admin'
import { ROOM_STATUS_LABEL } from '../../types/room'
import { validateRoomCode } from '../../validation/joinForm'
import { formatDateTime } from './adminFormat'

/** Tra cứu đúng một phòng theo mã; không có danh sách phòng. */
export function AdminRooms() {
  const [input, setInput] = useState('')
  const [inputError, setInputError] = useState<string>()
  const [code, setCode] = useState<string | null>(null)
  const query = useAdminRoom(code)
  const notFound = query.error instanceof ApiError && query.error.status === 404

  function handleLookup(event: FormEvent) {
    event.preventDefault()
    const next = input.trim().toUpperCase()
    const error = validateRoomCode(next)
    setInputError(error)
    if (error) return
    if (next === code) void query.refetch()
    else setCode(next)
  }

  return (
    <section className="card" aria-labelledby="admin-rooms-title">
      <h2 id="admin-rooms-title">Phòng</h2>
      <form className="mt-3 grid items-end gap-3 min-[641px]:grid-cols-[minmax(0,1fr)_auto]" onSubmit={handleLookup}>
        <FormField id="admin-room-code" label="Mã phòng" autoComplete="off" value={input} onChange={setInput} error={inputError} />
        <button className="btn btn-primary" type="submit">
          Tra cứu
        </button>
      </form>

      {code === null && <p className="mt-4 text-muted">Nhập mã phòng để xem thông tin.</p>}
      {code !== null && query.isPending && <p className="mt-4 text-muted">Đang tải…</p>}
      {notFound && (
        <p className="mt-4 rounded-[14px] border border-dashed border-control p-5 text-muted">Không tìm thấy phòng {code}.</p>
      )}
      {query.isError && !notFound && <ErrorRetry message={describeAdminError(query.error)} onRetry={() => void query.refetch()} />}
      {query.isSuccess && <RoomDetails room={query.data} />}
    </section>
  )
}

function RoomDetails({ room }: { room: AdminRoom }) {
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
    </div>
  )
}
