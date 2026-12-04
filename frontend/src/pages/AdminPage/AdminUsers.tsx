import { useState, type FormEvent } from 'react'
import { adjustBalance, setUserLocked } from '../../api/admin'
import { describeAdminError } from '../../api/adminErrors'
import { ErrorRetry } from '../../components/ErrorRetry'
import { FormField } from '../../components/FormField'
import { useAdminUsers } from '../../hooks/useAdmin'
import { useAdminWrite } from '../../hooks/useAdminWrite'
import { useAuth } from '../../hooks/useAuth'
import type { AdminAdjustment, AdminUser } from '../../types/admin'
import { AdjustDialog } from './AdjustDialog'
import { AdminUserRow, USER_COLUMNS } from './AdminUserRow'
import { LockDialog } from './LockDialog'
import { Pager } from './Pager'
import { WriteResult } from './WriteResult'

const MAX_SEARCH_LENGTH = 100

/** adjustment = null: khóa hoặc mở khóa, ngược với trạng thái lúc mở hộp. */
interface UserWrite {
  user: AdminUser
  adjustment: AdminAdjustment | null
}

function sendUserWrite({ user, adjustment }: UserWrite, requestId: string) {
  return adjustment ? adjustBalance(user.id, adjustment, requestId) : setUserLocked(user.id, !user.isLocked, requestId)
}

function describeUserWrite({ user, adjustment }: UserWrite) {
  if (adjustment) return `Đã chỉnh số dư của ${user.displayName}.`
  return `Đã ${user.isLocked ? 'mở khóa' : 'khóa'} ${user.displayName}.`
}

/** Danh sách và tìm tài khoản. Chỉ tìm khi bấm nút hoặc Enter: mỗi admin chỉ có 60 request mỗi phút. */
export function AdminUsers() {
  const { user: me } = useAuth()
  const [input, setInput] = useState('')
  const [inputError, setInputError] = useState<string>()
  const [filter, setFilter] = useState({ search: '', page: 1 })
  const query = useAdminUsers(filter.search, filter.page)
  const write = useAdminWrite<UserWrite>({ send: sendUserWrite, describeDone: describeUserWrite })
  // Giữ target cả khi hộp đã đóng: gỡ <dialog> đang mở khỏi trang thì trình duyệt không trả tiêu điểm về nút đã mở.
  const [target, setTarget] = useState<{ user: AdminUser; dialog: 'lock' | 'adjust' } | null>(null)

  function openDialog(user: AdminUser, dialog: 'lock' | 'adjust') {
    setTarget({ user, dialog })
    write.open()
  }

  function handleSearch(event: FormEvent) {
    event.preventDefault()
    const search = input.trim()
    const error = search.length > MAX_SEARCH_LENGTH ? `Từ khóa tối đa ${MAX_SEARCH_LENGTH} ký tự.` : undefined
    setInputError(error)
    // Từ khóa mới thì về trang 1: trang đang xem có thể không tồn tại trong kết quả mới.
    if (!error) setFilter({ search, page: 1 })
  }

  // key theo requestId: mỗi lần mở là một hộp mới với ô nhập trống.
  const dialogProps = { open: write.isOpen, pending: write.isPending, error: write.dialogError, onCancel: write.close }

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
                  <AdminUserRow
                    key={user.id}
                    user={user}
                    isSelf={user.id === me?.id}
                    disabled={write.isBusy}
                    onLock={() => openDialog(user, 'lock')}
                    onAdjust={() => openDialog(user, 'adjust')}
                  />
                ))}
              </ul>
            </>
          )}
          <Pager label="Trang danh sách tài khoản" result={query.data} onChange={(page) => setFilter({ ...filter, page })} />
        </>
      )}

      {target?.dialog === 'lock' && (
        <LockDialog
          key={write.requestId}
          {...dialogProps}
          user={target.user}
          onConfirm={() => write.submit({ user: target.user, adjustment: null })}
        />
      )}
      {target?.dialog === 'adjust' && (
        <AdjustDialog
          key={write.requestId}
          {...dialogProps}
          user={target.user}
          uncertain={write.uncertain}
          onSubmit={(adjustment) => write.submit({ user: target.user, adjustment })}
          onBack={write.reset}
        />
      )}
      <WriteResult notice={write.pageNotice} error={write.pageError} onDismiss={write.reset} />
    </section>
  )
}
