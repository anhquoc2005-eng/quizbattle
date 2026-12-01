import { useEffect, useId, useRef, type MouseEvent, type ReactNode } from 'react'

interface ConfirmDialogProps {
  open: boolean
  title: string
  message: string
  confirmLabel: string
  /** Đang gửi: khóa cả hai nút. Trình duyệt vẫn có thể tự đóng hộp, nên cha phải chịu được onCancel lúc này. */
  pending?: boolean
  /** Nội dung thêm giữa câu hỏi và hai nút (ô nhập, thông báo lỗi). */
  children?: ReactNode
  onConfirm: (event: MouseEvent) => void
  onCancel: () => void
}

/** Hộp xác nhận dùng thẻ <dialog> native (có sẵn focus trap và Esc). Trạng thái mở/đóng do cha điều khiển. */
export function ConfirmDialog({ open, title, message, confirmLabel, pending, children, onConfirm, onCancel }: ConfirmDialogProps) {
  const ref = useRef<HTMLDialogElement>(null)
  const titleId = useId()

  useEffect(() => {
    const dialog = ref.current
    if (!dialog) return
    if (open && !dialog.open) dialog.showModal()
    if (!open && dialog.open) dialog.close()
  }, [open])

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      className="m-auto w-[min(92vw,24rem)] rounded-[20px] bg-surface p-6 text-ink backdrop:bg-ground/80"
      // close luôn phát dù đóng bằng cách nào (Chrome có thể đóng mà không phát cancel); onCancel của cha idempotent.
      onClose={onCancel}
      onCancel={(event) => {
        event.preventDefault()
        if (!pending) onCancel()
      }}
    >
      <div className="grid min-w-0 gap-4">
        <h2 id={titleId}>{title}</h2>
        <p className="text-muted">{message}</p>
        {children}
        <div className="flex justify-end gap-2">
          <button className="btn btn-ghost" type="button" onClick={onCancel} disabled={pending}>
            Hủy
          </button>
          <button className="btn btn-primary" type="button" onClick={onConfirm} disabled={pending}>
            {confirmLabel}
          </button>
        </div>
      </div>
    </dialog>
  )
}
