/** Khớp với UserDto ở QuizBattle.Application/Auth. */
export interface AuthUser {
  id: string
  email: string
  displayName: string
  /**
   * Chỉ để ẩn/hiện giao diện, server luôn tự kiểm quyền. Phiên lưu từ bản cũ có thể THIẾU trường này lúc chạy, nên luôn so
   * `=== 'admin'`, không so `!== 'user'`.
   */
  role: 'user' | 'admin'
}

/** Khớp với AuthResponse ở QuizBattle.Application/Auth. */
export interface AuthResponse {
  token: string
  expiresAt: string
  user: AuthUser
}
