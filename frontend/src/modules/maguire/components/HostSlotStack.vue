<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { Icon } from '@iconify/vue'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { resolveSpiderPalette } from '../composables/spider-palette'

export interface HostActivitySlice {
  runId: string
  spiderId: string
  spiderVersion?: string
  stage?: string
  executing: number
  leasedPending: number
}

interface SlotWafer {
  index: number
  occupied: boolean
  runId: string
  spiderId: string
  spiderVersion: string
  stage: string
  color: string
  bg: string
  border: string
  tooltip: string
}

/**
 * Host 内部「进站队列 → 临时 Worker 舱片栈」切片式可视化组件（类似星舰/面包片堆叠，零多余跨节点连线）。
 * 与 Spider 节点和 Run 卡片共享同一套语义配色，悬停可按 Spider / Run 联动高亮对应执行舱片。
 */
defineOptions({ name: 'HostSlotStack' })

const props = withDefaults(defineProps<{
  /** 当前 Host 上报的并发执行槽位总数（来自 workerConcurrency，旧节点缺失时自动回落） */
  concurrency?: number | null
  /** 已租约等待执行的入站任务数 */
  leasedPending: number
  /** 当前正在执行的任务数 */
  executing: number
  /** 按 (Run, Spider, Stage) 聚合的活动明细 */
  activities: HostActivitySlice[]
  /** 节点是否失联或遥测过期（为 true 时显示状态未知，避免误报空闲） */
  isStale?: boolean
  /** 外部悬停高亮的 Spider ID */
  highlightSpiderId?: string | null
  /** 外部悬停高亮的 Run ID */
  highlightRunId?: string | null
  /** 紧凑模式（用于 02-quota 全景架构图底部 Host 节点） */
  compact?: boolean
}>(), {
  concurrency: null,
  isStale: false,
  highlightSpiderId: null,
  highlightRunId: null,
  compact: false,
})

const { t } = useI18n()

/** 归一化临时 Worker 舱片槽位数（最多直接渲染 16 片，其余折叠计数防撑爆） */
const maxVisualWafers = computed(() => (props.compact ? 8 : 12))
const totalSlots = computed(() => {
  const raw = props.concurrency && props.concurrency > 0
    ? Math.round(props.concurrency)
    : 8
  return Math.max(raw, props.executing, 1)
})

const visibleSlots = computed(() => Math.min(totalSlots.value, maxVisualWafers.value))
const hiddenSlotCount = computed(() => Math.max(0, totalSlots.value - visibleSlots.value))

/** 将按 (Run, Spider, Stage) 聚合的活动数量展开为有序舱片栈 */
const wafers = computed<SlotWafer[]>(() => {
  if (props.isStale)
    return []

  const occupied: SlotWafer[] = []
  const sorted = [...props.activities]
    .filter(a => a.executing > 0)
    .sort((a, b) => a.spiderId.localeCompare(b.spiderId) || a.runId.localeCompare(b.runId))

  for (const act of sorted) {
    const palette = resolveSpiderPalette(act.spiderId)
    const count = Math.max(0, act.executing)
    for (let k = 0; k < count && occupied.length < visibleSlots.value; k += 1) {
      occupied.push({
        index: occupied.length,
        occupied: true,
        runId: act.runId,
        spiderId: act.spiderId,
        spiderVersion: act.spiderVersion ?? '',
        stage: act.stage ?? '',
        color: palette.color,
        bg: palette.bg,
        border: palette.border,
        tooltip: `${act.spiderId}${act.spiderVersion
          ? ` @ ${act.spiderVersion}`
          : ''} · Run #${act.runId}${act.stage
          ? ` · ${act.stage}`
          : ''}`,
      })
    }
  }

  // 若总数大于活动明细（例如旧版本无明细字段），用默认主题色补齐占用片数
  const fallbackPalette = resolveSpiderPalette('default')
  while (occupied.length < Math.min(props.executing, visibleSlots.value)) {
    occupied.push({
      index: occupied.length,
      occupied: true,
      runId: '',
      spiderId: 'unknown',
      spiderVersion: '',
      stage: '',
      color: fallbackPalette.color,
      bg: fallbackPalette.bg,
      border: fallbackPalette.border,
      tooltip: t('maguire.cluster.slot_state_executing'),
    })
  }

  const idleLabel = t('maguire.cluster.slot_idle')
  while (occupied.length < visibleSlots.value) {
    occupied.push({
      index: occupied.length,
      occupied: false,
      runId: '',
      spiderId: '',
      spiderVersion: '',
      stage: '',
      color: '',
      bg: '',
      border: '',
      tooltip: idleLabel,
    })
  }

  return occupied
})

const hasHighlight = computed(() => Boolean(props.highlightSpiderId || props.highlightRunId))

/** 判断单个舱片是否匹配外部悬停的 Spider 或 Run */
function isWaferHighlighted(wafer: SlotWafer): boolean {
  if (!hasHighlight.value)
    return false
  if (!wafer.occupied)
    return false
  if (props.highlightRunId && wafer.runId && wafer.runId === props.highlightRunId)
    return true
  if (props.highlightSpiderId && wafer.spiderId && wafer.spiderId === props.highlightSpiderId)
    return true
  return false
}

/** 计算当前处于活跃占用状态的 Spider 分组图例 */
const activeSpiderLegend = computed(() => {
  const counts = new Map<string, number>()
  for (const act of props.activities) {
    if (act.executing <= 0)
      continue
    counts.set(act.spiderId, (counts.get(act.spiderId) ?? 0) + act.executing)
  }
  return [
    ...counts.entries(),
  ].map(([spiderId, count]) => ({
    spiderId,
    count,
    palette: resolveSpiderPalette(spiderId),
  }))
})

const inboundChips = computed(() => Math.min(Math.max(0, props.leasedPending), 4))
</script>

<template>
  <div
    class="mg-slot-stack"
    :class="{ 'is-compact': props.compact, 'is-stale': props.isStale }"
  >
    <div class="mg-slot-stack__meta">
      <span class="mg-slot-stack__label">
        <Icon icon="lucide:layers" width="12" height="12" />
        <span>{{ t('maguire.cluster.slot_workers') }}</span>
      </span>
      <span class="mg-slot-stack__count mg-mono">
        {{
          props.isStale
            ? t('maguire.cluster.slot_state_stale')
            : t('maguire.cluster.host_slots_label', { used: props.executing, total: totalSlots })
        }}
      </span>
    </div>

    <!-- 进站队列细片 ▸ 临时 Worker 舱片栈（按 Spider 着色，空闲虚线空舱） -->
    <div class="mg-slot-stack__bay">
      <div
        class="mg-slot-inbound"
        :class="{ 'has-queue': !props.isStale && props.leasedPending > 0 }"
        :title="`${t('maguire.cluster.slot_inbound')}: ${props.leasedPending}`"
      >
        <span class="mg-slot-inbound__bars" aria-hidden="true">
          <i
            v-for="n in 4"
            :key="n"
            class="mg-slot-inbound__slice"
            :class="{ 'is-on': !props.isStale && n <= inboundChips }"
          />
        </span>
        <span class="mg-slot-inbound__num mg-mono">{{ props.isStale ? '-' : props.leasedPending }}</span>
      </div>

      <span class="mg-slot-arrow" aria-hidden="true">
        <Icon icon="lucide:chevron-right" width="12" height="12" />
      </span>

      <div class="mg-slot-wafers" role="list" :aria-label="t('maguire.cluster.slot_workers')">
        <span
          v-if="props.isStale"
          class="mg-slot-stale-note"
        >
          {{ t('maguire.cluster.slot_state_stale') }}
        </span>
        <template v-else>
          <span
            v-for="wafer in wafers"
            :key="wafer.index"
            role="listitem"
            class="mg-slot-wafer"
            :class="{
              'is-occupied': wafer.occupied,
              'is-lit': isWaferHighlighted(wafer),
              'is-dim': hasHighlight && !isWaferHighlighted(wafer),
            }"
            :style="wafer.occupied ? {
              backgroundColor: wafer.bg,
              borderColor: wafer.border,
              color: wafer.color,
            } : undefined"
            :title="wafer.tooltip"
          >
            <i v-if="wafer.occupied" class="mg-slot-wafer__core" :style="{ backgroundColor: wafer.color }" />
          </span>
          <span v-if="hiddenSlotCount > 0" class="mg-slot-more mg-mono">+{{ hiddenSlotCount }}</span>
        </template>
      </div>
    </div>

    <div v-if="!props.isStale && activeSpiderLegend.length > 0 && !props.compact" class="mg-slot-legend">
      <span
        v-for="item in activeSpiderLegend"
        :key="item.spiderId"
        class="mg-slot-legend__item mg-mono"
        :style="{
          backgroundColor: item.palette.bg,
          borderColor: item.palette.border,
          color: item.palette.color,
        }"
      >
        <i class="mg-slot-legend__dot" :style="{ backgroundColor: item.palette.color }" />
        <span>{{ item.spiderId }}</span>
        <strong>×{{ item.count }}</strong>
      </span>
    </div>
  </div>
</template>

<style scoped>
.mg-slot-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
  padding: var(--xh-space-2);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-slot-stack.is-compact {
  gap: var(--xh-space-1);
  padding: var(--xh-space-1_5) var(--xh-space-2);
  background-color: color-mix(in srgb, var(--xh-bg-surface) 82%, transparent);
}

.mg-slot-stack__meta {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
  font-size: var(--xh-font-size-xs);
}

.mg-slot-stack__label {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  color: var(--xh-fg-muted);
}

.mg-slot-stack__count {
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-slot-stack__bay {
  display: flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  min-inline-size: 0;
}

.mg-slot-inbound {
  display: inline-flex;
  flex-shrink: 0;
  gap: var(--xh-space-1);
  align-items: center;
  padding: 0 var(--xh-space-1_5);
  block-size: 1.5rem;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-pill);
}

.mg-slot-inbound.has-queue {
  color: var(--xh-fg-warning);
  background-color: color-mix(in srgb, var(--xh-fg-warning) 10%, var(--xh-bg-surface));
  border-color: color-mix(in srgb, var(--xh-fg-warning) 42%, var(--xh-border-default));
}

.mg-slot-inbound__bars {
  display: inline-flex;
  gap: var(--xh-space-0_5);
  align-items: flex-end;
  block-size: 0.75rem;
}

.mg-slot-inbound__slice {
  display: block;
  inline-size: 0.1875rem;
  block-size: 0.625rem;
  background-color: var(--xh-border-subtle);
  border-radius: var(--xh-shape-pill);
}

.mg-slot-inbound__slice.is-on {
  background-color: var(--xh-fg-warning);
}

.mg-slot-inbound__num {
  font-size: var(--xh-font-size-xs);
  font-weight: var(--xh-font-weight-semibold);
  line-height: 1;
}

.mg-slot-arrow {
  display: inline-flex;
  flex-shrink: 0;
  color: var(--xh-fg-subtle);
}

.mg-slot-wafers {
  display: flex;
  flex: 1;
  flex-wrap: nowrap;
  gap: var(--xh-space-1);
  align-items: center;
  min-inline-size: 0;
}

.mg-slot-wafer {
  position: relative;
  display: inline-flex;
  flex: 1 1 0;
  align-items: center;
  justify-content: center;
  min-inline-size: 0.75rem;
  block-size: 1.375rem;
  background-color: transparent;
  border: 1px dashed var(--xh-border-default);
  border-radius: var(--xh-shape-control);
  transition:
    opacity 0.16s ease,
    transform 0.16s ease,
    border-color 0.16s ease;
}

.mg-slot-stack.is-compact .mg-slot-wafer {
  block-size: 1.125rem;
}

.mg-slot-wafer.is-occupied {
  border-style: solid;
  border-width: 1.5px;
}

.mg-slot-wafer.is-lit {
  transform: translateY(-1px);
  box-shadow: 0 0 0 2px color-mix(in srgb, currentcolor 26%, transparent);
}

.mg-slot-wafer.is-dim {
  opacity: 0.28;
}

.mg-slot-wafer__core {
  display: block;
  inline-size: 0.3125rem;
  block-size: 0.75rem;
  border-radius: var(--xh-shape-pill);
  opacity: 0.85;
}

.mg-slot-stack.is-compact .mg-slot-wafer__core {
  inline-size: 0.25rem;
  block-size: 0.5625rem;
}

.mg-slot-more {
  flex-shrink: 0;
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-muted);
}

.mg-slot-stale-note {
  font-size: var(--xh-font-size-xs);
  color: var(--xh-fg-warning);
}

.mg-slot-legend {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-slot-legend__item {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  padding: 0 var(--xh-space-1_5);
  font-size: var(--xh-font-size-xs);
  line-height: 1.5;
  border: 1px solid;
  border-radius: var(--xh-shape-pill);
}

.mg-slot-legend__dot {
  display: block;
  inline-size: 0.375rem;
  block-size: 0.375rem;
  border-radius: var(--xh-shape-pill);
}
</style>
