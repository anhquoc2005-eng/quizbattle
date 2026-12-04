import { useCallback, useRef } from 'react'
import { getMe } from '../api/auth'

/**
 * Trả về hàm hỏi lại server xem tài khoản chủ phòng còn dùng được không. Cần hàm này vì client SignalR không cho đọc mã HTTP
 * khi kết nối thất bại. Gặp 401 thì client HTTP chung xóa phiên và ProtectedRoute đưa về đăng nhập; lỗi khác (mạng, 5xx) thì
 * giữ phiên để tiếp tục thử kết nối.
 *
 * Người chơi (có sessionToken) không bao giờ gọi: phiên của họ không phụ thuộc JWT trên cùng trình duyệt. Mỗi lúc chỉ có một
 * lời gọi, kể cả khi kết nối được tạo lại.
 */
export function useHostAccountCheck(isHost: boolean): () => void {
  const checkingRef = useRef(false)

  return useCallback(() => {
    if (!isHost || checkingRef.current) return

    checkingRef.current = true
    getMe()
      .catch(() => undefined)
      .finally(() => {
        checkingRef.current = false
      })
  }, [isHost])
}
