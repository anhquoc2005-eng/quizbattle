import { keepPreviousData, notifyManager, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useSyncExternalStore } from 'react'
import { getAdminActions, getAdminRoom, getAdminStats, getAdminUsers } from '../api/admin'
import { isForbidden } from '../api/adminErrors'

/** Mọi truy vấn quản trị nằm dưới key này, để làm mới hoặc xóa cùng lúc. */
export const ADMIN_KEY = ['admin'] as const

export function useAdminStats() {
  return useQuery({ queryKey: [...ADMIN_KEY, 'stats'], queryFn: getAdminStats })
}

// keepPreviousData: khi đổi trang, giữ dữ liệu cũ tới lúc có dữ liệu mới để danh sách không giật.
export function useAdminUsers(search: string, page: number) {
  return useQuery({
    queryKey: [...ADMIN_KEY, 'users', search, page],
    queryFn: () => getAdminUsers(search, page),
    placeholderData: keepPreviousData,
  })
}

export function useAdminActions(page: number) {
  return useQuery({
    queryKey: [...ADMIN_KEY, 'actions', page],
    queryFn: () => getAdminActions(page),
    placeholderData: keepPreviousData,
  })
}

/** code = null là chưa tra cứu phòng nào. */
export function useAdminRoom(code: string | null) {
  return useQuery({
    queryKey: [...ADMIN_KEY, 'room', code],
    queryFn: () => getAdminRoom(code ?? ''),
    enabled: code !== null,
  })
}

/**
 * true khi một truy vấn quản trị bất kỳ bị 403 (quyền vừa bị thu). Suy ra từ cache của TanStack Query, không lưu bản sao.
 * recheck xóa các kết quả cũ để trang tải lại từ đầu.
 */
export function useAdminRevoked(): { revoked: boolean; recheck: () => void } {
  const queryClient = useQueryClient()
  const cache = queryClient.getQueryCache()
  const revoked = useSyncExternalStore(
    // batchCalls hoãn thông báo: cache đổi ngay khi component con render lần đầu, báo thẳng thì React cảnh báo.
    useCallback((onChange: () => void) => cache.subscribe(notifyManager.batchCalls(onChange)), [cache]),
    () => cache.findAll({ queryKey: ADMIN_KEY }).some((query) => isForbidden(query.state.error)),
  )
  return { revoked, recheck: () => queryClient.removeQueries({ queryKey: ADMIN_KEY }) }
}
