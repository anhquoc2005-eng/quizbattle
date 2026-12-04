import type { RoomStatus } from './room'

/** Khớp PagedResult<T> ở QuizBattle.Application. */
export interface PagedResult<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
}

/** Khớp AdminStatsDto. */
export interface AdminStats {
  totalUsers: number
  roomsByStatus: { draft: number; lobby: number; inProgress: number; finished: number }
  finishedMatchesToday: number
  finishedMatchesLast7Days: number
  aiCallsToday: number
  practiceXpToday: number
}

/** Khớp AdminUserDto. */
export interface AdminUser {
  id: string
  email: string
  displayName: string
  role: 'user' | 'admin'
  isLocked: boolean
  lockedAt: string | null
  level: number
  totalXp: number
  coinBalance: number
  createdAt: string
}

/** Khớp AdminRoomDto. */
export interface AdminRoom {
  code: string
  topic: string
  status: RoomStatus
  hostDisplayName: string
  playerCount: number
  createdAt: string
}

/** Một lần chỉnh số dư. kind là phần đầu của đường dẫn (coin-adjustments, xp-adjustments), không nằm trong body. */
export interface AdminAdjustment {
  kind: 'coin' | 'xp'
  delta: number
  note: string
}

export type AdminActionType = 'lock_user' | 'unlock_user' | 'delete_room' | 'adjust_coins' | 'adjust_xp'

/** Khớp AdminActionDto. `targetDisplayName` null khi tài khoản đích đã bị xóa (hoặc dòng xóa phòng). */
export interface AdminActionEntry {
  id: string
  adminUserId: string
  adminDisplayName: string
  action: AdminActionType
  targetUserId: string | null
  targetDisplayName: string | null
  targetRoomCode: string | null
  amount: number | null
  note: string | null
  createdAt: string
}
