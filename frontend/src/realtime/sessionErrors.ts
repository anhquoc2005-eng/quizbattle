import type { GameError } from '../types/game'

/**
 * Chỉ xóa sessionToken đã lưu khi chính JoinRoom thất bại vì phiên sai/không tồn tại (unauthorized/not_found).
 * Lỗi tạm thời (conflict, unknown - DB chập chờn, mất mạng giữa chừng...) KHÔNG được xóa: nếu xóa nhầm,
 * người chơi bị đẩy về /join rồi gặp 409 vì phòng không còn Lobby nữa - mất quyền vào lại trận đang diễn ra.
 */
export function shouldDiscardSession(error: GameError): boolean {
  return isSessionReplaced(error) || (error.method === 'JoinRoom' && (error.code === 'unauthorized' || error.code === 'not_found'))
}

/**
 * Cùng tài khoản vừa vào lại phòng từ thiết bị khác: token của thiết bị này đã vô hiệu (mọi method, kể cả SubmitAnswer),
 * nên phải xóa phiên đã lưu và dừng tự kết nối lại - kết nối lại với token cũ chỉ bị từ chối tiếp.
 */
export function isSessionReplaced(error: GameError): boolean {
  return error.code === 'session_replaced'
}

/**
 * Phòng không còn (admin vừa xóa phòng chờ, kể cả khi đã nhận RoomState), hoặc mã sai / phòng của người khác. Server dùng
 * chung JoinRoom/not_found cho mọi trường hợp; kết nối lại không giải quyết được.
 */
export function isRoomDeleted(error: GameError): boolean {
  return error.method === 'JoinRoom' && error.code === 'not_found'
}

/** SignalR luôn thêm câu mở đầu nên chỉ có phần cuối là cố định (HubException mà server ném ra). */
const ACCOUNT_REJECTED_SUFFIX = 'HubException: ACCOUNT_REJECTED'

/**
 * invoke thất bại vì tài khoản bị từ chối (bị khóa, token cũ...), KHÔNG phải mất kết nối: sự kiện Error đã mang lý do để hiện.
 * Chuỗi thật từ client 10.0.11: "An unexpected error occurred invoking 'StartGame' on the server. HubException: ACCOUNT_REJECTED".
 */
export function isAccountRejected(error: unknown): boolean {
  return error instanceof Error && error.message.endsWith(ACCOUNT_REJECTED_SUFFIX)
}

/**
 * EndQuestion/NextQuestion bị conflict nghĩa là server (timer) vừa tự chuyển trước khi bấm tới nơi:
 * trạng thái đúng sẽ tới qua sự kiện, nên không hiện lỗi cho chủ phòng.
 */
export function shouldIgnoreError(error: GameError): boolean {
  return (error.method === 'EndQuestion' || error.method === 'NextQuestion') && error.code === 'conflict'
}
