<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { JsonRecord } from '../composables/maguire-helpers'
import type { EditablePlanRecord } from './PlanEditorModal.vue'
import type { XDataTableColumn } from '~/components'
import { Icon } from '@iconify/vue'
import {
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerRoot,
  XhDrawerTitle,
  XhSpinner,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { renderTag, XDataTable, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed } from '~/composables'
import { mgPlans } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate } from '~/utils'
import {
  createRequestGuard,
  extractRecordList,
  isActionableId,
  pickBoolean,
  pickNumber,
  pickString,
  statusTone,
} from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'
import PlanEditorModal from './PlanEditorModal.vue'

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
 * 共享调度计划工作台面板：可在独立计划页与 Spider 详情页内嵌复用
 */
defineOptions({ name: 'PlanListPanel' })

const props = withDefaults(defineProps<{
  spiderId?: string | null
  defaultOperationId?: string
  compact?: boolean
}>(), {
  spiderId: null,
  defaultOperationId: '',
  compact: false,
})

const emit = defineEmits<{
  'update:coverage': [value: string | null]
  'update:loading': [value: boolean]
}>()

const { t } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const auth = useAuthStore()
const listGuard = createRequestGuard()
const historyGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-plans.manage'))
const canMutate = computed(() => canManage.value && ctx.hasExplicitRuntime)

const loading = ref(false)
const enabledFilter = ref<'all' | 'true' | 'false'>('all')
const plans = ref<PlanRow[]>([])

const editorOpen = ref(false)
const editingPlan = ref<PlanRow | null>(null)
const presetSpider = ref('')
const presetOperation = ref('')

const historyOpen = ref(false)
const historyLoading = ref(false)
const historyPlan = ref<PlanRow | null>(null)
const executions = ref<ExecutionRow[]>([])

const enabledOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  {
    label: t('maguire.common.enabled'),
    value: 'true',
  },
  {
    label: t('maguire.common.disabled'),
    value: 'false',
  },
])

/** 规整重叠策略枚举值，防止未知值回填为旧枚举 */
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

/** 拉取调度计划清单 */
async function fetchPlans(): Promise<void> {
  const seq = listGuard.next()
  loading.value = true
  emit('update:loading', true)
  try {
    const enabled = enabledFilter.value === 'all'
      ? null
      : enabledFilter.value === 'true'
    const resp = await mgPlans.list({
      ...ctx.queryContext(),
      enabled,
      spiderId: props.spiderId?.trim() || null,
      limit: 100,
    })
    if (!listGuard.isLatest(seq))
      return
    emit('update:coverage', resp.coverage)
    plans.value = extractRecordList(resp.data, ['items', 'plans', 'data'])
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
  }
  catch (error) {
    if (!listGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (listGuard.isLatest(seq)) {
      loading.value = false
      emit('update:loading', false)
    }
  }
}

/** 打开新建计划弹窗 */
function openCreate(spiderOverride?: string, operationOverride?: string): void {
  if (!canMutate.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  editingPlan.value = null
  presetSpider.value = spiderOverride ?? props.spiderId ?? ''
  presetOperation.value = operationOverride ?? props.defaultOperationId ?? ''
  editorOpen.value = true
}

/** 打开编辑计划弹窗 */
function openEdit(row: PlanRow): void {
  if (!canMutate.value) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  editingPlan.value = row
  presetSpider.value = row.spiderId
  presetOperation.value = ''
  editorOpen.value = true
}

/** 切换计划启用/停用状态 */
async function toggleEnabled(row: PlanRow): Promise<void> {
  if (!canMutate.value)
    return
  const next = !row.enabled
  await runWithToast('status', () => mgPlans.update({
    ...ctx.queryContext(),
    planId: row.planId,
    payloadJson: JSON.stringify({ enabled: next }),
  }), () => {
    void fetchPlans()
  })
}

/** 立即手动触发计划 */
async function triggerNow(row: PlanRow): Promise<void> {
  if (!canMutate.value)
    return
  const confirmed = await dialog.confirm({
    title: t('maguire.plans.confirm_trigger_title'),
    content: t('maguire.plans.confirm_trigger_desc', { name: row.planId }),
  })
  if (!confirmed)
    return
  try {
    await mgPlans.trigger({
      ...ctx.queryContext(),
      planId: row.planId,
    })
    toast.success(t('maguire.plans.trigger_success'))
    await fetchPlans()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

/** 删除调度计划 */
async function removePlan(row: PlanRow): Promise<void> {
  if (!canMutate.value)
    return
  const confirmed = await confirmDanger({
    title: t('maguire.plans.confirm_delete_title'),
    content: t('maguire.plans.confirm_delete_desc', { name: row.planId }),
  })
  if (!confirmed)
    return
  await runWithToast('delete', () => mgPlans.delete({
    ...ctx.queryContext(),
    planId: row.planId,
  }), () => {
    void fetchPlans()
  })
}

/** 查看计划触发历史与真实 fireId / actualTriggeredAtUtc */
async function openHistory(row: PlanRow): Promise<void> {
  const seq = historyGuard.next()
  historyPlan.value = row
  historyOpen.value = true
  historyLoading.value = true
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

/** 从触发历史中的 runId 跨页跳转到运行工作台 */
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

const columns = computed<XDataTableColumn<PlanRow>[]>(() => [
  {
    key: 'planId',
    title: t('maguire.plans.plan_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.planId),
  },
  ...(!props.spiderId
    ? [
        {
          key: 'spiderId',
          title: t('maguire.spiders.spider_id'),
          minWidth: 140,
          ellipsis: true,
        },
      ]
    : []),
  {
    key: 'spiderVersion',
    title: t('maguire.plans.version_strategy'),
    width: 120,
    render: row => row.spiderVersion
      ? renderTag(row.spiderVersion, 'info')
      : renderTag(t('maguire.common.follow_default_version'), 'neutral'),
  },
  {
    key: 'scheduleText',
    title: t('maguire.plans.cron_expr'),
    width: 148,
    render: row => h('span', { class: 'mg-mono' }, row.scheduleText),
  },
  {
    key: 'timeZoneId',
    title: t('maguire.plans.timezone'),
    width: 96,
  },
  {
    key: 'overlapPolicy',
    title: t('maguire.plans.overlap_policy'),
    width: 140,
  },
  {
    key: 'misfirePolicy',
    title: t('maguire.plans.misfire_policy'),
    width: 140,
  },
  {
    key: 'enabled',
    title: t('maguire.common.status'),
    width: 92,
    render: row => renderTag(
      row.enabled
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      row.enabled
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'nextFireAt',
    title: t('maguire.plans.next_fire'),
    width: 150,
    render: row => formatDate(row.nextFireAt),
  },
  ...(!props.compact
    ? [
        {
          key: 'lastRunId',
          title: t('maguire.plans.last_run_id'),
          minWidth: 132,
          ellipsis: true,
          render: (row: PlanRow) => isActionableId(row.lastRunId)
            ? h('button', {
                type: 'button',
                class: 'mg-link-btn',
                onClick: () => jumpToRun(row.lastRunId),
              }, row.lastRunId)
            : '-',
        },
      ]
    : []),
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 310,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, [
      h(XhButton, {
        size: 'sm',
        variant: 'subtle',
        onClick: () => openHistory(row),
      }, () => t('maguire.plans.history_btn')),
      ...(canManage.value
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'outline',
              disabled: !ctx.hasExplicitRuntime,
              onClick: () => triggerNow(row),
            }, () => t('maguire.plans.trigger_now')),
            h(XhButton, {
              size: 'sm',
              variant: 'ghost',
              disabled: !ctx.hasExplicitRuntime,
              onClick: () => toggleEnabled(row),
            }, () => row.enabled
              ? t('maguire.common.disable')
              : t('maguire.common.enable')),
            h(XhButton, {
              size: 'sm',
              variant: 'ghost',
              disabled: !ctx.hasExplicitRuntime,
              onClick: () => openEdit(row),
            }, () => t('maguire.common.edit')),
            h(XhButton, {
              size: 'sm',
              variant: 'ghost',
              tone: 'danger',
              disabled: !ctx.hasExplicitRuntime,
              onClick: () => removePlan(row),
            }, () => t('maguire.common.delete')),
          ]
        : []),
    ]),
  },
])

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
  // 切换运行域时关闭旧抽屉与弹窗并作废在途历史请求
  historyGuard.invalidate()
  historyOpen.value = false
  historyPlan.value = null
  executions.value = []
  editorOpen.value = false
  editingPlan.value = null
  void fetchPlans()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
  () => props.spiderId,
], () => {
  void fetchPlans()
})

onMounted(() => {
  void fetchPlans()
})

defineExpose({
  openCreate,
  refresh: fetchPlans,
})
</script>

<template>
  <div class="mg-plan-panel">
    <div class="mg-toolbar">
      <XSelect
        v-model:value="enabledFilter"
        :options="enabledOptions"
        class="mg-state-select"
        :aria-label="t('maguire.common.status')"
      />
      <XhButton size="sm" variant="outline" @click="fetchPlans">
        <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
      </XhButton>
      <XhButton
        v-if="canManage && props.compact"
        size="sm"
        variant="solid"
        :disabled="!ctx.hasExplicitRuntime"
        @click="openCreate()"
      >
        <XhButtonPrefix>
          <Icon icon="lucide:plus" width="14" height="14" />
        </XhButtonPrefix>
        <XhButtonLabel>{{ t('maguire.plans.create_btn') }}</XhButtonLabel>
      </XhButton>
    </div>

    <XDataTable
      :columns="columns"
      :data="plans"
      row-key="planId"
      :size="props.compact ? 'sm' : undefined"
      :loading="loading"
    />

    <PlanEditorModal
      v-model:show="editorOpen"
      :plan="editingPlan"
      :default-spider-id="presetSpider"
      :default-operation-id="presetOperation"
      @saved="fetchPlans"
    />

    <XhDrawerRoot v-model:open="historyOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.plans.history_title') }} · {{ historyPlan?.planId }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div class="xh-loading-stage" :class="{ 'is-loading': historyLoading }">
          <div class="xh-loading-stage__veil">
            <XhSpinner />
          </div>
          <XDataTable
            :columns="executionColumns"
            :data="executions"
            row-key="fireId"
            size="sm"
          />
        </div>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>

<style scoped>
.mg-plan-panel {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
}

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-state-select {
  inline-size: 10rem;
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}

:deep(.mg-row-actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
}

:deep(.mg-link-btn) {
  padding: 0;
  font-family: var(--xh-font-family-mono);
  color: var(--xh-fg-brand);
  cursor: pointer;
  background-color: transparent;
  border: 0;
}

:deep(.mg-link-btn:hover) {
  text-decoration: underline;
}
</style>
