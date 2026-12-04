import { beforeEach, describe, expect, it, vi } from 'vitest'
import { adjustBalance, deleteAdminRoom, getAdminUsers, setUserLocked } from './admin'
import { describeAdminError, isDuplicateRequest, isForbidden, isUncertain } from './adminErrors'
import { ApiError } from './apiError'
import { request } from './client'

vi.mock('./client')

beforeEach(() => void vi.mocked(request).mockReset().mockResolvedValue(undefined))

/** Lời gọi gần nhất: [đường dẫn, method, body đã parse]. */
function lastCall() {
  const [path, init] = vi.mocked(request).mock.lastCall!
  return [path, init?.method, init?.body === undefined ? undefined : JSON.parse(String(init.body))]
}

describe('admin API', () => {
  it('Writes_UseExpectedPathMethodAndBody', async () => {
    await setUserLocked('u1', true, 'r1')
    expect(lastCall()).toEqual(['/api/admin/users/u1/lock', 'POST', { requestId: 'r1' }])

    await setUserLocked('u1', false, 'r2')
    expect(lastCall()).toEqual(['/api/admin/users/u1/unlock', 'POST', { requestId: 'r2' }])

    await adjustBalance('u1', { kind: 'coin', delta: -15, note: 'Trừ' }, 'r3')
    expect(lastCall()).toEqual(['/api/admin/users/u1/coin-adjustments', 'POST', { requestId: 'r3', delta: -15, note: 'Trừ' }])

    await adjustBalance('u1', { kind: 'xp', delta: 40, note: 'Cộng' }, 'r4')
    expect(lastCall()).toEqual(['/api/admin/users/u1/xp-adjustments', 'POST', { requestId: 'r4', delta: 40, note: 'Cộng' }])

    await deleteAdminRoom('ABC234', 'r5')
    expect(lastCall()).toEqual(['/api/admin/rooms/ABC234?requestId=r5', 'DELETE', undefined])
  })

  it('GetUsers_EncodesSearch', async () => {
    await getAdminUsers('a&b=c %', 2)
    expect(vi.mocked(request).mock.lastCall![0]).toBe('/api/admin/users?search=a%26b%3Dc+%25&page=2')
  })
})

describe('adminErrors', () => {
  const apiError = (status: number, code?: string) => new ApiError(status, { title: 'Câu của server.', code })

  it('Classifies_ForbiddenDuplicateAndUncertain', () => {
    expect([isForbidden(apiError(403)), isForbidden(apiError(401)), isForbidden(new TypeError())]).toEqual([true, false, false])
    expect([isDuplicateRequest(apiError(409, 'duplicate_request')), isDuplicateRequest(apiError(409, 'already_locked'))]).toEqual([true, false])
    expect([new TypeError(), apiError(500), apiError(503)].map(isUncertain)).toEqual([true, true, true])
    expect([apiError(400), apiError(403), apiError(409), apiError(429)].map(isUncertain)).toEqual([false, false, false, false])
  })

  it('Describe_UsesServerTitle_AndNeverMentionsAi', () => {
    expect(describeAdminError(apiError(409, 'already_locked'))).toBe('Câu của server.')
    expect(describeAdminError(new TypeError())).toBe('Không kết nối được máy chủ.')
    expect(describeAdminError(apiError(429, 'ADMIN_RATE_LIMIT'))).toContain('60 lượt')
    for (const status of [502, 503]) expect(describeAdminError(apiError(status))).toBe('Máy chủ đang bận, thử lại sau ít phút.')
  })
})
