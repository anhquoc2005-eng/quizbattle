import { useState, type FormEvent } from 'react'
import { describeAdminError } from '../../api/adminErrors'
import { ErrorRetry } from '../../components/ErrorRetry'
import { FormField } from '../../components/FormField'
import { useAdminUsers } from '../../hooks/useAdmin'
import { AdminUserRow, USER_COLUMNS } from './AdminUserRow'
import { Pager } from './Pager'

const MAX_SEARCH_LENGTH = 100

/** Danh sách và tìm tài khoản. Chỉ tìm khi bấm nút hoặc Enter: mỗi admin chỉ có 60 request mỗi phút. */
export function AdminUsers() {
  const [input, setInput] = useState('')
  const [inputError, setInputError] = useState<string>()
  const [filter, setFilter] = useState({ search: '', page: 1 })
  const query = useAdminUsers(filter.search, filter.page)

  function handleSearch(event: FormEvent) {
    event.preventDefault()
    const search = input.trim()
    const error = search.length > MAX_SEARCH_LENGTH ? `Từ khóa tối đa ${MAX_SEARCH_LENGTH} ký tự.` : undefined
    setInputError(error)
    // Từ khóa mới thì về trang 1: trang đang xem có thể không tồn tại trong kết quả mới.
    if (!error) setFilter({ search, page: 1 })
  }

  return (
    <section className="card" aria-labelledby="admin-users-title">
      <h2 id="admin-users-title">Tài khoản</h2>
      <form className="mt-3 grid items-end gap-3 min-[641px]:grid-cols-[minmax(0,1fr)_auto]" role="search" onSubmit={handleSearch}>
        <FormField id="admin-user-search" label="Tìm theo email hoặc tên" value={input} onChange={setInput} error={inputError} />
        <button className="btn btn-primary" type="submit">
          Tìm
        </button>
      </form>

      {query.isPending && <p className="mt-4 text-muted">Đang tải…</p>}
      {query.isError && <ErrorRetry message={describeAdminError(query.error)} onRetry={() => void query.refetch()} />}
      {query.isSuccess && (
        <>
          {query.data.items.length === 0 ? (
            <p className="mt-4 rounded-[14px] border border-dashed border-control p-5 text-muted">Không có tài khoản nào phù hợp.</p>
          ) : (
            <>
              {/* taste-skill-ignore: CLAUDE.md quy định border-rule dùng cho đầu bảng */}
              <div className={`mt-4 hidden gap-x-4 border-b border-rule px-1 pb-2 text-xs text-faint min-[1024px]:grid ${USER_COLUMNS}`} aria-hidden="true">
                <span>Tài khoản</span>
                <span>Cấp và XP</span>
                <span>Xu</span>
                <span>Trạng thái</span>
              </div>
              <ul className="mt-2 grid list-none p-0">
                {query.data.items.map((user) => (
                  <AdminUserRow key={user.id} user={user} />
                ))}
              </ul>
            </>
          )}
          <Pager label="Trang danh sách tài khoản" result={query.data} onChange={(page) => setFilter({ ...filter, page })} />
        </>
      )}
    </section>
  )
}
