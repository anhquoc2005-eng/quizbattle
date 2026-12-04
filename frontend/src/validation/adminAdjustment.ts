// Khớp AdminService ở backend để báo lỗi nhanh. Server vẫn kiểm lại và quyết định cuối cùng.

const MAX_ADJUSTMENT = 10_000
const MIN_NOTE_LENGTH = 3
const MAX_NOTE_LENGTH = 200

export interface AdjustmentErrors {
  delta?: string
  note?: string
}

export interface ValidAdjustment {
  delta: number
  note: string
}

/** Ô số lượng là chuỗi người dùng gõ, ví dụ "50", "+50" hoặc "-15". Trả về giá trị đã chuẩn hóa hoặc lỗi của từng ô. */
export function validateAdjustment(rawDelta: string, rawNote: string): { value: ValidAdjustment } | { errors: AdjustmentErrors } {
  const trimmedDelta = rawDelta.trim()
  const delta = /^[+-]?\d+$/.test(trimmedDelta) ? Number(trimmedDelta) : NaN
  const note = rawNote.trim()
  const errors: AdjustmentErrors = {}

  // Viết theo chiều "hợp lệ khi" để NaN cũng bị từ chối.
  if (!(delta !== 0 && delta >= -MAX_ADJUSTMENT && delta <= MAX_ADJUSTMENT)) {
    errors.delta = 'Số lượng là số nguyên khác 0, từ -10000 đến 10000.'
  }
  if (note.length < MIN_NOTE_LENGTH || note.length > MAX_NOTE_LENGTH) {
    errors.note = `Ghi chú dài ${MIN_NOTE_LENGTH}–${MAX_NOTE_LENGTH} ký tự.`
  }

  return errors.delta || errors.note ? { errors } : { value: { delta, note } }
}
