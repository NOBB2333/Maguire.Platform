/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { describe, expect, it } from 'vitest'
import { formatTraceUrl } from '@/modules/maguire/components/HttpTraceDetailPane.vue'

describe('formatTraceUrl', () => {
  it('returns raw url when decode is disabled', () => {
    const raw = 'https://example.com/search?q=%E6%B8%85%E5%8D%8E%E5%A4%A7%E5%AD%A6'
    expect(formatTraceUrl(raw, false)).toBe(raw)
  })

  it('decodes percent-encoded UTF-8 characters when decode is enabled', () => {
    const raw = 'https://example.com/search?q=%E6%B8%85%E5%8D%8E%E5%A4%A7%E5%AD%A6'
    expect(formatTraceUrl(raw, true)).toBe('https://example.com/search?q=清华大学')
  })

  it('falls back to raw url on malformed percent sequences', () => {
    const malformed = 'https://example.com/search?q=%E0%A4%A'
    expect(formatTraceUrl(malformed, true)).toBe(malformed)
  })

  it('returns empty string untouched', () => {
    expect(formatTraceUrl('', true)).toBe('')
    expect(formatTraceUrl('', false)).toBe('')
  })
})
