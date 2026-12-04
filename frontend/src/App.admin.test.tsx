// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { clearAuth, loadAuth, saveAuth } from './api/tokenStorage'
import { App } from './App'
import { AuthProvider } from './components/AuthProvider'
import { adminAction, adminUser, paged, STATS } from './pages/AdminPage/adminFixtures'
import type { AuthUser } from './types/auth'

// Chỉ giả lập fetch. Route, ProtectedRoute, AdminRoute, AuthProvider, API client và localStorage (jsdom) đều là thật.
const fetchMock = vi.fn<typeof fetch>()
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status })

const adminCalls = () => fetchMock.mock.calls.map(([url]) => String(url)).filter((url) => url.includes('/api/admin/'))

/** Trả lời theo đường dẫn. admin.status đổi được giữa chừng để giả lập quyền bị thu rồi cấp lại. */
function serve(me: AuthUser, admin: { status: number }) {
  fetchMock.mockImplementation(async (input) => {
    const path = new URL(String(input)).pathname
    if (path === '/api/auth/me') return json(200, me)
    if (admin.status !== 200) return json(admin.status, { title: 'Forbidden', status: admin.status })
    if (path === '/api/admin/stats') return json(200, STATS)
    if (path === '/api/admin/users') return json(200, paged([adminUser()]))
    return json(200, paged([adminAction()]))
  })
}

function renderAdminRoute(user: AuthUser | null, admin = { status: 200 }) {
  if (user) {
    saveAuth({ token: 'jwt', expiresAt: new Date(Date.now() + 60_000).toISOString(), user })
    serve(user, admin)
  }
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <MemoryRouter initialEntries={['/admin']}>
        <AuthProvider>
          <App />
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  )
}

const USER: AuthUser = { id: 'u1', email: 'a@b.c', displayName: 'Alice', role: 'user' }
const ADMIN: AuthUser = { ...USER, role: 'admin' }

beforeEach(() => {
  localStorage.clear()
  fetchMock.mockReset()
  vi.stubGlobal('fetch', fetchMock)
})
afterEach(() => {
  cleanup()
  clearAuth()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('Route /admin', () => {
  it('Admin_SeesPage', async () => {
    renderAdminRoute(ADMIN)

    expect(await screen.findByRole('heading', { name: 'Quản trị' })).toBeTruthy()
    expect(await screen.findByText('1.234.567')).toBeTruthy()
  })

  it('NormalUser_SeesNotFoundAndCallsNoAdminApi', async () => {
    renderAdminRoute(USER)

    expect(await screen.findByRole('heading', { name: 'Không tìm thấy trang' })).toBeTruthy()
    expect(adminCalls()).toEqual([])
  })

  it('RoleIsTakenFromServer_NotFromStoredSession', async () => {
    saveAuth({ token: 'jwt', expiresAt: new Date(Date.now() + 60_000).toISOString(), user: ADMIN }) // localStorage tự nhận là admin
    serve(USER, { status: 200 })
    renderAdminRoute(null)

    expect(await screen.findByRole('heading', { name: 'Không tìm thấy trang' })).toBeTruthy()
    expect(adminCalls()).toEqual([])
  })

  it('SignedOut_GoesToLogin', async () => {
    renderAdminRoute(null)

    expect(await screen.findByRole('heading', { name: 'Đăng nhập chủ phòng' })).toBeTruthy()
  })
})

describe('Mất quyền quản trị giữa phiên', () => {
  it('Forbidden_ShowsMessageKeepsSession_AndRecheckLoadsPageAgain', async () => {
    const admin = { status: 403 }
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {})
    renderAdminRoute(ADMIN, admin)

    expect((await screen.findByRole('alert')).textContent).toBe('Bạn không còn quyền quản trị.')
    expect(screen.queryByRole('region', { name: 'Tài khoản' })).toBeNull()
    expect(loadAuth()?.token).toBe('jwt') // không đăng xuất
    expect(screen.getByRole('button', { name: 'Đăng xuất' })).toBeTruthy()

    admin.status = 200
    fireEvent.click(screen.getByRole('button', { name: 'Kiểm tra lại' }))

    expect(await screen.findByText('1.234.567')).toBeTruthy()
    expect(screen.queryByRole('alert')).toBeNull()
    expect(consoleError.mock.calls).toEqual([]) // các phần hiện lại không được làm AdminPage cập nhật giữa lúc render
  })
})
