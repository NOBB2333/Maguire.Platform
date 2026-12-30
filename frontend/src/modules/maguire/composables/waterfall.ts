/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { NormalizedAttemptItem } from './maguire-helpers'

/** 单条尝试瀑布图阶段区间行（DevTools 式累加偏移） */
export interface WaterfallPhaseRow {
  [key: string]: unknown
  /** 阶段名 */
  phase: string
  /** 累计起始毫秒 */
  startMs: number
  /** 累计结束毫秒 */
  endMs: number
  /** 当前阶段毫秒耗时 */
  durationMs: number
  /** 是否为 0ms（仍保留展示，区别于 null 未采集） */
  isZero: boolean
}

/** 单次尝试瀑布图构建结果 */
export interface AttemptWaterfallModel {
  /** 按执行顺序累加偏移后的已采集阶段 */
  rows: WaterfallPhaseRow[]
  /** 已采集阶段总耗时（毫秒），全部未采集时为 null */
  totalMs: number | null
  /** 是否存在未采集阶段（null） */
  hasUncollected: boolean
}

/**
 * 构建真实 DevTools 风格累加偏移瀑布图数据：[startMs, endMs]
 * 严格区分未采集（null）与真实 0ms，避免图表把所有阶段压在 0 起点
 */
export function buildAttemptWaterfall(attempt: NormalizedAttemptItem | null): AttemptWaterfallModel {
  if (!attempt)
    return { rows: [], totalMs: null, hasUncollected: false }

  const entries: Array<{ phase: string, durationMs: number | null }> = [
    { phase: 'QueueWait', durationMs: attempt.queueWaitMs },
    { phase: 'QuotaWait', durationMs: attempt.quotaWaitMs },
    { phase: 'HTTP', durationMs: attempt.httpMs },
    { phase: 'Playwright', durationMs: attempt.playwrightMs },
    { phase: 'Download', durationMs: attempt.downloadMs },
    { phase: 'Parse', durationMs: attempt.parseMs },
    { phase: 'Commit', durationMs: attempt.commitMs },
  ]

  let cursorMs = 0
  let hasUncollected = false
  const rows: WaterfallPhaseRow[] = []

  for (const entry of entries) {
    if (entry.durationMs === null) {
      hasUncollected = true
      continue
    }
    const safeDuration = Math.max(0, entry.durationMs)
    const startMs = cursorMs
    const endMs = cursorMs + safeDuration
    cursorMs = endMs
    rows.push({
      phase: entry.phase,
      startMs,
      endMs,
      durationMs: safeDuration,
      isZero: safeDuration === 0,
    })
  }

  return {
    rows,
    totalMs: rows.length > 0
      ? cursorMs
      : null,
    hasUncollected,
  }
}
