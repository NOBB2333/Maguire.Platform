<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource } from '~/components'
import type { ResponseOf } from '~/contracts'
import type { SelectOption } from '~/types'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDrawerBody,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerHeader,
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
import { computed, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, SchemaPage, XEditModal, XFieldLabel, XInput, XJsonBlock, XNumberInput, XSelect } from '~/components'
import { runWithToast, useFieldErrors } from '~/composables'
import { mgAlerts, toPageRequest, toSchemaPageResult } from '~/contracts'
import { blankToNull, formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import {
  severityTone,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

defineOptions({ name: 'MaguireAlertsView' })

type RuleRow = ResponseOf<'mg-alerts.rules'>['items'][number]
type IncidentRow = ResponseOf<'mg-alerts.incidents'>['items'][number]

const { t } = useI18n()
const ctx = useMaguireContext()

const incidentsPageRef = ref<SchemaPageInstance | null>(null)
const rulesPageRef = ref<SchemaPageInstance | null>(null)

const loadingIncidents = ref(false)
const loadingRules = ref(false)
const loading = computed(() => loadingIncidents.value || loadingRules.value)

const activeTab = ref<'incidents' | 'rules'>('incidents')
const incidentTotal = ref(0)
const ruleTotal = ref(0)

/** 行类型在 SchemaPage 边界放宽成 object，这里按告警事件/规则行类型取用 */
const asIncident = (row: object) => row as IncidentRow
const asRule = (row: object) => row as RuleRow

/** 刷新两张列表 */
function reloadAll(): void {
  void incidentsPageRef.value?.reload()
  void rulesPageRef.value?.reload()
}

const severityOptions: SelectOption[] = [
  { label: 'info', value: 'info' },
  { label: 'warning', value: 'warning' },
  { label: 'critical', value: 'critical' },
]

const ruleKindOptions: SelectOption[] = [
  { label: 'FailureSpike', value: 'FailureSpike' },
  { label: 'QueueBacklog', value: 'QueueBacklog' },
  { label: 'WorkerOffline', value: 'WorkerOffline' },
  { label: 'BrowserPoolSaturation', value: 'BrowserPoolSaturation' },
  { label: 'ApiErrorRate', value: 'ApiErrorRate' },
]

const incidentStatusOptions: SelectOption[] = [
  { label: 'open', value: 'open' },
  { label: 'acked', value: 'acked' },
  { label: 'resolved', value: 'resolved' },
]

const enabledOptions = computed<SelectOption[]>(() => [
  {
    label: t('maguire.common.enabled'),
    value: 'true',
  },
  {
    label: t('maguire.common.disabled'),
    value: 'false',
  },
])

/** 告警事件 SchemaPage 资源适配器 */
const incidentsResource: SchemaResource<IncidentRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingIncidents.value = true
    try {
      const req = toPageRequest(params, {
        filters: {
          runtimeCode: 'eq',
          status: 'eq',
          severity: 'eq',
        },
      })
      req.sorts = []
      if (ctx.runtimeCode && !req.filters.some(item => item.field === 'runtimeCode'))
        req.filters.push({ field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode })
      const resp = await mgAlerts.incidents(req)
      incidentTotal.value = resp.total
      return toSchemaPageResult(resp, params)
    }
    finally {
      loadingIncidents.value = false
    }
  },
}

/** 告警规则 SchemaPage 资源适配器 */
const rulesResource: SchemaResource<RuleRow> = {
  page: async (params: SchemaQueryParams) => {
    loadingRules.value = true
    try {
      const req = toPageRequest(params, {
        filters: {
          runtimeCode: 'eq',
          ruleKind: 'eq',
          severity: 'eq',
          isEnabled: 'eq',
        },
      })
      req.sorts = []
      if (ctx.runtimeCode && !req.filters.some(item => item.field === 'runtimeCode'))
        req.filters.push({ field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode })
      const resp = await mgAlerts.rules(req)
      ruleTotal.value = resp.total
      return toSchemaPageResult(resp, params)
    }
    finally {
      loadingRules.value = false
    }
  },
  remove: async (id) => {
    await mgAlerts.deleteRule({
      id: String(id),
    })
  },
}

const incidentFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.alerts.target_key'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.alerts.target_key'),
    order: 0,
  },
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    dataType: 'enum',
    searchable: true,
    options: severityOptions,
    searchPlaceholder: t('maguire.alerts.severity'),
    width: 96,
    exportable: true,
    order: 1,
    render: row => renderTag(asIncident(row).severity, severityTone(asIncident(row).severity)),
  },
  {
    key: 'status',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: incidentStatusOptions,
    searchPlaceholder: t('maguire.common.status'),
    width: 100,
    exportable: true,
    order: 2,
    render: row => renderTag(asIncident(row).status, statusTone(asIncident(row).status)),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    dataType: 'string',
    width: 116,
    ellipsis: true,
    exportable: true,
    order: 3,
  },
  {
    key: 'targetKey',
    title: t('maguire.alerts.target_key'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    exportable: true,
    order: 4,
  },
  {
    key: 'occurrenceCount',
    title: t('maguire.alerts.occurrences'),
    dataType: 'number',
    width: 88,
    exportable: true,
    order: 5,
  },
  {
    key: 'note',
    title: t('maguire.alerts.disposal_note'),
    dataType: 'string',
    minWidth: 150,
    ellipsis: true,
    exportable: true,
    order: 6,
  },
  {
    key: 'lastOccurredAtUtc',
    title: t('maguire.alerts.last_occurred'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 7,
  },
])

const ruleFields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.common.name'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.common.name'),
    order: 0,
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    dataType: 'string',
    minWidth: 150,
    ellipsis: true,
    exportable: true,
    order: 1,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    dataType: 'string',
    width: 116,
    ellipsis: true,
    exportable: true,
    order: 2,
  },
  {
    key: 'ruleKind',
    title: t('maguire.alerts.rule_kind'),
    dataType: 'enum',
    searchable: true,
    options: ruleKindOptions,
    searchPlaceholder: t('maguire.alerts.rule_kind'),
    width: 160,
    exportable: true,
    order: 3,
    render: row => renderTag(asRule(row).ruleKind, 'info'),
  },
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    dataType: 'enum',
    searchable: true,
    options: severityOptions,
    searchPlaceholder: t('maguire.alerts.severity'),
    width: 96,
    exportable: true,
    order: 4,
    render: row => renderTag(asRule(row).severity, severityTone(asRule(row).severity)),
  },
  {
    key: 'windowMinutes',
    title: t('maguire.alerts.window_minutes'),
    dataType: 'number',
    width: 100,
    exportable: true,
    order: 5,
  },
  {
    key: 'threshold',
    title: t('maguire.alerts.threshold'),
    dataType: 'number',
    width: 92,
    exportable: true,
    order: 6,
  },
  {
    key: 'notificationChannel',
    title: t('maguire.alerts.channel'),
    dataType: 'string',
    width: 130,
    ellipsis: true,
    exportable: true,
    order: 7,
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: enabledOptions.value,
    searchPlaceholder: t('maguire.common.status'),
    width: 96,
    exportable: true,
    order: 8,
    render: row => renderTag(
      asRule(row).isEnabled
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asRule(row).isEnabled
        ? 'success'
        : 'neutral',
    ),
  },
])

const incidentsSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.alerts.incidents',
  pageName: t('maguire.alerts.tab_incidents'),
  exportPermission: 'maguire.mg-alerts.read',
  rowKey: 'id',
  fields: incidentFields.value,
  resource: incidentsResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'inspect',
      title: t('maguire.common.inspect'),
      scope: 'row',
      icon: 'lucide:eye',
    },
    {
      key: 'ack',
      title: t('maguire.alerts.ack_btn'),
      scope: 'row',
      icon: 'lucide:check',
      visible: row => asIncident(row).status === 'open',
      permission: 'maguire.mg-alerts.manage',
    },
    {
      key: 'resolve',
      title: t('maguire.alerts.resolve_btn'),
      scope: 'row',
      icon: 'lucide:check-check',
      tone: 'success',
      visible: row => asIncident(row).status !== 'resolved',
      permission: 'maguire.mg-alerts.manage',
    },
  ],
}))

const rulesSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.alerts.rules',
  pageName: t('maguire.alerts.tab_rules'),
  exportPermission: 'maguire.mg-alerts.read',
  batchRemovable: true,
  removePermission: 'maguire.mg-alerts.manage',
  rowKey: 'id',
  fields: ruleFields.value,
  resource: rulesResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.alerts.create_rule_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      permission: 'maguire.mg-alerts.manage',
    },
    {
      key: 'edit',
      title: t('maguire.common.edit'),
      scope: 'row',
      icon: 'lucide:pencil',
      permission: 'maguire.mg-alerts.manage',
    },
    {
      key: 'disable',
      title: t('maguire.common.disable'),
      scope: 'row',
      icon: 'lucide:power',
      confirm: true,
      confirmText: row => `${t('maguire.common.disable')}: ${asRule(row).name}`,
      visible: row => asRule(row).isEnabled,
      permission: 'maguire.mg-alerts.manage',
    },
    {
      key: 'enable',
      title: t('maguire.common.enable'),
      scope: 'row',
      icon: 'lucide:power',
      confirm: true,
      confirmText: row => `${t('maguire.common.enable')}: ${asRule(row).name}`,
      visible: row => !asRule(row).isEnabled,
      permission: 'maguire.mg-alerts.manage',
    },
    {
      key: 'delete',
      title: t('maguire.common.delete'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.alerts.confirm_delete_rule_desc', { name: asRule(row).name }),
      permission: 'maguire.mg-alerts.manage',
    },
  ],
}))

/** 分发告警事件页签操作 */
function onIncidentAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asIncident(payload.row)
    : undefined
  if (!row)
    return
  switch (payload.key) {
    case 'inspect':
      openDetail(row)
      break
    case 'ack':
      openDisposeModal(row, 'ack')
      break
    case 'resolve':
      openDisposeModal(row, 'resolve')
      break
  }
}

/** 分发告警规则页签操作；声明了 confirm 的操作已由 SchemaPage 完成确认 */
function onRuleAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRule(payload.row)
    : undefined
  switch (payload.key) {
    case 'create':
      openRuleModal()
      break
    case 'edit':
      if (row)
        openRuleModal(row)
      break
    case 'disable':
    case 'enable':
      if (row)
        void toggleRule(row)
      break
    case 'delete':
      if (row)
        void deleteRule(row)
      break
  }
}

// ── 规则编辑弹窗 ────────────────────────────────────────────────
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

// ── 事件确认/解决处置弹窗 ───────────────────────────────────────
const disposeOpen = ref(false)
const disposeSubmitting = ref(false)
const disposeAction = ref<'ack' | 'resolve'>('ack')
const disposeIncident = ref<IncidentRow | null>(null)
const disposeNote = ref('')

// ── 事件载荷详情抽屉 ────────────────────────────────────────────
const detailOpen = ref(false)
const detailIncident = ref<IncidentRow | null>(null)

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
      void rulesPageRef.value?.reload()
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
    void rulesPageRef.value?.reload()
  })
}

/** 删除告警规则 */
async function deleteRule(row: RuleRow): Promise<void> {
  await runWithToast('delete', () => mgAlerts.deleteRule({ id: row.id }), () => {
    void rulesPageRef.value?.reload()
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
      void incidentsPageRef.value?.reload()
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

watch(() => ctx.runtimeCode, () => {
  detailOpen.value = false
  detailIncident.value = null
  disposeOpen.value = false
  disposeIncident.value = null
  reloadAll()
})

watch(() => ctx.refreshTick, () => {
  reloadAll()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.alerts.title')"
      :show-range="false"
      :show-tenant="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <XhAlertRoot tone="info" variant="subtle" class="shrink-0">
        <XhAlertIndicator>
          <Icon icon="lucide:info" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.alerts.auto_eval_pending_banner') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhTabsRoot v-model:value="activeTab" variant="line" class="mg-schema-tabs">
        <XhTabsList>
          <XhTabsTrigger value="incidents">
            {{ t('maguire.alerts.tab_incidents') }} ({{ incidentTotal }})
          </XhTabsTrigger>
          <XhTabsTrigger value="rules">
            {{ t('maguire.alerts.tab_rules') }} ({{ ruleTotal }})
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="incidents" class="mg-schema-tab-panel">
          <SchemaPage ref="incidentsPageRef" :schema="incidentsSchema" @action="onIncidentAction" />
        </XhTabsContent>

        <XhTabsContent value="rules" class="mg-schema-tab-panel">
          <SchemaPage ref="rulesPageRef" :schema="rulesSchema" @action="onRuleAction" />
        </XhTabsContent>
      </XhTabsRoot>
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
      <XhDrawerContent class="w-4xl overflow-hidden">
        <XhDrawerHeader>
          <XhDrawerTitle>{{ t('maguire.alerts.incident_detail_title') }}</XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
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
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>
