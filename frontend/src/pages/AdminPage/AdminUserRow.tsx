import type { AdminUser } from '../../types/admin'
import { formatNumber } from './adminFormat'

/** Cột của danh sách trên desktop; dòng tiêu đề và từng dòng dùng chung để thẳng hàng. Trên điện thoại mỗi dòng xếp dọc như thẻ. */
export const USER_COLUMNS = 'min-[1024px]:grid-cols-[minmax(0,1fr)_150px_110px_80px_250px]'

interface AdminUserRowProps {
  user: AdminUser
  /** Dòng của chính admin: server cấm tự khóa và tự chỉnh số dư, nên không có nút. */
  isSelf: boolean
  /** Có thao tác ghi đang gửi. */
  disabled: boolean
  onLock: () => void
  onAdjust: () => void
}

export function AdminUserRow({ user, isSelf, disabled, onLock, onAdjust }: AdminUserRowProps) {
  const lockLabel = user.isLocked ? 'Mở khóa' : 'Khóa'
  return (
    <li className={`grid min-w-0 gap-x-4 gap-y-1 rounded-[14px] px-1 py-3 min-[1024px]:items-center ${USER_COLUMNS}`}>
      <div className="min-w-0">
        <p className="flex min-w-0 items-baseline gap-2">
          <span className="name-truncate font-semibold" title={user.displayName}>
            {user.displayName}
          </span>
          {user.role === 'admin' && <span className="shrink-0 text-xs text-faint">Quản trị viên</span>}
        </p>
        <p className="name-truncate text-muted" title={user.email}>
          {user.email}
        </p>
      </div>
      <p className="tabular-nums text-muted">
        Cấp {user.level}, {formatNumber(user.totalXp)} XP
      </p>
      <p className="tabular-nums text-muted">{formatNumber(user.coinBalance)} Xu</p>
      <p className={user.isLocked ? 'text-negative' : 'text-muted'}>{user.isLocked ? 'Đã khóa' : 'Hoạt động'}</p>
      {isSelf ? (
        <p className="text-faint">Tài khoản của bạn</p>
      ) : (
        // Nhãn kèm tên để trình đọc màn hình phân biệt các dòng.
        <div className="mt-2 flex flex-wrap gap-2 min-[1024px]:mt-0">
          <button className="btn btn-ghost" type="button" aria-label={`${lockLabel} ${user.displayName}`} disabled={disabled} onClick={onLock}>
            {lockLabel}
          </button>
          <button
            className="btn btn-ghost"
            type="button"
            aria-label={`Chỉnh số dư ${user.displayName}`}
            disabled={disabled}
            onClick={onAdjust}
          >
            Chỉnh số dư
          </button>
        </div>
      )}
    </li>
  )
}
