// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { getMe } from '../api/auth'
import { accountRejectedError, fakeHub, notConnectedError } from './fakeHubConnection'
import { GameConnectionProvider } from './GameConnectionProvider'
import { useGameConnection } from './useGameConnection'

vi.mock('@microsoft/signalr', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@microsoft/signalr')>()),
  HubConnectionBuilder: (await import('./fakeHubConnection')).FakeHubConnectionBuilder,
}))
vi.mock('../api/auth', () => ({ getMe: vi.fn() }))

const ME = { id: 'u1', email: 'a@b.c', displayName: 'Alice', role: 'user' as const }

function Probe() {
  const { connectionStatus, startGame, endQuestion, nextQuestion, submitAnswer, reconnect } = useGameConnection()
  const [thrown, setThrown] = useState('')
  const run = (action: () => Promise<unknown>) => () => void action().catch((e: Error) => setThrown(e.message))
  return (
    <div>
      <p>trạng thái: {connectionStatus}</p>
      <p>lỗi: {thrown}</p>
      <button type="button" onClick={run(startGame)}>StartGame</button>
      <button type="button" onClick={run(endQuestion)}>EndQuestion</button>
      <button type="button" onClick={run(nextQuestion)}>NextQuestion</button>
      <button type="button" onClick={run(() => submitAnswer('q1', 0))}>SubmitAnswer</button>
      <button type="button" onClick={reconnect}>reconnect</button>
    </div>
  )
}

/** Không truyền sessionToken là chủ phòng; có sessionToken là người chơi. */
const renderProvider = (sessionToken?: string) =>
  render(
    <GameConnectionProvider code="ABC123" sessionToken={sessionToken}>
      <Probe />
    </GameConnectionProvider>,
  )

/** Chờ mọi promise đang dở chạy xong, để khẳng định được một việc KHÔNG xảy ra. */
const settle = () => act(async () => new Promise((resolve) => setTimeout(resolve, 0)))
const expectStatus = (status: string) => expect(screen.getByText(`trạng thái: ${status}`)).toBeTruthy()

beforeEach(() => {
  fakeHub.reset()
  vi.mocked(getMe).mockReset().mockResolvedValue(ME)
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
})

describe('JoinRoom', () => {
  it('FirstJoin_HostRejected_ChecksAccountAndIsNotDisconnected', async () => {
    fakeHub.configure = (c) => c.onInvoke.mockRejectedValue(accountRejectedError('JoinRoom'))
    renderProvider()
    await settle()

    expectStatus('connected')
    expect(getMe).toHaveBeenCalledTimes(1)
  })

  it('FirstJoin_PlayerRejected_NeverChecksAccount', async () => {
    fakeHub.configure = (c) => c.onInvoke.mockRejectedValue(accountRejectedError('JoinRoom'))
    renderProvider('session-token')
    await settle()

    expectStatus('connected')
    expect(getMe).not.toHaveBeenCalled()
  })

  it('FirstJoin_ConnectionDropsMidCall_StaysReconnecting', async () => {
    fakeHub.configure = (c) =>
      c.onInvoke.mockImplementation(async () => {
        c.dropConnection()
        throw new Error('Invocation canceled due to the underlying connection being closed.')
      })
    renderProvider()
    await settle()

    expectStatus('reconnecting')
  })

  it('FirstJoin_OtherErrorWhileConnected_IsDisconnected', async () => {
    fakeHub.configure = (c) => c.onInvoke.mockRejectedValue(new Error('lỗi khác'))
    renderProvider()
    await settle()

    expectStatus('disconnected')
    expect(getMe).not.toHaveBeenCalled()
  })

  it('JoinAfterReconnect_HostRejected_ChecksAccountWithoutUnhandledRejection', async () => {
    const unhandled = vi.fn()
    process.on('unhandledRejection', unhandled)
    try {
      renderProvider()
      await settle()
      expect(getMe).not.toHaveBeenCalled()

      fakeHub.last.onInvoke.mockRejectedValue(accountRejectedError('JoinRoom'))
      act(() => fakeHub.last.dropConnection())
      act(() => fakeHub.last.restoreConnection())
      await settle()

      expect(unhandled).not.toHaveBeenCalled()
      expect(getMe).toHaveBeenCalledTimes(1)
      expectStatus('connected')
    } finally {
      process.off('unhandledRejection', unhandled)
    }
  })

  it('JoinAfterReconnect_OtherError_IsDisconnectedInsteadOfLookingConnected', async () => {
    renderProvider()
    await settle()

    fakeHub.last.onInvoke.mockRejectedValue(new Error('lỗi khác'))
    act(() => fakeHub.last.dropConnection())
    act(() => fakeHub.last.restoreConnection())
    await settle()

    expectStatus('disconnected')
  })
})

describe('Kết nối thất bại', () => {
  async function failStartTwice(sessionToken?: string) {
    vi.useFakeTimers()
    fakeHub.configure = (c) => c.start.mockRejectedValueOnce(new Error('x')).mockRejectedValueOnce(new Error('x'))
    renderProvider(sessionToken)
    await act(() => vi.advanceTimersByTimeAsync(2_000)) // các lần thử cách nhau 0 giây rồi 2 giây
    expect(fakeHub.last.start).toHaveBeenCalledTimes(3)
    expectStatus('connected')
  }

  it('Start_HostFailsTwice_ChecksAccountAfterEachFailure', async () => {
    await failStartTwice()
    expect(getMe).toHaveBeenCalledTimes(2)
  })

  it('Start_PlayerFailsTwice_NeverChecksAccount', async () => {
    await failStartTwice('session-token')
    expect(getMe).not.toHaveBeenCalled()
  })

  it('AutoReconnect_Host_ChecksOnlyAfterAFailedAttempt', async () => {
    renderProvider()
    await settle()

    // Vừa rớt mạng, chưa thử nối lại lần nào: retryReason đã có giá trị nhưng chưa có gì để nghi ngờ tài khoản.
    expect(fakeHub.last.askRetryDelay(0)).toBe(0)
    expect(getMe).not.toHaveBeenCalled()

    expect(fakeHub.last.askRetryDelay(1)).toBe(2_000) // vẫn theo nhịp của retryPolicy
    expect(getMe).toHaveBeenCalledTimes(1)
  })

  it('AutoReconnect_Player_NeverChecksAccount', async () => {
    renderProvider('session-token')
    await settle()

    expect(fakeHub.last.askRetryDelay(1)).toBe(2_000)
    expect(getMe).not.toHaveBeenCalled()
  })

  it('AccountCheck_OnlyOneAtATime_EvenAfterManualReconnect', async () => {
    let finishCheck: () => void = () => undefined
    vi.mocked(getMe).mockImplementation(() => new Promise((resolve) => (finishCheck = () => resolve(ME))))
    renderProvider()
    await settle()

    fakeHub.last.askRetryDelay(1)
    fakeHub.last.askRetryDelay(2)
    fireEvent.click(screen.getByRole('button', { name: 'reconnect' }))
    await settle()
    expect(fakeHub.connections).toHaveLength(2)
    fakeHub.last.askRetryDelay(1) // kết nối mới, lời gọi cũ vẫn chưa xong
    expect(getMe).toHaveBeenCalledTimes(1)

    finishCheck()
    await settle()
    fakeHub.last.askRetryDelay(2)
    expect(getMe).toHaveBeenCalledTimes(2) // xong rồi thì lần sau được kiểm lại
  })
})

describe('Lệnh khi đã vào phòng', () => {
  it.each(['StartGame', 'EndQuestion', 'NextQuestion'])('%s_HostRejected_ChecksAccountAndRethrows', async (method) => {
    renderProvider()
    await settle()
    const error = accountRejectedError(method)
    fakeHub.last.onInvoke.mockRejectedValue(error)

    fireEvent.click(screen.getByRole('button', { name: method }))

    await waitFor(() => expect(screen.getByText(`lỗi: ${error.message}`)).toBeTruthy())
    expect(fakeHub.last.onInvoke).toHaveBeenLastCalledWith(method)
    expect(getMe).toHaveBeenCalledTimes(1)
    expectStatus('connected')
  })

  it('StartGame_NotConnected_RethrowsWithoutCheckingAccount', async () => {
    renderProvider()
    await settle()
    fakeHub.last.onInvoke.mockRejectedValue(notConnectedError())

    fireEvent.click(screen.getByRole('button', { name: 'StartGame' }))

    await waitFor(() => expect(screen.getByText(`lỗi: ${notConnectedError().message}`)).toBeTruthy())
    expect(getMe).not.toHaveBeenCalled()
  })

  it('SubmitAnswer_PlayerRejected_RethrowsWithoutCheckingAccount', async () => {
    renderProvider('session-token')
    await settle()
    const error = accountRejectedError('SubmitAnswer')
    fakeHub.last.onInvoke.mockRejectedValue(error)

    fireEvent.click(screen.getByRole('button', { name: 'SubmitAnswer' }))

    await waitFor(() => expect(screen.getByText(`lỗi: ${error.message}`)).toBeTruthy())
    expect(getMe).not.toHaveBeenCalled()
  })
})
