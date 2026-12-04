// @vitest-environment jsdom
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { getAdminActions, getAdminRoom, getAdminStats, getAdminUsers } from '../../api/admin'
import { ApiError } from '../../api/apiError'
import type { AuthContextValue } from '../../components/AuthProvider'
import { AuthContext } from '../../components/authContext'
import { ADMIN_ID, adminAction, adminRoom, adminUser, paged, STATS } from './adminFixtures'
import { AdminPage } from './AdminPage'

vi.mock('../../api/admin')

const AUTH = {
  user: { id: ADMIN_ID, email: 'admin@test.local', displayName: 'Quản trị', role: 'admin' }, isLoading: false, logout: vi.fn(),
} as unknown as AuthContextValue

function renderPage() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AuthContext.Provider value={AUTH}>
        <MemoryRouter>
          <AdminPage />
        </MemoryRouter>
      </AuthContext.Provider>
    </QueryClientProvider>,
  )
}

/** Một phần của trang, theo tiêu đề. */
const section = (name: string) => within(screen.getByRole('region', { name }))

function lookupRoom(code: string) {
  fireEvent.change(screen.getByLabelText('Mã phòng'), { target: { value: code } })
  fireEvent.click(screen.getByRole('button', { name: 'Tra cứu' }))
}

beforeEach(() => {
  vi.mocked(getAdminStats).mockReset().mockResolvedValue(STATS)
  vi.mocked(getAdminUsers).mockReset().mockResolvedValue(paged([adminUser()]))
  vi.mocked(getAdminActions).mockReset().mockResolvedValue(paged([adminAction()]))
  vi.mocked(getAdminRoom).mockReset().mockResolvedValue(adminRoom())
})
afterEach(cleanup)

describe('AdminPage: tải, lỗi, rỗng', () => {
  it('Loading_EverySectionShowsLoading', () => {
    vi.mocked(getAdminStats).mockReturnValue(new Promise(() => {}))
    vi.mocked(getAdminUsers).mockReturnValue(new Promise(() => {}))
    vi.mocked(getAdminActions).mockReturnValue(new Promise(() => {}))
    renderPage()

    for (const name of ['Thống kê', 'Tài khoản', 'Nhật ký']) expect(section(name).getByText('Đang tải…')).toBeTruthy()
    expect(section('Phòng').getByText('Nhập mã phòng để xem thông tin.')).toBeTruthy()
  })

  it.each([
    ['Thống kê', getAdminStats, 'Trận xong hôm nay'],
    ['Tài khoản', getAdminUsers, 'An'],
    ['Nhật ký', getAdminActions, 'Hoàn tác thưởng sai'],
  ] as const)('Error_%s_ShowsRetryThatRefetchesOnlyThatSection', async (name, api, loadedText) => {
    vi.mocked(api).mockRejectedValueOnce(new ApiError(500, { title: 'Máy chủ lỗi.' }))
    renderPage()

    expect(await section(name).findByText('Máy chủ lỗi.')).toBeTruthy()
    fireEvent.click(section(name).getByRole('button', { name: 'Thử lại' }))

    expect(await section(name).findByText(loadedText)).toBeTruthy()
    expect(api).toHaveBeenCalledTimes(2)
    for (const other of [getAdminStats, getAdminUsers, getAdminActions]) {
      if (other !== api) expect(other).toHaveBeenCalledTimes(1)
    }
  })

  it('RateLimited_ShowsAdminMessage', async () => {
    vi.mocked(getAdminStats).mockRejectedValue(new ApiError(429, { title: 'x', code: 'ADMIN_RATE_LIMIT' }))
    renderPage()

    expect(await screen.findByText(/tối đa 60 lượt mỗi phút/)).toBeTruthy()
  })

  it('Empty_UsersAndActionsShowEmptyState_StatsShowsRealZeros', async () => {
    vi.mocked(getAdminUsers).mockResolvedValue(paged([]))
    vi.mocked(getAdminActions).mockResolvedValue(paged([]))
    renderPage()

    expect(await screen.findByText('Không có tài khoản nào phù hợp.')).toBeTruthy()
    expect(await screen.findByText('Chưa có thao tác quản trị nào.')).toBeTruthy()
    const inProgress = (await section('Thống kê').findByText('Đang chơi')).parentElement!
    expect(within(inProgress).getByText('0')).toBeTruthy()
  })
})

describe('AdminPage: có dữ liệu', () => {
  it('Stats_EveryValueIsUnderItsOwnLabel', async () => {
    renderPage()
    await screen.findByText('1.234.567')

    const values = section('Thống kê').getAllByRole('term').map((term) => [term.textContent, term.nextElementSibling!.textContent])
    expect(values).toEqual([
      ['Tài khoản', '1.234.567'], ['Trận xong hôm nay', '2'], ['Trận xong 7 ngày', '14'], ['Lượt AI hôm nay', '37'],
      ['XP ôn tập hôm nay', '85'], ['Soạn câu hỏi', '9'], ['Phòng chờ', '1'], ['Đang chơi', '0'], ['Đã kết thúc', '19'],
    ])
  })

  it('Users_ShowRoleStatusAndBalances', async () => {
    vi.mocked(getAdminUsers).mockResolvedValue(
      paged([
        adminUser({ id: ADMIN_ID, displayName: 'Sếp', role: 'admin' }),
        adminUser({ displayName: 'Bình', isLocked: true, totalXp: 1234567, coinBalance: 7654321 }),
      ]),
    )
    renderPage()
    await screen.findByText('Sếp')

    const [admin, locked] = section('Tài khoản').getAllByRole('listitem')
    expect(within(admin!).getByText('Quản trị viên')).toBeTruthy()
    expect(within(admin!).getByText('Hoạt động')).toBeTruthy()
    expect(within(locked!).queryByText('Quản trị viên')).toBeNull()
    expect(within(locked!).getByText('Đã khóa')).toBeTruthy()
    expect(within(locked!).getByText('Cấp 3, 1.234.567 XP')).toBeTruthy()
    expect(within(locked!).getByText('7.654.321 Xu')).toBeTruthy()
  })

  it.each([
    ['liền khối', 'N'.repeat(50)],
    ['có dấu cách', 'Nguyễn Thị Minh Khai Phương Anh Bảo Ngọc Thanh Vân'],
  ])('Users_LongName_%s_IsTruncatedWithTitleAndParentsMayShrink', async (_label, displayName) => {
    expect(displayName).toHaveLength(50)
    const email = `${'e'.repeat(60)}@test.local`
    vi.mocked(getAdminUsers).mockResolvedValue(paged([adminUser({ displayName, email, role: 'admin' })]))
    renderPage()

    for (const text of [displayName, email]) {
      const element = await screen.findByText(text)
      expect(element.className).toContain('name-truncate')
      expect(element.title).toBe(text)
      expect(element.closest('li')!.className).toContain('min-w-0')
    }
    expect(screen.getByText('Quản trị viên').className).toContain('shrink-0') // nhãn không bị tên đẩy mất
  })

  it('Actions_DescribeEveryActionWithTargetAmountAndNote', async () => {
    vi.mocked(getAdminActions).mockResolvedValue(
      paged([
        adminAction({ id: '1', action: 'adjust_coins', amount: -15 }),
        adminAction({ id: '2', action: 'adjust_xp', amount: 1000, note: 'Bù XP' }),
        adminAction({ id: '3', action: 'lock_user', amount: null, note: null }),
        adminAction({ id: '4', action: 'unlock_user', amount: null, note: null }),
        adminAction({ id: '5', action: 'delete_room', amount: null, note: null, targetUserId: null, targetRoomCode: 'XYZ789' }),
      ]),
    )
    renderPage()
    await screen.findByText('Chỉnh Xu -15')

    const texts = section('Nhật ký').getAllByRole('listitem').map((li) => li.textContent)
    expect(texts[0]).toContain('Hoàn tác thưởng sai')
    expect(texts[0]).toContain('Tài khoản bbbbbbbb')
    expect(texts[1]).toContain('Chỉnh XP +1.000')
    expect(texts[2]).toContain('Khóa tài khoản')
    expect(texts[3]).toContain('Mở khóa tài khoản')
    expect(texts[4]).toContain('Xóa phòngXYZ789')
    expect(screen.getAllByTitle('bbbbbbbb-0000-0000-0000-000000000002')).toHaveLength(4)
  })

  it('Actions_TargetName_ShownTruncatedWithIdInTitle_FallsBackToShortIdWhenDeleted', async () => {
    vi.mocked(getAdminActions).mockResolvedValue(
      paged([
        adminAction({ id: '1', targetDisplayName: 'Người nhận rất dài' }),
        adminAction({ id: '2', targetDisplayName: null }),
      ]),
    )
    renderPage()
    const named = await section('Nhật ký').findByText('Người nhận rất dài')

    expect(named.className).toContain('name-truncate')
    expect(named.title).toBe('Người nhận rất dài (bbbbbbbb-0000-0000-0000-000000000002)')
    const [withName, deleted] = section('Nhật ký').getAllByRole('listitem').map((li) => li.textContent)
    expect(withName).not.toContain('Tài khoản bbbbbbbb')
    expect(deleted).toContain('Tài khoản bbbbbbbb')
    expect(screen.getByTitle('bbbbbbbb-0000-0000-0000-000000000002').textContent).toBe('Tài khoản bbbbbbbb')
  })

  it('EveryButtonInPage_IsAtLeast44px_ByFixedPixelsNotRem', async () => {
    renderPage()
    await screen.findByText('An')

    // jsdom không tính CSS nên chỉ kiểm được class; chiều cao thật do script đo (specs/006-admin, T063). min-h-11 chỉ bằng
    // 38.5px vì html đặt cỡ chữ 14px (1rem = 14px).
    const main = screen.getByRole('main')
    expect(main.className.split(' ')).toContain('[&_.btn]:min-h-[44px]')
    for (const button of within(main).getAllByRole('button')) expect(button.className).toContain('btn')
  })
})

describe('AdminPage: tìm và phân trang', () => {
  const manyUsers = () => vi.mocked(getAdminUsers).mockImplementation(async (_search, page) => paged([adminUser()], { page, totalCount: 45 }))

  it('Search_OnlyOnSubmit_AndGoesBackToFirstPage', async () => {
    manyUsers()
    renderPage()
    const pager = within(await screen.findByRole('navigation', { name: 'Trang danh sách tài khoản' }))
    fireEvent.click(pager.getByRole('button', { name: 'Sau' }))
    await waitFor(() => expect(getAdminUsers).toHaveBeenLastCalledWith('', 2))
    await pager.findByText('Trang 2/3')

    fireEvent.change(screen.getByLabelText('Tìm theo email hoặc tên'), { target: { value: '  an@  ' } })
    expect(getAdminUsers).toHaveBeenCalledTimes(2) // chưa bấm Tìm thì không gọi API
    fireEvent.submit(screen.getByRole('search'))

    await waitFor(() => expect(getAdminUsers).toHaveBeenLastCalledWith('an@', 1))
  })

  it('Search_TooLong_ShowsErrorWithoutCallingApi', async () => {
    renderPage()
    await screen.findByText('An')

    fireEvent.change(screen.getByLabelText('Tìm theo email hoặc tên'), { target: { value: 'x'.repeat(101) } })
    fireEvent.submit(screen.getByRole('search'))

    expect(await screen.findByText('Từ khóa tối đa 100 ký tự.')).toBeTruthy()
    expect(getAdminUsers).toHaveBeenCalledTimes(1)
  })

  it('Pager_DisablesButtonsAtBothEnds_AndIsHiddenForSinglePage', async () => {
    manyUsers()
    renderPage()
    const pager = within(await screen.findByRole('navigation', { name: 'Trang danh sách tài khoản' }))
    const button = (name: string) => pager.getByRole<HTMLButtonElement>('button', { name })
    expect([button('Trước').disabled, button('Sau').disabled]).toEqual([true, false])

    fireEvent.click(button('Sau'))
    await pager.findByText('Trang 2/3')
    fireEvent.click(button('Sau'))
    await pager.findByText('Trang 3/3')

    expect([button('Trước').disabled, button('Sau').disabled]).toEqual([false, true])
    expect(screen.queryByRole('navigation', { name: 'Trang nhật ký' })).toBeNull()
  })

  it('Actions_NextPage_RequestsThatPage', async () => {
    vi.mocked(getAdminActions).mockImplementation(async (page) => paged([adminAction()], { page, totalCount: 21 }))
    renderPage()
    const pager = within(await screen.findByRole('navigation', { name: 'Trang nhật ký' }))

    fireEvent.click(pager.getByRole('button', { name: 'Sau' }))

    await waitFor(() => expect(getAdminActions).toHaveBeenLastCalledWith(2))
  })
})

describe('AdminPage: tra cứu phòng', () => {
  it('Lookup_LowercaseCode_IsTrimmedUppercasedAndShown', async () => {
    renderPage()
    lookupRoom(' abc234 ')

    expect(await screen.findByText('Lịch sử Việt Nam')).toBeTruthy()
    expect(getAdminRoom).toHaveBeenCalledWith('ABC234')
    expect(screen.getByText('ABC234').className).toContain('text-accent')
    expect(screen.getByText(/Phòng chờ, 4 người chơi/)).toBeTruthy()
  })

  it('Lookup_InvalidCode_ShowsErrorWithoutCallingApi', async () => {
    renderPage()
    lookupRoom('AB1')

    expect(await screen.findByText('Mã phòng gồm 6 ký tự.')).toBeTruthy()
    expect(getAdminRoom).not.toHaveBeenCalled()
  })

  it('Lookup_NotFound_ShowsEmptyStateNotErrorRetry', async () => {
    vi.mocked(getAdminRoom).mockRejectedValue(new ApiError(404, { title: 'Không tìm thấy phòng.', code: 'room_not_found' }))
    renderPage()
    lookupRoom('ZZZZZZ')

    expect(await screen.findByText('Không tìm thấy phòng ZZZZZZ.')).toBeTruthy()
    expect(section('Phòng').queryByRole('button', { name: 'Thử lại' })).toBeNull()
  })

  it('Lookup_ServerError_ShowsRetry_AndSameCodeLooksUpAgain', async () => {
    vi.mocked(getAdminRoom).mockRejectedValueOnce(new ApiError(500, { title: 'Máy chủ lỗi.' }))
    renderPage()
    lookupRoom('ABC234')
    expect(await section('Phòng').findByRole('button', { name: 'Thử lại' })).toBeTruthy()

    lookupRoom('ABC234')

    expect(await screen.findByText('Lịch sử Việt Nam')).toBeTruthy()
    expect(getAdminRoom).toHaveBeenCalledTimes(2)
  })
})
