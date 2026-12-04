import type { PagedResult } from '../../types/admin'

/** Nút chuyển trang; ẩn khi chỉ có một trang. Vẫn hiện nếu đang ở trang đã hết dữ liệu, để quay lại được. */
export function Pager({ label, result, onChange }: { label: string; result: PagedResult<unknown>; onChange: (page: number) => void }) {
  const { page, pageSize, totalCount } = result
  const pageCount = Math.max(1, Math.ceil(totalCount / pageSize))
  if (pageCount === 1 && page === 1) return null

  return (
    <nav className="mt-4 flex items-center justify-between gap-3" aria-label={label}>
      <button className="btn btn-ghost" type="button" onClick={() => onChange(page - 1)} disabled={page <= 1}>
        Trước
      </button>
      <span className="tabular-nums text-muted">
        Trang {page}/{pageCount}
      </span>
      <button className="btn btn-ghost" type="button" onClick={() => onChange(page + 1)} disabled={page >= pageCount}>
        Sau
      </button>
    </nav>
  )
}
