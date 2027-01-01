<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { EditablePlanRecord } from '../../components/PlanEditorModal.vue'
import type { JsonRecord } from '../../composables/maguire-helpers'
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource, XDataTableColumn } from '~/components'
import {
  XhDrawerBody,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerHeader,
  XhDrawerRoot,
  XhDrawerTitle,
  XhSpinner,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { renderTag, SchemaPage, XDataTable } from '~/components'
import { runWithToast, toast, toastLoadFailed } from '~/composables'
import { mgPlans, toSchemaPageResult } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import PlanEditorModal from '../../components/PlanEditorModal.vue'
import {
  createRequestGuard,
  extractRecordList,
  isActionableId,
  parsePlanTriggerOutcome,
  pickBoolean,
  pickNumber,
  pickString,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'
import { useSpiderDisplayNames } from '../../composables/useSpiderDisplayNames'

interface PlanRow extends EditablePlanRecord {
  scheduleText: string
  nextFireAt: string
  lastStatus: string
  lastRunId: string
}

interface ExecutionRow {
  fireId: string
  scheduledAt: string
  actualTriggeredAtUtc: string
  status: string
  runId: string
  replacedRunId: string
  reason: string
}

/**
 * 定时计划独立 SchemaPage 页面：核心 6 列 + 可选策略列（列设置/行速览可见）+ 统一行操作菜单
 */
defineOptions({ name: 'MaguirePlansView' })

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const spiderNames = useSpiderDisplayNames()
const auth = useAuthStore()

const historyGuard = createRequestGuard()
const schemaPageRef = ref<SchemaPageInstance | null>(null)
const loading = ref(false)
const coverage = ref<string | null>(null)

const asRow = (row: object) => row as PlanRow

const editorOpen = ref(false)
const editingPlan = ref<PlanRow | null>(null)
const presetSpider = ref('')
const presetOperation = ref('')
const presetVersion = ref('')

const historyOpen = ref(false)
const historyLoading = ref(false)
const historyPlan = ref<PlanRow | null>(null)
const executions = ref<ExecutionRow[]>([])
const execPage = ref(1)
const execPageSize = ref(10)

const pagedExecutions = computed(() => {
  if (executions.value.length <= 10)
    return executions.value
  const start = (execPage.value - 1) * execPageSize.value
  return executions.value.slice(start, start + execPageSize.value)
})

/** 规整重叠策略枚举值 */
function toOverlapPolicy(value: string): EditablePlanRecord['overlapPolicy'] {
  if (value === 'Allow' || value === 'Queue' || value === 'ReplaceCancelActive')
    return value
  return 'Forbid'
}

/** 规整漏触发策略枚举值 */
function toMisfirePolicy(value: string): EditablePlanRecord['misfirePolicy'] {
  if (value === 'FireOnceCoalesced' || value === 'CatchUpBounded')
    return value
  return 'Skip'
}

/** 跳转到运行工作台并携带当前上下文 */
function jumpToRun(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

/** SchemaPage 资源适配器：拉取宿主计划清单并执行本地分页切片 */
const resource: SchemaResource<PlanRow> = {
  page: async (params: SchemaQueryParams) => {
    loading.value = true
    try {
      const enabledFilter = params.filters.enabled
      const enabled = enabledFilter === 'true'
        ? true
        : enabledFilter === 'false'
          ? false
          : null
      const spiderId = typeof params.filters.spiderId === 'string'
        ? params.filters.spiderId.trim() || null
        : null
      const resp = await mgPlans.list({
        ...ctx.queryContext(),
        enabled,
        spiderId,
        limit: 200,
      })
      coverage.value = resp.coverage
      const mapped = extractRecordList(resp.data, ['items', 'plans', 'data'])
        .map((item: JsonRecord, idx: number): PlanRow => {
          const planId = pickString(item, ['planId', 'id'], `plan-${idx}`)
          const cronExpression = pickString(item, ['cronExpression', 'cron'], '') || null
          const intervalMs = pickNumber(item, ['intervalMs'], null)
          const spiderVersion = pickString(item, ['spiderVersion'], '') || null
          return {
            planId,
            spiderId: pickString(item, ['spiderId', 'spider'], ''),
            spiderVersion,
            cronExpression,
            intervalMs,
            scheduleText: cronExpression || (intervalMs !== null
              ? `${intervalMs} ms`
              : '-'),
            timeZoneId: pickString(item, ['timeZoneId'], 'UTC'),
            overlapPolicy: toOverlapPolicy(pickString(item, ['overlapPolicy'], 'Forbid')),
            misfirePolicy: toMisfirePolicy(pickString(item, ['misfirePolicy'], 'Skip')),
            enabled: pickBoolean(item, ['enabled', 'isEnabled'], true),
            nextFireAt: pickString(item, ['nextFireAtUtc'], ''),
            lastStatus: pickString(item, ['lastStatus'], ''),
            lastRunId: pickString(item, ['lastRunId'], ''),
            raw: item,
          }
        })
      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: mapped.slice(start, start + params.pageSize),
        total: mapped.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      loading.value = false
    }
  },
}

const enabledOptions = computed(() => [
  {
    label: t('maguire.common.enabled'),
    value: 'true',
  },
  {
    label: t('maguire.common.disabled'),
    value: 'false',
  },
])

const fields = computed<ListFieldSchema[]>(() => [
  {
    key: 'planId',
    title: t('maguire.plans.plan_id'),
    dataType: 'string',
    minWidth: 180,
    ellipsis: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asRow(row).planId),
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.spiders.search_placeholder'),
    minWidth: 180,
    ellipsis: true,
    order: 2,
    render: row => spiderNames.renderSpiderCell(asRow(row).spiderId),
  },
  {
    key: 'scheduleText',
    title: t('maguire.plans.cron_expr'),
    dataType: 'string',
    minWidth: 160,
    order: 3,
    render: row => h('span', { class: 'mg-mono' }, asRow(row).scheduleText),
  },
  {
    key: 'enabled',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: enabledOptions.value,
    width: 100,
    order: 4,
    render: row => renderTag(
      asRow(row).enabled
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asRow(row).enabled
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'nextFireAt',
    title: t('maguire.plans.next_fire'),
    dataType: 'datetime',
    minWidth: 168,
    order: 5,
    render: row => formatDate(asRow(row).nextFireAt),
  },
  {
    key: 'lastRunId',
    title: t('maguire.plans.last_run_id'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    order: 6,
    render: row => isActionableId(asRow(row).lastRunId)
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn',
          onClick: () => jumpToRun(asRow(row).lastRunId),
        }, asRow(row).lastRunId)
      : '-',
  },
  {
    key: 'spiderVersion',
    title: t('maguire.plans.version_strategy'),
    dataType: 'string',
    visible: false,
    minWidth: 130,
    order: 7,
    render: row => asRow(row).spiderVersion
      ? renderTag(asRow(row).spiderVersion!, 'info')
      : renderTag(t('maguire.common.follow_default_version'), 'neutral'),
  },
  {
    key: 'timeZoneId',
    title: t('maguire.plans.timezone'),
    dataType: 'string',
    visible: false,
    width: 110,
    order: 8,
  },
  {
    key: 'overlapPolicy',
    title: t('maguire.plans.overlap_policy'),
    dataType: 'string',
    visible: false,
    minWidth: 150,
    order: 9,
  },
  {
    key: 'misfirePolicy',
    title: t('maguire.plans.misfire_policy'),
    dataType: 'string',
    visible: false,
    minWidth: 150,
    order: 10,
  },
])

const schema = computed<PageSchema>(() => ({
  pageCode: 'maguire.plans.list',
  pageName: t('maguire.plans.title'),
  rowKey: 'planId',
  fields: fields.value,
  resource: resource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.plans.create_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      permission: 'maguire.mg-plans.manage',
    },
    {
      key: 'history',
      title: t('maguire.plans.history_btn'),
      scope: 'row',
      icon: 'lucide:history',
    },
    {
      key: 'trigger',
      title: t('maguire.plans.trigger_now'),
      scope: 'row',
      icon: 'lucide:play',
      confirm: true,
      confirmText: row => t('maguire.plans.confirm_trigger_desc', { name: asRow(row).planId }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-plans.manage',
    },
    {
      key: 'toggle',
      title: t('maguire.common.enable'),
      scope: 'row',
      icon: 'lucide:power',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-plans.manage',
      visible: row => !asRow(row).enabled,
    },
    {
      key: 'disable',
      title: t('maguire.common.disable'),
      scope: 'row',
      icon: 'lucide:power-off',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-plans.manage',
      visible: row => asRow(row).enabled,
    },
    {
      key: 'edit',
      title: t('maguire.common.edit'),
      scope: 'row',
      icon: 'lucide:pencil',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-plans.manage',
    },
    {
      key: 'delete',
      title: t('maguire.common.delete'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.plans.confirm_delete_desc', { name: asRow(row).planId }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-plans.manage',
    },
  ],
}))

/** 刷新 SchemaPage 列表 */
function reload(): void {
  void schemaPageRef.value?.reload()
}

/** 打开新建计划弹窗 */
function openCreate(spiderOverride?: string, operationOverride?: string, versionOverride?: string): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  editingPlan.value = null
  presetSpider.value = spiderOverride ?? ''
  presetOperation.value = operationOverride ?? ''
  presetVersion.value = versionOverride ?? ''
  editorOpen.value = true
}

/** 打开编辑计划弹窗 */
function openEdit(row: PlanRow): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  editingPlan.value = row
  presetSpider.value = row.spiderId
  presetOperation.value = ''
  presetVersion.value = ''
  editorOpen.value = true
}

/** 切换计划启用状态 */
async function toggleEnabled(row: PlanRow, next: boolean): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  await runWithToast('status', () => mgPlans.update({
    ...ctx.queryContext(),
    planId: row.planId,
    payloadJson: JSON.stringify({ enabled: next }),
  }), reload)
}

/** 立即触发计划并按真实触发结果展示运行号或跳过原因 */
async function triggerNow(row: PlanRow): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  try {
    const resp = await mgPlans.trigger({
      ...ctx.queryContext(),
      planId: row.planId,
    })
    const outcome = parsePlanTriggerOutcome(resp.data)
    // 生成真实运行号时反馈成功，否则以警告提示跳过状态与原因
    if (outcome.kind === 'fired') {
      toast.success(t('maguire.plans.trigger_fired_with_run', { runId: outcome.runId }))
    }
    else if (outcome.kind === 'skipped') {
      toast.warning(t('maguire.plans.trigger_skipped', {
        status: outcome.status,
        reason: outcome.reason || '-',
      }))
    }
    else {
      toast.success(t('maguire.plans.trigger_success'))
    }
    reload()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

/** 删除调度计划 */
async function removePlan(row: PlanRow): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  await runWithToast('delete', () => mgPlans.delete({
    ...ctx.queryContext(),
    planId: row.planId,
  }), reload)
}

/** 查看触发历史抽屉 */
async function openHistory(row: PlanRow): Promise<void> {
  const seq = historyGuard.next()
  historyPlan.value = row
  historyOpen.value = true
  historyLoading.value = true
  execPage.value = 1
  executions.value = []
  try {
    const resp = await mgPlans.executions({
      ...ctx.queryContext(),
      planId: row.planId,
      limit: 50,
    })
    if (!historyGuard.isLatest(seq))
      return
    executions.value = extractRecordList(resp.data, ['items', 'executions', 'data']).map((item: JsonRecord, idx: number) => ({
      fireId: pickString(item, ['fireId', 'executionId', 'id'], `fire-${idx}`),
      scheduledAt: pickString(item, ['scheduledAtUtc'], ''),
      actualTriggeredAtUtc: pickString(item, ['actualTriggeredAtUtc', 'firedAtUtc'], ''),
      status: pickString(item, ['status', 'decision', 'outcome'], 'Unknown'),
      runId: pickString(item, ['runId'], ''),
      replacedRunId: pickString(item, ['replacedRunId'], ''),
      reason: pickString(item, ['reason', 'detail', 'message'], ''),
    }))
  }
  catch (error) {
    if (!historyGuard.isLatest(seq))
      return
    toastLoadFailed(error)
    executions.value = []
  }
  finally {
    if (historyGuard.isLatest(seq))
      historyLoading.value = false
  }
}

/** 分发 SchemaPage 操作事件 */
function onAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRow(payload.row)
    : undefined
  switch (payload.key) {
    case 'create':
      openCreate()
      break
    case 'history':
      if (row)
        void openHistory(row)
      break
    case 'trigger':
      if (row)
        void triggerNow(row)
      break
    case 'toggle':
      if (row)
        void toggleEnabled(row, true)
      break
    case 'disable':
      if (row)
        void toggleEnabled(row, false)
      break
    case 'edit':
      if (row)
        openEdit(row)
      break
    case 'delete':
      if (row)
        void removePlan(row)
      break
  }
}

const executionColumns = computed<XDataTableColumn<ExecutionRow>[]>(() => [
  {
    key: 'fireId',
    title: t('maguire.plans.fire_id'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.fireId),
  },
  {
    key: 'status',
    title: t('maguire.plans.decision'),
    width: 140,
    render: row => renderTag(row.status, statusTone(row.status)),
  },
  {
    key: 'scheduledAt',
    title: t('maguire.plans.scheduled_at'),
    width: 156,
    render: row => formatDate(row.scheduledAt),
  },
  {
    key: 'actualTriggeredAtUtc',
    title: t('maguire.plans.fired_at'),
    width: 156,
    render: row => formatDate(row.actualTriggeredAtUtc),
  },
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    minWidth: 136,
    ellipsis: true,
    render: row => isActionableId(row.runId)
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn',
          onClick: () => jumpToRun(row.runId),
        }, row.runId)
      : '-',
  },
  {
    key: 'replacedRunId',
    title: t('maguire.plans.replaced_run_id'),
    minWidth: 120,
    ellipsis: true,
    render: row => isActionableId(row.replacedRunId)
      ? h('button', {
          type: 'button',
          class: 'mg-link-btn',
          onClick: () => jumpToRun(row.replacedRunId),
        }, row.replacedRunId)
      : '-',
  },
  {
    key: 'reason',
    title: t('maguire.common.detail'),
    minWidth: 140,
    ellipsis: true,
  },
])

watch(() => ctx.runtimeCode, () => {
  historyGuard.invalidate()
  historyOpen.value = false
  historyPlan.value = null
  executions.value = []
  editorOpen.value = false
  editingPlan.value = null
  reload()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  reload()
})

onMounted(() => {
  const qRuntime = typeof route.query.runtimeCode === 'string'
    ? route.query.runtimeCode
    : null
  if (qRuntime && qRuntime !== ctx.runtimeCode)
    ctx.setRuntimeCode(qRuntime)
  const qTenant = typeof route.query.targetTenantId === 'string'
    ? route.query.targetTenantId
    : null
  if (qTenant)
    ctx.setTargetTenantId(qTenant)

  if (route.query.action === 'create' && auth.can('maguire.mg-plans.manage') && ctx.hasExplicitRuntime) {
    const qSpiderId = typeof route.query.spiderId === 'string'
      ? route.query.spiderId
      : undefined
    const qOp = typeof route.query.operationId === 'string'
      ? route.query.operationId
      : undefined
    const qVersion = typeof route.query.version === 'string'
      ? route.query.version
      : undefined
    openCreate(qSpiderId, qOp, qVersion)
  }
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.plans.title')"
      :coverage="coverage"
      :show-range="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <SchemaPage ref="schemaPageRef" :schema="schema" @action="onAction">
        <PlanEditorModal
          v-model:show="editorOpen"
          :plan="editingPlan"
          :default-spider-id="presetSpider"
          :default-operation-id="presetOperation"
          :default-version="presetVersion"
          @saved="reload"
        />

        <XhDrawerRoot v-model:open="historyOpen" placement="right">
          <XhDrawerContent class="mg-drawer-wide">
            <XhDrawerHeader>
              <XhDrawerTitle>{{ t('maguire.plans.history_title') }} · {{ historyPlan?.planId }}</XhDrawerTitle>
            </XhDrawerHeader>
            <XhDrawerCloseTrigger />
            <XhDrawerBody class="mg-drawer-body">
              <div class="mg-drawer-stack xh-loading-stage" :class="{ 'is-loading': historyLoading }">
                <div class="xh-loading-stage__veil">
                  <XhSpinner />
                </div>
                <XDataTable
                  :columns="executionColumns"
                  :data="pagedExecutions"
                  row-key="fireId"
                  :pagination="executions.length > 10
                    ? {
                      page: execPage,
                      pageSize: execPageSize,
                      itemCount: executions.length,
                      pageSizes: [10, 20, 50],
                      compact: true,
                      onUpdatePage: (next: number) => { execPage = next },
                      onUpdatePageSize: (next: number) => { execPageSize = next; execPage = 1 },
                    }
                    : undefined"
                />
              </div>
            </XhDrawerBody>
          </XhDrawerContent>
        </XhDrawerRoot>
      </SchemaPage>
    </div>
  </div>
</template>
