import { AppHeader } from '../../components/AppHeader'
import { useAdminRevoked } from '../../hooks/useAdmin'
import { AdminActions } from './AdminActions'
import { AdminRooms } from './AdminRooms'
import { AdminStats } from './AdminStats'
import { AdminUsers } from './AdminUsers'

/**
 * Trang quản trị (bọc bởi ProtectedRoute + AdminRoute). Mất quyền giữa phiên thì báo rõ chứ không đăng xuất: phiên đăng nhập
 * vẫn hợp lệ, chỉ quyền admin bị thu.
 */
export function AdminPage() {
  const { revoked, recheck } = useAdminRevoked()

  return (
    <>
      <AppHeader current="admin" />

      {/*
        Mọi nút trong trang, kể cả trong hộp thoại, cao ít nhất 44px. Không dùng min-h-11: 1rem ở đây là 14px nên chỉ được
        38.5px. .btn-ghost không có kiểu disabled chung nên đặt luôn ở đây.
      */}
      <main className="col grid gap-3.5 py-6 pb-12 [&_.btn]:min-h-[44px] [&_.btn-ghost:disabled]:cursor-not-allowed [&_.btn-ghost:disabled]:text-faint">
        <h1>Quản trị</h1>
        {revoked ? (
          <section className="card grid justify-items-start gap-4">
            <p className="text-negative" role="alert">
              Bạn không còn quyền quản trị.
            </p>
            <button className="btn btn-ghost" type="button" onClick={recheck}>
              Kiểm tra lại
            </button>
          </section>
        ) : (
          <>
            <AdminStats />
            <AdminUsers />
            <AdminRooms />
            <AdminActions />
          </>
        )}
      </main>
    </>
  )
}
