/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

export type SpiderColorTone = 'brand' | 'info' | 'success' | 'warning' | 'danger' | 'accent'

export interface SpiderPaletteEntry {
  tone: SpiderColorTone
  /** 主色 CSS 变量（全部复用 XiHan 语义令牌，自动适配亮/暗主题与动态配色） */
  color: string
  /** 浅底色混合表达式 */
  bg: string
  /** 描边色混合表达式 */
  border: string
}

const SPIDER_PALETTE: readonly SpiderPaletteEntry[] = [
  {
    tone: 'brand',
    color: 'var(--xh-fg-brand)',
    bg: 'color-mix(in srgb, var(--xh-fg-brand) 16%, var(--xh-bg-surface))',
    border: 'color-mix(in srgb, var(--xh-fg-brand) 52%, var(--xh-border-default))',
  },
  {
    tone: 'info',
    color: 'var(--xh-fg-info)',
    bg: 'color-mix(in srgb, var(--xh-fg-info) 16%, var(--xh-bg-surface))',
    border: 'color-mix(in srgb, var(--xh-fg-info) 52%, var(--xh-border-default))',
  },
  {
    tone: 'success',
    color: 'var(--xh-fg-success)',
    bg: 'color-mix(in srgb, var(--xh-fg-success) 16%, var(--xh-bg-surface))',
    border: 'color-mix(in srgb, var(--xh-fg-success) 52%, var(--xh-border-default))',
  },
  {
    tone: 'warning',
    color: 'var(--xh-fg-warning)',
    bg: 'color-mix(in srgb, var(--xh-fg-warning) 18%, var(--xh-bg-surface))',
    border: 'color-mix(in srgb, var(--xh-fg-warning) 54%, var(--xh-border-default))',
  },
  {
    tone: 'danger',
    color: 'var(--xh-fg-danger)',
    bg: 'color-mix(in srgb, var(--xh-fg-danger) 15%, var(--xh-bg-surface))',
    border: 'color-mix(in srgb, var(--xh-fg-danger) 50%, var(--xh-border-default))',
  },
  {
    tone: 'accent',
    color: 'var(--xh-fg-default)',
    bg: 'color-mix(in srgb, var(--xh-fg-default) 11%, var(--xh-bg-surface))',
    border: 'color-mix(in srgb, var(--xh-fg-default) 38%, var(--xh-border-default))',
  },
]

const KNOWN_SPIDER_SLOTS: Record<string, number> = {
  'global-pulse': 0,
  'weather-forecast': 1,
  'gaokao-schools': 3,
  'gaokao-scores': 3,
  'gaokao-majors': 3,
  'fx-rates': 2,
  'gold-quote': 4,
}

/** 按爬虫标识稳定映射固定语义配色，让 Spider → Run → Host 舱片全链路同色贯通 */
export function resolveSpiderPalette(spiderId: string): SpiderPaletteEntry {
  const key = spiderId.trim().toLowerCase()
  const presetIdx = KNOWN_SPIDER_SLOTS[key]
  if (presetIdx !== undefined)
    return SPIDER_PALETTE[presetIdx]!

  let hash = 2166136261
  for (let i = 0; i < key.length; i += 1) {
    hash ^= key.charCodeAt(i)
    hash = Math.imul(hash, 16777619)
  }
  return SPIDER_PALETTE[(hash >>> 0) % SPIDER_PALETTE.length]!
}
