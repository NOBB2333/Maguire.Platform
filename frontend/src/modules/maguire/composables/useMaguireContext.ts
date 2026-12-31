/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { ResponseOf } from '~/contracts'
import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { mgRuntimes } from '~/contracts'
import { createRequestGuard } from './maguire-helpers'

export type MgRuntimeItem = ResponseOf<'mg-runtimes.list'>['items'][number]
export type MaguireRangePreset = '1' | '6' | '24' | '72' | '168'
export type MaguireRefreshIntervalSec = 1 | 5 | 10 | 30 | 60

export const MAGUIRE_REFRESH_INTERVALS: readonly MaguireRefreshIntervalSec[] = [1, 5, 10, 30, 60]

const STORAGE_KEY = 'xihan.maguire.context'

interface PersistedContext {
  runtimeCode: string | null
  targetTenantId: string
  rangeHours: MaguireRangePreset
  autoRefresh: boolean
  refreshIntervalSec: MaguireRefreshIntervalSec
}

/** 校验持久化刷新间隔是否属于支持档位，异常时回落至默认 10 秒 */
function normalizeRefreshInterval(raw: unknown): MaguireRefreshIntervalSec {
  const num = Number(raw)
  return MAGUIRE_REFRESH_INTERVALS.includes(num as MaguireRefreshIntervalSec)
    ? (num as MaguireRefreshIntervalSec)
    : 10
}

/** 从本地存储恢复上次选择的运行域与筛选条件 */
function readPersisted(): Partial<PersistedContext> {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    if (!raw)
      return {}
    return JSON.parse(raw) as Partial<PersistedContext>
  }
  catch {
    return {}
  }
}

/** 将当前运行域上下文持久化到本地存储 */
function writePersisted(state: PersistedContext): void {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(state))
  }
  catch {}
}

/**
 * Maguire 全局上下文仓库：管理联邦运行域清单、当前运行域、目标租户、时间窗与自动刷新信号
 */
export const useMaguireContextStore = defineStore('maguire-context', () => {
  const initial = readPersisted()
  const runtimeGuard = createRequestGuard()

  const runtimes = ref<MgRuntimeItem[]>([])
  const loadingRuntimes = ref(false)
  const runtimeLoadError = ref<string | null>(null)
  const loadedOnce = ref(false)

  const runtimeCode = ref<string | null>(initial.runtimeCode ?? null)
  const targetTenantId = ref<string>(initial.targetTenantId ?? '')
  const rangeHours = ref<MaguireRangePreset>(initial.rangeHours ?? '24')
  const autoRefresh = ref<boolean>(initial.autoRefresh ?? false)
  const refreshIntervalSec = ref<MaguireRefreshIntervalSec>(normalizeRefreshInterval(initial.refreshIntervalSec))
  const refreshTick = ref(0)

  /** 是否已显式选中单一运行域（全部运行域仅支持只读聚合，写操作需明确运行域） */
  const hasExplicitRuntime = computed<boolean>(() => Boolean(runtimeCode.value && runtimeCode.value.trim() !== ''))

  const selectedRuntime = computed<MgRuntimeItem | null>(() => {
    if (!runtimeCode.value)
      return null
    return runtimes.value.find(item => item.runtimeCode === runtimeCode.value) ?? null
  })

  /** 规范化后的租户参数，空白字符串视为未指定 */
  const normalizedTenantId = computed<string | null>(() => {
    const trimmed = targetTenantId.value.trim()
    return trimmed === ''
      ? null
      : trimmed
  })

  /** 当前时间窗对应的小时数 */
  const hoursNumber = computed<number>(() => Number(rangeHours.value) || 24)

  /** 同步写入本地持久化 */
  function persist(): void {
    writePersisted({
      runtimeCode: runtimeCode.value,
      targetTenantId: targetTenantId.value,
      rangeHours: rangeHours.value,
      autoRefresh: autoRefresh.value,
      refreshIntervalSec: refreshIntervalSec.value,
    })
  }

  /** 拉取已登记的联邦运行时列表，并校正失效的选中值 */
  async function loadRuntimes(force = false): Promise<MgRuntimeItem[]> {
    if (loadingRuntimes.value && !force)
      return runtimes.value
    if (loadedOnce.value && !force)
      return runtimes.value

    const seq = runtimeGuard.next()
    loadingRuntimes.value = true
    runtimeLoadError.value = null
    try {
      const response = await mgRuntimes.list({
        page: { index: 1, size: 100 },
        filters: [],
        sorts: [],
        keyword: null,
      })
      if (!runtimeGuard.isLatest(seq))
        return runtimes.value
      runtimes.value = response.items
      loadedOnce.value = true
      // 首次访问且尚未保存偏好、集群仅有唯一启用运行域时，自动选中避免写操作被只读聚合拦截
      const hasPersistedChoice = Object.hasOwn(initial, 'runtimeCode')
      const enabledRuntimes = response.items.filter(item => item.isEnabled)
      if (!hasPersistedChoice && runtimeCode.value === null && enabledRuntimes.length === 1) {
        runtimeCode.value = enabledRuntimes[0]!.runtimeCode
        persist()
      }
      // 已选运行时不存在于清单时自动落到首个启用项或全部
      else if (runtimeCode.value && !response.items.some(item => item.runtimeCode === runtimeCode.value)) {
        const firstEnabled = enabledRuntimes[0] ?? response.items[0] ?? null
        runtimeCode.value = firstEnabled?.runtimeCode ?? null
        persist()
      }
      return runtimes.value
    }
    catch (error) {
      if (!runtimeGuard.isLatest(seq))
        return runtimes.value
      runtimeLoadError.value = error instanceof Error
        ? error.message
        : String(error)
      return runtimes.value
    }
    finally {
      if (runtimeGuard.isLatest(seq))
        loadingRuntimes.value = false
    }
  }

  /** 切换当前运行域 */
  function setRuntimeCode(code: string | null): void {
    runtimeCode.value = code && code.trim() !== ''
      ? code.trim()
      : null
    persist()
  }

  /** 更新目标运行时租户过滤值 */
  function setTargetTenantId(tenantId: string): void {
    targetTenantId.value = tenantId
    persist()
  }

  /** 切换 UTC 时间窗预设 */
  function setRangeHours(preset: MaguireRangePreset): void {
    rangeHours.value = preset
    persist()
  }

  /** 切换自动刷新开关 */
  function setAutoRefresh(enabled: boolean): void {
    autoRefresh.value = enabled
    persist()
  }

  /** 设置自动刷新频率（支持 1s / 5s / 10s / 30s / 60s） */
  function setRefreshIntervalSec(seconds: MaguireRefreshIntervalSec): void {
    refreshIntervalSec.value = normalizeRefreshInterval(seconds)
    persist()
  }

  /** 手动广播一次刷新信号，通知所有订阅页面拉取最新数据 */
  function triggerRefresh(): void {
    refreshTick.value += 1
  }

  /** 组装给运行时代理接口的公共上下文参数 */
  function queryContext(): { runtimeCode: string | null, targetTenantId: string | null } {
    return {
      runtimeCode: runtimeCode.value,
      targetTenantId: normalizedTenantId.value,
    }
  }

  return {
    runtimes,
    loadingRuntimes,
    runtimeLoadError,
    loadedOnce,
    runtimeCode,
    hasExplicitRuntime,
    targetTenantId,
    normalizedTenantId,
    rangeHours,
    hoursNumber,
    autoRefresh,
    refreshIntervalSec,
    refreshTick,
    selectedRuntime,
    loadRuntimes,
    setRuntimeCode,
    setTargetTenantId,
    setRangeHours,
    setAutoRefresh,
    setRefreshIntervalSec,
    triggerRefresh,
    queryContext,
  }
})

/** 获取 Maguire 共享上下文 Store，供所有 16 个页面与工具条复用 */
export function useMaguireContext() {
  return useMaguireContextStore()
}
