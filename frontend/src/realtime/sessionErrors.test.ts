import { describe, expect, it } from 'vitest'
import type { GameError } from '../types/game'
import { isAccountRejected, isRoomDeleted, isSessionReplaced, shouldDiscardSession, shouldIgnoreError } from './sessionErrors'

function error(overrides: Partial<GameError> = {}): GameError {
  return { method: 'JoinRoom', code: 'unauthorized', message: 'Phiên không hợp lệ.', ...overrides }
}

describe('shouldDiscardSession', () => {
  it('JoinRoom + unauthorized -> xóa phiên', () => {
    expect(shouldDiscardSession(error({ method: 'JoinRoom', code: 'unauthorized' }))).toBe(true)
  })

  it('JoinRoom + not_found -> xóa phiên', () => {
    expect(shouldDiscardSession(error({ method: 'JoinRoom', code: 'not_found' }))).toBe(true)
  })

  it('JoinRoom + conflict (lỗi tạm thời) -> KHÔNG xóa phiên', () => {
    expect(shouldDiscardSession(error({ method: 'JoinRoom', code: 'conflict' }))).toBe(false)
  })

  it('JoinRoom + unknown (lỗi tạm thời) -> KHÔNG xóa phiên', () => {
    expect(shouldDiscardSession(error({ method: 'JoinRoom', code: 'unknown' }))).toBe(false)
  })

  it('SubmitAnswer + unauthorized (không phải JoinRoom) -> KHÔNG xóa phiên', () => {
    expect(shouldDiscardSession(error({ method: 'SubmitAnswer', code: 'unauthorized' }))).toBe(false)
  })
})

describe('session_replaced (cùng tài khoản vào lại từ thiết bị khác)', () => {
  it('JoinRoom + session_replaced -> xóa phiên đã lưu', () => {
    expect(shouldDiscardSession(error({ method: 'JoinRoom', code: 'session_replaced' }))).toBe(true)
  })

  it('SubmitAnswer + session_replaced -> xóa phiên đã lưu (khác các lỗi SubmitAnswer khác)', () => {
    expect(shouldDiscardSession(error({ method: 'SubmitAnswer', code: 'session_replaced' }))).toBe(true)
  })

  it('isSessionReplaced chỉ đúng với mã session_replaced', () => {
    expect(isSessionReplaced(error({ code: 'session_replaced' }))).toBe(true)
    expect(isSessionReplaced(error({ code: 'unauthorized' }))).toBe(false)
  })

  it('session_replaced không bị bỏ qua như conflict của EndQuestion/NextQuestion', () => {
    expect(shouldIgnoreError(error({ method: 'NextQuestion', code: 'session_replaced' }))).toBe(false)
  })
})

describe('isRoomDeleted', () => {
  it('chỉ JoinRoom + not_found mới là phòng không còn', () => {
    expect(isRoomDeleted(error({ method: 'JoinRoom', code: 'not_found' }))).toBe(true)
  })

  it.each(['StartGame', 'SubmitAnswer', 'NextQuestion'])('%s + not_found -> không phải', (method) => {
    expect(isRoomDeleted(error({ method, code: 'not_found' }))).toBe(false)
  })

  it.each(['unauthorized', 'conflict', 'session_replaced', 'unknown'] as const)('JoinRoom + %s -> không phải', (code) => {
    expect(isRoomDeleted(error({ method: 'JoinRoom', code }))).toBe(false)
  })
})

// Các chuỗi dưới đây chép NGUYÊN VĂN err.message in ra từ @microsoft/signalr 10.0.11 nối tới backend thật, trừ ca ghi "tự đặt".
describe('isAccountRejected', () => {
  it.each(['StartGame', 'EndQuestion', 'NextQuestion', 'JoinRoom'])('chuỗi thật khi %s bị từ chối -> đúng', (method) => {
    expect(isAccountRejected(new Error(`An unexpected error occurred invoking '${method}' on the server. HubException: ACCOUNT_REJECTED`))).toBe(true)
  })

  it.each([
    ['invoke sau khi đã ngắt kết nối', "Cannot send data if the connection is not in the 'Connected' State."],
    [
      'start() bằng token đã vô hiệu',
      'Failed to complete negotiation with the server: Error: {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401}: Status code \'401\'',
    ],
    ['lỗi ngoài dự kiến, không có mã (tự đặt)', "An unexpected error occurred invoking 'StartGame' on the server."],
    ['mã nằm giữa chuỗi (tự đặt)', 'HubException: ACCOUNT_REJECTED, nhưng đây là phần khác'],
  ])('%s -> không phải', (_name, message) => {
    expect(isAccountRejected(new Error(message))).toBe(false)
  })

  it('không phải Error -> không phải', () => {
    expect(isAccountRejected('HubException: ACCOUNT_REJECTED')).toBe(false)
    expect(isAccountRejected(null)).toBe(false)
  })
})

describe('shouldIgnoreError', () => {
  it('EndQuestion + conflict -> bỏ qua', () => {
    expect(shouldIgnoreError(error({ method: 'EndQuestion', code: 'conflict' }))).toBe(true)
  })

  it('NextQuestion + conflict -> bỏ qua', () => {
    expect(shouldIgnoreError(error({ method: 'NextQuestion', code: 'conflict' }))).toBe(true)
  })

  it('EndQuestion + unauthorized -> vẫn hiện', () => {
    expect(shouldIgnoreError(error({ method: 'EndQuestion', code: 'unauthorized' }))).toBe(false)
  })

  it('StartGame + conflict -> vẫn hiện', () => {
    expect(shouldIgnoreError(error({ method: 'StartGame', code: 'conflict' }))).toBe(false)
  })
})
