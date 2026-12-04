import { useState } from 'react'
import { describeAdminError } from '../../api/adminErrors'
import { ErrorRetry } from '../../components/ErrorRetry'
import { useAdminActions } from '../../hooks/useAdmin'
import type { AdminActionEntry } from '../../types/admin'
import { describeAction, formatDateTime } from './adminFormat'
import { Pager } from './Pager'

/** Nhật ký chỉ đọc, mới nhất trước. */
export function AdminActions() {
  const [page, setPage] = useState(1)
  const query = useAdminActions(page)

  return (
    <section className="card" aria-labelledby="admin-actions-title">
      <h2 id="admin-actions-title">Nhật ký</h2>
      {query.isPending && <p className="mt-3 text-muted">Đang tải…</p>}
      {query.isError && <ErrorRetry message={describeAdminError(query.error)} onRetry={() => void query.refetch()} />}
      {query.isSuccess && (
        <>
          {query.data.items.length === 0 ? (
            <p className="mt-3 rounded-[14px] border border-dashed border-control p-5 text-muted">Chưa có thao tác quản trị nào.</p>
          ) : (
            <ul className="mt-3 grid list-none gap-4 p-0">
              {query.data.items.map((entry) => (
                <ActionRow key={entry.id} entry={entry} />
              ))}
            </ul>
          )}
          <Pager label="Trang nhật ký" result={query.data} onChange={setPage} />
        </>
      )}
    </section>
  )
}

function ActionRow({ entry }: { entry: AdminActionEntry }) {
  return (
    <li className="grid min-w-0 gap-1">
      <p className="flex min-w-0 flex-wrap items-baseline gap-x-3">
        <span className="font-semibold tabular-nums">{describeAction(entry)}</span>
        {entry.targetRoomCode && <span className="tabular-nums text-accent">{entry.targetRoomCode}</span>}
        {entry.targetUserId &&
          (entry.targetDisplayName ? (
            <span className="name-truncate text-muted" title={`${entry.targetDisplayName} (${entry.targetUserId})`}>
              {entry.targetDisplayName}
            </span>
          ) : (
            // Tài khoản đích đã bị xóa: chỉ còn id, hiện phần đầu, đầy đủ ở title.
            <span className="tabular-nums text-muted" title={entry.targetUserId}>
              Tài khoản {entry.targetUserId.slice(0, 8)}
            </span>
          ))}
      </p>
      {entry.note && <p className="name-wrap">{entry.note}</p>}
      <p className="flex min-w-0 items-baseline gap-2 text-xs text-faint">
        <span className="name-truncate" title={entry.adminDisplayName}>
          {entry.adminDisplayName}
        </span>
        <time className="shrink-0 tabular-nums" dateTime={entry.createdAt}>
          {formatDateTime(entry.createdAt)}
        </time>
      </p>
    </li>
  )
}
