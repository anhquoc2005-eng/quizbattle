// @vitest-environment jsdom
import { act, cleanup, render, screen } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { AuthContextValue } from '../../components/AuthProvider'
import { AuthContext } from '../../components/authContext'
import { fakeHub, LOBBY_STATE } from '../../realtime/fakeHubConnection'
import { RoomLivePage } from './RoomLivePage'

vi.mock('@microsoft/signalr', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@microsoft/signalr')>()),
  HubConnectionBuilder: (await import('../../realtime/fakeHubConnection')).FakeHubConnectionBuilder,
}))
vi.mock('../../api/auth', () => ({ getMe: vi.fn() }))

const DELETED = 'Phòng đã bị quản trị viên xóa.'
const AUTH = {
  user: { id: 'u1', email: 'a@b.c', displayName: 'Alice', role: 'user' }, isLoading: false, logout: vi.fn(),
} as unknown as AuthContextValue

async function renderLive() {
  render(
    <AuthContext.Provider value={AUTH}>
      <MemoryRouter initialEntries={['/rooms/ABC123/live']}>
        <Routes>
          <Route path="/rooms/:code/live" element={<RoomLivePage />} />
        </Routes>
      </MemoryRouter>
    </AuthContext.Provider>,
  )
  await act(async () => undefined) // chờ kết nối và JoinRoom xong
}

beforeEach(() => fakeHub.reset())
afterEach(cleanup)

describe('RoomLivePage khi phòng bị xóa', () => {
  it.each([
    ['đã có RoomState', true],
    ['chưa có RoomState', false],
  ])('RoomDeleted_%s_ShowsMessageAndDashboardLinkInsteadOfLobby', async (_name, hasState) => {
    await renderLive()
    if (hasState) {
      act(() => fakeHub.last.emit('RoomState', LOBBY_STATE))
      expect(screen.getByRole('heading', { name: 'Phòng chờ' })).toBeTruthy()
    }

    act(() => fakeHub.last.emit('Error', { method: 'JoinRoom', code: 'not_found', message: DELETED }))

    expect(screen.getByRole('alert').textContent).toBe(DELETED)
    expect(screen.getByRole('link', { name: 'Về Phòng của tôi' }).getAttribute('href')).toBe('/dashboard')
    expect(screen.queryByRole('heading', { name: 'Phòng chờ' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Thử lại' })).toBeNull()
  })

  it('OtherError_KeepsLobbyAndShowsMessage', async () => {
    await renderLive()
    act(() => fakeHub.last.emit('RoomState', LOBBY_STATE))

    act(() => fakeHub.last.emit('Error', { method: 'StartGame', code: 'not_found', message: 'Không tìm thấy phòng.' }))

    expect(screen.getByRole('heading', { name: 'Phòng chờ' })).toBeTruthy()
    expect(screen.getByRole('alert').textContent).toContain('Không tìm thấy phòng.')
  })
})
