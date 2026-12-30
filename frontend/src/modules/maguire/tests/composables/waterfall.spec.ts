/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { NormalizedAttemptItem } from '@/modules/maguire/composables/maguire-helpers'
import { describe, expect, it } from 'vitest'
import { buildAttemptWaterfall } from '@/modules/maguire/composables/waterfall'

function makeAttempt(overrides: Partial<NormalizedAttemptItem> = {}): NormalizedAttemptItem {
  return {
    rowKey: 'epoch-1-0',
    attemptEpoch: 1,
    workerId: 'worker-1',
    outcome: 'Failed',
    errorCategory: 'Timeout',
    errorMessage: 'HTTP timeout',
    claimedAtUtc: '2026-12-30T00:00:00Z',
    completedAtUtc: '2026-12-30T00:00:01Z',
    queueWaitMs: null,
    quotaWaitMs: null,
    httpMs: null,
    playwrightMs: null,
    downloadMs: null,
    parseMs: null,
    commitMs: null,
    httpStatusCode: null,
    responseBytes: null,
    raw: {},
    ...overrides,
  }
}

describe('buildAttemptWaterfall', () => {
  it('returns empty model for null attempt', () => {
    expect(buildAttemptWaterfall(null)).toEqual({
      rows: [],
      totalMs: null,
      hasUncollected: false,
    })
  })

  it('computes cumulative [startMs, endMs] waterfall offsets across collected phases', () => {
    const model = buildAttemptWaterfall(makeAttempt({
      queueWaitMs: 120,
      quotaWaitMs: 30,
      httpMs: 450,
      playwrightMs: null,
      downloadMs: 0,
      parseMs: 80,
      commitMs: 20,
    }))

    expect(model.hasUncollected).toBe(true)
    expect(model.totalMs).toBe(700)
    expect(model.rows).toEqual([
      {
        phase: 'QueueWait',
        startMs: 0,
        endMs: 120,
        durationMs: 120,
        isZero: false,
      },
      {
        phase: 'QuotaWait',
        startMs: 120,
        endMs: 150,
        durationMs: 30,
        isZero: false,
      },
      {
        phase: 'HTTP',
        startMs: 150,
        endMs: 600,
        durationMs: 450,
        isZero: false,
      },
      {
        phase: 'Download',
        startMs: 600,
        endMs: 600,
        durationMs: 0,
        isZero: true,
      },
      {
        phase: 'Parse',
        startMs: 600,
        endMs: 680,
        durationMs: 80,
        isZero: false,
      },
      {
        phase: 'Commit',
        startMs: 680,
        endMs: 700,
        durationMs: 20,
        isZero: false,
      },
    ])
  })

  it('distinguishes all-uncollected from explicit zero duration', () => {
    expect(buildAttemptWaterfall(makeAttempt()).totalMs).toBeNull()
    expect(buildAttemptWaterfall(makeAttempt({ httpMs: 0 })).totalMs).toBe(0)
    expect(buildAttemptWaterfall(makeAttempt({ httpMs: 0 })).rows).toEqual([
      {
        phase: 'HTTP',
        startMs: 0,
        endMs: 0,
        durationMs: 0,
        isZero: true,
      },
    ])
  })
})
