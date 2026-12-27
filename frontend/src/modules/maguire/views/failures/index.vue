<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries } from '@xihan-ui/headless'
import type { NormalizedAttemptItem, NormalizedFailureItem } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonIndicator,
  XhButtonLabel,
  XhButtonPrefix,
  XhCartesianChartRoot,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerRoot,
  XhDrawerTitle,
  XhSpinner,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XInput, XJsonBlock, XPageShell, XSegmented } from '~/components'
import { dialog, toast, toastLoadFailed } from '~/composables'
import { mgFailures } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate, formatFileSize } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  extractRecordList,
  formatOptionalDurationMs,
  normalizeAttemptItem,
  normalizeFailureItem,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type PreviewResp = ResponseOf<'mg-failures.preview-replay'>
type ExecuteResp = ResponseOf<'mg-failures.execute-replay'>

const { t, locale } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const listGuard = createRequestGuard()
const previewGuard = createRequestGuard()
const attemptGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-failures.manage'))

const loading = ref(false)
const coverage = ref<string | null>(null)
const viewMode = ref<'current' | 'history'>('current')
const runIdFilter = ref('')
const spiderIdFilter = ref('')
const businessKeyFilter = ref('')
const eventKindFilter = ref('')
const rows = ref<NormalizedFailureItem[]>([])
const selectedTaskIds = ref<string[]>([])

const previewLoading = ref(false)
const previewResult = ref<PreviewResp | null>(null)
/** 不可变预览任务快照：执行重放严格消费本集合，确保 preview set === execute set */
const previewTaskIds = ref<string[]>([])
const previewInvalidated = ref(false)
const replayReason = ref('')
const executeLoading = ref(false)
const executeResult = ref<ExecuteResp | null>(null)

const attemptDrawerOpen = ref(false)
const attemptLoading = ref(false)
const activeFailure = ref<NormalizedFailureItem | null>(null)
const attempts = ref<NormalizedAttemptItem[]>([])
const selectedAttemptIndex = ref(0)

const modeOptions = computed(() => [
  {
    label: t('maguire.failures.mode_current_dead'),
    value: 'current' as const,
  },
  {
    label: t('maguire.failures.mode_history'),
    value: 'history' as const,
  },
])

/** 清空不可变预览快照（筛选或勾选变化时调用） */
function invalidatePreview(markStale = false): void {
  const hadSnapshot = previewTaskIds.value.length > 0 || previewResult.value !== null
  previewGuard.invalidate()
  previewResult.value = null
  previewTaskIds.value = []
  previewInvalidated.value = markStale && hadSnapshot
}

/** 构造服务端支持的筛选参数（不再发送不支持的 errorCategory） */
function buildServerFilters() {
  return {
    ...ctx.queryContext(),
    mode: viewMode.value,
    runId: runIdFilter.value.trim() || null,
    spiderId: spiderIdFilter.value.trim() || null,
    businessKey: businessKeyFilter.value.trim() || null,
    eventKind: eventKindFilter.value.trim() || null,
  }
}

/** 拉取失败任务清单 */
async function fetchFailures(): Promise<void> {
  const seq = listGuard.next()
  loading.value = true
  try {
    const resp = await mgFailures.list({
      ...buildServerFilters(),
      limit: 100,
    })
    if (!listGuard.isLatest(seq))
      return
    coverage.value = resp.coverage
    rows.value = extractRecordList(resp.data, ['items', 'failures', 'tasks', 'data'])
      .map((item, idx) => normalizeFailureItem(item, idx))
    selectedTaskIds.value = []
    invalidatePreview(false)
  }
  catch (error) {
    if (!listGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (listGuard.isLatest(seq))
      loading.value = false
  }
}

/** 第一步：强制执行 Dry-Run 预览并锁定不可变 taskId 快照 */
async function runDryRunPreview(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const seq = previewGuard.next()
  previewLoading.value = true
  executeResult.value = null
  previewInvalidated.value = false
  try {
    const resp = await mgFailures.previewReplay({
      ...buildServerFilters(),
      maxTasks: Math.max(selectedTaskIds.value.length, 50),
    })
    if (!previewGuard.isLatest(seq))
      return
    previewResult.value = resp
    const snapshot = selectedTaskIds.value.length > 0
      ? [
          ...new Set(selectedTaskIds.value),
        ]
      : [
          ...new Set(resp.sampleTaskIds),
        ]
    previewTaskIds.value = snapshot
    toast.info(t('maguire.failures.preview_ready', { count: snapshot.length }))
  }
  catch (error) {
    if (!previewGuard.isLatest(seq))
      return
    invalidatePreview(false)
    toastLoadFailed(error)
  }
  finally {
    if (previewGuard.isLatest(seq))
      previewLoading.value = false
  }
}

const canExecuteReplay = computed(() =>
  canManage.value
  && ctx.hasExplicitRuntime
  && previewResult.value !== null
  && previewTaskIds.value.length > 0
  && replayReason.value.trim().length > 0,
)

/** 第二步：严格使用不可变 previewTaskIds 快照执行受控重放 */
async function executeControlledReplay(): Promise<void> {
  if (!canExecuteReplay.value)
    return
  const immutableTargets = [...previewTaskIds.value]
  const confirmed = await dialog.confirm({
    title: t('maguire.failures.confirm_replay_title'),
    content: t('maguire.failures.confirm_replay_desc', { count: immutableTargets.length }),
    tone: 'warning',
  })
  if (!confirmed)
    return

  executeLoading.value = true
  try {
    const resp = await mgFailures.executeReplay({
      ...ctx.queryContext(),
      taskIds: immutableTargets,
      reason: replayReason.value.trim(),
    })
    executeResult.value = resp
    toast.success(t('maguire.failures.replay_done', { ok: resp.succeededCount, fail: resp.failedCount }))
    invalidatePreview(false)
    selectedTaskIds.value = []
    await fetchFailures()
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    executeLoading.value = false
  }
}

/** 打开单任务尝试历史与 7 阶段耗时瀑布图抽屉（null 耗时与 0ms 严格区分） */
async function openAttempts(row: NormalizedFailureItem): Promise<void> {
  const seq = attemptGuard.next()
  activeFailure.value = row
  selectedAttemptIndex.value = 0
  attemptDrawerOpen.value = true
  attemptLoading.value = true
  attempts.value = []
  try {
    const resp = await mgFailures.attempts({
      ...ctx.queryContext(),
      taskId: row.taskId,
    })
    if (!attemptGuard.isLatest(seq))
      return
    attempts.value = extractRecordList(resp.data, ['attempts', 'items', 'data'])
      .map((item, idx) => normalizeAttemptItem(item, idx))
  }
  catch (error) {
    if (!attemptGuard.isLatest(seq))
      return
    toastLoadFailed(error)
    attempts.value = []
  }
  finally {
    if (attemptGuard.isLatest(seq))
      attemptLoading.value = false
  }
}

const activeAttempt = computed(() => attempts.value[selectedAttemptIndex.value] ?? attempts.value[0] ?? null)

/** 仅向瀑布图传入真实采集到（非 null）的阶段耗时，避免把未采集伪造为 0 */
const waterfallInfo = computed(() => {
  const cur = activeAttempt.value
  if (!cur)
    return { rows: [], hasUncollected: false }
  const entries = [
    { phase: 'QueueWait', durationMs: cur.queueWaitMs },
    { phase: 'QuotaWait', durationMs: cur.quotaWaitMs },
    { phase: 'HTTP', durationMs: cur.httpMs },
    { phase: 'Playwright', durationMs: cur.playwrightMs },
    { phase: 'Download', durationMs: cur.downloadMs },
    { phase: 'Parse', durationMs: cur.parseMs },
    { phase: 'Commit', durationMs: cur.commitMs },
  ]
  const hasUncollected = entries.some(item => item.durationMs === null)
  const rows = entries
    .filter((item): item is { phase: string, durationMs: number } => item.durationMs !== null)
  return { rows, hasUncollected }
})

const waterfallSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'durationMs',
    mark: 'bar',
    x: 'phase',
    y: 'durationMs',
    name: t('maguire.failures.phase_duration_ms'),
    labels: 'end',
  },
])

/** 汇总单次尝试的已采集耗时；全部未采集时返回 null */
function sumCollectedMs(row: NormalizedAttemptItem): number | null {
  const vals = [
    row.queueWaitMs,
    row.quotaWaitMs,
    row.httpMs,
    row.playwrightMs,
    row.downloadMs,
    row.parseMs,
    row.commitMs,
  ].filter((v): v is number => v !== null)
  if (vals.length === 0)
    return null
  return vals.reduce((acc, v) => acc + v, 0)
}

const uncollectedLabel = computed(() => t('maguire.common.uncollected'))

const failureColumns = computed<XDataTableColumn<NormalizedFailureItem>[]>(() => [
  {
    key: 'taskId',
    title: t('maguire.failures.task_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.taskId),
  },
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    minWidth: 132,
    ellipsis: true,
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    minWidth: 120,
    ellipsis: true,
  },
  {
    key: 'businessKey',
    title: t('maguire.failures.business_key'),
    minWidth: 120,
    ellipsis: true,
  },
  {
    key: 'currentTaskState',
    title: t('maguire.common.status'),
    width: 108,
    render: row => renderTag(row.currentTaskState, statusTone(row.currentTaskState)),
  },
  {
    key: 'errorCategory',
    title: t('maguire.failures.error_category'),
    width: 130,
    render: row => renderTag(row.errorCategory, 'danger'),
  },
  {
    key: 'attemptEpoch',
    title: t('maguire.failures.attempt_epoch'),
    width: 100,
    align: 'right',
  },
  {
    key: 'errorMessage',
    title: t('maguire.failures.error_message'),
    minWidth: 180,
    ellipsis: true,
  },
  {
    key: 'occurredAtUtc',
    title: t('maguire.failures.failed_at'),
    width: 156,
    render: row => formatDate(row.occurredAtUtc),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 124,
    fixed: 'right',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'subtle',
      onClick: () => openAttempts(row),
    }, () => t('maguire.failures.inspect_waterfall')),
  },
])

const attemptColumns = computed<XDataTableColumn<NormalizedAttemptItem>[]>(() => [
  {
    key: 'attemptEpoch',
    title: t('maguire.failures.attempt_epoch'),
    width: 96,
    align: 'right',
  },
  {
    key: 'outcome',
    title: t('maguire.common.status'),
    width: 104,
    render: row => renderTag(row.outcome, statusTone(row.outcome)),
  },
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 120,
    ellipsis: true,
  },
  {
    key: 'httpMs',
    title: 'HTTP',
    width: 92,
    render: row => formatOptionalDurationMs(row.httpMs, uncollectedLabel.value),
  },
  {
    key: 'playwrightMs',
    title: 'Playwright',
    width: 96,
    render: row => formatOptionalDurationMs(row.playwrightMs, uncollectedLabel.value),
  },
  {
    key: 'httpStatusCode',
    title: t('maguire.failures.http_status'),
    width: 88,
    render: row => row.httpStatusCode !== null
      ? String(row.httpStatusCode)
      : uncollectedLabel.value,
  },
  {
    key: 'responseBytes',
    title: t('maguire.failures.response_bytes'),
    width: 100,
    render: row => row.responseBytes !== null
      ? formatFileSize(row.responseBytes)
      : uncollectedLabel.value,
  },
  {
    key: 'totalMs',
    title: t('maguire.failures.total_ms'),
    width: 100,
    render: row => formatOptionalDurationMs(sumCollectedMs(row), uncollectedLabel.value),
  },
  {
    key: 'select',
    title: t('maguire.common.actions'),
    width: 92,
    render: (_row, index) => h(XhButton, {
      size: 'sm',
      variant: 'ghost',
      onClick: () => { selectedAttemptIndex.value = index },
    }, () => t('maguire.failures.view_phase')),
  },
])

watch([
  viewMode,
  selectedTaskIds,
], () => {
  invalidatePreview(true)
})

watch(() => ctx.runtimeCode, () => {
  attemptGuard.invalidate()
  attemptDrawerOpen.value = false
  activeFailure.value = null
  attempts.value = []
  executeResult.value = null
  invalidatePreview(false)
  void fetchFailures()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchFailures()
})

watch(viewMode, () => {
  void fetchFailures()
})

onMounted(() => {
  void fetchFailures()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.failures.title')"
        :coverage="coverage"
        :show-range="false"
        :loading="loading"
      />
    </template>

    <div class="mg-page">
      <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle">
        <XhAlertIndicator>
          <Icon icon="lucide:triangle-alert" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <!-- 强制 Dry-Run 预览护栏与不可变快照重放 -->
      <MaguirePageCard
        v-if="canManage"
        icon="lucide:rotate-ccw"
        :title="t('maguire.failures.replay_barrier_title')"
        :subtitle="t('maguire.failures.replay_barrier_desc')"
      >
        <div class="mg-replay-bar">
          <XhButton
            size="sm"
            variant="outline"
            :loading="previewLoading"
            :disabled="!ctx.hasExplicitRuntime"
            @click="runDryRunPreview"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:eye" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonIndicator />
            <XhButtonLabel>{{ t('maguire.failures.preview_replay_btn') }}</XhButtonLabel>
          </XhButton>

          <XInput
            v-model:value="replayReason"
            clearable
            class="mg-reason-input"
            :placeholder="t('maguire.failures.audit_reason_placeholder')"
          />

          <XhButton
            size="sm"
            variant="solid"
            tone="warning"
            :loading="executeLoading"
            :disabled="!canExecuteReplay"
            @click="executeControlledReplay"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:play" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonIndicator />
            <XhButtonLabel>{{ t('maguire.failures.execute_replay_btn') }} ({{ previewTaskIds.length }})</XhButtonLabel>
          </XhButton>
        </div>

        <XhAlertRoot v-if="previewInvalidated" tone="warning" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:triangle-alert" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>{{ t('maguire.failures.preview_expired_hint') }}</XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhAlertRoot v-if="previewResult" tone="info" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:info" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>
              <div class="mg-preview-chips">
                <XhTagRoot variant="subtle" size="sm" tone="info">
                  <XhTagLabel>{{ t('maguire.failures.estimated_count') }}: {{ previewResult.estimatedCount }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="outline" size="sm" tone="neutral">
                  <XhTagLabel>{{ t('maguire.context.coverage') }}: {{ previewResult.coverage }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" tone="warning">
                  <XhTagLabel>{{ t('maguire.failures.preview_snapshot_locked', { count: previewTaskIds.length }) }}</XhTagLabel>
                </XhTagRoot>
              </div>
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhAlertRoot v-if="executeResult" :tone="executeResult.failedCount > 0 ? 'warning' : 'success'" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:check-circle" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>
              {{ t('maguire.failures.replay_done', { ok: executeResult.succeededCount, fail: executeResult.failedCount }) }}
            </XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>
      </MaguirePageCard>

      <!-- 失败任务清单（对齐宿主 mode/runId/spiderId/businessKey/eventKind 参数） -->
      <MaguirePageCard
        icon="lucide:alert-triangle"
        :title="t('maguire.failures.list_title')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XSegmented v-model:value="viewMode" :options="modeOptions" />
            <XInput
              v-model:value="runIdFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.failures.run_id_placeholder')"
              @enter="fetchFailures"
            />
            <XInput
              v-model:value="spiderIdFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.failures.spider_id_placeholder')"
              @enter="fetchFailures"
            />
            <XInput
              v-model:value="businessKeyFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.failures.business_key_placeholder')"
              @enter="fetchFailures"
            />
            <XInput
              v-model:value="eventKindFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.failures.event_kind_placeholder')"
              @enter="fetchFailures"
            />
            <XhButton size="sm" variant="outline" @click="fetchFailures">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XDataTable
          v-model:checked-row-keys="selectedTaskIds"
          :columns="failureColumns"
          :data="rows"
          row-key="taskId"
          selectable
          :loading="loading"
        />
      </MaguirePageCard>
    </div>

    <!-- Viz #3: Single-Task Execution Phase Timing Waterfall 抽屉 -->
    <XhDrawerRoot v-model:open="attemptDrawerOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.failures.waterfall_drawer_title') }} · {{ activeFailure?.taskId }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div class="xh-loading-stage" :class="{ 'is-loading': attemptLoading }">
          <div class="xh-loading-stage__veil">
            <XhSpinner />
          </div>
          <div class="mg-drawer-stack">
            <MaguirePageCard
              icon="lucide:bar-chart-horizontal"
              :title="t('maguire.failures.viz_waterfall_title')"
              :subtitle="t('maguire.failures.viz_waterfall_desc')"
              :empty="!waterfallInfo.rows.length"
            >
              <XhAlertRoot v-if="waterfallInfo.hasUncollected" tone="info" variant="subtle">
                <XhAlertIndicator>
                  <Icon icon="lucide:info" width="16" height="16" />
                </XhAlertIndicator>
                <XhAlertContent>
                  <XhAlertDescription>{{ t('maguire.failures.phase_uncollected_hint') }}</XhAlertDescription>
                </XhAlertContent>
              </XhAlertRoot>
              <div class="mg-chart-box">
                <XhCartesianChartRoot
                  :data="waterfallInfo.rows"
                  :series="waterfallSeries"
                  orientation="horizontal"
                  :locale="locale"
                  :aria-label="t('maguire.failures.viz_waterfall_title')"
                />
              </div>
            </MaguirePageCard>

            <XDataTable
              :columns="attemptColumns"
              :data="attempts"
              row-key="rowKey"
              size="sm"
            />

            <XJsonBlock v-if="activeAttempt" :raw="toPrettyJson(activeAttempt.raw)" :default-expanded-depth="2" max-height="16rem" />
          </div>
        </div>
      </XhDrawerContent>
    </XhDrawerRoot>
  </XPageShell>
</template>

<style scoped>
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}

.mg-toolbar,
.mg-replay-bar,
.mg-preview-chips {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 11rem;
}

.mg-reason-input {
  flex: 1;
  min-inline-size: 16rem;
}

.mg-drawer-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
}

.mg-chart-box {
  min-block-size: 16rem;
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}
</style>
