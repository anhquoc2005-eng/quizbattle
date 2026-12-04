import type { ReactNode } from 'react'
import { useAuth } from '../hooks/useAuth'
import { NotFoundPage } from '../pages/NotFoundPage/NotFoundPage'

/**
 * Đặt bên trong ProtectedRoute (đã lo phần đang tải và chưa đăng nhập). Không phải admin thì thấy trang không tìm thấy. Chỉ
 * ẩn giao diện: sửa role trong localStorage vẫn bị server trả 403.
 */
export function AdminRoute({ children }: { children: ReactNode }) {
  const { user } = useAuth()
  return user?.role === 'admin' ? children : <NotFoundPage />
}
