import type { AdminActionEntry, AdminRoom, AdminStats, AdminUser, PagedResult } from '../../types/admin'

// CHỈ DÙNG TRONG TEST: dữ liệu mẫu đúng kiểu của trang quản trị.

export const ADMIN_ID = 'aaaaaaaa-0000-0000-0000-000000000001'

export const STATS: AdminStats = {
  totalUsers: 1234567,
  roomsByStatus: { draft: 9, lobby: 1, inProgress: 0, finished: 19 },
  finishedMatchesToday: 2,
  finishedMatchesLast7Days: 14,
  aiCallsToday: 37,
  practiceXpToday: 85,
}

export function adminUser(overrides: Partial<AdminUser> = {}): AdminUser {
  return {
    id: 'bbbbbbbb-0000-0000-0000-000000000002', email: 'an@test.local', displayName: 'An', role: 'user', isLocked: false,
    lockedAt: null, level: 3, totalXp: 640, coinBalance: 125, createdAt: '2026-11-01T00:00:00Z', ...overrides,
  }
}

export function adminRoom(overrides: Partial<AdminRoom> = {}): AdminRoom {
  return {
    code: 'ABC234', topic: 'Lịch sử Việt Nam', status: 'Lobby', hostDisplayName: 'Chủ phòng', playerCount: 4,
    createdAt: '2026-11-30T05:00:00Z', ...overrides,
  }
}

export function adminAction(overrides: Partial<AdminActionEntry> = {}): AdminActionEntry {
  return {
    id: 'cccccccc-0000-0000-0000-000000000003', adminUserId: ADMIN_ID, adminDisplayName: 'Quản trị', action: 'adjust_coins',
    targetUserId: 'bbbbbbbb-0000-0000-0000-000000000002', targetDisplayName: null, targetRoomCode: null, amount: -15, note: 'Hoàn tác thưởng sai',
    createdAt: '2026-12-01T05:00:00Z', ...overrides,
  }
}

export function paged<T>(items: T[], overrides: Partial<PagedResult<T>> = {}): PagedResult<T> {
  return { items, page: 1, pageSize: 20, totalCount: items.length, ...overrides }
}
