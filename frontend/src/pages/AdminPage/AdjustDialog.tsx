import { useEffect, useRef, useState, type MouseEvent, type ReactNode } from 'react'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { FormField } from '../../components/FormField'
import type { AdminAdjustment, AdminUser } from '../../types/admin'
import { validateAdjustment, type AdjustmentErrors } from '../../validation/adminAdjustment'
import { formatSigned } from './adminFormat'

const KIND_LABEL: Record<AdminAdjustment['kind'], string> = { coin: 'Xu', xp: 'XP' }

interface AdjustDialogProps {
  user: AdminUser
  open: boolean
  pending: boolean
  /** Chưa rõ lần gửi trước đã được áp dụng chưa: chỉ cho gửi lại y nguyên hoặc hủy. */
  uncertain: boolean
  error: string | null
  onSubmit: (adjustment: AdminAdjustment) => void
  /** Quay lại bước nhập: bỏ lỗi của lần gửi trước. */
  onBack: () => void
  onCancel: () => void
}

/** Chỉnh Xu/XP qua hai bước: nhập, rồi xem lại đủ người nhận, loại, số lượng và ghi chú. Chỉ bước hai mới gửi. */
export function AdjustDialog({ user, open, pending, uncertain, error, onSubmit, onBack, onCancel }: AdjustDialogProps) {
  const [kind, setKind] = useState<AdminAdjustment['kind']>('coin')
  const [delta, setDelta] = useState('')
  const [note, setNote] = useState('')
  const [errors, setErrors] = useState<AdjustmentErrors>({})
  const [review, setReview] = useState<AdminAdjustment | null>(null)
  const reviewRef = useRef<HTMLDListElement>(null)

  // Đưa tiêu điểm khỏi nút xác nhận: giữ phím Enter không gửi luôn, và trình đọc màn hình đọc phần xem lại.
  useEffect(() => {
    if (review) reviewRef.current?.focus()
  }, [review])

  function handleConfirm(event: MouseEvent) {
    if (review) {
      // Cú bấm thứ hai của một lần bấm đúp vào "Tiếp tục" rơi đúng nút này; bỏ qua để admin kịp xem lại.
      if (event.detail <= 1) onSubmit(review)
      return
    }
    const result = validateAdjustment(delta, note)
    if ('errors' in result) {
      setErrors(result.errors)
      return
    }
    setErrors({})
    setReview({ kind, ...result.value })
  }

  // Sửa ô nào thì bỏ lỗi của ô đó; không kiểm lại khi đang gõ, chỉ kiểm đủ khi bấm Tiếp tục.
  function clearError(field: keyof AdjustmentErrors) {
    setErrors((prev) => ({ ...prev, [field]: undefined }))
  }

  function handleBack() {
    setReview(null)
    onBack()
  }

  return (
    <ConfirmDialog
      open={open}
      title="Chỉnh số dư"
      message={review ? 'Kiểm tra lại trước khi gửi.' : 'Số âm để trừ. Ghi chú được lưu trong nhật ký.'}
      confirmLabel={!review ? 'Tiếp tục' : pending ? 'Đang gửi…' : 'Xác nhận'}
      pending={pending}
      onConfirm={handleConfirm}
      onCancel={onCancel}
    >
      {review ? (
        <>
          <dl ref={reviewRef} className="grid gap-3 rounded-[14px] bg-raised p-4" tabIndex={-1}>
            <ReviewItem label="Người nhận">
              {user.displayName}
              <span className="block text-muted">{user.email}</span>
            </ReviewItem>
            <ReviewItem label="Loại">{KIND_LABEL[review.kind]}</ReviewItem>
            <ReviewItem label="Số lượng">{formatSigned(review.delta)}</ReviewItem>
            <ReviewItem label="Ghi chú">{review.note}</ReviewItem>
          </dl>
          {error && (
            <p className="text-negative" role="alert">
              {error}
            </p>
          )}
          <button className="btn btn-ghost justify-self-start" type="button" onClick={handleBack} disabled={pending || uncertain}>
            Quay lại sửa
          </button>
        </>
      ) : (
        <>
          <p className="name-wrap font-semibold">{user.displayName}</p>
          <fieldset className="flex gap-6 border-0 p-0">
            <legend className="mb-1 font-medium">Loại</legend>
            {(['coin', 'xp'] as const).map((value) => (
              <label key={value} className="flex min-h-[44px] items-center gap-2">
                <input
                  className="size-5 shrink-0"
                  type="radio"
                  name="admin-adjust-kind"
                  checked={kind === value}
                  onChange={() => {
                    setKind(value)
                    clearError('delta')
                  }}
                />
                {KIND_LABEL[value]}
              </label>
            ))}
          </fieldset>
          <FormField
            id="admin-adjust-delta"
            label="Số lượng"
            autoComplete="off"
            value={delta}
            onChange={(value) => {
              setDelta(value)
              clearError('delta')
            }}
            error={errors.delta}
          />
          <FormField
            id="admin-adjust-note"
            label="Ghi chú"
            autoComplete="off"
            value={note}
            onChange={(value) => {
              setNote(value)
              clearError('note')
            }}
            error={errors.note}
          />
        </>
      )}
    </ConfirmDialog>
  )
}

function ReviewItem({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs text-muted">{label}</dt>
      <dd className="name-wrap m-0 font-medium tabular-nums">{children}</dd>
    </div>
  )
}
