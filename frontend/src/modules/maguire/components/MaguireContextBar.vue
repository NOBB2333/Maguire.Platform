<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { MaguireRangePreset, MaguireRefreshIntervalSec } from '../composables/useMaguireContext'
import {
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, onMounted, onUnmounted, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { XIconButton, XInput, XSegmented, XSelect } from '~/components'
import { coverageTone, healthTone } from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'

/**
 * Maguire 紧凑顶部共享上下文栏：单行汇聚标题、状态徽标、运行域选择、时间窗、自动刷新与主操作槽
 */
defineOptions({ name: 'MaguireContextBar' })

const props = withDefaults(defineProps<{
  /** 页面标题键或已译标题 */
  title: string
  /** 当前页面数据覆盖度徽标（可选） */
  coverage?: string | null
  /** 是否显示时间窗预设 */
  showRange?: boolean
  /** 是否显示目标租户输入框 */
  showTenant?: boolean
  /** 是否处于数据刷新中 */
  loading?: boolean
}>(), {
  coverage: null,
  showRange: true,
  showTenant: true,
  loading: false,
})

const { t } = useI18n()
const router = useRouter()
const route = useRoute()
const ctx = useMaguireContext()

const ALL_RUNTIMES = '__all__'

const runtimeOptions = computed(() => [
  {
    label: t('maguire.context.all_runtimes'),
    value: ALL_RUNTIMES,
  },
  ...ctx.runtimes.map(item => ({
    label: `${item.name} (${item.runtimeCode})`,
    value: item.runtimeCode,
  })),
])

const selectedRuntimeValue = computed<string>({
  get: () => ctx.runtimeCode ?? ALL_RUNTIMES,
  set: (value) => {
    ctx.setRuntimeCode(value === ALL_RUNTIMES
      ? null
      : value)
  },
})

const tenantModel = computed<string>({
  get: () => ctx.targetTenantId,
  set: value => ctx.setTargetTenantId(value),
})

const rangeModel = computed<MaguireRangePreset>({
  get: () => ctx.rangeHours,
  set: value => ctx.setRangeHours(value),
})

const autoRefreshModel = computed<boolean>({
  get: () => ctx.autoRefresh,
  set: value => ctx.setAutoRefresh(value),
})

const refreshIntervalModel = computed<string>({
  get: () => String(ctx.refreshIntervalSec),
  set: value => ctx.setRefreshIntervalSec(Number(value) as MaguireRefreshIntervalSec),
})

const refreshIntervalOptions = computed<Array<{ label: string, value: string }>>(() => [
  {
    label: t('maguire.context.refresh_1s'),
    value: '1',
  },
  {
    label: t('maguire.context.refresh_5s'),
    value: '5',
  },
  {
    label: t('maguire.context.refresh_10s'),
    value: '10',
  },
  {
    label: t('maguire.context.refresh_30s'),
    value: '30',
  },
  {
    label: t('maguire.context.refresh_60s'),
    value: '60',
  },
])

const rangeOptions = computed<Array<{ label: string, value: MaguireRangePreset }>>(() => [
  { label: '1h', value: '1' },
  { label: '6h', value: '6' },
  { label: '24h', value: '24' },
  { label: '3d', value: '72' },
  { label: '7d', value: '168' },
])

let autoTimer: ReturnType<typeof setInterval> | null = null

/** 清理自动刷新定时器 */
function clearAutoTimer(): void {
  if (autoTimer) {
    clearInterval(autoTimer)
    autoTimer = null
  }
}

/** 按当前配置的秒数启动或停止轮询自动刷新（支持 1s / 5s / 10s / 30s / 60s） */
function syncAutoTimer(enabled: boolean, intervalSec: MaguireRefreshIntervalSec): void {
  clearAutoTimer()
  if (!enabled)
    return
  const ms = Math.max(1, intervalSec) * 1000
  autoTimer = setInterval(() => {
    ctx.triggerRefresh()
  }, ms)
}

/** 触发手动刷新，同步重载运行域清单并仅发出单次全局刷新信号 */
async function onRefresh(): Promise<void> {
  await ctx.loadRuntimes(true)
  ctx.triggerRefresh()
}

/** 跳转到目标 Maguire 路由 */
function jumpTo(path: string): void {
  if (route.path !== path)
    void router.push(path)
}

watch(
  [
    () => ctx.autoRefresh,
    () => ctx.refreshIntervalSec,
  ],
  ([enabled, intervalSec]) => syncAutoTimer(enabled, intervalSec),
  { immediate: true },
)

onMounted(() => {
  void ctx.loadRuntimes()
})

onUnmounted(() => {
  clearAutoTimer()
})
</script>

<template>
  <header class="mg-context-bar">
    <div class="mg-context-bar__heading">
      <h2 class="mg-context-bar__title">
        {{ props.title }}
      </h2>
      <XhTagRoot
        v-if="ctx.selectedRuntime"
        variant="subtle"
        size="sm"
        :tone="healthTone(ctx.selectedRuntime.lastHealthState)"
      >
        <XhTagLabel>{{ ctx.selectedRuntime.lastHealthState || t('maguire.common.unknown') }}</XhTagLabel>
      </XhTagRoot>
      <XhTagRoot
        v-if="props.coverage"
        variant="subtle"
        size="sm"
        :tone="coverageTone(props.coverage)"
      >
        <XhTagLabel>{{ t('maguire.context.coverage') }}: {{ props.coverage }}</XhTagLabel>
      </XhTagRoot>
    </div>

    <div class="mg-context-bar__controls">
      <div class="mg-context-bar__field mg-context-bar__field--runtime">
        <XSelect
          v-model:value="selectedRuntimeValue"
          :options="runtimeOptions"
          :loading="ctx.loadingRuntimes"
          :placeholder="t('maguire.context.runtime_placeholder')"
          :aria-label="t('maguire.context.runtime_label')"
        />
      </div>

      <div v-if="props.showTenant" class="mg-context-bar__field mg-context-bar__field--tenant">
        <XInput
          v-model:value="tenantModel"
          clearable
          :placeholder="t('maguire.context.tenant_placeholder')"
          :aria-label="t('maguire.context.tenant_label')"
          @enter="onRefresh"
        />
      </div>

      <XSegmented
        v-if="props.showRange"
        v-model:value="rangeModel"
        :options="rangeOptions"
      />

      <div class="mg-context-bar__auto-group">
        <label class="mg-context-bar__auto">
          <XhSwitch v-model:checked="autoRefreshModel" size="sm" />
          <span>{{ t('maguire.context.auto_refresh') }}</span>
        </label>
        <div class="mg-context-bar__interval">
          <XSelect
            v-model:value="refreshIntervalModel"
            :options="refreshIntervalOptions"
            :disabled="!autoRefreshModel"
            :aria-label="t('maguire.context.refresh_interval_label')"
          />
        </div>
      </div>

      <XIconButton
        icon="lucide:server"
        :label="t('maguire.runtimes.title')"
        variant="ghost"
        @click="jumpTo('/maguire/cluster?tab=runtimes')"
      />

      <XIconButton
        icon="lucide:refresh-cw"
        :label="t('maguire.common.refresh')"
        variant="outline"
        :loading="props.loading"
        @click="onRefresh"
      />

      <slot name="actions" />
    </div>
  </header>
</template>

<style scoped>
.mg-context-bar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-2) var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border-block-end: 1px solid var(--xh-border-subtle);
}

.mg-context-bar__heading {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-context-bar__title {
  margin: 0;
  font-size: var(--xh-font-size-md);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
  white-space: nowrap;
}

.mg-context-bar__controls {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: flex-end;
}

.mg-context-bar__field--runtime {
  min-inline-size: 11.5rem;
}

.mg-context-bar__field--tenant {
  inline-size: 10.5rem;
}

.mg-context-bar__auto-group {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-context-bar__auto {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-context-bar__interval {
  inline-size: 5.5rem;
}
</style>
