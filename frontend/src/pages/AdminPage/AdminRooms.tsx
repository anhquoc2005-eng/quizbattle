import { useState, type FormEvent } from 'react'
import { deleteAdminRoom } from '../../api/admin'
import { describeAdminError } from '../../api/adminErrors'
import { ApiError } from '../../api/apiError'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { ErrorRetry } from '../../components/ErrorRetry'
import { FormField } from '../../components/FormField'
import { useAdminRoom } from '../../hooks/useAdmin'
import { useAdminWrite } from '../../hooks/useAdminWrite'
import { validateRoomCode } from '../../validation/joinForm'
import { RoomDetails } from './RoomDetails'
import { WriteResult } from './WriteResult'

/** Tra cứu và xóa đúng một phòng theo mã; không có danh sách phòng. */
export function AdminRooms() {
  const [input, setInput] = useState('')
  const [inputError, setInputError] = useState<string>()
  const [code, setCode] = useState<string | null>(null)
  // Mã phòng lúc mở hộp xóa, không đổi theo phần tra cứu.
  const [target, setTarget] = useState('')
  const query = useAdminRoom(code)
  const write = useAdminWrite<string>({
    send: deleteAdminRoom,
    describeDone: (deleted) => `Đã xóa phòng ${deleted}.`,
    onApplied: () => setCode(null),
  })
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

  function openDelete(roomCode: string) {
    setTarget(roomCode)
    write.open()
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
      {query.isSuccess && <RoomDetails room={query.data} disabled={write.isBusy} onDelete={() => openDelete(query.data.code)} />}

      <ConfirmDialog
        open={write.isOpen}
        title={`Xóa phòng ${target}`}
        message="Xóa phòng cùng câu hỏi, người chơi và câu trả lời trong trận. Không hoàn tác được. Xu và XP đã nhận vẫn giữ nguyên."
        confirmLabel={write.isPending ? 'Đang gửi…' : 'Xóa phòng'}
        pending={write.isPending}
        onConfirm={() => write.submit(target)}
        onCancel={write.close}
      >
        {write.dialogError && (
          <p className="text-negative" role="alert">
            {write.dialogError}
          </p>
        )}
      </ConfirmDialog>
      <WriteResult notice={write.pageNotice} error={write.pageError} onDismiss={write.reset} />
    </section>
  )
}
