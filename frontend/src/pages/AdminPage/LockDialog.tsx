import { ConfirmDialog } from '../../components/ConfirmDialog'
import type { AdminUser } from '../../types/admin'

interface LockDialogProps {
  /** Tài khoản lúc mở hộp: isLocked quyết định đây là khóa hay mở khóa, không đổi theo dữ liệu tải lại sau đó. */
  user: AdminUser
  open: boolean
  pending: boolean
  error: string | null
  onConfirm: () => void
  onCancel: () => void
}

export function LockDialog({ user, open, pending, error, onConfirm, onCancel }: LockDialogProps) {
  const action = user.isLocked ? 'Mở khóa' : 'Khóa'
  return (
    <ConfirmDialog
      open={open}
      title={`${action} tài khoản`}
      message={
        user.isLocked
          ? 'Người này đăng nhập lại được. Các phiên cũ vẫn không dùng được.'
          : 'Người này bị đăng xuất khỏi mọi thiết bị và không đăng nhập được cho tới khi được mở khóa.'
      }
      confirmLabel={pending ? 'Đang gửi…' : action}
      pending={pending}
      onConfirm={onConfirm}
      onCancel={onCancel}
    >
      <p className="name-wrap rounded-[14px] bg-raised p-4 font-medium">
        {user.displayName}
        <span className="block text-muted">{user.email}</span>
      </p>
      {error && (
        <p className="text-negative" role="alert">
          {error}
        </p>
      )}
    </ConfirmDialog>
  )
}
