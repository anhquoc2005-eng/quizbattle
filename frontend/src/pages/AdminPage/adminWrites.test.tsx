// @vitest-environment jsdom
import { onlineManager, QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { adjustBalance, deleteAdminRoom, getAdminActions, getAdminRoom, getAdminStats, getAdminUsers, setUserLocked } from '../../api/admin'
import { ApiError } from '../../api/apiError'
import type { AuthContextValue } from '../../components/AuthProvider'
import { AuthContext } from '../../components/authContext'
import { ADMIN_ID, adminAction, adminRoom, adminUser, paged, STATS } from './adminFixtures'
import { AdminPage } from './AdminPage'

vi.mock('../../api/admin')

const AN = adminUser()
const BINH = adminUser({ id: 'dddddddd-0000-0000-0000-000000000004', displayName: 'Bình', email: 'binh@test.local', isLocked: true })
const ME = adminUser({ id: ADMIN_ID, displayName: 'Sếp', email: 'admin@test.local', role: 'admin' })
const DUPLICATE = new ApiError(409, { title: 'Yêu cầu này đã được ghi nhận.', code: 'duplicate_request' })
const DUPLICATE_NOTICE = 'Thao tác này đã được ghi nhận trước đó. Xem nhật ký để biết chi tiết.'
const AUTH = {
  user: { id: ADMIN_ID, email: ME.email, displayName: ME.displayName, role: 'admin' }, isLoading: false, logout: vi.fn(),
} as unknown as AuthContextValue

async function renderPage() {
  // Giống main.tsx ở chỗ quan trọng: mặc định của app cho mutation KHÔNG tắt thử lại, nên test bắt được nếu hook quên retry: false.
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: 2, retryDelay: 1 } } })
  render(
    <QueryClientProvider client={client}>
      <AuthContext.Provider value={AUTH}>
        <MemoryRouter>
          <AdminPage />
        </MemoryRouter>
      </AuthContext.Provider>
    </QueryClientProvider>,
  )
  await screen.findByText('An')
}

const button = (name: string) => screen.getByRole<HTMLButtonElement>('button', { name })
const dialog = () => within(screen.getByRole('dialog'))
const dialogButton = (name: string) => dialog().getByRole<HTMLButtonElement>('button', { name })
const click = (element: HTMLElement) => fireEvent.click(element, { detail: 1 })

/**
 * Kiểm "chưa gửi" sau khi chờ một nhịp. TanStack Query gọi mutationFn bất đồng bộ, kiểm ngay sau cú bấm thì lúc nào cũng xanh.
 */
async function expectNotSent(api: (...args: never[]) => unknown) {
  await act(() => new Promise((resolve) => setTimeout(resolve, 20)))
  expect(api).not.toHaveBeenCalled()
}

/** Promise do test tự kết thúc, để dừng ở trạng thái đang gửi. */
function deferred() {
  let resolve!: () => void
  let reject!: (error: unknown) => void
  const promise = new Promise<void>((res, rej) => ([resolve, reject] = [res, rej]))
  return { promise, resolve, reject }
}

function fillAdjustment(delta: string, note: string) {
  fireEvent.change(dialog().getByLabelText('Số lượng'), { target: { value: delta } })
  fireEvent.change(dialog().getByLabelText('Ghi chú'), { target: { value: note } })
}

function openAdjustReview(delta = '100', note = 'Bù thưởng') {
  click(button('Chỉnh số dư An'))
  fillAdjustment(delta, note)
  click(dialogButton('Tiếp tục'))
}

async function openRoomDialog() {
  fireEvent.change(screen.getByLabelText('Mã phòng'), { target: { value: 'ABC234' } })
  click(button('Tra cứu'))
  click(await screen.findByRole('button', { name: 'Xóa phòng' }))
}

beforeEach(() => {
  vi.mocked(getAdminStats).mockReset().mockResolvedValue(STATS)
  vi.mocked(getAdminUsers).mockReset().mockResolvedValue(paged([ME, AN, BINH]))
  vi.mocked(getAdminActions).mockReset().mockResolvedValue(paged([adminAction()]))
  vi.mocked(getAdminRoom).mockReset().mockResolvedValue(adminRoom())
  vi.mocked(setUserLocked).mockReset().mockResolvedValue(undefined)
  vi.mocked(adjustBalance).mockReset().mockResolvedValue(undefined)
  vi.mocked(deleteAdminRoom).mockReset().mockResolvedValue(undefined)

  // jsdom không có showModal/close. Như trình duyệt: "close" phát SAU khi đóng, kể cả khi chính code gọi close().
  HTMLDialogElement.prototype.showModal = function () {
    this.open = true
  }
  HTMLDialogElement.prototype.close = function () {
    this.open = false
    setTimeout(() => act(() => void fireEvent(this, new Event('close'))))
  }
})
afterEach(() => {
  cleanup()
  onlineManager.setOnline(true)
})

describe('Quyền và bước xác nhận', () => {
  it('OwnRow_HasNoLockOrAdjustButton', async () => {
    await renderPage()

    const [mine, an] = within(screen.getByRole('region', { name: 'Tài khoản' })).getAllByRole('listitem')
    expect(within(mine!).queryAllByRole('button')).toEqual([])
    expect(within(mine!).getByText('Tài khoản của bạn')).toBeTruthy()
    expect(within(an!).getAllByRole('button')).toHaveLength(2)
  })

  it('Lock_AsksFirst_ShowsWho_AndSendsOnlyAfterConfirm', async () => {
    await renderPage()

    click(button('Khóa An'))
    await expectNotSent(setUserLocked)
    expect(dialog().getByRole('heading', { name: 'Khóa tài khoản' })).toBeTruthy()
    expect(dialog().getByText('an@test.local')).toBeTruthy()
    click(dialogButton('Khóa'))

    expect(await screen.findByText('Đã khóa An.')).toBeTruthy()
    expect(setUserLocked).toHaveBeenCalledExactlyOnceWith(AN.id, true, expect.stringMatching(/^[0-9a-f-]{36}$/))
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('Unlock_SendsUnlock_ForLockedUser', async () => {
    await renderPage()

    click(button('Mở khóa Bình'))
    click(dialogButton('Mở khóa'))

    expect(await screen.findByText('Đã mở khóa Bình.')).toBeTruthy()
    expect(setUserLocked).toHaveBeenCalledExactlyOnceWith(BINH.id, false, expect.any(String))
  })

  it('Cancel_SendsNothing', async () => {
    await renderPage()

    click(button('Khóa An'))
    click(dialogButton('Hủy'))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await expectNotSent(setUserLocked)
  })

  it('InProgressRoom_HasReasonInsteadOfDeleteButton', async () => {
    vi.mocked(getAdminRoom).mockResolvedValue(adminRoom({ status: 'InProgress' }))
    await renderPage()
    fireEvent.change(screen.getByLabelText('Mã phòng'), { target: { value: 'ABC234' } })
    click(button('Tra cứu'))

    expect(await screen.findByText('Phòng đang thi đấu nên chưa xóa được.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Xóa phòng' })).toBeNull()
  })

  it('DeleteRoom_AsksFirst_ThenSendsAndClearsLookup', async () => {
    await renderPage()
    await openRoomDialog()
    await expectNotSent(deleteAdminRoom)
    expect(dialog().getByRole('heading', { name: 'Xóa phòng ABC234' })).toBeTruthy()

    click(dialogButton('Xóa phòng'))

    expect(await screen.findByText('Đã xóa phòng ABC234.')).toBeTruthy()
    expect(deleteAdminRoom).toHaveBeenCalledExactlyOnceWith('ABC234', expect.any(String))
    expect(screen.getByText('Nhập mã phòng để xem thông tin.')).toBeTruthy()
  })
})

describe('Chỉnh số dư', () => {
  it('FirstStep_InvalidInput_ShowsErrorsAndStays', async () => {
    await renderPage()
    click(button('Chỉnh số dư An'))
    fillAdjustment('0', 'ab')
    click(dialogButton('Tiếp tục'))

    expect(dialog().getByText(/Số lượng là số nguyên khác 0/)).toBeTruthy()
    expect(dialog().getByText(/Ghi chú dài/)).toBeTruthy()
    expect(dialog().queryByRole('button', { name: 'Xác nhận' })).toBeNull()
    await expectNotSent(adjustBalance)
  })

  it('EditingAField_ClearsOnlyThatFieldsError_WithoutValidatingWhileTyping', async () => {
    await renderPage()
    click(button('Chỉnh số dư An'))
    fillAdjustment('0', 'ab')
    click(dialogButton('Tiếp tục'))
    const deltaError = /Số lượng là số nguyên khác 0/
    const noteError = /Ghi chú dài/

    // Vẫn sai nhưng không kiểm khi đang gõ: lỗi delta mất, lỗi note còn.
    fireEvent.change(dialog().getByLabelText('Số lượng'), { target: { value: 'x' } })
    expect(dialog().queryByText(deltaError)).toBeNull()
    expect(dialog().getByText(noteError)).toBeTruthy()

    fireEvent.change(dialog().getByLabelText('Ghi chú'), { target: { value: 'a' } })
    expect(dialog().queryByText(noteError)).toBeNull()

    // Bấm Tiếp tục kiểm lại đủ cả hai ô.
    click(dialogButton('Tiếp tục'))
    expect(dialog().getByText(deltaError)).toBeTruthy()
    expect(dialog().getByText(noteError)).toBeTruthy()

    // Đổi Loại cũng bỏ lỗi delta, giữ lỗi note.
    click(dialog().getByLabelText('XP'))
    expect(dialog().queryByText(deltaError)).toBeNull()
    expect(dialog().getByText(noteError)).toBeTruthy()
    await expectNotSent(adjustBalance)
  })

  it('SecondStep_ShowsRecipientKindAmountAndNote_ThenSendsExactlyThat', async () => {
    await renderPage()
    click(button('Chỉnh số dư An'))
    click(dialog().getByLabelText('XP'))
    fillAdjustment('-1500', '  Trừ XP gian lận  ')
    click(dialogButton('Tiếp tục'))
    await expectNotSent(adjustBalance)

    const items = dialog().getAllByRole('term').map((term) => [term.textContent, term.nextElementSibling!.textContent])
    expect(items).toEqual([
      ['Người nhận', 'Anan@test.local'],
      ['Loại', 'XP'],
      ['Số lượng', '-1.500'],
      ['Ghi chú', 'Trừ XP gian lận'],
    ])
    click(dialogButton('Xác nhận'))

    expect(await screen.findByText('Đã chỉnh số dư của An.')).toBeTruthy()
    expect(adjustBalance).toHaveBeenCalledExactlyOnceWith(
      AN.id, { kind: 'xp', delta: -1500, note: 'Trừ XP gian lận' }, expect.any(String),
    )
  })

  it('DoubleClickOnContinue_DoesNotSend_AndFocusLeavesConfirmButton', async () => {
    await renderPage()
    openAdjustReview()

    fireEvent.click(dialogButton('Xác nhận'), { detail: 2 }) // cú thứ hai của lần bấm đúp vào "Tiếp tục"

    await expectNotSent(adjustBalance)
    expect((document.activeElement as HTMLElement).tagName).toBe('DL')
  })

  it('BusinessError_CanGoBackEditAndResendWithSameRequestId', async () => {
    vi.mocked(adjustBalance).mockRejectedValueOnce(new ApiError(409, { title: 'Người dùng không đủ Xu để trừ.', code: 'insufficient_balance' }))
    await renderPage()
    openAdjustReview('-500')
    click(dialogButton('Xác nhận'))
    expect((await dialog().findByRole('alert')).textContent).toBe('Người dùng không đủ Xu để trừ.')

    click(dialogButton('Quay lại sửa'))
    fillAdjustment('-5', 'Bù thưởng')
    click(dialogButton('Tiếp tục'))
    await waitFor(() => expect(dialog().queryByRole('alert')).toBeNull()) // không còn lỗi của lần gửi trước
    click(dialogButton('Xác nhận'))

    expect(await screen.findByText('Đã chỉnh số dư của An.')).toBeTruthy()
    const [first, second] = vi.mocked(adjustBalance).mock.calls
    expect(second![1].delta).toBe(-5)
    expect(second![2]).toBe(first![2])
  })

  it('Reopen_StartsWithEmptyForm', async () => {
    await renderPage()
    click(button('Chỉnh số dư An'))
    fillAdjustment('100', 'Bù thưởng')
    click(dialogButton('Hủy'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    click(button('Chỉnh số dư An'))

    expect(dialog().getByLabelText<HTMLInputElement>('Số lượng').value).toBe('')
    expect(dialog().getByLabelText<HTMLInputElement>('Ghi chú').value).toBe('')
  })
})

describe('RequestId và gửi lại', () => {
  it('ResendInSameDialog_ReusesRequestId_ReopenUsesNewOne', async () => {
    vi.mocked(setUserLocked).mockRejectedValue(new ApiError(429, { title: 'x', code: 'ADMIN_RATE_LIMIT' }))
    await renderPage()
    click(button('Khóa An'))
    click(dialogButton('Khóa'))
    await dialog().findByText(/60 lượt/)
    click(dialogButton('Khóa'))
    await waitFor(() => expect(setUserLocked).toHaveBeenCalledTimes(2))
    await waitFor(() => expect(dialogButton('Hủy').disabled).toBe(false))
    click(dialogButton('Hủy'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    click(button('Khóa An'))
    expect(dialog().queryByRole('alert')).toBeNull()
    click(dialogButton('Khóa'))
    await waitFor(() => expect(setUserLocked).toHaveBeenCalledTimes(3))

    const ids = vi.mocked(setUserLocked).mock.calls.map((call) => call[2])
    expect(ids[1]).toBe(ids[0])
    expect(ids[2]).not.toBe(ids[0])
  })

  it.each(['khóa tài khoản', 'xóa phòng'])('DuplicateRequest_IsReportedAsRecorded_NotFailure: %s', async (kind) => {
    vi.mocked(setUserLocked).mockRejectedValue(DUPLICATE)
    vi.mocked(deleteAdminRoom).mockRejectedValue(DUPLICATE)
    await renderPage()
    if (kind === 'xóa phòng') {
      await openRoomDialog()
      click(dialogButton('Xóa phòng'))
    } else {
      click(button('Khóa An'))
      click(dialogButton('Khóa'))
    }

    expect(await screen.findByText(DUPLICATE_NOTICE)).toBeTruthy()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.queryByRole('alert')).toBeNull()
    await waitFor(() => expect(getAdminActions).toHaveBeenCalledTimes(2)) // nhật ký được tải lại
    if (kind === 'xóa phòng') expect(screen.getByText('Nhập mã phòng để xem thông tin.')).toBeTruthy()
  })

  it.each([
    ['thành công', null],
    ['lỗi nghiệp vụ', new ApiError(409, { title: 'Tài khoản đã bị khóa từ trước.', code: 'already_locked' })],
    ['lỗi mạng', new TypeError('Failed to fetch')],
  ])('AfterWrite_ReloadsStatsUsersAndLog: %s', async (_label, error) => {
    if (error) vi.mocked(setUserLocked).mockRejectedValue(error)
    await renderPage()
    click(button('Khóa An'))
    click(dialogButton('Khóa'))

    await waitFor(() => {
      for (const api of [getAdminStats, getAdminUsers, getAdminActions]) expect(api).toHaveBeenCalledTimes(2)
    })
  })

  it('OtherConflict_IsShownInDialog', async () => {
    vi.mocked(setUserLocked).mockRejectedValue(new ApiError(409, { title: 'Tài khoản đã bị khóa từ trước.', code: 'already_locked' }))
    await renderPage()
    click(button('Khóa An'))
    click(dialogButton('Khóa'))

    expect((await dialog().findByRole('alert')).textContent).toBe('Tài khoản đã bị khóa từ trước.')
  })

  it('ServerError_IsNotRetriedAutomatically', async () => {
    vi.mocked(setUserLocked).mockRejectedValue(new ApiError(500, { title: 'Lỗi máy chủ.' }))
    await renderPage()
    click(button('Khóa An'))
    click(dialogButton('Khóa'))

    await dialog().findByRole('alert', undefined, { timeout: 3000 })
    expect(setUserLocked).toHaveBeenCalledTimes(1)
  })

  it('Offline_SendsOnceAndFailsNow_InsteadOfWaitingForNetwork', async () => {
    vi.mocked(setUserLocked).mockRejectedValue(new TypeError('Failed to fetch'))
    await renderPage()
    onlineManager.setOnline(false)
    click(button('Khóa An'))
    click(dialogButton('Khóa'))

    expect((await dialog().findByRole('alert')).textContent).toContain('Không kết nối được máy chủ.')
    act(() => onlineManager.setOnline(true))
    await act(() => new Promise((resolve) => setTimeout(resolve, 20)))
    expect(setUserLocked).toHaveBeenCalledTimes(1) // có mạng lại không tự gửi
  })

  it('Forbidden_ReloadsAndShowsRevokedMessage', async () => {
    const forbidden = new ApiError(403, { title: 'Bạn không còn quyền quản trị.', code: 'admin_revoked' })
    vi.mocked(setUserLocked).mockRejectedValue(forbidden)
    await renderPage()
    vi.mocked(getAdminUsers).mockRejectedValue(new ApiError(403, null))
    click(button('Khóa An'))
    click(dialogButton('Khóa'))

    expect(await screen.findByRole('button', { name: 'Kiểm tra lại' })).toBeTruthy()
    expect(AUTH.logout).not.toHaveBeenCalled()
  })
})

describe('Đang gửi', () => {
  it('Pending_DisablesDialogButtons_AndEscCancelIsIgnored', async () => {
    const sending = deferred()
    vi.mocked(setUserLocked).mockReturnValue(sending.promise)
    await renderPage()
    click(button('Khóa An'))
    click(dialogButton('Khóa'))

    expect((await dialog().findByRole<HTMLButtonElement>('button', { name: 'Đang gửi…' })).disabled).toBe(true)
    expect(dialogButton('Hủy').disabled).toBe(true)
    fireEvent(screen.getByRole('dialog'), new Event('cancel', { cancelable: true })) // Esc
    expect(screen.getByRole('dialog')).toBeTruthy()

    sending.resolve()
    expect(await screen.findByText('Đã khóa An.')).toBeTruthy()
    expect(setUserLocked).toHaveBeenCalledTimes(1)
  })

  it('BrowserClosesDialogWhilePending_AllWriteButtonsStayDisabledUntilResult', async () => {
    const sending = deferred()
    vi.mocked(setUserLocked).mockReturnValue(sending.promise)
    await renderPage()
    fireEvent.change(screen.getByLabelText('Mã phòng'), { target: { value: 'ABC234' } })
    click(button('Tra cứu'))
    await screen.findByRole('button', { name: 'Xóa phòng' })
    click(button('Khóa An'))
    click(dialogButton('Khóa'))
    await dialog().findByRole('button', { name: 'Đang gửi…' })

    act(() => screen.getByRole<HTMLDialogElement>('dialog').close()) // Chrome tự đóng, không phát cancel
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const writeButtons = ['Khóa An', 'Chỉnh số dư An', 'Mở khóa Bình', 'Chỉnh số dư Bình', 'Xóa phòng']
    expect(writeButtons.map((name) => button(name).disabled)).toEqual([true, true, true, true, true])

    sending.reject(new ApiError(409, { title: 'Tài khoản đã bị khóa từ trước.', code: 'already_locked' }))

    expect(await screen.findByText('Tài khoản đã bị khóa từ trước.')).toBeTruthy() // kết quả vẫn hiện trên trang
    await waitFor(() => expect(writeButtons.map((name) => button(name).disabled)).toEqual([false, false, false, false, false]))
  })

  it('Notice_SurvivesCloseEvent_AndCanBeDismissed', async () => {
    await renderPage()
    click(button('Khóa An'))
    click(dialogButton('Khóa'))
    await screen.findByText('Đã khóa An.')
    await act(() => new Promise((resolve) => setTimeout(resolve, 20))) // sự kiện close đến sau khi có kết quả
    expect(screen.getByText('Đã khóa An.').closest('[role=status]')).toBeTruthy()

    click(button('Đóng'))

    await waitFor(() => expect(screen.queryByText('Đã khóa An.')).toBeNull())
  })
})

describe('Chưa rõ kết quả', () => {
  it.each([
    ['lỗi mạng', new TypeError('Failed to fetch')],
    ['lỗi 500', new ApiError(500, { title: 'Lỗi máy chủ.' })],
  ])('Uncertain_LocksEditing_EvenAfterResendGets429_AndResendIsIdentical: %s', async (_label, firstError) => {
    vi.mocked(adjustBalance)
      .mockRejectedValueOnce(firstError)
      .mockRejectedValueOnce(new ApiError(429, { title: 'x', code: 'ADMIN_RATE_LIMIT' }))
      .mockRejectedValueOnce(DUPLICATE)
    await renderPage()
    openAdjustReview()

    click(dialogButton('Xác nhận'))
    await dialog().findByText(/Chưa rõ thao tác đã được áp dụng hay chưa/)
    expect(dialogButton('Quay lại sửa').disabled).toBe(true)

    click(dialogButton('Xác nhận'))
    const message = await dialog().findByText(/60 lượt/)
    expect(dialogButton('Quay lại sửa').disabled).toBe(true) // kiểm khóa trước câu chữ để thấy đúng lý do khi test đỏ
    expect(message.textContent).toContain('Chưa rõ')
    expect(dialogButton('Hủy').disabled).toBe(false)

    click(dialogButton('Xác nhận'))
    expect(await screen.findByText(DUPLICATE_NOTICE)).toBeTruthy()
    const calls = vi.mocked(adjustBalance).mock.calls
    expect(calls).toHaveLength(3)
    expect(calls[1]).toEqual(calls[0])
    expect(calls[2]).toEqual(calls[0])
  })

  it('UncertainThenCancel_KeepsWarningOnPage_AndNextDialogIsEditableAgain', async () => {
    vi.mocked(adjustBalance).mockRejectedValue(new TypeError('Failed to fetch'))
    await renderPage()
    openAdjustReview()
    click(dialogButton('Xác nhận'))
    await dialog().findByText(/Chưa rõ/)

    click(dialogButton('Hủy'))
    expect(await screen.findByText('Chưa rõ thao tác đã được áp dụng hay chưa. Xem nhật ký trước khi làm lại.')).toBeTruthy()

    openAdjustReview()
    expect(screen.queryByText(/Chưa rõ/)).toBeNull()
    expect(dialogButton('Quay lại sửa').disabled).toBe(false)
  })
})
