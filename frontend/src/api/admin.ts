import type { AdminActionEntry, AdminAdjustment, AdminRoom, AdminStats, AdminUser, PagedResult } from '../types/admin'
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

// Các lời gọi ghi. requestId sinh một lần khi mở hộp thoại: server chỉ áp dụng mỗi mã một lần nên gửi lại không bị tính đôi.

export function setUserLocked(userId: string, locked: boolean, requestId: string): Promise<void> {
  return post(`/api/admin/users/${userId}/${locked ? 'lock' : 'unlock'}`, { requestId })
}

export function adjustBalance(userId: string, { kind, delta, note }: AdminAdjustment, requestId: string): Promise<void> {
  return post(`/api/admin/users/${userId}/${kind}-adjustments`, { requestId, delta, note })
}

export function deleteAdminRoom(code: string, requestId: string): Promise<void> {
  return request<void>(`/api/admin/rooms/${encodeURIComponent(code)}?requestId=${requestId}`, { method: 'DELETE' })
}

// Bỏ qua body trả về (số dư mới): sau khi ghi, trang tải lại dữ liệu từ server.
function post(path: string, body: object): Promise<void> {
  return request<void>(path, { method: 'POST', body: JSON.stringify(body) })
}
