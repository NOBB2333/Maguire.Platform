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
  XhButton,
  XhButtonIndicator,
  XhButtonLabel,
  XhButtonPrefix,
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
  XhSeparator,
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { renderTag, SchemaPage, XEditModal, XFieldLabel, XInput, XJsonBlock, XJsonInput, XNumberInput, XSelect } from '~/components'
import { runWithToast, toast, useFieldErrors } from '~/composables'
import { mgServices, mgSpiders, toPageRequest, toSchemaPageResult } from '~/contracts'
import { blankToNull, copyToClipboard, errorText, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import {
  buildOpenGatewayCurl,
  createRequestGuard,
  extractRecordList,
  formatDurationMs,
  isActionableId,
  pickString,
  pickStringArray,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

defineOptions({ name: 'MaguireServicesView' })

type ServiceRow = ResponseOf<'mg-services.list'>['items'][number]
type SandboxResp = ResponseOf<'mg-services.sandbox-try'>

interface SpiderOptionEntry {
  spiderId: string
  versions: string[]
}

interface OperationOption {
  operationId: string
  description: string
}

const { t } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const sandboxGuard = createRequestGuard()
const spiderGuard = createRequestGuard()
const opGuard = createRequestGuard()

const schemaPageRef = ref<SchemaPageInstance | null>(null)
const loading = ref(false)

/** 行类型在 SchemaPage 边界放宽成 object，这里按本页行类型取用 */
const asRow = (row: object) => row as ServiceRow

/** 重新拉取列表 */
function reload(): void {
  void schemaPageRef.value?.reload()
}

const modeOptions: SelectOption[] = [
  { label: 'StoredQuery', value: 'StoredQuery' },
  { label: 'RealtimeInvoke', value: 'RealtimeInvoke' },
  { label: 'AsyncJob', value: 'AsyncJob' },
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

/** SchemaPage 资源适配器：把筛选条件与全局运行域上下文映射到 mg-services.list */
const resource: SchemaResource<ServiceRow> = {
  page: async (params: SchemaQueryParams) => {
    loading.value = true
    try {
      const req = toPageRequest(params, {
        filters: {
          mode: 'eq',
          isEnabled: 'eq',
          runtimeCode: 'eq',
          endpointCode: 'eq',
        },
      })
      req.sorts = []
      if (ctx.runtimeCode && !req.filters.some(item => item.field === 'runtimeCode'))
        req.filters.push({ field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode })
      return toSchemaPageResult(await mgServices.list(req), params)
    }
    finally {
      loading.value = false
    }
  },
  remove: async (id) => {
    await mgServices.delete({
      id: String(id),
    })
  },
}

const fields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.services.search_placeholder'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.services.search_placeholder'),
    order: 0,
  },
  {
    key: 'endpointCode',
    title: t('maguire.services.endpoint_code'),
    dataType: 'string',
    minWidth: 190,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, `${asRow(row).endpointCode} (${asRow(row).version})`),
  },
  {
    key: 'displayName',
    title: t('maguire.common.name'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    exportable: true,
    order: 2,
  },
  {
    key: 'mode',
    title: t('maguire.services.mode'),
    dataType: 'enum',
    searchable: true,
    options: modeOptions,
    searchPlaceholder: t('maguire.services.mode'),
    width: 132,
    exportable: true,
    order: 3,
    render: row => renderTag(asRow(row).mode, statusTone(asRow(row).mode)),
  },
  {
    key: 'binding',
    title: t('maguire.services.binding_target'),
    dataType: 'string',
    minWidth: 230,
    ellipsis: true,
    order: 4,
    render: (row) => {
      const r = asRow(row)
      return h('span', { class: 'mg-mono' }, `${r.spiderId}${r.spiderVersion
        ? ` (${r.spiderVersion})`
        : ''} / ${r.operationName}`)
    },
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    dataType: 'string',
    visible: false,
    exportable: true,
    order: 5,
  },
  {
    key: 'operationName',
    title: t('maguire.runs.operation_name'),
    dataType: 'string',
    visible: false,
    exportable: true,
    order: 6,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    dataType: 'string',
    width: 130,
    ellipsis: true,
    exportable: true,
    order: 7,
  },
  {
    key: 'timeoutMs',
    title: t('maguire.services.timeout_ms'),
    dataType: 'number',
    width: 100,
    exportable: true,
    order: 8,
    render: row => formatDurationMs(asRow(row).timeoutMs),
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
    order: 9,
    render: row => renderTag(
      asRow(row).isEnabled
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asRow(row).isEnabled
        ? 'success'
        : 'neutral',
    ),
  },
])

const schema = computed<PageSchema>(() => ({
  pageCode: 'maguire.services',
  pageName: t('maguire.services.title'),
  exportPermission: 'maguire.mg-services.read',
  batchRemovable: true,
  removePermission: 'maguire.mg-services.manage',
  rowKey: 'id',
  fields: fields.value,
  resource: resource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.services.create_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      permission: 'maguire.mg-services.manage',
    },
    {
      key: 'sandbox',
      title: t('maguire.services.try_it_btn'),
      scope: 'row',
      icon: 'lucide:terminal',
      permission: 'maguire.mg-services.manage',
    },
    {
      key: 'edit',
      title: t('maguire.common.edit'),
      scope: 'row',
      icon: 'lucide:pencil',
      permission: 'maguire.mg-services.manage',
    },
    {
      key: 'delete',
      title: t('maguire.common.delete'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.services.confirm_delete_desc', { code: `${asRow(row).endpointCode} (${asRow(row).version})` }),
      permission: 'maguire.mg-services.manage',
    },
  ],
}))

/** 分发页面与行操作；声明了 confirm 的操作已由 SchemaPage 完成二次确认 */
function onAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRow(payload.row)
    : undefined
  switch (payload.key) {
    case 'create':
      openEditor()
      break
    case 'sandbox':
      if (row)
        openSandbox(row)
      break
    case 'edit':
      if (row)
        openEditor(row)
      break
    case 'delete':
      if (row)
        void removeService(row)
      break
  }
}

// ── 新建 / 编辑弹窗 ─────────────────────────────────────────────
const editorOpen = ref(false)
const editorSubmitting = ref(false)
const editingId = ref<string | null>(null)
const formId = 'mg-service-binding-form'

const spiderCatalog = ref<SpiderOptionEntry[]>([])
const operationOptions = ref<OperationOption[]>([])
const opsLoading = ref(false)

const form = reactive({
  endpointCode: '',
  version: 'v1',
  displayName: '',
  mode: 'StoredQuery',
  runtimeCode: '',
  spiderId: '',
  spiderVersion: '',
  operationName: 'query',
  dataSourceCode: '',
  dataScopeJson: '{}',
  fieldProjectionJson: '["id", "title", "updatedAt"]',
  inputTemplateJson: '{}',
  timeoutMs: 15000 as number | null,
  isEnabled: true,
})

const fieldErrors = useFieldErrors({
  validate: () => ({
    endpointCode: editingId.value || form.endpointCode.trim()
      ? ''
      : t('maguire.validation.required'),
    version: editingId.value || form.version.trim()
      ? ''
      : t('maguire.validation.required'),
    displayName: form.displayName.trim()
      ? ''
      : t('maguire.validation.required'),
    runtimeCode: form.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    spiderId: form.spiderId.trim()
      ? ''
      : t('maguire.validation.required'),
    operationName: form.operationName.trim()
      ? ''
      : t('maguire.validation.required'),
    dataScopeJson: jsonTextProblem(t, form.dataScopeJson, 'object'),
    fieldProjectionJson: jsonTextProblem(t, form.fieldProjectionJson, 'array'),
    inputTemplateJson: jsonTextProblem(t, form.inputTemplateJson, 'object'),
  }),
})

// ── TryIt 沙箱抽屉 ──────────────────────────────────────────────
const sandboxOpen = ref(false)
const sandboxService = ref<ServiceRow | null>(null)
const sandboxPayload = ref('{\n  "query": "sample"\n}')
const sandboxDryRun = ref(true)
const sandboxTenant = ref('')
const sandboxLoading = ref(false)
const sandboxResult = ref<SandboxResp | null>(null)
const sandboxError = ref<string | null>(null)

const spiderSelectOptions = computed(() => {
  const list = spiderCatalog.value.map(item => ({
    label: item.spiderId,
    value: item.spiderId,
  }))
  if (form.spiderId && !list.some(item => item.value === form.spiderId))
    list.unshift({ label: form.spiderId, value: form.spiderId })
  return list
})

const opSelectOptions = computed(() => {
  const list = operationOptions.value.map(op => ({
    label: op.description
      ? `${op.operationId} · ${op.description}`
      : op.operationId,
    value: op.operationId,
  }))
  if (form.operationName && !list.some(item => item.value === form.operationName))
    list.unshift({ label: form.operationName, value: form.operationName })
  return list
})

/** 按目标运行域加载可用 Spider 下拉 */
async function loadSpiders(targetRuntime: string): Promise<void> {
  const rt = targetRuntime.trim()
  if (!rt) {
    spiderCatalog.value = []
    return
  }
  const seq = spiderGuard.next()
  try {
    const resp = await mgSpiders.list({
      runtimeCode: rt,
      targetTenantId: ctx.normalizedTenantId,
    })
    if (!spiderGuard.isLatest(seq))
      return
    const bySpider = new Map<string, Set<string>>()
    for (const entry of extractRecordList(resp.data, ['items', 'spiders', 'data'])) {
      const ver = pickString(entry, ['version', 'defaultVersion'], '')
      const ids = pickStringArray(entry, ['spiderIds'])
      const targetIds = ids.length > 0
        ? ids
        : [
            pickString(entry, ['spiderId', 'id'], ''),
          ].filter(Boolean)
      for (const id of targetIds) {
        const set = bySpider.get(id) ?? new Set<string>()
        if (ver)
          set.add(ver)
        bySpider.set(id, set)
      }
    }
    spiderCatalog.value = [
      ...bySpider.entries(),
    ]
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([spiderId, versions]) => ({
        spiderId,
        versions: [...versions],
      }))
  }
  catch {
    if (!spiderGuard.isLatest(seq))
      return
    spiderCatalog.value = []
  }
}

/** 按所选 Spider 拉取 Operation 下拉 */
async function loadOperations(targetRuntime: string, spiderId: string, version?: string | null): Promise<void> {
  const rt = targetRuntime.trim()
  const sp = spiderId.trim()
  if (!rt || !sp) {
    opGuard.invalidate()
    operationOptions.value = []
    return
  }
  const seq = opGuard.next()
  opsLoading.value = true
  try {
    const resp = await mgSpiders.operations({
      runtimeCode: rt,
      spiderId: sp,
      version: version || null,
      targetTenantId: ctx.normalizedTenantId,
    })
    if (!opGuard.isLatest(seq))
      return
    const list = extractRecordList(resp.data, ['operations', 'items', 'data'])
      .map(op => ({
        operationId: pickString(op, ['operationId', 'name', 'id'], ''),
        description: pickString(op, ['description', 'summary'], ''),
      }))
      .filter(op => op.operationId !== '')
    operationOptions.value = list
    if (!form.operationName && list.length > 0)
      form.operationName = list[0]!.operationId
  }
  catch {
    if (!opGuard.isLatest(seq))
      return
    operationOptions.value = []
  }
  finally {
    if (opGuard.isLatest(seq))
      opsLoading.value = false
  }
}

/** 切换绑定 Spider 时同步加载对应 Operation 清单 */
function onSpiderChange(val: string | number | Array<string | number> | null): void {
  form.spiderId = typeof val === 'string'
    ? val
    : ''
  form.operationName = ''
  void loadOperations(form.runtimeCode, form.spiderId, form.spiderVersion || null)
}

/** 打开新建或编辑服务绑定弹窗 */
function openEditor(row?: ServiceRow): void {
  editingId.value = row?.id ?? null
  form.endpointCode = row?.endpointCode ?? ''
  form.version = row?.version ?? 'v1'
  form.displayName = row?.displayName ?? ''
  form.mode = row?.mode ?? 'StoredQuery'
  form.runtimeCode = row?.runtimeCode ?? ctx.runtimeCode ?? ctx.runtimes[0]?.runtimeCode ?? ''
  form.spiderId = row?.spiderId ?? ''
  form.spiderVersion = row?.spiderVersion ?? ''
  form.operationName = row?.operationName ?? ''
  form.dataSourceCode = row?.dataSourceCode ?? ''
  form.dataScopeJson = row?.dataScopeJson ?? '{}'
  form.fieldProjectionJson = row?.fieldProjectionJson ?? '["id", "title"]'
  form.inputTemplateJson = row?.inputTemplateJson ?? '{}'
  form.timeoutMs = row?.timeoutMs ?? 15000
  form.isEnabled = row?.isEnabled ?? true
  fieldErrors.clear()
  editorOpen.value = true
  void loadSpiders(form.runtimeCode)
  if (form.spiderId)
    void loadOperations(form.runtimeCode, form.spiderId, form.spiderVersion || null)
}

/** 提交新建或更新服务绑定 */
async function onSubmit(): Promise<void> {
  if (!fieldErrors.check())
    return
  editorSubmitting.value = true
  try {
    const timeoutMs = Math.max(500, form.timeoutMs ?? 15000)
    await runWithToast('save', () => editingId.value
      ? mgServices.update({
          id: editingId.value,
          displayName: form.displayName.trim(),
          mode: form.mode,
          runtimeCode: form.runtimeCode.trim(),
          spiderId: form.spiderId.trim(),
          spiderVersion: blankToNull(form.spiderVersion),
          operationName: form.operationName.trim(),
          dataSourceCode: blankToNull(form.dataSourceCode),
          dataScopeJson: form.dataScopeJson.trim(),
          fieldProjectionJson: form.fieldProjectionJson.trim(),
          inputTemplateJson: form.inputTemplateJson.trim(),
          timeoutMs,
          isEnabled: form.isEnabled,
        })
      : mgServices.create({
          endpointCode: form.endpointCode.trim(),
          version: form.version.trim(),
          displayName: form.displayName.trim(),
          mode: form.mode,
          runtimeCode: form.runtimeCode.trim(),
          spiderId: form.spiderId.trim(),
          spiderVersion: blankToNull(form.spiderVersion),
          operationName: form.operationName.trim(),
          dataSourceCode: blankToNull(form.dataSourceCode),
          dataScopeJson: form.dataScopeJson.trim(),
          fieldProjectionJson: form.fieldProjectionJson.trim(),
          inputTemplateJson: form.inputTemplateJson.trim(),
          timeoutMs,
          isEnabled: form.isEnabled,
        }), () => {
      editorOpen.value = false
      reload()
    })
  }
  finally {
    editorSubmitting.value = false
  }
}

/** 删除服务绑定 */
async function removeService(row: ServiceRow): Promise<void> {
  await runWithToast('delete', () => mgServices.delete({ id: row.id }), () => {
    reload()
  })
}

/** 打开交互式 TryIt 安全沙箱抽屉 */
function openSandbox(row: ServiceRow): void {
  sandboxService.value = row
  sandboxPayload.value = toPrettyJson(row.inputTemplateJson) || '{\n  "query": "sample"\n}'
  sandboxDryRun.value = true
  sandboxTenant.value = ctx.targetTenantId
  sandboxResult.value = null
  sandboxError.value = null
  sandboxOpen.value = true
}

/** 注入禁用字段 targetUrl 以验证后端安全拒收 */
function injectForbiddenField(): void {
  let base: Record<string, unknown> = {}
  try {
    const parsed = JSON.parse(sandboxPayload.value) as unknown
    if (typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed))
      base = parsed as Record<string, unknown>
  }
  catch {
    base = {}
  }
  base.targetUrl = 'http://169.254.169.254/latest/meta-data/'
  sandboxPayload.value = JSON.stringify(base, null, 2)
  toast.warning(t('maguire.services.forbidden_injected_hint'))
}

/** 执行沙箱试跑请求 */
async function runSandbox(): Promise<void> {
  if (!sandboxService.value)
    return
  const seq = sandboxGuard.next()
  sandboxLoading.value = true
  sandboxError.value = null
  sandboxResult.value = null
  try {
    const resp = await mgServices.sandboxTry({
      serviceBindingId: sandboxService.value.id,
      payloadJson: sandboxPayload.value,
      dryRun: sandboxDryRun.value,
      targetTenantId: blankToNull(sandboxTenant.value),
    })
    if (!sandboxGuard.isLatest(seq))
      return
    sandboxResult.value = resp
  }
  catch (error) {
    if (!sandboxGuard.isLatest(seq))
      return
    sandboxError.value = errorText(error) || t('common.messages.operation_failed')
  }
  finally {
    if (sandboxGuard.isLatest(seq))
      sandboxLoading.value = false
  }
}

const sandboxStatusMeta = computed(() => {
  const res = sandboxResult.value
  if (!res)
    return null
  const normalized = res.businessStatus.toLowerCase()
  if (normalized === 'dry_run' || sandboxDryRun.value) {
    return {
      label: t('maguire.services.sandbox_status_dry_run'),
      tone: 'warning' as const,
    }
  }
  if (res.httpStatus === 202 || normalized === 'queued' || normalized === 'pending') {
    return {
      label: t('maguire.services.sandbox_status_pending'),
      tone: 'info' as const,
    }
  }
  if (res.httpStatus >= 200 && res.httpStatus < 300 && normalized === 'succeeded') {
    return {
      label: t('maguire.services.sandbox_status_succeeded'),
      tone: 'success' as const,
    }
  }
  return {
    label: t('maguire.services.sandbox_status_failed'),
    tone: 'danger' as const,
  }
})

/** 生成真实可用的开放网关 /api/open/v1/{endpointCode} cURL 命令 */
const curlSnippet = computed(() => {
  const svc = sandboxService.value
  if (!svc)
    return ''
  return buildOpenGatewayCurl(svc.endpointCode, svc.mode, sandboxPayload.value)
})

/** 复制生成的 cURL 命令到剪贴板 */
async function copyCurl(): Promise<void> {
  const ok = await copyToClipboard(curlSnippet.value)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 跳转到关联采集运行详情 */
function jumpToRun(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  const rt = sandboxService.value?.runtimeCode ?? ctx.runtimeCode
  if (rt)
    query.runtimeCode = rt
  const tenant = blankToNull(sandboxTenant.value) ?? ctx.normalizedTenantId
  if (tenant)
    query.targetTenantId = tenant
  void router.push({ path: '/maguire/runs', query })
}

watch(() => ctx.runtimeCode, () => {
  sandboxGuard.invalidate()
  sandboxOpen.value = false
  sandboxService.value = null
  sandboxResult.value = null
  sandboxError.value = null
  reload()
})

watch(() => ctx.refreshTick, () => {
  reload()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.services.title')"
      :show-range="false"
      :show-tenant="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <SchemaPage ref="schemaPageRef" :schema="schema" @action="onAction">
        <!-- 新建/编辑服务绑定弹窗 -->
        <XEditModal
          v-model:show="editorOpen"
          :title="editingId ? t('maguire.services.edit_title') : t('maguire.services.create_title')"
          :loading="editorSubmitting"
          :form-id="formId"
          :width="720"
        >
          <XhFormRoot :id="formId" class="xh-edit-form-grid" novalidate @submit="onSubmit">
            <XhFieldRoot :invalid="fieldErrors.invalid('endpointCode')" :required="!editingId" @focusout="fieldErrors.reveal('endpointCode')">
              <XFieldLabel>{{ t('maguire.services.endpoint_code') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="form.endpointCode" :disabled="Boolean(editingId)" clearable />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('endpointCode') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot :invalid="fieldErrors.invalid('version')" :required="!editingId" @focusout="fieldErrors.reveal('version')">
              <XFieldLabel>{{ t('maguire.packages.version') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="form.version" :disabled="Boolean(editingId)" clearable />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('version') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot :invalid="fieldErrors.invalid('displayName')" required @focusout="fieldErrors.reveal('displayName')">
              <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="form.displayName" clearable />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('displayName') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.services.mode') }}</XFieldLabel>
              <XhFieldControl>
                <XSelect v-model:value="form.mode" :options="modeOptions" />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot :invalid="fieldErrors.invalid('runtimeCode')" required @focusout="fieldErrors.reveal('runtimeCode')">
              <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
              <XhFieldControl>
                <XInput
                  v-model:value="form.runtimeCode"
                  clearable
                  @blur="() => loadSpiders(form.runtimeCode)"
                />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('runtimeCode') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot :invalid="fieldErrors.invalid('spiderId')" required @focusout="fieldErrors.reveal('spiderId')">
              <XFieldLabel>{{ t('maguire.spiders.spider_id') }}</XFieldLabel>
              <XhFieldControl>
                <XSelect
                  v-if="spiderSelectOptions.length > 0"
                  :value="form.spiderId"
                  :options="spiderSelectOptions"
                  @update:value="onSpiderChange"
                />
                <XInput
                  v-else
                  v-model:value="form.spiderId"
                  clearable
                  @blur="() => loadOperations(form.runtimeCode, form.spiderId, form.spiderVersion || null)"
                />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('spiderId') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.services.spider_version') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="form.spiderVersion" clearable />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot :invalid="fieldErrors.invalid('operationName')" required @focusout="fieldErrors.reveal('operationName')">
              <XFieldLabel>{{ t('maguire.runs.operation_name') }}</XFieldLabel>
              <XhFieldControl>
                <XSelect
                  v-if="opSelectOptions.length > 0"
                  v-model:value="form.operationName"
                  :options="opSelectOptions"
                  :loading="opsLoading"
                />
                <XInput v-else v-model:value="form.operationName" clearable />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('operationName') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.runs.datasource_code') }}</XFieldLabel>
              <XhFieldControl>
                <XInput v-model:value="form.dataSourceCode" clearable />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot>
              <XFieldLabel>{{ t('maguire.services.timeout_ms') }}</XFieldLabel>
              <XhFieldControl>
                <XNumberInput v-model:value="form.timeoutMs" :min="500" :precision="0" />
              </XhFieldControl>
            </XhFieldRoot>

            <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('dataScopeJson')" required @focusout="fieldErrors.reveal('dataScopeJson')">
              <XFieldLabel>{{ t('maguire.services.data_scope_json') }}</XFieldLabel>
              <XhFieldControl>
                <XJsonInput v-model:value="form.dataScopeJson" />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('dataScopeJson') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('fieldProjectionJson')" required @focusout="fieldErrors.reveal('fieldProjectionJson')">
              <XFieldLabel>{{ t('maguire.services.field_projection_json') }}</XFieldLabel>
              <XhFieldControl>
                <XJsonInput v-model:value="form.fieldProjectionJson" />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('fieldProjectionJson') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('inputTemplateJson')" required @focusout="fieldErrors.reveal('inputTemplateJson')">
              <XFieldLabel>{{ t('maguire.services.input_template_json') }}</XFieldLabel>
              <XhFieldControl>
                <XJsonInput v-model:value="form.inputTemplateJson" />
              </XhFieldControl>
              <XhFieldErrorText>{{ fieldErrors.error('inputTemplateJson') }}</XhFieldErrorText>
            </XhFieldRoot>

            <XhFieldRoot class="xh-span-2">
              <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
              <XhFieldControl>
                <XhSwitch v-model:checked="form.isEnabled" />
              </XhFieldControl>
            </XhFieldRoot>
          </XhFormRoot>
        </XEditModal>

        <!-- 交互式 TryIt 与真实开放网关 cURL 宽幅抽屉 -->
        <XhDrawerRoot v-model:open="sandboxOpen" placement="right">
          <XhDrawerContent class="mg-drawer-wide">
            <XhDrawerHeader>
              <XhDrawerTitle class="mg-sandbox-title">
                {{ t('maguire.services.sandbox_title') }} · {{ sandboxService?.endpointCode }}
              </XhDrawerTitle>
            </XhDrawerHeader>
            <XhDrawerCloseTrigger />
            <XhDrawerBody class="mg-drawer-body">
              <div v-if="sandboxService" class="mg-drawer-stack">
                <XhDescriptionsRoot :columns="3" variant="outline" size="sm">
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.services.mode') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue>{{ sandboxService.mode }}</XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.services.binding_target') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue class="mg-mono">
                      {{ sandboxService.spiderId }} / {{ sandboxService.operationName }}
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.services.gateway_endpoint') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue class="mg-mono">
                      {{ sandboxService.mode === 'StoredQuery' ? 'GET' : 'POST' }} /api/open/v1/{{ sandboxService.endpointCode }}
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                </XhDescriptionsRoot>

                <div class="mg-toolbar">
                  <label class="mg-switch-row">
                    <XhSwitch v-model:checked="sandboxDryRun" size="sm" />
                    <span>{{ t('maguire.services.dry_run_mode') }}</span>
                  </label>
                  <XInput
                    v-model:value="sandboxTenant"
                    clearable
                    class="mg-tenant-input"
                    :placeholder="t('maguire.context.tenant_placeholder')"
                  />
                  <XhButton size="sm" variant="outline" tone="danger" @click="injectForbiddenField">
                    <XhButtonPrefix>
                      <Icon icon="lucide:shield-alert" width="14" height="14" />
                    </XhButtonPrefix>
                    <XhButtonLabel>{{ t('maguire.services.inject_forbidden_btn') }}</XhButtonLabel>
                  </XhButton>
                  <XhButton size="sm" variant="solid" :loading="sandboxLoading" @click="runSandbox">
                    <XhButtonPrefix>
                      <Icon icon="lucide:play" width="14" height="14" />
                    </XhButtonPrefix>
                    <XhButtonIndicator />
                    <XhButtonLabel>{{ t('maguire.services.execute_sandbox_btn') }}</XhButtonLabel>
                  </XhButton>
                </div>

                <XhFieldRoot>
                  <XFieldLabel>{{ t('maguire.services.sandbox_payload') }}</XFieldLabel>
                  <XhFieldControl>
                    <XJsonInput v-model:value="sandboxPayload" />
                  </XhFieldControl>
                </XhFieldRoot>

                <XhAlertRoot v-if="sandboxError" tone="danger" variant="subtle">
                  <XhAlertIndicator>
                    <Icon icon="lucide:shield-x" width="16" height="16" />
                  </XhAlertIndicator>
                  <XhAlertContent>
                    <XhAlertDescription>{{ sandboxError }}</XhAlertDescription>
                  </XhAlertContent>
                </XhAlertRoot>

                <div v-if="sandboxResult" class="mg-drawer-stack">
                  <div class="mg-toolbar">
                    <XhTagRoot v-if="sandboxStatusMeta" variant="subtle" size="sm" :tone="sandboxStatusMeta.tone">
                      <XhTagLabel>{{ sandboxStatusMeta.label }}</XhTagLabel>
                    </XhTagRoot>
                    <XhTagRoot variant="subtle" size="sm" :tone="statusTone(sandboxResult.businessStatus)">
                      <XhTagLabel>HTTP {{ sandboxResult.httpStatus }} · {{ sandboxResult.businessStatus }}</XhTagLabel>
                    </XhTagRoot>
                    <XhTagRoot variant="outline" size="sm" tone="neutral">
                      <XhTagLabel>{{ formatDurationMs(sandboxResult.durationMs) }}</XhTagLabel>
                    </XhTagRoot>
                    <XhTagRoot variant="outline" size="sm" tone="info">
                      <XhTagLabel>{{ sandboxResult.coverage }}</XhTagLabel>
                    </XhTagRoot>
                    <XhButton
                      v-if="sandboxResult.primaryRunId"
                      size="sm"
                      variant="ghost"
                      @click="jumpToRun(sandboxResult.primaryRunId)"
                    >
                      <XhButtonLabel>Run: {{ sandboxResult.primaryRunId }}</XhButtonLabel>
                    </XhButton>
                  </div>

                  <div class="mg-toolbar">
                    <XhTagRoot
                      v-for="st in sandboxResult.stages"
                      :key="st.stage"
                      variant="subtle"
                      size="sm"
                      :tone="statusTone(st.status)"
                    >
                      <XhTagLabel>{{ st.stage }}: {{ st.status }} ({{ st.durationMs }}ms · {{ st.detail }})</XhTagLabel>
                    </XhTagRoot>
                  </div>

                  <XJsonBlock
                    :raw="toPrettyJson(sandboxResult.result ?? { errorMessage: sandboxResult.errorMessage, requestId: sandboxResult.requestId })"
                    :default-expanded-depth="2"
                    max-height="18rem"
                  />
                </div>

                <XhSeparator>{{ t('maguire.services.curl_heading') }}</XhSeparator>
                <div class="mg-curl-box">
                  <pre class="mg-code-pre">{{ curlSnippet }}</pre>
                  <XhButton size="sm" variant="outline" @click="copyCurl">
                    <XhButtonPrefix>
                      <Icon icon="lucide:copy" width="14" height="14" />
                    </XhButtonPrefix>
                    <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
                  </XhButton>
                </div>
              </div>
            </XhDrawerBody>
          </XhDrawerContent>
        </XhDrawerRoot>
      </SchemaPage>
    </div>
  </div>
</template>

<style scoped>
.mg-sandbox-title {
  overflow-wrap: anywhere;
}

.mg-tenant-input {
  inline-size: 11rem;
}

.mg-switch-row {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-curl-box {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: flex-end;
}

.mg-curl-box .mg-code-pre {
  inline-size: 100%;
}
</style>
