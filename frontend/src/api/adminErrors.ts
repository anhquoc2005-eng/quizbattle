import { ApiError, describeApiError } from './apiError'

/** Mã lỗi (trường `code` trong ProblemDetails) cần câu riêng; các mã khác dùng tiêu đề tiếng Việt của server. */
const ADMIN_ERROR_MESSAGES: Record<string, string> = {
  ADMIN_RATE_LIMIT: 'Bạn thao tác quá nhanh (tối đa 60 lượt mỗi phút). Đợi một chút rồi thử lại.',
}

/** Không còn quyền quản trị: policy trả 403 không có code, thao tác ghi trả 403 admin_revoked. Không phải 401 nên phiên vẫn còn. */
export function isForbidden(error: unknown): boolean {
  return error instanceof ApiError && error.status === 403
}

export function describeAdminError(error: unknown): string {
  const code = error instanceof ApiError ? error.problem?.code : undefined
  return (code && ADMIN_ERROR_MESSAGES[code]) || describeApiError(error)
}
