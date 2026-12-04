import { describeAdminError } from '../../api/adminErrors'
import { ErrorRetry } from '../../components/ErrorRetry'
import { useAdminStats } from '../../hooks/useAdmin'
import type { AdminStats as Stats } from '../../types/admin'
import { ROOM_STATUS_LABEL } from '../../types/room'
import { formatNumber } from './adminFormat'

/** Thống kê chỉ đọc, ngày tính theo giờ Việt Nam. Không có trạng thái rỗng: số 0 vẫn là kết quả thật. */
export function AdminStats() {
  const query = useAdminStats()

  return (
    <section className="card" aria-labelledby="admin-stats-title">
      <h2 id="admin-stats-title">Thống kê</h2>
      {query.isPending && <p className="mt-3 text-muted">Đang tải…</p>}
      {query.isError && <ErrorRetry message={describeAdminError(query.error)} onRetry={() => void query.refetch()} />}
      {query.isSuccess && (
        <>
          <Figures items={activityOf(query.data)} columns="min-[861px]:grid-cols-5" />
          <h3 className="mt-6 text-muted">Số phòng theo trạng thái</h3>
          <Figures items={roomsOf(query.data)} columns="min-[861px]:grid-cols-5" />
        </>
      )}
    </section>
  )
}

type Figure = [label: string, value: number]

function activityOf(stats: Stats): Figure[] {
  return [
    ['Tài khoản', stats.totalUsers],
    ['Trận xong hôm nay', stats.finishedMatchesToday],
    ['Trận xong 7 ngày', stats.finishedMatchesLast7Days],
    ['Lượt AI hôm nay', stats.aiCallsToday],
    ['XP ôn tập hôm nay', stats.practiceXpToday],
  ]
}

function roomsOf({ roomsByStatus }: Stats): Figure[] {
  return [
    [ROOM_STATUS_LABEL.Draft, roomsByStatus.draft],
    [ROOM_STATUS_LABEL.Lobby, roomsByStatus.lobby],
    [ROOM_STATUS_LABEL.InProgress, roomsByStatus.inProgress],
    [ROOM_STATUS_LABEL.Finished, roomsByStatus.finished],
  ]
}

function Figures({ items, columns }: { items: Figure[]; columns: string }) {
  return (
    <dl className={`mt-3 grid grid-cols-2 gap-4 ${columns}`}>
      {items.map(([label, value]) => (
        <div key={label} className="min-w-0">
          <dt className="text-muted">{label}</dt>
          <dd className="text-xl font-semibold tabular-nums">{formatNumber(value)}</dd>
        </div>
      ))}
    </dl>
  )
}
