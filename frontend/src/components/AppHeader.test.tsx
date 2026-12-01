// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { Link, MemoryRouter, Route, Routes, useLocation } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AppHeader } from './AppHeader'
import type { AuthContextValue } from './AuthProvider'
import { AuthContext } from './authContext'

const USER = { id: 'u1', email: 'a@b.c', displayName: 'Alice', role: 'user' as const }

function renderHeader(auth: Partial<AuthContextValue>, current?: 'practice' | 'shop' | 'admin') {
  const value = { user: null, isLoading: false, logout: vi.fn(), ...auth } as unknown as AuthContextValue
  return {
    value,
    ...render(
      <AuthContext.Provider value={value}>
        <MemoryRouter initialEntries={['/shop?x=1']}>
          <AppHeader current={current} />
          <Routes>
            <Route path="/login" element={<LoginProbe />} />
            <Route path="*" element={null} />
          </Routes>
        </MemoryRouter>
      </AuthContext.Provider>,
    ),
  }
}

function LoginProbe() {
  const { state } = useLocation()
  return <Link to="/">{`from:${state?.from?.pathname}${state?.from?.search}`}</Link>
}

afterEach(cleanup)

describe('AppHeader', () => {
  it('AppHeader_SignedIn_MenuHoldsAllFourNavLinks', () => {
    const { container } = renderHeader({ user: USER })
    const menu = container.querySelector('details')!

    expect(menu.querySelector('summary')?.textContent).toBe('Menu')
    expect([...menu.querySelectorAll('a')].map((a) => a.textContent)).toEqual(['Phòng của tôi', 'Ôn tập', 'Cửa hàng', 'Xếp hạng'])
  })

  it('AppHeader_Admin_HasAdminLinkInBothMenuAndDesktopBar', () => {
    const { container } = renderHeader({ user: { ...USER, role: 'admin' } }, 'admin')

    const menuLinks = [...container.querySelectorAll('.menu-panel a')]
    expect(menuLinks.map((a) => a.textContent)).toEqual(['Phòng của tôi', 'Ôn tập', 'Cửa hàng', 'Xếp hạng', 'Quản trị'])
    const desktopLinks = [...container.querySelectorAll('nav > a.hide-sm')]
    expect(desktopLinks.map((a) => a.textContent)).toContain('Quản trị')
    for (const link of screen.getAllByRole('link', { name: 'Quản trị' })) {
      expect(link.getAttribute('href')).toBe('/admin')
      expect(link.getAttribute('aria-current')).toBe('page')
    }
  })

  it.each([
    ['NormalUser', USER],
    ['LegacySessionWithoutRole', { id: 'u1', email: 'a@b.c', displayName: 'Alice' }],
    ['SignedOut', null],
  ])('AppHeader_%s_HasNoAdminLink', (_label, user) => {
    renderHeader({ user: user as AuthContextValue['user'] })

    expect(screen.queryByRole('link', { name: 'Quản trị' })).toBeNull()
  })

  it('AppHeader_ClickMenuLink_ClosesMenu', () => {
    const { container } = renderHeader({ user: USER })
    const menu = container.querySelector('details')!
    menu.open = true
    fireEvent(menu, new Event('toggle')) // jsdom không tự phát 'toggle' khi gán open
    expect(menu.open).toBe(true)

    fireEvent.click(menu.querySelector('a')!)

    expect(menu.open).toBe(false)
  })

  function openMenu(container: HTMLElement) {
    const menu = container.querySelector('details')!
    menu.open = true
    fireEvent(menu, new Event('toggle')) // jsdom không tự phát 'toggle' khi gán open
    expect(menu.open).toBe(true)
    return menu
  }

  it('AppHeader_MenuOpen_EscapeClosesMenuAndFocusesSummary', () => {
    const { container } = renderHeader({ user: USER })
    const menu = openMenu(container)

    fireEvent.keyDown(document, { key: 'Escape' })

    expect(menu.open).toBe(false)
    expect(document.activeElement).toBe(menu.querySelector('summary'))
  })

  it('AppHeader_MenuOpen_OtherKeyKeepsMenuOpen', () => {
    const { container } = renderHeader({ user: USER })
    const menu = openMenu(container)

    fireEvent.keyDown(document, { key: 'a' })

    expect(menu.open).toBe(true)
  })

  it('AppHeader_MenuOpen_PointerDownOutsideHeaderClosesMenu', () => {
    const { container } = renderHeader({ user: USER })
    const menu = openMenu(container)

    fireEvent.pointerDown(document.body)

    expect(menu.open).toBe(false)
  })

  it('AppHeader_MenuOpen_PointerDownOnUserNameLinkClosesMenu', () => {
    const { container } = renderHeader({ user: USER })
    const menu = openMenu(container)

    fireEvent.pointerDown(screen.getByRole('link', { name: 'Alice' })) // trong header nhưng ngoài <details>

    expect(menu.open).toBe(false)
  })

  it('AppHeader_MenuOpen_PointerDownInsideMenuKeepsItOpen', () => {
    const { container } = renderHeader({ user: USER })
    const menu = openMenu(container)

    fireEvent.pointerDown(container.querySelector('.menu-panel')!)
    fireEvent.pointerDown(menu.querySelector('summary')!)

    expect(menu.open).toBe(true)
  })

  it('AppHeader_MenuClosed_EscapeAndPointerDownDoNothing', () => {
    const { container } = renderHeader({ user: USER })
    const menu = container.querySelector('details')!

    fireEvent.keyDown(document, { key: 'Escape' })
    fireEvent.pointerDown(document.body)

    expect(menu.open).toBe(false)
    expect(document.activeElement).not.toBe(menu.querySelector('summary'))
  })

  it('AppHeader_SignedOut_HasNoMenu', () => {
    const { container } = renderHeader({})

    expect(container.querySelector('details')).toBeNull()
  })

  it('AppHeader_SignedIn_ShowsNameLogoutAndMarksCurrentPage', () => {
    renderHeader({ user: USER }, 'practice')

    expect(screen.getByRole('link', { name: 'Alice' }).getAttribute('href')).toBe('/profile')
    expect(screen.getByRole('link', { name: 'Alice' }).getAttribute('title')).toBe('Alice') // tên dài bị cắt bằng CSS, title giữ đủ tên
    expect(screen.getByRole('button', { name: 'Đăng xuất' })).toBeTruthy()
    // Mỗi link có hai bản: trên thanh (máy tính) và trong Menu (điện thoại).
    for (const link of screen.getAllByRole('link', { name: 'Ôn tập' })) expect(link.getAttribute('aria-current')).toBe('page')
    for (const link of screen.getAllByRole('link', { name: 'Cửa hàng' })) expect(link.getAttribute('aria-current')).toBeNull()
    expect(screen.queryByRole('link', { name: 'Đăng nhập' })).toBeNull()
  })

  it('AppHeader_SignedOut_ShowsLoginLinkCarryingCurrentPageAsFrom', () => {
    renderHeader({}, 'shop')

    expect(screen.queryByRole('button', { name: 'Đăng xuất' })).toBeNull()
    fireEvent.click(screen.getByRole('link', { name: 'Đăng nhập' }))
    expect(screen.getByText('from:/shop?x=1')).toBeTruthy()
  })

  it.each([
    ['SignedIn', { user: USER }, true],
    ['SignedOut', {}, false],
  ])('AppHeader_%s_LogoLinkKeepsAccessibleNameAndMarksHeader', (_label, auth, signedIn) => {
    const { container } = renderHeader(auth)

    expect(screen.getByRole('link', { name: 'QuizBattle' }).getAttribute('href')).toBe('/')
    expect(container.querySelector('header')!.classList.contains('signed-in')).toBe(signedIn)
  })

  it('AppHeader_AuthLoading_ShowsNeitherNameNorLogin', () => {
    renderHeader({ user: null, isLoading: true })

    expect(screen.queryByRole('link', { name: 'Đăng nhập' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'Đăng xuất' })).toBeNull()
  })

  it('AppHeader_ClickLogout_CallsLogoutAndReloadsToHome', () => {
    const original = window.location
    Object.defineProperty(window, 'location', { configurable: true, value: { href: '/shop' } })
    try {
      const { value } = renderHeader({ user: USER })
      fireEvent.click(screen.getByRole('button', { name: 'Đăng xuất' }))

      expect(value.logout).toHaveBeenCalledTimes(1)
      expect(window.location.href).toBe('/')
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: original })
    }
  })
})
