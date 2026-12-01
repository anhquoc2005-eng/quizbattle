import type { AdminActionEntry, AdminRoom, AdminStats, AdminUser, PagedResult } from '../types/admin'
import { request } from './client'

export function getAdminStats(): Promise<AdminStats> {
  return request<AdminStats>('/api/admin/stats')
}

export function getAdminUsers(search: string, page: number): Promise<PagedResult<AdminUser>> {
  return request<PagedResult<AdminUser>>(`/api/admin/users?${new URLSearchParams({ search, page: String(page) })}`)
}

export function getAdminRoom(code: string): Promise<AdminRoom> {
  return request<AdminRoom>(`/api/admin/rooms/${encodeURIComponent(code)}`)
}

export function getAdminActions(page: number): Promise<PagedResult<AdminActionEntry>> {
  return request<PagedResult<AdminActionEntry>>(`/api/admin/actions?page=${page}`)
}
