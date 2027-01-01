<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
  XhDrawerBody,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerHeader,
  XhDrawerRoot,
  XhDrawerTitle,
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XInput, XSegmented, XSelect } from '~/components'
import { toastLoadFailed } from '~/composables'
import { mgTraces } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate, formatFileSize } from '~/utils'
import {
  createRequestGuard,
  formatDurationMs,
  isActionableId,
  shortenUrl,
  statusCodeTone,
} from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'
import HttpTraceDetailPane, { formatTraceUrl } from './HttpTraceDetailPane.vue'

type TraceSummary = ResponseOf<'mg-traces.by-run'>['items'][number]
type TraceDetail = ResponseOf<'mg-traces.get'>

/**
 * Chrome DevTools 风格 HTTP 抓包检查器：支持按 Run / Task 检索，以及抽屉或内联查看请求/响应详情
 */
defineOptions({ name: 'HttpTraceInspector' })

const props = withDefaults(defineProps<{
  /** 目标运行标识（Run 模式） */
  runId?: string | null
  /** 目标任务标识（Task 模式或 Run 下筛选） */
  taskId?: string | null
  /** 是否以单任务模式直查 byTask */
  taskOnly?: boolean
  /** 若提供则自动加载该 exchangeId 详情 */
  initialExchangeId?: string | null
  /** 可选覆盖运行时编码 */
  runtimeCode?: string | null
  /** 在父级抽屉内嵌使用时设为 true，详情直接内联展开而不叠加第二层抽屉 */
  inlineDetail?: boolean
}>(), {
  runId: null,
  taskId: null,
  taskOnly: false,
  initialExchangeId: null,
  runtimeCode: null,
  inlineDetail: false,
})

const emit = defineEmits<{
  clearTaskFilter: []
}>()

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const listGuard = createRequestGuard()
const detailGuard = createRequestGuard()

const canReadTraces = computed(() => auth.can('maguire.mg-traces.read'))

const loading = ref(false)
const coverage = ref<string | null>(null)
const errorBanner = ref<string | null>(null)
const items = ref<TraceSummary[]>([])
const totalCount = ref(0)
const page = ref(1)
const pageSize = ref(50)

const statusClass = ref<string>('all')
const methodFilter = ref<string>('all')
const workerFilter = ref('')
const keywordFilter = ref('')
// 默认开启 URL 解码，便于直接阅读中文与查询参数
const decodeUrl = ref(true)
let lastTargetKey = ''

const detailOpen = ref(false)
const detailLoading = ref(false)
const activeDetail = ref<TraceDetail | null>(null)

const resolvedRuntime = computed(() => props.runtimeCode ?? ctx.runtimeCode)

const emptyStateText = computed(() =>
  isActionableId(props.taskId) && !props.taskOnly
    ? t('maguire.traces.empty_for_task')
    : undefined,
)

const statusClassOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  { label: '2xx', value: '2xx' },
  { label: '4xx', value: '4xx' },
  { label: '5xx', value: '5xx' },
  {
    label: t('maguire.traces.status_error'),
    value: 'error',
  },
])

const methodOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  { label: 'GET', value: 'GET' },
  { label: 'POST', value: 'POST' },
  { label: 'PUT', value: 'PUT' },
  { label: 'DELETE', value: 'DELETE' },
])

/** 清空当前详情并作废在途详情请求 */
function clearDetail(): void {
  detailGuard.invalidate()
  activeDetail.value = null
  detailLoading.value = false
  detailOpen.value = false
}

/** 拉取抓包摘要列表 */
async function fetchTraces(options?: { clearStale?: boolean }): Promise<void> {
  if (!canReadTraces.value) {
    listGuard.invalidate()
    items.value = []
    totalCount.value = 0
    coverage.value = null
    errorBanner.value = null
    loading.value = false
    return
  }
  const seq = listGuard.next()
  loading.value = true
  errorBanner.value = null
  if (options?.clearStale) {
    items.value = []
    totalCount.value = 0
    coverage.value = null
  }
  try {
    if (props.taskOnly) {
      if (!isActionableId(props.taskId)) {
        items.value = []
        totalCount.value = 0
        coverage.value = null
        return
      }
      const resp = await mgTraces.byTask({
        taskId: props.taskId,
        runtimeCode: resolvedRuntime.value,
        targetTenantId: ctx.normalizedTenantId,
      })
      if (!listGuard.isLatest(seq))
        return
      coverage.value = resp.coverage
      errorBanner.value = resp.errorMessage ?? null
      items.value = resp.items
      totalCount.value = resp.totalCount
      return
    }

    if (!isActionableId(props.runId)) {
      items.value = []
      totalCount.value = 0
      coverage.value = null
      return
    }
    const resp = await mgTraces.byRun({
      runId: props.runId,
      runtimeCode: resolvedRuntime.value,
      targetTenantId: ctx.normalizedTenantId,
      statusClass: statusClass.value === 'all'
        ? null
        : statusClass.value,
      method: methodFilter.value === 'all'
        ? null
        : methodFilter.value,
      workerId: workerFilter.value.trim() || null,
      taskId: isActionableId(props.taskId)
        ? props.taskId
        : null,
      keyword: keywordFilter.value.trim() || null,
      limit: pageSize.value,
      offset: (page.value - 1) * pageSize.value,
    })
    if (!listGuard.isLatest(seq))
      return
    coverage.value = resp.coverage
    errorBanner.value = resp.errorMessage ?? null
    items.value = resp.items
    totalCount.value = resp.totalCount
  }
  catch (error) {
    if (!listGuard.isLatest(seq))
      return
    items.value = []
    totalCount.value = 0
    coverage.value = null
    toastLoadFailed(error)
  }
  finally {
    if (listGuard.isLatest(seq))
      loading.value = false
  }
}

/** 加载单次 HTTP 交互详情；内联模式下直接展示在列表下方而不弹出嵌套抽屉 */
async function openExchange(exchangeId: string): Promise<void> {
  if (!canReadTraces.value || !isActionableId(exchangeId))
    return
  const seq = detailGuard.next()
  if (!props.inlineDetail)
    detailOpen.value = true
  detailLoading.value = true
  activeDetail.value = null
  try {
    const resp = await mgTraces.get({
      exchangeId,
      runtimeCode: resolvedRuntime.value,
      targetTenantId: ctx.normalizedTenantId,
    })
    if (!detailGuard.isLatest(seq))
      return
    activeDetail.value = resp
  }
  catch (error) {
    if (!detailGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (detailGuard.isLatest(seq))
      detailLoading.value = false
  }
}

const columns = computed<XDataTableColumn<TraceSummary>[]>(() => [
  {
    key: 'startedAtUtc',
    title: t('maguire.traces.time'),
    width: 148,
    render: row => formatDate(row.startedAtUtc, 'MM-DD HH:mm:ss'),
  },
  {
    key: 'method',
    title: t('maguire.traces.method'),
    width: 78,
    render: row => renderTag(row.method, row.method === 'POST'
      ? 'warning'
      : 'info'),
  },
  {
    key: 'statusCode',
    title: t('maguire.traces.status'),
    width: 84,
    render: row => renderTag(
      row.statusCode !== null && row.statusCode !== undefined
        ? String(row.statusCode)
        : t('maguire.traces.status_error'),
      statusCodeTone(row.statusCode),
    ),
  },
  {
    key: 'url',
    title: 'URL',
    minWidth: 260,
    ellipsis: true,
    render: (row) => {
      // 根据解码开关同步切换表格文本与完整 URL 悬停提示
      const displayText = formatTraceUrl(shortenUrl(row.url), decodeUrl.value)
      const fullText = formatTraceUrl(row.url, decodeUrl.value)
      return h('button', {
        type: 'button',
        class: 'mg-link-btn',
        title: fullText,
        onClick: () => openExchange(row.exchangeId),
      }, displayText)
    },
  },
  {
    key: 'workerId',
    title: t('maguire.traces.worker'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.workerId || '-'),
  },
  {
    key: 'originHost',
    title: t('maguire.traces.origin_host'),
    minWidth: 130,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.originHost || '-'),
  },
  {
    key: 'durationMs',
    title: t('maguire.calls.duration'),
    width: 96,
    align: 'right',
    render: row => formatDurationMs(row.durationMs),
  },
  {
    key: 'responseBytes',
    title: t('maguire.traces.size'),
    width: 96,
    align: 'right',
    render: row => row.responseBytes !== null && row.responseBytes !== undefined
      ? formatFileSize(row.responseBytes)
      : '-',
  },
  {
    key: 'errorCategory',
    title: t('maguire.traces.error'),
    minWidth: 140,
    ellipsis: true,
    render: row => row.errorCategory || row.errorMessage
      ? renderTag(row.errorCategory || row.errorMessage || '-', 'danger')
      : '-',
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 88,
    fixed: 'right',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'subtle',
      onClick: () => openExchange(row.exchangeId),
    }, () => t('maguire.common.inspect')),
  },
])

// 筛选目标或运行时/权限上下文变化时重置筛选条件与页码并刷新摘要列表，避免旧过滤项或旧行数据遮挡新任务抓包
watch([
  () => props.runId,
  () => props.taskId,
  () => props.taskOnly,
  () => resolvedRuntime.value,
  () => ctx.normalizedTenantId,
  () => canReadTraces.value,
], ([runId, taskId, taskOnly, runtime, tenant], prev) => {
  const prevRunId = prev?.[0]
  const prevTaskId = prev?.[1]
  const targetKey = `${runtime ?? ''}|${tenant ?? ''}|${taskOnly ? 'task' : 'run'}|${runId ?? ''}|${taskId ?? ''}`
  const targetChanged = targetKey !== lastTargetKey
  lastTargetKey = targetKey
  if (runId !== prevRunId || (isActionableId(taskId) && taskId !== prevTaskId)) {
    statusClass.value = 'all'
    methodFilter.value = 'all'
    workerFilter.value = ''
    keywordFilter.value = ''
  }
  page.value = 1
  if (!canReadTraces.value || targetChanged || (props.inlineDetail && !isActionableId(props.initialExchangeId)))
    clearDetail()
  void fetchTraces({ clearStale: targetChanged })
}, { immediate: true })

// 外部指定抓包 ID 变化时同步加载或清空详情
watch(() => props.initialExchangeId, (next) => {
  if (isActionableId(next))
    void openExchange(next)
  else if (props.inlineDetail)
    clearDetail()
}, { immediate: true })
</script>

<template>
  <div class="mg-trace-panel">
    <XhAlertRoot v-if="!canReadTraces" tone="warning" variant="subtle">
      <XhAlertIndicator>
        <Icon icon="lucide:shield-alert" width="16" height="16" />
      </XhAlertIndicator>
      <XhAlertContent>
        <XhAlertDescription>{{ t('maguire.traces.permission_denied') }}</XhAlertDescription>
      </XhAlertContent>
    </XhAlertRoot>

    <template v-else>
      <div v-if="!props.taskOnly" class="mg-trace-toolbar">
        <XSegmented
          v-model:value="statusClass"
          class="mg-trace-segmented"
          :options="statusClassOptions"
          @update:value="() => { page = 1; void fetchTraces() }"
        />
        <XSelect
          v-model:value="methodFilter"
          :options="methodOptions"
          class="mg-trace-method"
          :aria-label="t('maguire.traces.method')"
          @update:value="() => { page = 1; void fetchTraces() }"
        />
        <XInput
          v-model:value="keywordFilter"
          clearable
          class="mg-trace-search"
          :placeholder="t('maguire.traces.search_placeholder')"
          @enter="() => { page = 1; void fetchTraces() }"
        />
        <XInput
          v-model:value="workerFilter"
          clearable
          class="mg-trace-worker"
          :placeholder="t('maguire.cluster.worker_id')"
          @enter="() => { page = 1; void fetchTraces() }"
        />
        <div class="mg-trace-toolbar__tail">
          <div v-if="isActionableId(props.taskId)" class="mg-trace-task-pill">
            <XhTagRoot variant="subtle" size="sm" tone="info">
              <XhTagLabel>Task: {{ props.taskId }}</XhTagLabel>
            </XhTagRoot>
            <XhButton
              size="sm"
              variant="ghost"
              class="mg-trace-nowrap"
              @click="emit('clearTaskFilter')"
            >
              <XhButtonLabel>{{ t('maguire.traces.clear_task') }}</XhButtonLabel>
            </XhButton>
          </div>
          <label class="mg-trace-switch">
            <XhSwitch v-model:checked="decodeUrl" size="sm" />
            <span>{{ t('maguire.traces.decode_url') }}</span>
          </label>
          <XhButton size="sm" variant="outline" class="mg-trace-nowrap" :loading="loading" @click="() => void fetchTraces()">
            <XhButtonPrefix>
              <Icon icon="lucide:refresh-cw" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
          </XhButton>
          <XhTagRoot v-if="coverage" variant="outline" size="sm" tone="neutral" class="mg-trace-nowrap">
            <XhTagLabel>{{ totalCount }} {{ t('maguire.traces.requests_unit') }} · {{ coverage }}</XhTagLabel>
          </XhTagRoot>
        </div>
      </div>

      <XhAlertRoot v-if="errorBanner" tone="warning" variant="subtle">
        <XhAlertIndicator>
          <Icon icon="lucide:triangle-alert" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ errorBanner }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XDataTable
        :columns="columns"
        :data="items"
        row-key="exchangeId"
        :loading="loading"
        :empty-text="emptyStateText"
        :pagination="props.taskOnly ? undefined : {
          page,
          pageSize,
          itemCount: totalCount,
          onUpdatePage: (next) => { page = next; void fetchTraces() },
          onUpdatePageSize: (next) => { pageSize = next; page = 1; void fetchTraces() },
        }"
      />

      <!-- 内联详情面板：嵌套于父级抽屉时避免再弹出第二层抽屉 -->
      <section v-if="props.inlineDetail && (activeDetail || detailLoading)" class="mg-inline-detail">
        <HttpTraceDetailPane
          v-model:decode-url="decodeUrl"
          :detail="activeDetail"
          :loading="detailLoading"
          show-header
        />
      </section>
    </template>

    <!-- 独立抽屉模式：用于主工作台中的请求/响应详情检查（随权限撤销立即卸载并关闭） -->
    <XhDrawerRoot v-if="!props.inlineDetail && canReadTraces" v-model:open="detailOpen" placement="right">
      <XhDrawerContent class="mg-drawer-wide">
        <XhDrawerHeader>
          <XhDrawerTitle>
            <div class="mg-cell-inline">
              <XhTagRoot v-if="activeDetail" variant="subtle" size="sm" :tone="statusCodeTone(activeDetail.statusCode)">
                <XhTagLabel>{{ activeDetail.method }} {{ activeDetail.statusCode ?? t('maguire.traces.status_error') }}</XhTagLabel>
              </XhTagRoot>
              <span>{{ t('maguire.traces.detail_title') }}</span>
            </div>
          </XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <HttpTraceDetailPane
            v-model:decode-url="decodeUrl"
            :detail="activeDetail"
            :loading="detailLoading"
          />
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>

<style scoped>
.mg-trace-panel {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  min-inline-size: 0;
}

.mg-trace-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-trace-segmented {
  flex-shrink: 0;
}

.mg-trace-method {
  flex-shrink: 0;
  inline-size: 12rem;
}

.mg-trace-search,
.mg-trace-worker {
  flex: 1 1 12rem;
  min-inline-size: 10rem;
  max-inline-size: 20rem;
}

.mg-trace-toolbar__tail {
  display: flex;
  flex-shrink: 0;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  margin-inline-start: auto;
}

.mg-trace-task-pill {
  display: inline-flex;
  flex-shrink: 0;
  gap: var(--xh-space-1);
  align-items: center;
  padding-inline: var(--xh-space-1_5) var(--xh-space-1);
  padding-block: var(--xh-space-0_5);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-trace-switch {
  display: inline-flex;
  flex-shrink: 0;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
  cursor: pointer;
}

.mg-trace-nowrap {
  flex-shrink: 0;
  white-space: nowrap;
}

.mg-inline-detail {
  padding-block-start: var(--xh-space-3);
  border-block-start: 1px solid var(--xh-border-subtle);
  min-inline-size: 0;
}
</style>
