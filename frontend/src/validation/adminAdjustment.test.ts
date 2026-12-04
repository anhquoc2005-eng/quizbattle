import { describe, expect, it } from 'vitest'
import { validateAdjustment } from './adminAdjustment'

const NOTE = 'Bù thưởng'

describe('validateAdjustment: số lượng', () => {
  it.each([
    ['1', 1],
    ['-1', -1],
    ['+50', 50],
    [' 25 ', 25],
    ['10000', 10000],
    ['-10000', -10000],
  ])('ValidDelta_%s_IsParsed', (raw, delta) => {
    expect(validateAdjustment(raw, NOTE)).toEqual({ value: { delta, note: NOTE } })
  })

  it.each(['', ' ', '0', '-0', '10001', '-10001', '1.5', '1,5', '1e3', '0x10', '1 000', 'abc', '--5', '99999999999999999999'])(
    'InvalidDelta_"%s"_ReturnsError',
    (raw) => {
      expect(validateAdjustment(raw, NOTE)).toEqual({ errors: { delta: 'Số lượng là số nguyên khác 0, từ -10000 đến 10000.' } })
    },
  )
})

describe('validateAdjustment: ghi chú', () => {
  it.each([
    ['abc', 'abc'],
    ['  abc  ', 'abc'],
    ['x'.repeat(200), 'x'.repeat(200)],
    [` ${'x'.repeat(200)} `, 'x'.repeat(200)],
  ])('ValidNote_IsTrimmed (%#)', (raw, note) => {
    expect(validateAdjustment('5', raw)).toEqual({ value: { delta: 5, note } })
  })

  it.each(['', '     ', 'ab', ' ab ', 'x'.repeat(201)])('InvalidNote_ReturnsError (%#)', (raw) => {
    expect(validateAdjustment('5', raw)).toEqual({ errors: { note: 'Ghi chú dài 3–200 ký tự.' } })
  })

  it('BothInvalid_ReturnsBothErrors', () => {
    const result = validateAdjustment('0', '')
    expect('errors' in result && Object.keys(result.errors)).toEqual(['delta', 'note'])
  })
})
