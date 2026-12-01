// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, cleanup, render, screen } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { loadPlayerSession, savePlayerSession } from '../../api/playerSession'
import { AuthProvider } from '../../components/AuthProvider'
import { fakeHub, LOBBY_STATE } from '../../realtime/fakeHubConnection'
import { JoinPage } from '../JoinPage/JoinPage'
import { PlayPage } from './PlayPage'

// Kết nối SignalR giả; PlayPage, JoinPage và phiên người chơi trong localStorage (jsdom) là thật.
vi.mock('@microsoft/signalr', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@microsoft/signalr')>()),
  HubConnectionBuilder: (await import('../../realtime/fakeHubConnection')).FakeHubConnectionBuilder,
}))
vi.mock('../../api/auth', () => ({ getMe: vi.fn(), login: vi.fn(), register: vi.fn() }))
vi.mock('../../api/game', () => ({ createPlayer: vi.fn() }))

const DELETED = 'Phòng đã bị quản trị viên xóa.'

async function renderPlay() {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={['/play/ABC123']}>
        <AuthProvider>
          <Routes>
            <Route path="/play/:code" element={<PlayPage />} />
            <Route path="/join" element={<JoinPage />} />
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  )
  await act(async () => undefined) // chờ kết nối và JoinRoom xong
}

beforeEach(() => {
  fakeHub.reset()
  localStorage.clear()
  savePlayerSession('ABC123', { playerId: 'p1', sessionToken: 'session-token' })
})
afterEach(cleanup)

describe('PlayPage khi phiên không còn dùng được', () => {
  it.each([
    ['đang ở phòng chờ', true],
    ['chưa nhận RoomState', false],
  ])('RoomDeleted_%s_GoesToJoinWithServerMessage', async (_name, hasState) => {
    await renderPlay()
    if (hasState) {
      act(() => fakeHub.last.emit('RoomState', { ...LOBBY_STATE, isHost: false, playerId: 'p1' }))
      expect(screen.getByRole('heading', { name: 'Đang chờ chủ phòng bắt đầu' })).toBeTruthy()
    }

    act(() => fakeHub.last.emit('Error', { method: 'JoinRoom', code: 'not_found', message: DELETED }))

    expect(await screen.findByRole('heading', { name: 'Vào phòng' })).toBeTruthy()
    expect(screen.getByRole('status').textContent).toBe(DELETED)
    expect(loadPlayerSession('ABC123')).toBeNull()
  })

  // Server dùng chung mã unauthorized cho cả ba lý do (GameService.JoinAsPlayerAsync), chỉ khác câu thông báo.
  it.each(['Tài khoản đã bị khóa.', 'Phiên không hợp lệ.', 'Phiên không khớp với phòng này.'])(
    'JoinUnauthorized_GoesToJoinWithServerReason: %s',
    async (message) => {
      await renderPlay()

      act(() => fakeHub.last.emit('Error', { method: 'JoinRoom', code: 'unauthorized', message }))

      expect(await screen.findByRole('heading', { name: 'Vào phòng' })).toBeTruthy()
      expect(screen.getByRole('status').textContent).toBe(message)
      expect(loadPlayerSession('ABC123')).toBeNull()
    },
  )

  it('OtherMethodNotFound_StaysInRoomAndKeepsSession', async () => {
    await renderPlay()
    act(() => fakeHub.last.emit('RoomState', { ...LOBBY_STATE, isHost: false, playerId: 'p1' }))

    act(() => fakeHub.last.emit('Error', { method: 'SubmitAnswer', code: 'not_found', message: 'Không tìm thấy người chơi.' }))

    expect(screen.getByRole('heading', { name: 'Đang chờ chủ phòng bắt đầu' })).toBeTruthy()
    expect(loadPlayerSession('ABC123')).not.toBeNull()
  })
})
