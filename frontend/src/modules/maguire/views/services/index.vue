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
  XhButtonIndicator,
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
  XhSeparator,
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XJsonInput, XNumberInput, XPageShell, XSelect } from '~/components'
import { confirmDanger, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgServices } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, copyToClipboard, errorText, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  formatDurationMs,
  isActionableId,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type ServiceRow = ResponseOf<'mg-services.list'>['items'][number]
type SandboxResp = ResponseOf<'mg-services.sandbox-try'>

const { t } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()
const sandboxGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-services.manage'))

const loading = ref(false)
const items = ref<ServiceRow[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = ref(20)
const keyword = ref('')
const modeFilter = ref('all')

const editorOpen = ref(false)
const editorSubmitting = ref(false)
const editingId = ref<string | null>(null)
const formId = 'mg-service-binding-form'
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

const sandboxOpen = ref(false)
const sandboxService = ref<ServiceRow | null>(null)
const sandboxPayload = ref('{\n  "query": "sample"\n}')
const sandboxDryRun = ref(true)
const sandboxTenant = ref('')
const sandboxLoading = ref(false)
const sandboxResult = ref<SandboxResp | null>(null)
const sandboxError = ref<string | null>(null)

const modeOptions = [
  { label: 'StoredQuery', value: 'StoredQuery' },
  { label: 'RealtimeInvoke', value: 'RealtimeInvoke' },
  { label: 'AsyncJob', value: 'AsyncJob' },
]

const modeFilterOptions = computed(() => [
  {
    label: t('maguire.common.all'),
    value: 'all',
  },
  ...modeOptions,
])

/** 拉取 OpenAPI 服务绑定列表 */
async function fetchServices(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const filters: Array<{ field: string, operator: 'eq', value: string }> = []
    if (ctx.runtimeCode)
      filters.push({ field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode })
    if (modeFilter.value !== 'all')
      filters.push({ field: 'mode', operator: 'eq', value: modeFilter.value })
    const resp = await mgServices.list({
      page: { index: page.value, size: pageSize.value },
      filters,
      sorts: [],
      keyword: blankToNull(keyword.value),
    })
    if (!reqGuard.isLatest(seq))
      return
    items.value = resp.items
    total.value = resp.total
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
  form.operationName = row?.operationName ?? 'query'
  form.dataSourceCode = row?.dataSourceCode ?? ''
  form.dataScopeJson = row?.dataScopeJson ?? '{}'
  form.fieldProjectionJson = row?.fieldProjectionJson ?? '["id", "title"]'
  form.inputTemplateJson = row?.inputTemplateJson ?? '{}'
  form.timeoutMs = row?.timeoutMs ?? 15000
  form.isEnabled = row?.isEnabled ?? true
  fieldErrors.clear()
  editorOpen.value = true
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
      void fetchServices()
    })
  }
  finally {
    editorSubmitting.value = false
  }
}

/** 删除服务绑定 */
async function removeService(row: ServiceRow): Promise<void> {
  const confirmed = await confirmDanger({
    title: t('maguire.services.confirm_delete_title'),
    content: t('maguire.services.confirm_delete_desc', { code: `${row.endpointCode} (${row.version})` }),
  })
  if (!confirmed)
    return
  await runWithToast('delete', () => mgServices.delete({ id: row.id }), () => {
    void fetchServices()
  })
}

/** 打开交互式 TryIt 沙箱抽屉 */
function openSandbox(row: ServiceRow): void {
  sandboxService.value = row
  sandboxPayload.value = toPrettyJson(row.inputTemplateJson) || '{\n  "query": "sample"\n}'
  sandboxDryRun.value = true
  sandboxTenant.value = ctx.targetTenantId
  sandboxResult.value = null
  sandboxError.value = null
  sandboxOpen.value = true
}

/** 一键注入禁用字段 targetUrl 以验证后端安全拒收防线 */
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

/** 执行沙箱试跑（干跑或真实执行） */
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
    // 展示后端安全拒收（如 targetUrl 禁用字段）或执行报错详情
    sandboxError.value = errorText(error) || t('common.messages.operation_failed')
  }
  finally {
    if (sandboxGuard.isLatest(seq))
      sandboxLoading.value = false
  }
}

/** 将沙箱结果映射为诚实的语义标签（区分 dry-run、202 pending、succeeded 与 failed） */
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

/** 生成当前可用的管理端沙盒调试 cURL 命令（明确标注外部开放网关尚待接入） */
const curlSnippet = computed(() => {
  const svc = sandboxService.value
  if (!svc)
    return ''
  const requestBody = JSON.stringify({
    serviceBindingId: svc.id,
    payloadJson: sandboxPayload.value,
    dryRun: sandboxDryRun.value,
    targetTenantId: blankToNull(sandboxTenant.value),
  }, null, 2)
  return `curl -X POST "/api/mg-services:sandbox-try" \\\n  -H "Content-Type: application/json" \\\n  -H "Authorization: Bearer <PLATFORM_ACCESS_TOKEN>" \\\n  -d '${requestBody.replace(/'/g, '\'\\\'\'')}'`
})

/** 复制生成的 cURL 代码 */
async function copyCurl(): Promise<void> {
  const ok = await copyToClipboard(curlSnippet.value)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 从沙箱执行结果跳到关联 Run */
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

const columns = computed<XDataTableColumn<ServiceRow>[]>(() => [
  {
    key: 'endpointCode',
    title: t('maguire.services.endpoint_code'),
    minWidth: 160,
    render: row => h('span', { class: 'mg-mono' }, `${row.endpointCode} (${row.version})`),
  },
  {
    key: 'displayName',
    title: t('maguire.common.name'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'mode',
    title: t('maguire.services.mode'),
    width: 132,
    render: row => renderTag(row.mode, statusTone(row.mode)),
  },
  {
    key: 'binding',
    title: t('maguire.services.binding_target'),
    minWidth: 200,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, `${row.spiderId}${row.spiderVersion
      ? ` (${row.spiderVersion})`
      : ''} / ${row.operationName}`),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 110,
    ellipsis: true,
  },
  {
    key: 'timeoutMs',
    title: t('maguire.services.timeout_ms'),
    width: 100,
    align: 'right',
    render: row => formatDurationMs(row.timeoutMs),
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
    width: 240,
    fixed: 'right',
    render: row => canManage.value
      ? h('div', { class: 'mg-row-actions' }, [
          h(XhButton, {
            size: 'sm',
            variant: 'subtle',
            onClick: () => openSandbox(row),
          }, () => t('maguire.services.try_it_btn')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => openEditor(row),
          }, () => t('maguire.common.edit')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            tone: 'danger',
            onClick: () => removeService(row),
          }, () => t('maguire.common.delete')),
        ])
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  sandboxGuard.invalidate()
  sandboxOpen.value = false
  sandboxService.value = null
  sandboxResult.value = null
  sandboxError.value = null
  page.value = 1
  void fetchServices()
})

watch(() => ctx.refreshTick, () => {
  void fetchServices()
})

onMounted(() => {
  void fetchServices()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.services.title')"
        :show-range="false"
        :show-tenant="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton v-if="canManage" size="sm" variant="solid" @click="openEditor()">
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.services.create_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <MaguirePageCard
        icon="lucide:plug-zap"
        :title="t('maguire.services.list_title')"
        :subtitle="t('maguire.services.list_desc')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="keyword"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.services.search_placeholder')"
              @enter="fetchServices"
            />
            <XSelect
              v-model:value="modeFilter"
              :options="modeFilterOptions"
              class="mg-mode-select"
              :aria-label="t('maguire.services.mode')"
            />
            <XhButton size="sm" variant="outline" @click="fetchServices">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XDataTable
          :columns="columns"
          :data="items"
          row-key="id"
          :loading="loading"
          :pagination="{
            page,
            pageSize,
            itemCount: total,
            onUpdatePage: (next) => { page = next; void fetchServices() },
            onUpdatePageSize: (next) => { pageSize = next; page = 1; void fetchServices() },
          }"
        />
      </MaguirePageCard>
    </div>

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
            <XInput v-model:value="form.runtimeCode" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('spiderId')" required @focusout="fieldErrors.reveal('spiderId')">
          <XFieldLabel>{{ t('maguire.spiders.spider_id') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.spiderId" clearable />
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
            <XInput v-model:value="form.operationName" clearable />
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

    <!-- 交互式 TryIt 沙箱抽屉 -->
    <XhDrawerRoot v-model:open="sandboxOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.services.sandbox_title') }} · {{ sandboxService?.endpointCode }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div v-if="sandboxService" class="mg-sandbox-stack">
          <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.services.mode') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ sandboxService.mode }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.services.binding_target') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ sandboxService.spiderId }} / {{ sandboxService.operationName }}</XhDescriptionsValue>
            </XhDescriptionsItem>
          </XhDescriptionsRoot>

          <div class="mg-sandbox-controls">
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

          <div v-if="sandboxResult" class="mg-sandbox-result">
            <div class="mg-result-badges">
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

            <div class="mg-stage-strip">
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
              max-height="16rem"
            />
          </div>

          <XhSeparator>{{ t('maguire.services.curl_heading_sandbox') }}</XhSeparator>
          <XhAlertRoot tone="info" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:info" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.services.curl_sandbox_notice') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
          <div class="mg-curl-box">
            <pre class="mg-curl-code">{{ curlSnippet }}</pre>
            <XhButton size="sm" variant="outline" @click="copyCurl">
              <XhButtonPrefix>
                <Icon icon="lucide:copy" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
            </XhButton>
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
.mg-sandbox-controls,
.mg-result-badges,
.mg-stage-strip {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 13rem;
}

.mg-mode-select {
  inline-size: 11rem;
}

.mg-tenant-input {
  inline-size: 11rem;
}

.mg-switch-row {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-sandbox-stack,
.mg-sandbox-result {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
}

.mg-curl-box {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: flex-start;
}

.mg-curl-code {
  inline-size: 100%;
  padding: var(--xh-space-3);
  margin: 0;
  overflow-x: auto;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}

:deep(.mg-row-actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
}
</style>
