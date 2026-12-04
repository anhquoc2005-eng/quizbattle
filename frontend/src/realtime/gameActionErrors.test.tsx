// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import type { ReactElement } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { TEST_AVATAR } from '../avatar/avatarFixture'
import { PlayQuestion } from '../pages/PlayPage/PlayQuestion'
import { LiveLobby } from '../pages/RoomLivePage/LiveLobby'
import { LiveQuestion } from '../pages/RoomLivePage/LiveQuestion'
import { accountRejectedError, notConnectedError } from './fakeHubConnection'
import { GameConnectionContext } from './gameConnectionContext'
import type { GameConnectionContextValue } from './GameConnectionProvider'
import { initialGameState, type GameState } from './gameReducer'

vi.mock('../avatar/avatarRenderer', () => ({
  peekAvatarDataUri: vi.fn(() => 'data:image/svg+xml,x'),
  renderAvatarDataUri: vi.fn().mockResolvedValue('data:image/svg+xml,x'),
}))

const OFFLINE_TEXT = 'Mất kết nối, thử lại khi đã kết nối lại.'
const PLAYERS = [{ playerId: 'p1', displayName: 'An', score: 0, level: null, avatar: TEST_AVATAR, online: true }]
const questionState = (ended: boolean): GameState => ({
  ...initialGameState,
  status: 'InProgress',
  players: PLAYERS,
  currentQuestion: {
    questionId: 'q1', index: 0, total: 2, text: 'Câu hỏi', options: ['A1', 'B1', 'C1', 'D1'], startedAt: new Date().toISOString(),
    deadline: new Date(Date.now() + 60_000).toISOString(), ended, correctIndex: ended ? 0 : null, nextQuestionAt: null,
  },
})

// Cùng một quy tắc cho cả ba màn gọi invoke: bị từ chối thì KHÔNG báo mất kết nối (sự kiện Error đã hiện lý do), mất kết nối thì có.
const CASES: [name: string, method: string, button: string, screen: ReactElement][] = [
  ['LiveLobby', 'StartGame', 'Bắt đầu', <LiveLobby state={{ ...initialGameState, code: 'ABC123', status: 'Lobby', players: PLAYERS }} />],
  ['LiveQuestion', 'NextQuestion', 'Chuyển ngay', <LiveQuestion state={questionState(true)} />],
  ['PlayQuestion', 'SubmitAnswer', 'A1', <PlayQuestion state={questionState(false)} />],
]

async function clickWithFailure(button: string, element: ReactElement, error: Error) {
  const fail = vi.fn().mockRejectedValue(error)
  const value = { startGame: fail, endQuestion: fail, nextQuestion: fail, submitAnswer: fail } as unknown as GameConnectionContextValue
  render(
    <MemoryRouter>
      <GameConnectionContext.Provider value={value}>{element}</GameConnectionContext.Provider>
    </MemoryRouter>,
  )
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: button }))
  })
  expect(fail).toHaveBeenCalledTimes(1)
}

afterEach(cleanup)

describe('Lỗi invoke trên các màn chơi', () => {
  it.each(CASES)('%s_AccountRejected_DoesNotShowOffline', async (_name, method, button, element) => {
    await clickWithFailure(button, element, accountRejectedError(method))

    expect(screen.queryByText(OFFLINE_TEXT)).toBeNull()
    expect(screen.getByRole<HTMLButtonElement>('button', { name: button }).disabled).toBe(false) // nút mở lại
  })

  it.each(CASES)('%s_NotConnected_ShowsOffline', async (_name, _method, button, element) => {
    await clickWithFailure(button, element, notConnectedError())

    expect(screen.getByText(OFFLINE_TEXT)).toBeTruthy()
  })
})
