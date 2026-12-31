<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { JsonRecord } from '../composables/maguire-helpers'
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource } from '~/components'
import type { SelectOption } from '~/types'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhSwitch,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
} from '@xihan-ui/vue'
import { computed, h, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, SchemaPage, XEditModal, XFieldLabel, XInput, XSelect } from '~/components'
import { runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgDeliveries, toSchemaPageResult } from '~/contracts'
import { useAuthStore } from '~/stores'
import {
  extractRecordList,
  isActionableId,
  pickBoolean,
  pickNumber,
  pickString,
  statusTone,
} from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'

/**
 * 外部系统事件订阅与 Outbox 投递面板（供独立路由页与告警中心内嵌页签复用）
 */
defineOptions({ name: 'DeliveriesPanel' })

const emit = defineEmits<{
  'update:loading': [value: boolean]
  'update:coverage': [value: string | null]
}>()

interface SubscriptionRow {
  subscriptionId: string
  kind: string
  destination: string
  eventTypeFilter: string
  secretRef: string
  isActive: boolean
}

interface OutboxRow {
  eventId: string
  subscriptionId: string
  deliveryState: string
  claimEpoch: number
  attempts: number
  availableAtUtc: string
  lastError: string
}

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()

const subsPageRef = ref<SchemaPageInstance | null>(null)
const outboxPageRef = ref<SchemaPageInstance | null>(null)

const loadingSubs = ref(false)
const loadingOutbox = ref(false)
const loading = computed(() => loadingSubs.value || loadingOutbox.value)

const canManage = computed(() => auth.can('maguire.mg-deliveries.manage'))
const activeTab = ref<'subscriptions' | 'outbox'>('subscriptions')
const subTotal = ref(0)
const outboxTotal = ref(0)

// 同步加载态给外层页面头部
watch(loading, val => emit('update:loading', val))

/** 行类型在 SchemaPage 边界放宽成 object，这里按本面板行类型取用 */
const asSub = (row: object) => row as SubscriptionRow
const asOutbox = (row: object) => row as OutboxRow

/** 刷新订阅与 Outbox 列表 */
function reload(): void {
  void subsPageRef.value?.reload()
  void outboxPageRef.value?.reload()
}

const kindOptions: SelectOption[] = [
  { label: 'Webhook', value: 'Webhook' },
  { label: 'RabbitMq', value: 'RabbitMq' },
  { label: 'Kafka', value: 'Kafka' },
]

const activeOptions = computed<SelectOption[]>(() => [
  {
    label: t('maguire.common.enabled'),
    value: 'true',
  },
  {
    label: t('maguire.common.disabled'),
    value: 'false',
  },
])

const outboxStateOptions: SelectOption[] = [
  { label: 'Pending', value: 'Pending' },
  { label: 'InFlight', value: 'InFlight' },
  { label: 'RetryWait', value: 'RetryWait' },
  { label: 'Succeeded', value: 'Succeeded' },
  { label: 'DeadLetter', value: 'DeadLetter' },
]

/** 事件过滤快捷预设：默认推荐批次级事件避免逐任务推送风暴 */
const eventFilterPresets = computed(() => [
  {
    key: 'batch',
    label: t('maguire.deliveries.preset_batch_only'),
    value: 'run.completed,run.failed',
    tone: 'success' as const,
  },
  {
    key: 'dlq',
    label: t('maguire.deliveries.preset_alert_dlq'),
    value: 'run.failed,dead_letter.summary',
    tone: 'warning' as const,
  },
  {
    key: 'all',
    label: t('maguire.deliveries.preset_all_events'),
    value: '*',
    tone: 'danger' as const,
  },
])

/** 事件订阅 SchemaPage 资源适配器（拉取后本地筛选与切片） */
const subscriptionsResource: SchemaResource<SubscriptionRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingSubs.value = true
    try {
      const resp = await mgDeliveries.subscriptions(ctx.queryContext())
      if (resp.coverage)
        emit('update:coverage', resp.coverage)
      const all = extractRecordList(resp.data, ['items', 'subscriptions', 'data']).map((item: JsonRecord, idx: number) => ({
        subscriptionId: pickString(item, ['subscriptionId', 'id'], `sub-${idx}`),
        kind: pickString(item, ['kind', 'transport', 'channel'], 'Webhook'),
        destination: pickString(item, [
          'destination',
          'endpoint',
          'url',
          'topic',
        ], '-'),
        eventTypeFilter: pickString(item, ['eventTypeFilter', 'eventTypes'], '*'),
        secretRef: pickString(item, ['secretRef'], ''),
        isActive: pickBoolean(item, ['isActive', 'enabled'], true),
      }))
      subTotal.value = all.length

      const keyword = typeof params.filters.keyword === 'string'
        ? params.filters.keyword.trim().toLowerCase()
        : ''
      const kindFilter = typeof params.filters.kind === 'string'
        ? params.filters.kind
        : ''
      const activeFilter = params.filters.isActive

      const filtered = all.filter((row) => {
        if (kindFilter && row.kind !== kindFilter)
          return false
        if (activeFilter !== undefined && activeFilter !== null && activeFilter !== '') {
          const wantActive = String(activeFilter) === 'true'
          if (row.isActive !== wantActive)
            return false
        }
        if (keyword) {
          const haystack = `${row.subscriptionId} ${row.destination} ${row.eventTypeFilter}`.toLowerCase()
          if (!haystack.includes(keyword))
            return false
        }
        return true
      })

      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: filtered.slice(start, start + params.pageSize),
        total: filtered.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      loadingSubs.value = false
    }
  },
}

/** Outbox 投递记录 SchemaPage 资源适配器 */
const outboxResource: SchemaResource<OutboxRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingOutbox.value = true
    try {
      const subscriptionId = typeof params.filters.subscriptionId === 'string' && params.filters.subscriptionId.trim()
        ? params.filters.subscriptionId.trim()
        : null
      const state = typeof params.filters.deliveryState === 'string' && params.filters.deliveryState
        ? params.filters.deliveryState
        : null

      const resp = await mgDeliveries.outbox({
        ...ctx.queryContext(),
        subscriptionId,
        state,
        limit: 100,
      })
      if (resp.coverage)
        emit('update:coverage', resp.coverage)

      const all = extractRecordList(resp.data, [
        'items',
        'entries',
        'deliveries',
        'data',
      ]).map((item: JsonRecord, idx: number) => ({
        eventId: pickString(item, [
          'eventId',
          'deliveryId',
          'outboxId',
          'id',
        ], `evt-${idx}`),
        subscriptionId: pickString(item, ['subscriptionId'], '-'),
        deliveryState: pickString(item, ['deliveryState', 'state', 'status'], 'Pending'),
        claimEpoch: pickNumber(item, ['claimEpoch', 'processingEpoch', 'epoch'], 0) ?? 0,
        attempts: pickNumber(item, ['attempts', 'attemptCount', 'retryCount'], 0) ?? 0,
        availableAtUtc: pickString(item, ['availableAtUtc', 'updatedAtUtc', 'createdAtUtc'], ''),
        lastError: pickString(item, ['lastError', 'errorMessage'], ''),
      }))
      outboxTotal.value = all.length

      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: all.slice(start, start + params.pageSize),
        total: all.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      loadingOutbox.value = false
    }
  },
}

const subFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.deliveries.subscription_id'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.deliveries.subscription_id'),
    order: 0,
  },
  {
    key: 'subscriptionId',
    title: t('maguire.deliveries.subscription_id'),
    dataType: 'string',
    minWidth: 150,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asSub(row).subscriptionId),
  },
  {
    key: 'kind',
    title: t('maguire.deliveries.transport'),
    dataType: 'enum',
    searchable: true,
    options: kindOptions,
    searchPlaceholder: t('maguire.deliveries.transport'),
    width: 110,
    exportable: true,
    order: 2,
    render: row => renderTag(asSub(row).kind, 'info'),
  },
  {
    key: 'destination',
    title: t('maguire.deliveries.destination'),
    dataType: 'string',
    minWidth: 220,
    ellipsis: true,
    exportable: true,
    order: 3,
    render: row => h('span', { class: 'mg-mono' }, asSub(row).destination),
  },
  {
    key: 'eventTypeFilter',
    title: t('maguire.deliveries.event_type_filter'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    exportable: true,
    order: 4,
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: activeOptions.value,
    searchPlaceholder: t('maguire.common.status'),
    width: 100,
    exportable: true,
    order: 5,
    render: row => renderTag(
      asSub(row).isActive
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asSub(row).isActive
        ? 'success'
        : 'neutral',
    ),
  },
])

const outboxFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'eventId',
    title: t('maguire.deliveries.event_id'),
    dataType: 'string',
    minWidth: 150,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asOutbox(row).eventId),
  },
  {
    key: 'subscriptionId',
    title: t('maguire.deliveries.subscription_id'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.deliveries.subscription_id'),
    minWidth: 140,
    ellipsis: true,
    exportable: true,
    order: 2,
  },
  {
    key: 'deliveryState',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: outboxStateOptions,
    searchPlaceholder: t('maguire.common.status'),
    width: 118,
    exportable: true,
    order: 3,
    render: row => renderTag(asOutbox(row).deliveryState, statusTone(asOutbox(row).deliveryState)),
  },
  {
    key: 'claimEpoch',
    title: t('maguire.deliveries.claim_epoch'),
    dataType: 'number',
    width: 108,
    exportable: true,
    order: 4,
  },
  {
    key: 'attempts',
    title: t('maguire.runs.attempts'),
    dataType: 'number',
    width: 84,
    exportable: true,
    order: 5,
  },
  {
    key: 'availableAtUtc',
    title: t('maguire.deliveries.available_at'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 6,
  },
  {
    key: 'lastError',
    title: t('maguire.failures.error_message'),
    dataType: 'string',
    minWidth: 180,
    ellipsis: true,
    exportable: true,
    order: 7,
  },
])

const subscriptionsSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.deliveries.subscriptions',
  pageName: t('maguire.deliveries.tab_subscriptions'),
  exportPermission: 'maguire.mg-deliveries.read',
  rowKey: 'subscriptionId',
  fields: subFields.value,
  resource: subscriptionsResource as unknown as PageSchema['resource'],
  pageSize: 10,
  actions: [
    {
      key: 'create',
      title: t('maguire.deliveries.create_sub_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      permission: 'maguire.mg-deliveries.manage',
    },
    {
      key: 'delete',
      title: t('maguire.common.delete'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.deliveries.confirm_delete_desc', { name: asSub(row).subscriptionId }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-deliveries.manage',
    },
  ],
}))

const outboxSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.deliveries.outbox',
  pageName: t('maguire.deliveries.tab_outbox'),
  exportPermission: 'maguire.mg-deliveries.read',
  rowKey: 'eventId',
  fields: outboxFields.value,
  resource: outboxResource as unknown as PageSchema['resource'],
  pageSize: 10,
  actions: [
    {
      key: 'replay',
      title: t('maguire.deliveries.replay_btn'),
      scope: 'row',
      icon: 'lucide:rotate-ccw',
      tone: 'warning',
      confirm: true,
      confirmText: row => t('maguire.deliveries.confirm_replay_single_desc', { id: asOutbox(row).eventId }),
      visible: row => ['deadletter', 'dead', 'retrywait'].includes(asOutbox(row).deliveryState.toLowerCase()),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-deliveries.manage',
    },
  ],
}))

/** 分发事件订阅页签操作 */
function onSubAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asSub(payload.row)
    : undefined
  if (payload.key === 'create')
    openCreate()
  else if (payload.key === 'delete' && row)
    void removeSubscription(row)
}

/** 分发 Outbox 投递页签操作 */
function onOutboxAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asOutbox(payload.row)
    : undefined
  if (payload.key === 'replay' && row)
    void replayEvent(row.eventId)
}

// ── 新建事件订阅弹窗 ────────────────────────────────────────────
const createOpen = ref(false)
const createSubmitting = ref(false)
const formId = 'mg-delivery-sub-form'
const form = reactive({
  subscriptionId: '',
  kind: 'Webhook' as 'Webhook' | 'RabbitMq' | 'Kafka',
  destination: 'https://hooks.example.com/maguire',
  eventTypeFilter: 'run.completed,run.failed',
  secretRef: '',
  isActive: true,
})

/** 应用事件过滤快捷预设 */
function applyEventPreset(value: string): void {
  form.eventTypeFilter = value
}

const fieldErrors = useFieldErrors({
  validate: () => ({
    subscriptionId: form.subscriptionId.trim()
      ? ''
      : t('maguire.validation.required'),
    destination: form.destination.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

/** 生成默认订阅标识 */
function generateSubscriptionId(): string {
  const rand = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID().slice(0, 8)
    : String(Date.now()).slice(-6)
  return `sub-${rand}`
}

/** 打开创建事件订阅弹窗 */
function openCreate(): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  form.subscriptionId = generateSubscriptionId()
  form.kind = 'Webhook'
  form.destination = 'https://hooks.example.com/maguire'
  form.eventTypeFilter = 'run.completed,run.failed'
  form.secretRef = ''
  form.isActive = true
  fieldErrors.clear()
  createOpen.value = true
}

/** 按宿主 `CreateSubscriptionHttpRequest` 精确契约提交新建订阅 */
async function onCreateSubmit(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  if (!fieldErrors.check())
    return
  createSubmitting.value = true
  try {
    const payload: Record<string, unknown> = {
      subscriptionId: form.subscriptionId.trim(),
      kind: form.kind,
      destination: form.destination.trim(),
      isActive: form.isActive,
    }
    if (form.eventTypeFilter.trim())
      payload.eventTypeFilter = form.eventTypeFilter.trim()
    if (form.secretRef.trim())
      payload.secretRef = form.secretRef.trim()

    await runWithToast('save', () => mgDeliveries.createSubscription({
      ...ctx.queryContext(),
      payloadJson: JSON.stringify(payload),
    }), () => {
      createOpen.value = false
      void subsPageRef.value?.reload()
    })
  }
  finally {
    createSubmitting.value = false
  }
}

/** 删除订阅 */
async function removeSubscription(row: SubscriptionRow): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  await runWithToast('delete', () => mgDeliveries.deleteSubscription({
    ...ctx.queryContext(),
    subscriptionId: row.subscriptionId,
  }), () => {
    void subsPageRef.value?.reload()
  })
}

/** 按单条真实 `eventId` 重放 Outbox 死信条目 */
async function replayEvent(eventId: string): Promise<void> {
  if (!ctx.hasExplicitRuntime || !isActionableId(eventId))
    return
  try {
    await mgDeliveries.replayOutbox({
      ...ctx.queryContext(),
      eventId,
      payloadJson: '{}',
    })
    toast.success(t('maguire.deliveries.replay_success'))
    await outboxPageRef.value?.reload()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

watch(() => ctx.runtimeCode, () => {
  createOpen.value = false
  reload()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  reload()
})

defineExpose({ reload })
</script>

<template>
  <div class="mg-deliveries-panel">
    <!-- 区分聚合告警邮件与外部 Outbox 订阅防风暴指引 -->
    <XhAlertRoot tone="info" variant="subtle" class="shrink-0">
      <XhAlertIndicator>
        <Icon icon="lucide:shield-check" width="16" height="16" />
      </XhAlertIndicator>
      <XhAlertContent>
        <XhAlertDescription>{{ t('maguire.deliveries.anti_storm_notice') }}</XhAlertDescription>
      </XhAlertContent>
    </XhAlertRoot>

    <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle" class="shrink-0">
      <XhAlertIndicator>
        <Icon icon="lucide:triangle-alert" width="16" height="16" />
      </XhAlertIndicator>
      <XhAlertContent>
        <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
      </XhAlertContent>
    </XhAlertRoot>

    <XhTabsRoot v-model:value="activeTab" variant="line" class="mg-schema-tabs">
      <XhTabsList>
        <XhTabsTrigger value="subscriptions">
          {{ t('maguire.deliveries.tab_subscriptions') }} ({{ subTotal }})
        </XhTabsTrigger>
        <XhTabsTrigger value="outbox">
          {{ t('maguire.deliveries.tab_outbox') }} ({{ outboxTotal }})
        </XhTabsTrigger>
        <XhTabsIndicator />
      </XhTabsList>

      <XhTabsContent value="subscriptions" class="mg-schema-tab-panel">
        <SchemaPage ref="subsPageRef" :schema="subscriptionsSchema" @action="onSubAction" />
      </XhTabsContent>

      <XhTabsContent value="outbox" class="mg-schema-tab-panel">
        <XhAlertRoot tone="info" variant="subtle" class="shrink-0">
          <XhAlertIndicator>
            <Icon icon="lucide:info" width="16" height="16" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>{{ t('maguire.deliveries.replay_single_hint') }}</XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <SchemaPage ref="outboxPageRef" :schema="outboxSchema" @action="onOutboxAction" />
      </XhTabsContent>
    </XhTabsRoot>

    <XEditModal
      v-model:show="createOpen"
      :title="t('maguire.deliveries.create_sub_title')"
      :loading="createSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="formId"
      :width="660"
    >
      <XhFormRoot :id="formId" class="xh-edit-form-grid" novalidate @submit="onCreateSubmit">
        <XhFieldRoot :invalid="fieldErrors.invalid('subscriptionId')" required @focusout="fieldErrors.reveal('subscriptionId')">
          <XFieldLabel :help="t('maguire.deliveries.subscription_id_help')">
            {{ t('maguire.deliveries.subscription_id') }}
          </XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.subscriptionId" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('subscriptionId') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.deliveries.transport') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="form.kind" :options="kindOptions" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('destination')" required @focusout="fieldErrors.reveal('destination')">
          <XFieldLabel>{{ t('maguire.deliveries.destination') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.destination" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('destination') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel :help="t('maguire.deliveries.preset_help')">
            {{ t('maguire.deliveries.event_type_filter') }}
          </XFieldLabel>
          <div class="mg-preset-row">
            <XhButton
              v-for="preset in eventFilterPresets"
              :key="preset.key"
              size="sm"
              :variant="form.eventTypeFilter === preset.value ? 'solid' : 'outline'"
              :tone="preset.tone"
              type="button"
              @click="applyEventPreset(preset.value)"
            >
              {{ preset.label }}
            </XhButton>
          </div>
          <XhFieldControl>
            <XInput v-model:value="form.eventTypeFilter" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.deliveries.secret_ref') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.secretRef" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.isActive" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>
  </div>
</template>

<style scoped>
.mg-deliveries-panel {
  display: flex;
  flex: 1 0 auto;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
}

.mg-preset-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  margin-block-end: var(--xh-space-2);
}
</style>
