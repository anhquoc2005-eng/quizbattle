import type { AdminActionEntry } from '../../types/admin'

const numberFormat = new Intl.NumberFormat('vi-VN')
const signedFormat = new Intl.NumberFormat('vi-VN', { signDisplay: 'always' })
const dateTimeFormat = new Intl.DateTimeFormat('vi-VN', { dateStyle: 'short', timeStyle: 'short' })

export function formatNumber(value: number): string {
  return numberFormat.format(value)
}

/** Luôn có dấu: +40 hoặc -15. */
export function formatSigned(value: number): string {
  return signedFormat.format(value)
}

export function formatDateTime(iso: string): string {
  return dateTimeFormat.format(new Date(iso))
}

/** Tên thao tác trong nhật ký, kèm số lượng nếu có. */
export function describeAction({ action, amount }: Pick<AdminActionEntry, 'action' | 'amount'>): string {
  switch (action) {
    case 'lock_user':
      return 'Khóa tài khoản'
    case 'unlock_user':
      return 'Mở khóa tài khoản'
    case 'delete_room':
      return 'Xóa phòng'
    case 'adjust_coins':
      return `Chỉnh Xu ${formatSigned(amount ?? 0)}`
    case 'adjust_xp':
      return `Chỉnh XP ${formatSigned(amount ?? 0)}`
  }
}
