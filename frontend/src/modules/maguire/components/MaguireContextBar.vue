<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { MaguireRangePreset } from '../composables/useMaguireContext'
import { Icon } from '@iconify/vue'
import {
  XhButton,
  XhButtonIndicator,
  XhButtonLabel,
  XhButtonPrefix,
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, onMounted, onUnmounted, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { XInput, XSegmented, XSelect } from '~/components'
import { coverageTone, healthTone } from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'

/**
 * Maguire 顶部共享上下文栏：统一控制运行域选择、目标租户、UTC 时间窗、自动刷新与控制平面 / 数据平面快速跳转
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

const rangeOptions = computed<Array<{ label: string, value: MaguireRangePreset }>>(() => [
  { label: '1h', value: '1' },
  { label: '6h', value: '6' },
  { label: '24h', value: '24' },
  { label: '3d', value: '72' },
  { label: '7d', value: '168' },
])

/** 当前路径是否位于数据与开放服务平面 */
const isDataPlane = computed(() => {
  const dataRoutes = [
    '/maguire/results',
    '/maguire/deliveries',
    '/maguire/services',
    '/maguire/clients',
    '/maguire/calls',
    '/maguire/alerts',
    '/maguire/runtimes',
  ]
  return dataRoutes.some(prefix => route.path.startsWith(prefix))
})

let autoTimer: ReturnType<typeof setInterval> | null = null

/** 清理自动刷新定时器 */
function clearAutoTimer(): void {
  if (autoTimer) {
    clearInterval(autoTimer)
    autoTimer = null
  }
}

/** 启动或停止 15 秒轮询自动刷新 */
function syncAutoTimer(enabled: boolean): void {
  clearAutoTimer()
  if (!enabled)
    return
  autoTimer = setInterval(() => {
    ctx.triggerRefresh()
  }, 15_000)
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

watch(() => ctx.autoRefresh, enabled => syncAutoTimer(enabled), { immediate: true })

onMounted(() => {
  void ctx.loadRuntimes()
})

onUnmounted(() => {
  clearAutoTimer()
})
</script>

<template>
  <header class="mg-context-bar">
    <div class="mg-context-bar__row">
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
          v-if="ctx.selectedRuntime?.dbEngine"
          variant="outline"
          size="sm"
          tone="neutral"
        >
          <XhTagLabel>{{ ctx.selectedRuntime.dbEngine }}</XhTagLabel>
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

      <div class="mg-context-bar__nav">
        <XhButton
          size="sm"
          :variant="isDataPlane ? 'ghost' : 'subtle'"
          @click="jumpTo('/maguire/overview')"
        >
          <XhButtonPrefix>
            <Icon icon="lucide:layout-dashboard" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ t('maguire.context.control_plane') }}</XhButtonLabel>
        </XhButton>
        <XhButton
          size="sm"
          :variant="isDataPlane ? 'subtle' : 'ghost'"
          @click="jumpTo('/maguire/services')"
        >
          <XhButtonPrefix>
            <Icon icon="lucide:plug-zap" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ t('maguire.context.data_api_plane') }}</XhButtonLabel>
        </XhButton>
        <XhButton
          size="sm"
          variant="ghost"
          @click="jumpTo('/maguire/runtimes')"
        >
          <XhButtonPrefix>
            <Icon icon="lucide:server" width="14" height="14" />
          </XhButtonPrefix>
          <XhButtonLabel>{{ t('maguire.runtimes.title') }}</XhButtonLabel>
        </XhButton>
      </div>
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

      <label class="mg-context-bar__auto">
        <XhSwitch v-model:checked="autoRefreshModel" size="sm" />
        <span>{{ t('maguire.context.auto_refresh') }}</span>
      </label>

      <XhButton
        size="sm"
        variant="outline"
        :loading="props.loading"
        @click="onRefresh"
      >
        <XhButtonPrefix>
          <Icon icon="lucide:refresh-cw" width="14" height="14" />
        </XhButtonPrefix>
        <XhButtonIndicator />
        <XhButtonLabel>{{ t('maguire.common.refresh') }}</XhButtonLabel>
      </XhButton>

      <slot name="actions" />
    </div>
  </header>
</template>

<style scoped>
.mg-context-bar {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3) var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border-block-end: 1px solid var(--xh-border-subtle);
}

.mg-context-bar__row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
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
  font-size: var(--xh-text-heading-3-size);
  font-weight: var(--xh-text-heading-3-weight);
  color: var(--xh-fg-default);
}

.mg-context-bar__nav {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-context-bar__controls {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-context-bar__field--runtime {
  min-inline-size: 14rem;
}

.mg-context-bar__field--tenant {
  min-inline-size: 11rem;
}

.mg-context-bar__auto {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}
</style>
