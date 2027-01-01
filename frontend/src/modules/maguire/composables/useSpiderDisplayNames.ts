/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { VNodeChild } from 'vue'
import { computed, h, reactive, watch } from 'vue'
import { mgSpiders } from '~/contracts'
import { extractRecordList, pickString, pickStringArray } from './maguire-helpers'
import { useMaguireContextStore } from './useMaguireContext'

const displayNamesByRuntime = reactive<Record<string, Record<string, string>>>({})
const inFlightByRuntime = new Map<string, Promise<void>>()

function runtimeCacheKey(runtimeCode: string | null | undefined, tenantId: string | null | undefined): string {
  return `${(runtimeCode ?? '').trim() || '__all__'}::${(tenantId ?? '').trim() || '__all__'}`
}

/** 从 `/v1/spiders` 响应中提取 spiderId -> displayName 映射（兼容多 Spider 包与旧单字段形态） */
export function extractSpiderDisplayNames(rawData: unknown): Record<string, string> {
  const result: Record<string, string> = {}
  for (const item of extractRecordList(rawData, ['items', 'spiders', 'data'])) {
    const mapRaw = item.spiderDisplayNames
    if (mapRaw && typeof mapRaw === 'object' && !Array.isArray(mapRaw)) {
      for (const [id, label] of Object.entries(mapRaw as Record<string, unknown>)) {
        const trimmedId = id.trim()
        const trimmedLabel = typeof label === 'string'
          ? label.trim()
          : ''
        if (trimmedId && trimmedLabel && !result[trimmedId])
          result[trimmedId] = trimmedLabel
      }
    }

    const fallbackLabel = pickString(item, ['displayName', 'name'], '').trim()
    if (!fallbackLabel)
      continue

    const expandedIds = pickStringArray(item, ['spiderIds'])
    const targetIds = expandedIds.length > 0
      ? expandedIds
      : [
          pickString(item, ['spiderId', 'id'], ''),
        ].filter(Boolean)
    const singleId = targetIds.length === 1
      ? targetIds[0]
      : undefined
    if (singleId && !result[singleId])
      result[singleId] = fallbackLabel
  }
  return result
}

/**
 * 共享的 Spider 中文显示名查询与渲染助手。
 * 按运行域与租户缓存 `/v1/spiders` 返回的 `spiderDisplayNames`，未声明中文名时自动回退显示 `spiderId`。
 */
export function useSpiderDisplayNames() {
  const ctx = useMaguireContextStore()
  const key = computed(() => runtimeCacheKey(ctx.runtimeCode, ctx.normalizedTenantId))

  function isCacheableResponse(resp: { coverage?: string | null, data?: unknown }): boolean {
    if (resp.data === null || resp.data === undefined)
      return false
    const cov = (resp.coverage ?? '').trim().toLowerCase()
    return cov !== 'unreachable' && cov !== 'error' && cov !== 'failed' && cov !== 'unavailable' && cov !== 'not_configured'
  }

  function registerFromCatalog(
    rawData: unknown,
    targetKey: string = key.value,
    replace = false,
  ): Record<string, string> {
    const extracted = extractSpiderDisplayNames(rawData)
    if (replace) {
      displayNamesByRuntime[targetKey] = { ...extracted }
    }
    else {
      const current = displayNamesByRuntime[targetKey] ?? {}
      displayNamesByRuntime[targetKey] = {
        ...current,
        ...extracted,
      }
    }
    return extracted
  }

  function registerFromResponse(
    resp: { coverage?: string | null, data?: unknown },
    targetKey: string,
    replace = false,
  ): Record<string, string> {
    if (!isCacheableResponse(resp))
      return {}
    return registerFromCatalog(resp.data, targetKey, replace)
  }

  async function ensureLoaded(force = false): Promise<void> {
    const cacheKey = key.value
    if (!force && displayNamesByRuntime[cacheKey])
      return
    const existing = inFlightByRuntime.get(cacheKey)
    if (existing)
      return existing

    const queryCtx = ctx.queryContext()
    const request = (async () => {
      try {
        const resp = await mgSpiders.list({
          ...queryCtx,
        })
        // 远端不可达或空载荷时即使 HTTP 200 也不写入空缓存，确保后续刷新可重试恢复
        registerFromResponse(resp, cacheKey, resp.coverage === 'complete')
      }
      catch {
        // 请求失败不写入空缓存，避免临时抖动导致显示名长期无法恢复
      }
      finally {
        inFlightByRuntime.delete(cacheKey)
      }
    })()

    inFlightByRuntime.set(cacheKey, request)
    return request
  }

  function displayNameOf(spiderId: string | null | undefined): string {
    const trimmed = (spiderId ?? '').trim()
    if (!trimmed)
      return ''
    return displayNamesByRuntime[key.value]?.[trimmed] ?? ''
  }

  function formatSpiderLabel(spiderId: string | null | undefined): string {
    const trimmed = (spiderId ?? '').trim()
    if (!trimmed)
      return '-'
    const displayName = displayNameOf(trimmed)
    return displayName
      ? `${displayName} (${trimmed})`
      : trimmed
  }

  /** 渲染「主标题中文名 + 副标题等宽 spiderId」双行单元格，无中文名时仅显示 ID */
  function renderSpiderCell(spiderId: string | null | undefined, onClick?: () => void): VNodeChild {
    const trimmed = (spiderId ?? '').trim()
    if (!trimmed)
      return '-'
    const displayName = displayNameOf(trimmed)
    const primary = onClick
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn mg-spider-cell__title',
          onClick,
        }, displayName || trimmed)
      : h('span', { class: 'mg-spider-cell__title' }, displayName || trimmed)

    if (!displayName)
      return primary

    return h('div', { class: 'mg-spider-cell', title: `${displayName} (${trimmed})` }, [
      primary,
      h('span', { class: 'mg-spider-cell__id mg-mono' }, trimmed),
    ])
  }

  watch(key, () => {
    void ensureLoaded(false)
  }, { immediate: true })

  return {
    currentCacheKey: key,
    displayNameOf,
    formatSpiderLabel,
    renderSpiderCell,
    registerFromCatalog,
    registerFromResponse,
    ensureLoaded,
  }
}
