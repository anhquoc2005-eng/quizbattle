// @vitest-environment jsdom
import { cleanup, render, screen, waitFor } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { clearAuth, loadAuth, saveAuth } from '../api/tokenStorage'
import { AuthProvider } from '../components/AuthProvider'
import { ProtectedRoute } from '../components/ProtectedRoute'
import { accountRejectedError, fakeHub } from './fakeHubConnection'
import { GameConnectionProvider } from './GameConnectionProvider'

// Chỉ giả lập fetch và kết nối SignalR. AuthProvider, ProtectedRoute, API client và localStorage (jsdom) đều là thật, để chứng
// minh phiên đăng nhập THẬT SỰ bị xóa hoặc được giữ.
vi.mock('@microsoft/signalr', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@microsoft/signalr')>()),
  HubConnectionBuilder: (await import('./fakeHubConnection')).FakeHubConnectionBuilder,
}))

const USER = { id: 'u1', email: 'a@b.c', displayName: 'Alice', role: 'user' as const }
const fetchMock = vi.fn<typeof fetch>()
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status })

function renderHostRoom() {
  return render(
    <MemoryRouter initialEntries={['/rooms/ABC123/live']}>
      <AuthProvider>
        <Routes>
          <Route
            path="/rooms/:code/live"
            element={
              <ProtectedRoute>
                <GameConnectionProvider code="ABC123">
                  <p>màn chủ phòng</p>
                </GameConnectionProvider>
              </ProtectedRoute>
            }
          />
          <Route path="/login" element={<p>trang đăng nhập</p>} />
        </Routes>
      </AuthProvider>
    </MemoryRouter>,
  )
}

beforeEach(() => {
  fakeHub.reset()
  localStorage.clear()
  saveAuth({ token: 'jwt', expiresAt: new Date(Date.now() + 60_000).toISOString(), user: USER })
  // Lời gọi đầu là AuthProvider xác nhận phiên lúc mở trang; các lời gọi sau do từng test quyết định.
  fetchMock.mockReset().mockResolvedValueOnce(json(200, USER))
  vi.stubGlobal('fetch', fetchMock)
})
afterEach(() => {
  cleanup()
  clearAuth()
  vi.unstubAllGlobals()
})

describe('Phiên đăng nhập của chủ phòng', () => {
  it('StartFails_MeReturns401_ClearsSessionAndGoesToLogin', async () => {
    fakeHub.configure = (c) => c.start.mockRejectedValue(new Error('negotiate thất bại'))
    fetchMock.mockImplementation(async () => json(401, { title: 'Unauthorized' }))

    renderHostRoom()

    expect(await screen.findByText('trang đăng nhập')).toBeTruthy()
    expect(loadAuth()).toBeNull()
  })

  it('JoinRejected_MeReturns401_ClearsSessionAndGoesToLogin', async () => {
    fakeHub.configure = (c) => c.onInvoke.mockRejectedValue(accountRejectedError('JoinRoom'))
    fetchMock.mockImplementation(async () => json(401, { title: 'Unauthorized' }))

    renderHostRoom()

    expect(await screen.findByText('trang đăng nhập')).toBeTruthy()
    expect(loadAuth()).toBeNull()
  })

  it.each([
    ['lỗi mạng', () => Promise.reject(new TypeError('Failed to fetch'))],
    ['lỗi 500', async () => json(500, { title: 'Lỗi' })],
  ])('StartFails_%s_KeepsSessionAndKeepsRetrying', async (_name, respond) => {
    fakeHub.configure = (c) => c.start.mockRejectedValue(new Error('không kết nối được'))
    fetchMock.mockImplementation(respond)

    renderHostRoom()

    // Lần thử thứ hai chạy ngay. Đã hỏi /me sau lần thất bại (lời gọi đầu là lúc mở trang) mà phiên vẫn còn.
    await waitFor(() => expect(fakeHub.last.start.mock.calls.length).toBeGreaterThanOrEqual(2))
    await waitFor(() => expect(fetchMock.mock.calls.length).toBeGreaterThanOrEqual(2))
    await Promise.allSettled(fetchMock.mock.results.map((r) => r.value as Promise<Response>))
    await new Promise((resolve) => setTimeout(resolve, 0)) // để phần xử lý sau fetch chạy xong
    expect(loadAuth()?.token).toBe('jwt')
    expect(screen.getByText('màn chủ phòng')).toBeTruthy()
  })
})
