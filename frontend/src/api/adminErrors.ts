import { ApiError, describeApiError } from './apiError'

/** Mã lỗi (trường `code` trong ProblemDetails) cần câu riêng; các mã khác dùng tiêu đề tiếng Việt của server. */
const ADMIN_ERROR_MESSAGES: Record<string, string> = {
  ADMIN_RATE_LIMIT: 'Bạn thao tác quá nhanh (tối đa 60 lượt mỗi phút). Đợi một chút rồi thử lại.',
}

/** Không còn quyền quản trị: policy trả 403 không có code, thao tác ghi trả 403 admin_revoked. Không phải 401 nên phiên vẫn còn. */
export function isForbidden(error: unknown): boolean {
  return error instanceof ApiError && error.status === 403
}

// Câu mặc định của 502/503 nói về dịch vụ AI; ở trang quản trị, hai mã này đến từ proxy hoặc máy chủ.
const SERVER_BUSY = 'Máy chủ đang bận, thử lại sau ít phút.'

export function describeAdminError(error: unknown): string {
  const code = error instanceof ApiError ? error.problem?.code : undefined
  return (code && ADMIN_ERROR_MESSAGES[code]) || describeApiError(error, { 502: SERVER_BUSY, 503: SERVER_BUSY })
}

/** Server đã ghi nhận requestId này từ lần gửi trước (lần đó mất phản hồi). Không phải thất bại. */
export function isDuplicateRequest(error: unknown): boolean {
  return error instanceof ApiError && error.problem?.code === 'duplicate_request'
}

/** Mất mạng hoặc lỗi 5xx: không biết server đã áp dụng thao tác hay chưa. */
export function isUncertain(error: unknown): boolean {
  return !(error instanceof ApiError) || error.status >= 500
}
