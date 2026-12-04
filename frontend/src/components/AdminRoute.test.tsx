// @vitest-environment jsdom
import { cleanup, render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, describe, expect, it } from 'vitest'
import type { AuthUser } from '../types/auth'
import { AdminRoute } from './AdminRoute'
import type { AuthContextValue } from './AuthProvider'
import { AuthContext } from './authContext'

const USER: AuthUser = { id: 'u1', email: 'a@b.c', displayName: 'Alice', role: 'user' }

// Phiên lưu từ bản cũ: kiểu nói là có role nhưng dữ liệu thật thì không.
const LEGACY_USER = { id: 'u1', email: 'a@b.c', displayName: 'Alice' }

function renderRoute(user: unknown) {
  render(
    <AuthContext.Provider value={{ user, isLoading: false } as AuthContextValue}>
      <MemoryRouter>
        <AdminRoute>
          <p>nội dung quản trị</p>
        </AdminRoute>
      </MemoryRouter>
    </AuthContext.Provider>,
  )
}

afterEach(cleanup)

describe('AdminRoute', () => {
  it('AdminRoute_Admin_ShowsContent', () => {
    renderRoute({ ...USER, role: 'admin' })

    expect(screen.getByText('nội dung quản trị')).toBeTruthy()
  })

  it.each([
    ['user thường', USER],
    ['phiên cũ thiếu role', LEGACY_USER],
    ['chưa đăng nhập', null],
  ])('AdminRoute_%s_ShowsNotFound', (_name, user) => {
    renderRoute(user)

    expect(screen.queryByText('nội dung quản trị')).toBeNull()
    expect(screen.getByRole('heading', { name: 'Không tìm thấy trang' })).toBeTruthy()
  })
})
