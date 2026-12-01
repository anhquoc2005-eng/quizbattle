import { useReducer, useState } from 'react'
import { Classroom } from '../../components/Classroom'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { canConfirm, confirmReducer, initialConfirmState } from '../../components/confirmReducer'
import { Countdown } from '../../components/Countdown'
import { Leaderboard } from '../../components/Leaderboard'
import { NextQuestionIn } from '../../components/NextQuestionIn'
import type { GameState } from '../../realtime/gameReducer'
import { isAccountRejected } from '../../realtime/sessionErrors'
import { useGameConnection } from '../../realtime/useGameConnection'

export function LiveQuestion({ state }: { state: GameState }) {
  const { endQuestion, nextQuestion } = useGameConnection()
  const [pending, setPending] = useState(false)
  const [offline, setOffline] = useState(false)
  const [confirm, dispatchConfirm] = useReducer(confirmReducer, initialConfirmState)
  const question = state.currentQuestion

  if (!question) {
    return null
  }

  const progress = state.answerProgress
  const isLast = question.index === question.total - 1

  const runAction = async (action: () => Promise<void>) => {
    setPending(true)
    setOffline(false)
    try {
      await action()
    } catch (error) {
      // Lỗi nghiệp vụ về qua sự kiện Error. invoke chỉ ném khi mất kết nối, hoặc khi tài khoản bị từ chối (Error đã hiện lý do).
      if (!isAccountRejected(error)) setOffline(true)
    } finally {
      setPending(false)
    }
  }

  // Hộp tự đóng khi câu đã ended/đổi câu (activeId null/khác), và khi đó Đồng ý không gửi lệnh nữa.
  const activeId = question.ended ? null : question.questionId
  const confirmOpen = canConfirm(confirm, activeId)
  const handleConfirmEnd = () => {
    dispatchConfirm({ type: 'cancel' })
    if (confirmOpen) void runAction(endQuestion)
  }
  const handleNext = () => runAction(nextQuestion)

  return (
    <section className="card grid gap-4">
      <p className="text-xs text-faint">
        Câu {question.index + 1}/{question.total}
      </p>
      <h1>{question.text}</h1>
      {!question.ended && <Countdown deadline={question.deadline} offsetMs={state.clockOffsetMs} totalSeconds={state.questionTimeLimitSeconds} />}

      <ul className="grid list-none gap-2 p-0 sm:grid-cols-2">
        {question.options.map((option, index) => {
          const isCorrect = question.ended && index === question.correctIndex
          return (
            <li key={index} className={`rounded-[14px] border px-4 py-3 ${isCorrect ? 'border-positive' : 'border-control'}`}>
              {option}
              {isCorrect && <span className="ml-2 text-xs font-semibold text-positive">Đáp án đúng</span>}
            </li>
          )
        })}
      </ul>

      {!question.ended && (
        <p className="text-muted">
          Đã trả lời {progress?.answeredCount ?? 0}/{progress?.totalPlayers ?? state.players.length}
        </p>
      )}

      {offline && <p className="error" role="alert">Mất kết nối, thử lại khi đã kết nối lại.</p>}

      {!question.ended ? (
        <>
          <button
            className="btn btn-primary justify-self-start"
            type="button"
            onClick={() => dispatchConfirm({ type: 'open', targetId: question.questionId })}
            disabled={pending}
          >
            {pending ? 'Đang kết thúc…' : 'Kết thúc sớm'}
          </button>
          <ConfirmDialog
            open={confirmOpen}
            title="Kết thúc câu hỏi sớm?"
            message="Người chơi chưa trả lời sẽ không được tính điểm cho câu này."
            confirmLabel="Kết thúc"
            onCancel={() => dispatchConfirm({ type: 'cancel' })}
            onConfirm={handleConfirmEnd}
          />
        </>
      ) : (
        <>
          <button className="btn btn-primary justify-self-start" type="button" onClick={handleNext} disabled={pending}>
            {pending ? 'Đang chuyển…' : isLast ? 'Xem kết quả ngay' : 'Chuyển ngay'}
          </button>
          {question.nextQuestionAt && (
            <NextQuestionIn
              label={isLast ? 'Tự kết thúc trận sau' : 'Tự chuyển câu sau'}
              nextQuestionAt={question.nextQuestionAt}
              offsetMs={state.clockOffsetMs}
            />
          )}
        </>
      )}

      {/* "Lớp" nằm dưới "bảng" (thẻ câu hỏi) và các nút điều khiển: 50 người không đẩy nút ra ngoài màn 1366×768. */}
      <Classroom
        players={state.players}
        round={{ ended: question.ended, answeredPlayerIds: state.answeredPlayerIds, correctPlayerIds: state.correctPlayerIds }}
      />

      {question.ended && (
        <div className="grid gap-3 border-t border-rule pt-4">
          <h2>Bảng xếp hạng</h2>
          <Leaderboard entries={state.leaderboard} />
        </div>
      )}
    </section>
  )
}
