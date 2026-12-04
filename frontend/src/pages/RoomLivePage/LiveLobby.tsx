import { useState } from 'react'
import { Link } from 'react-router'
import { Classroom } from '../../components/Classroom'
import { RoomCodeBoxes } from '../../components/RoomCodeBoxes'
import type { GameState } from '../../realtime/gameReducer'
import { isAccountRejected } from '../../realtime/sessionErrors'
import { useGameConnection } from '../../realtime/useGameConnection'

export function LiveLobby({ state }: { state: GameState }) {
  const { startGame } = useGameConnection()
  const [starting, setStarting] = useState(false)
  const [offline, setOffline] = useState(false)
  const code = state.code ?? ''

  async function handleStart() {
    setStarting(true)
    setOffline(false)
    try {
      await startGame()
    } catch (error) {
      // Lỗi nghiệp vụ về qua sự kiện Error. invoke chỉ ném khi mất kết nối, hoặc khi tài khoản bị từ chối (Error đã hiện lý do).
      if (!isAccountRejected(error)) setOffline(true)
    } finally {
      setStarting(false)
    }
  }

  return (
    <section className="card grid gap-4">
      <div className="grid gap-3">
        <h1>Phòng chờ</h1>
        <RoomCodeBoxes chars={code.split('')} label={`Mã phòng ${code}`} />
        <p className="text-muted">
          Người chơi vào tại{' '}
          <Link className="underline" to={`/join?code=${code}`}>
            /join?code={code}
          </Link>
        </p>
      </div>

      <div>
        <h2 className="mb-2">Người chơi ({state.players.length})</h2>
        <Classroom players={state.players} />
      </div>

      {offline && <p className="error" role="alert">Mất kết nối, thử lại khi đã kết nối lại.</p>}

      <button
        className="btn btn-primary justify-self-start"
        type="button"
        onClick={handleStart}
        disabled={state.players.length === 0 || starting}
      >
        {starting ? 'Đang bắt đầu…' : 'Bắt đầu'}
      </button>
    </section>
  )
}
