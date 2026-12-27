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
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerRoot,
  XhDrawerTitle,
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
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XNumberInput, XPageShell, XSelect } from '~/components'
import { confirmDanger, runWithToast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgAlerts } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  severityTone,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type RuleRow = ResponseOf<'mg-alerts.rules'>['items'][number]
type IncidentRow = ResponseOf<'mg-alerts.incidents'>['items'][number]

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-alerts.manage'))

const loading = ref(false)
const activeTab = ref<'incidents' | 'rules'>('incidents')
const incidentStatusFilter = ref('all')

const incidents = ref<IncidentRow[]>([])
const incidentTotal = ref(0)
const incidentPage = ref(1)
const incidentPageSize = ref(20)

const rules = ref<RuleRow[]>([])
const ruleTotal = ref(0)
const rulePage = ref(1)
const rulePageSize = ref(20)

// 规则编辑弹窗
const ruleOpen = ref(false)
const ruleSubmitting = ref(false)
const editingRuleId = ref<string | null>(null)
const ruleFormId = 'mg-alert-rule-form'
const ruleForm = reactive({
  runtimeCode: '',
  name: '',
  ruleKind: 'FailureSpike',
  severity: 'warning',
  windowMinutes: 15 as number | null,
  threshold: 10 as number | null,
  notificationChannel: '',
  isEnabled: true,
})
const ruleErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: editingRuleId.value || ruleForm.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: ruleForm.name.trim()
      ? ''
      : t('maguire.validation.required'),
    ruleKind: ruleForm.ruleKind.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

// 事件确认/恢复处置弹窗
const disposeOpen = ref(false)
const disposeSubmitting = ref(false)
const disposeAction = ref<'ack' | 'resolve'>('ack')
const disposeIncident = ref<IncidentRow | null>(null)
const disposeNote = ref('')

// 事件载荷详情抽屉
const detailOpen = ref(false)
const detailIncident = ref<IncidentRow | null>(null)

const severityOptions = [
  { label: 'info', value: 'info' },
  { label: 'warning', value: 'warning' },
  { label: 'critical', value: 'critical' },
]

const ruleKindOptions = [
  { label: 'FailureSpike', value: 'FailureSpike' },
  { label: 'QueueBacklog', value: 'QueueBacklog' },
  { label: 'WorkerOffline', value: 'WorkerOffline' },
  { label: 'BrowserPoolSaturation', value: 'BrowserPoolSaturation' },
  { label: 'ApiErrorRate', value: 'ApiErrorRate' },
]

const incidentStatusOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  { label: 'open', value: 'open' },
  { label: 'acked', value: 'acked' },
  { label: 'resolved', value: 'resolved' },
])

/** 拉取告警事件与告警规则分页列表 */
async function fetchAlerts(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const incidentFilters: Array<{ field: string, operator: 'eq', value: string }> = []
    const ruleFilters: Array<{ field: string, operator: 'eq', value: string }> = []
    if (ctx.runtimeCode) {
      incidentFilters.push({ field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode })
      ruleFilters.push({ field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode })
    }
    if (incidentStatusFilter.value !== 'all')
      incidentFilters.push({ field: 'status', operator: 'eq', value: incidentStatusFilter.value })

    const [incResp, ruleResp] = await Promise.all([
      mgAlerts.incidents({
        page: { index: incidentPage.value, size: incidentPageSize.value },
        filters: incidentFilters,
        sorts: [],
        keyword: null,
      }),
      mgAlerts.rules({
        page: { index: rulePage.value, size: rulePageSize.value },
        filters: ruleFilters,
        sorts: [],
        keyword: null,
      }),
    ])
    if (!reqGuard.isLatest(seq))
      return
    incidents.value = incResp.items
    incidentTotal.value = incResp.total
    rules.value = ruleResp.items
    ruleTotal.value = ruleResp.total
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

/** 打开告警规则弹窗 */
function openRuleModal(row?: RuleRow): void {
  editingRuleId.value = row?.id ?? null
  ruleForm.runtimeCode = row?.runtimeCode ?? ctx.runtimeCode ?? ctx.runtimes[0]?.runtimeCode ?? ''
  ruleForm.name = row?.name ?? ''
  ruleForm.ruleKind = row?.ruleKind ?? 'FailureSpike'
  ruleForm.severity = row?.severity ?? 'warning'
  ruleForm.windowMinutes = row?.windowMinutes ?? 15
  ruleForm.threshold = row?.threshold ?? 10
  ruleForm.notificationChannel = row?.notificationChannel ?? ''
  ruleForm.isEnabled = row?.isEnabled ?? true
  ruleErrors.clear()
  ruleOpen.value = true
}

/** 提交新建或更新告警规则 */
async function onRuleSubmit(): Promise<void> {
  if (!ruleErrors.check())
    return
  ruleSubmitting.value = true
  try {
    const windowMinutes = Math.max(1, ruleForm.windowMinutes ?? 15)
    const threshold = ruleForm.threshold ?? 1
    await runWithToast('save', () => editingRuleId.value
      ? mgAlerts.updateRule({
          id: editingRuleId.value,
          name: ruleForm.name.trim(),
          ruleKind: ruleForm.ruleKind.trim(),
          severity: ruleForm.severity,
          windowMinutes,
          threshold,
          notificationChannel: blankToNull(ruleForm.notificationChannel),
          isEnabled: ruleForm.isEnabled,
        })
      : mgAlerts.createRule({
          runtimeCode: ruleForm.runtimeCode.trim(),
          name: ruleForm.name.trim(),
          ruleKind: ruleForm.ruleKind.trim(),
          severity: ruleForm.severity,
          windowMinutes,
          threshold,
          notificationChannel: blankToNull(ruleForm.notificationChannel),
          isEnabled: ruleForm.isEnabled,
        }), () => {
      ruleOpen.value = false
      void fetchAlerts()
    })
  }
  finally {
    ruleSubmitting.value = false
  }
}

/** 启停告警规则 */
async function toggleRule(row: RuleRow): Promise<void> {
  await runWithToast('status', () => mgAlerts.updateRule({
    id: row.id,
    name: row.name,
    ruleKind: row.ruleKind,
    severity: row.severity,
    windowMinutes: row.windowMinutes,
    threshold: row.threshold,
    notificationChannel: row.notificationChannel ?? null,
    isEnabled: !row.isEnabled,
  }), () => {
    void fetchAlerts()
  })
}

/** 删除告警规则 */
async function deleteRule(row: RuleRow): Promise<void> {
  const confirmed = await confirmDanger({
    title: t('maguire.alerts.confirm_delete_rule_title'),
    content: t('maguire.alerts.confirm_delete_rule_desc', { name: row.name }),
  })
  if (!confirmed)
    return
  await runWithToast('delete', () => mgAlerts.deleteRule({ id: row.id }), () => {
    void fetchAlerts()
  })
}

/** 打开事件确认或解决处置弹窗 */
function openDisposeModal(row: IncidentRow, action: 'ack' | 'resolve'): void {
  disposeIncident.value = row
  disposeAction.value = action
  disposeNote.value = row.note ?? ''
  disposeOpen.value = true
}

/** 提交确认或解决告警事件并保存处置备注 */
async function onDisposeSubmit(): Promise<void> {
  if (!disposeIncident.value)
    return
  disposeSubmitting.value = true
  try {
    const req = {
      incidentId: disposeIncident.value.id,
      note: blankToNull(disposeNote.value),
    }
    await runWithToast('save', () => disposeAction.value === 'ack'
      ? mgAlerts.ack(req)
      : mgAlerts.resolve(req), () => {
      disposeOpen.value = false
      void fetchAlerts()
    })
  }
  finally {
    disposeSubmitting.value = false
  }
}

/** 查看告警事件上下文载荷抽屉 */
function openDetail(row: IncidentRow): void {
  detailIncident.value = row
  detailOpen.value = true
}

const incidentColumns = computed<XDataTableColumn<IncidentRow>[]>(() => [
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    width: 96,
    render: row => renderTag(row.severity, severityTone(row.severity)),
  },
  {
    key: 'status',
    title: t('maguire.common.status'),
    width: 100,
    render: row => renderTag(row.status, statusTone(row.status)),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 116,
  },
  {
    key: 'targetKey',
    title: t('maguire.alerts.target_key'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'occurrenceCount',
    title: t('maguire.alerts.occurrences'),
    width: 88,
    align: 'right',
  },
  {
    key: 'note',
    title: t('maguire.alerts.disposal_note'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'lastOccurredAtUtc',
    title: t('maguire.alerts.last_occurred'),
    width: 156,
    render: row => formatDate(row.lastOccurredAtUtc),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 240,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, [
      h(XhButton, {
        size: 'sm',
        variant: 'ghost',
        onClick: () => openDetail(row),
      }, () => t('maguire.common.inspect')),
      ...(canManage.value && row.status !== 'resolved'
        ? [
            ...(row.status === 'open'
              ? [
                  h(XhButton, {
                    size: 'sm',
                    variant: 'outline',
                    onClick: () => openDisposeModal(row, 'ack'),
                  }, () => t('maguire.alerts.ack_btn')),
                ]
              : []),
            h(XhButton, {
              size: 'sm',
              variant: 'subtle',
              tone: 'success',
              onClick: () => openDisposeModal(row, 'resolve'),
            }, () => t('maguire.alerts.resolve_btn')),
          ]
        : []),
    ]),
  },
])

const ruleColumns = computed<XDataTableColumn<RuleRow>[]>(() => [
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 116,
  },
  {
    key: 'ruleKind',
    title: t('maguire.alerts.rule_kind'),
    width: 160,
    render: row => renderTag(row.ruleKind, 'info'),
  },
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    width: 96,
    render: row => renderTag(row.severity, severityTone(row.severity)),
  },
  {
    key: 'windowMinutes',
    title: t('maguire.alerts.window_minutes'),
    width: 100,
    align: 'right',
  },
  {
    key: 'threshold',
    title: t('maguire.alerts.threshold'),
    width: 92,
    align: 'right',
  },
  {
    key: 'notificationChannel',
    title: t('maguire.alerts.channel'),
    width: 130,
    ellipsis: true,
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 96,
    render: row => renderTag(row.isEnabled
      ? t('maguire.common.enabled')
      : t('maguire.common.disabled'), row.isEnabled ? 'success' : 'neutral'),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 220,
    fixed: 'right',
    render: row => canManage.value
      ? h('div', { class: 'mg-row-actions' }, [
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => openRuleModal(row),
          }, () => t('maguire.common.edit')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => toggleRule(row),
          }, () => row.isEnabled
            ? t('maguire.common.disable')
            : t('maguire.common.enable')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            tone: 'danger',
            onClick: () => deleteRule(row),
          }, () => t('maguire.common.delete')),
        ])
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  detailOpen.value = false
  detailIncident.value = null
  disposeOpen.value = false
  disposeIncident.value = null
  void fetchAlerts()
})

watch(() => ctx.refreshTick, () => {
  void fetchAlerts()
})

onMounted(() => {
  void fetchAlerts()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.alerts.title')"
        :show-range="false"
        :show-tenant="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton v-if="canManage" size="sm" variant="solid" @click="openRuleModal()">
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.alerts.create_rule_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <XhAlertRoot tone="info" variant="subtle">
        <XhAlertIndicator>
          <Icon icon="lucide:info" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.alerts.auto_eval_pending_banner') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <MaguirePageCard
        icon="lucide:bell-ring"
        :title="t('maguire.alerts.center_title')"
        :loading="loading"
      >
        <XhTabsRoot v-model:value="activeTab" variant="line">
          <XhTabsList>
            <XhTabsTrigger value="incidents">
              {{ t('maguire.alerts.tab_incidents') }} ({{ incidentTotal }})
            </XhTabsTrigger>
            <XhTabsTrigger value="rules">
              {{ t('maguire.alerts.tab_rules') }} ({{ ruleTotal }})
            </XhTabsTrigger>
            <XhTabsIndicator />
          </XhTabsList>

          <XhTabsContent value="incidents" class="mg-tab-body">
            <div class="mg-toolbar">
              <XSelect
                v-model:value="incidentStatusFilter"
                :options="incidentStatusOptions"
                class="mg-state-select"
                :aria-label="t('maguire.common.status')"
              />
              <XhButton size="sm" variant="outline" @click="fetchAlerts">
                <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
              </XhButton>
            </div>
            <XDataTable
              :columns="incidentColumns"
              :data="incidents"
              row-key="id"
              :loading="loading"
              :pagination="{
                page: incidentPage,
                pageSize: incidentPageSize,
                itemCount: incidentTotal,
                onUpdatePage: (next) => { incidentPage = next; void fetchAlerts() },
              }"
            />
          </XhTabsContent>

          <XhTabsContent value="rules" class="mg-tab-body">
            <XDataTable
              :columns="ruleColumns"
              :data="rules"
              row-key="id"
              :loading="loading"
              :pagination="{
                page: rulePage,
                pageSize: rulePageSize,
                itemCount: ruleTotal,
                onUpdatePage: (next) => { rulePage = next; void fetchAlerts() },
              }"
            />
          </XhTabsContent>
        </XhTabsRoot>
      </MaguirePageCard>
    </div>

    <!-- 告警规则 CRUD 弹窗 -->
    <XEditModal
      v-model:show="ruleOpen"
      :title="editingRuleId ? t('maguire.alerts.edit_rule_title') : t('maguire.alerts.create_rule_title')"
      :loading="ruleSubmitting"
      :form-id="ruleFormId"
      :width="640"
    >
      <XhFormRoot :id="ruleFormId" class="xh-edit-form-grid" novalidate @submit="onRuleSubmit">
        <XhFieldRoot :invalid="ruleErrors.invalid('runtimeCode')" :required="!editingRuleId" @focusout="ruleErrors.reveal('runtimeCode')">
          <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="ruleForm.runtimeCode" :disabled="Boolean(editingRuleId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ ruleErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="ruleErrors.invalid('name')" required @focusout="ruleErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="ruleForm.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ ruleErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="ruleErrors.invalid('ruleKind')" required @focusout="ruleErrors.reveal('ruleKind')">
          <XFieldLabel>{{ t('maguire.alerts.rule_kind') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="ruleForm.ruleKind" :options="ruleKindOptions" />
          </XhFieldControl>
          <XhFieldErrorText>{{ ruleErrors.error('ruleKind') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.alerts.severity') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="ruleForm.severity" :options="severityOptions" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.alerts.window_minutes') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="ruleForm.windowMinutes" :min="1" :precision="0" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.alerts.threshold') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="ruleForm.threshold" :min="0" :precision="2" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.alerts.channel') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="ruleForm.notificationChannel" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="ruleForm.isEnabled" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- Ack / Resolve 处置备注弹窗 -->
    <XEditModal
      v-model:show="disposeOpen"
      :title="disposeAction === 'ack' ? t('maguire.alerts.ack_modal_title') : t('maguire.alerts.resolve_modal_title')"
      :loading="disposeSubmitting"
      :width="520"
      @save="onDisposeSubmit"
    >
      <XhFieldRoot>
        <XFieldLabel>{{ t('maguire.alerts.disposal_note') }}</XFieldLabel>
        <XhFieldControl>
          <XInput
            v-model:value="disposeNote"
            type="textarea"
            :rows="4"
            :placeholder="t('maguire.alerts.disposal_note_placeholder')"
          />
        </XhFieldControl>
      </XhFieldRoot>
    </XEditModal>

    <!-- 事件载荷详情抽屉 -->
    <XhDrawerRoot v-model:open="detailOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.alerts.incident_detail_title') }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div v-if="detailIncident" class="mg-drawer-stack">
          <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.common.runtime') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ detailIncident.runtimeCode }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.alerts.target_key') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ detailIncident.targetKey }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.alerts.acked_by') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ detailIncident.ackedBy ?? '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.alerts.resolved_at') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ formatDate(detailIncident.resolvedAtUtc) }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem :span="2">
              <XhDescriptionsLabel>{{ t('maguire.alerts.disposal_note') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ detailIncident.note ?? '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
          </XhDescriptionsRoot>

          <XJsonBlock :raw="detailIncident.payloadJson" :default-expanded-depth="2" max-height="24rem" />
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

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  margin-block-end: var(--xh-space-3);
}

.mg-state-select {
  inline-size: 10rem;
}

.mg-tab-body {
  padding-block-start: var(--xh-space-3);
}

.mg-drawer-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
}

:deep(.mg-row-actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
}
</style>
