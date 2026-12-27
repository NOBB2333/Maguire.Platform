<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { JsonRecord } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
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
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XPageShell, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgDeliveries } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  extractRecordList,
  isActionableId,
  pickBoolean,
  pickNumber,
  pickString,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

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
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-deliveries.manage'))

const loading = ref(false)
const coverage = ref<string | null>(null)
const activeTab = ref<'subscriptions' | 'outbox'>('subscriptions')
const outboxStateFilter = ref('all')
const outboxSubFilter = ref('')

const subscriptions = ref<SubscriptionRow[]>([])
const outboxRows = ref<OutboxRow[]>([])

const createOpen = ref(false)
const createSubmitting = ref(false)
const formId = 'mg-delivery-sub-form'
const form = reactive({
  subscriptionId: '',
  kind: 'Webhook' as 'Webhook' | 'RabbitMq' | 'Kafka',
  destination: 'https://hooks.example.com/maguire',
  eventTypeFilter: 'run.completed',
  secretRef: '',
  isActive: true,
})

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

const kindOptions = [
  { label: 'Webhook', value: 'Webhook' },
  { label: 'RabbitMq', value: 'RabbitMq' },
  { label: 'Kafka', value: 'Kafka' },
]

const outboxStateOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  { label: 'Pending', value: 'Pending' },
  { label: 'InFlight', value: 'InFlight' },
  { label: 'RetryWait', value: 'RetryWait' },
  { label: 'Succeeded', value: 'Succeeded' },
  { label: 'DeadLetter', value: 'DeadLetter' },
])

/** 生成默认订阅标识 */
function generateSubscriptionId(): string {
  const rand = typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID().slice(0, 8)
    : String(Date.now()).slice(-6)
  return `sub-${rand}`
}

/** 拉取事件订阅列表与 Outbox 投递队列 */
async function fetchDeliveries(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const query = ctx.queryContext()
    const [subResp, outResp] = await Promise.all([
      mgDeliveries.subscriptions(query),
      mgDeliveries.outbox({
        ...query,
        subscriptionId: outboxSubFilter.value.trim() || null,
        state: outboxStateFilter.value === 'all'
          ? null
          : outboxStateFilter.value,
        limit: 100,
      }),
    ])
    if (!reqGuard.isLatest(seq))
      return
    coverage.value = outResp.coverage ?? subResp.coverage

    subscriptions.value = extractRecordList(subResp.data, ['items', 'subscriptions', 'data']).map((item: JsonRecord, idx: number) => ({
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

    outboxRows.value = extractRecordList(outResp.data, [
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
  }
  catch (error) {
    if (!reqGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (reqGuard.isLatest(seq))
      loading.value = false
  }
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
  form.eventTypeFilter = 'run.completed'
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
      void fetchDeliveries()
    })
  }
  finally {
    createSubmitting.value = false
  }
}

/** 删除订阅 */
async function removeSubscription(row: SubscriptionRow): Promise<void> {
  if (!ctx.hasExplicitRuntime)
    return
  const confirmed = await confirmDanger({
    title: t('maguire.deliveries.confirm_delete_title'),
    content: t('maguire.deliveries.confirm_delete_desc', { name: row.subscriptionId }),
  })
  if (!confirmed)
    return
  await runWithToast('delete', () => mgDeliveries.deleteSubscription({
    ...ctx.queryContext(),
    subscriptionId: row.subscriptionId,
  }), () => {
    void fetchDeliveries()
  })
}

/** 按单条真实 `eventId` 重放 Outbox 死信条目 */
async function replayEvent(eventId: string): Promise<void> {
  if (!ctx.hasExplicitRuntime || !isActionableId(eventId))
    return
  const confirmed = await dialog.confirm({
    title: t('maguire.deliveries.confirm_replay_title'),
    content: t('maguire.deliveries.confirm_replay_single_desc', { id: eventId }),
    tone: 'warning',
  })
  if (!confirmed)
    return
  try {
    await mgDeliveries.replayOutbox({
      ...ctx.queryContext(),
      eventId,
      payloadJson: '{}',
    })
    toast.success(t('maguire.deliveries.replay_success'))
    await fetchDeliveries()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

const subColumns = computed<XDataTableColumn<SubscriptionRow>[]>(() => [
  {
    key: 'subscriptionId',
    title: t('maguire.deliveries.subscription_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.subscriptionId),
  },
  {
    key: 'kind',
    title: t('maguire.deliveries.transport'),
    width: 110,
    render: row => renderTag(row.kind, 'info'),
  },
  {
    key: 'destination',
    title: t('maguire.deliveries.destination'),
    minWidth: 220,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.destination),
  },
  {
    key: 'eventTypeFilter',
    title: t('maguire.deliveries.event_type_filter'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    width: 100,
    render: row => renderTag(
      row.isActive
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      row.isActive
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 108,
    fixed: 'right',
    render: row => canManage.value
      ? h(XhButton, {
          size: 'sm',
          variant: 'ghost',
          tone: 'danger',
          disabled: !ctx.hasExplicitRuntime,
          onClick: () => removeSubscription(row),
        }, () => t('maguire.common.delete'))
      : '-',
  },
])

const outboxColumns = computed<XDataTableColumn<OutboxRow>[]>(() => [
  {
    key: 'eventId',
    title: t('maguire.deliveries.event_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.eventId),
  },
  {
    key: 'subscriptionId',
    title: t('maguire.deliveries.subscription_id'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'deliveryState',
    title: t('maguire.common.status'),
    width: 118,
    render: row => renderTag(row.deliveryState, statusTone(row.deliveryState)),
  },
  {
    key: 'claimEpoch',
    title: t('maguire.deliveries.claim_epoch'),
    width: 108,
    align: 'right',
  },
  {
    key: 'attempts',
    title: t('maguire.runs.attempts'),
    width: 84,
    align: 'right',
  },
  {
    key: 'availableAtUtc',
    title: t('maguire.deliveries.available_at'),
    width: 156,
    render: row => formatDate(row.availableAtUtc),
  },
  {
    key: 'lastError',
    title: t('maguire.failures.error_message'),
    minWidth: 180,
    ellipsis: true,
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 116,
    fixed: 'right',
    render: row => canManage.value && ['deadletter', 'dead', 'retrywait'].includes(row.deliveryState.toLowerCase())
      ? h(XhButton, {
          size: 'sm',
          variant: 'outline',
          tone: 'warning',
          disabled: !ctx.hasExplicitRuntime,
          onClick: () => replayEvent(row.eventId),
        }, () => t('maguire.deliveries.replay_btn'))
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  createOpen.value = false
  void fetchDeliveries()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchDeliveries()
})

onMounted(() => {
  void fetchDeliveries()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.deliveries.title')"
        :coverage="coverage"
        :show-range="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton
            v-if="canManage"
            size="sm"
            variant="solid"
            :disabled="!ctx.hasExplicitRuntime"
            @click="openCreate"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.deliveries.create_sub_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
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

      <MaguirePageCard
        icon="lucide:send"
        :title="t('maguire.deliveries.workspace_title')"
        :loading="loading"
      >
        <XhTabsRoot v-model:value="activeTab" variant="line">
          <XhTabsList>
            <XhTabsTrigger value="subscriptions">
              {{ t('maguire.deliveries.tab_subscriptions') }} ({{ subscriptions.length }})
            </XhTabsTrigger>
            <XhTabsTrigger value="outbox">
              {{ t('maguire.deliveries.tab_outbox') }} ({{ outboxRows.length }})
            </XhTabsTrigger>
            <XhTabsIndicator />
          </XhTabsList>

          <XhTabsContent value="subscriptions" class="mg-tab-body">
            <XDataTable
              :columns="subColumns"
              :data="subscriptions"
              row-key="subscriptionId"
              :loading="loading"
            />
          </XhTabsContent>

          <XhTabsContent value="outbox" class="mg-tab-body">
            <XhAlertRoot tone="info" variant="subtle" class="mg-outbox-hint">
              <XhAlertIndicator>
                <Icon icon="lucide:info" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>{{ t('maguire.deliveries.replay_single_hint') }}</XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <div class="mg-toolbar">
              <XInput
                v-model:value="outboxSubFilter"
                clearable
                class="mg-filter-input"
                :placeholder="t('maguire.deliveries.subscription_id')"
                @enter="fetchDeliveries"
              />
              <XSelect
                v-model:value="outboxStateFilter"
                :options="outboxStateOptions"
                class="mg-state-select"
                :aria-label="t('maguire.common.status')"
              />
              <XhButton size="sm" variant="outline" @click="fetchDeliveries">
                <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
              </XhButton>
            </div>
            <XDataTable
              :columns="outboxColumns"
              :data="outboxRows"
              row-key="eventId"
              :loading="loading"
            />
          </XhTabsContent>
        </XhTabsRoot>
      </MaguirePageCard>
    </div>

    <XEditModal
      v-model:show="createOpen"
      :title="t('maguire.deliveries.create_sub_title')"
      :loading="createSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="formId"
      :width="640"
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

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.deliveries.event_type_filter') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.eventTypeFilter" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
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
  </XPageShell>
</template>

<style scoped>
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}

.mg-outbox-hint {
  margin-block-end: var(--xh-space-3);
}

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  margin-block-end: var(--xh-space-3);
}

.mg-filter-input {
  inline-size: 14rem;
}

.mg-state-select {
  inline-size: 11rem;
}

.mg-tab-body {
  padding-block-start: var(--xh-space-3);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}
</style>
