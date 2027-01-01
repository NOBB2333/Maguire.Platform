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
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, SchemaPage, XEditModal, XFieldLabel, XInput, XJsonBlock, XSelect } from '~/components'
import { runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgRuntimes, toPageRequest, toSchemaPageResult } from '~/contracts'
import { blankToNull, formatDate } from '~/utils'
import {
  coverageTone,
  formatDurationMs,
  healthTone,
  isRecord,
  safeParseJson,
} from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'

/**
 * 联邦运行域连接管理 SchemaPage 面板（供独立路由页与集群页内嵌页签复用）
 */
defineOptions({ name: 'RuntimesPanel' })

const emit = defineEmits<{
  'update:loading': [value: boolean]
}>()

type RuntimeRow = ResponseOf<'mg-runtimes.list'>['items'][number]
type TestResp = ResponseOf<'mg-runtimes.test'>

const { t } = useI18n()
const ctx = useMaguireContext()

const schemaPageRef = ref<SchemaPageInstance | null>(null)
const testingId = ref<string | null>(null)

/** 行类型在 SchemaPage 边界放宽成 object，这里按本面板行类型取用 */
const asRow = (row: object) => row as RuntimeRow

/** 重新拉取运行域连接列表 */
function reload(): void {
  void schemaPageRef.value?.reload()
}

const authKindOptions: SelectOption[] = [
  { label: 'None', value: 'none' },
  { label: 'ApiKey', value: 'apikey' },
  { label: 'Bearer', value: 'bearer' },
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

/** SchemaPage 资源适配器：把筛选条件映射到 mg-runtimes.list */
const resource: SchemaResource<RuntimeRow> = {
  page: async (params: SchemaQueryParams) => {
    emit('update:loading', true)
    try {
      const req = toPageRequest(params, {
        filters: {
          runtimeCode: 'contains',
          isEnabled: 'eq',
          lastHealthState: 'eq',
        },
      })
      req.sorts = []
      return toSchemaPageResult(await mgRuntimes.list(req), params)
    }
    finally {
      emit('update:loading', false)
    }
  },
  remove: async (id) => {
    await mgRuntimes.delete({
      id: String(id),
    })
  },
}

const fields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.runtimes.search_placeholder'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.runtimes.search_placeholder'),
    order: 0,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.runtimes.runtime_code'),
    dataType: 'string',
    minWidth: 130,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asRow(row).runtimeCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    dataType: 'string',
    minWidth: 150,
    ellipsis: true,
    exportable: true,
    order: 2,
  },
  {
    key: 'baseUrl',
    title: t('maguire.runtimes.base_url'),
    dataType: 'url',
    minWidth: 200,
    ellipsis: true,
    exportable: true,
    order: 3,
    render: row => h('span', { class: 'mg-mono' }, asRow(row).baseUrl),
  },
  {
    key: 'authKind',
    title: t('maguire.runtimes.auth_kind'),
    dataType: 'string',
    width: 130,
    exportable: true,
    order: 4,
    render: row => renderTag(
      `${asRow(row).authKind}${asRow(row).hasCredential
        ? ' · Key'
        : ''}`,
      asRow(row).hasCredential
        ? 'info'
        : 'neutral',
    ),
  },
  {
    key: 'lastHealthState',
    title: t('maguire.runtimes.health_state'),
    dataType: 'string',
    width: 112,
    exportable: true,
    order: 5,
    render: row => renderTag(
      asRow(row).lastHealthState || t('maguire.common.unknown'),
      healthTone(asRow(row).lastHealthState),
    ),
  },
  {
    key: 'dbEngine',
    title: t('maguire.runtimes.db_engine'),
    dataType: 'string',
    width: 130,
    exportable: true,
    order: 6,
    render: (row) => {
      const r = asRow(row)
      return r.dbEngine
        ? `${r.dbEngine}${r.schemaVersion
          ? ` (${r.schemaVersion})`
          : ''}`
        : '-'
    },
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    dataType: 'enum',
    searchable: true,
    options: enabledOptions.value,
    searchPlaceholder: t('maguire.common.status'),
    width: 90,
    exportable: true,
    order: 7,
    render: row => renderTag(
      asRow(row).isEnabled
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asRow(row).isEnabled
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'lastTestedAtUtc',
    title: t('maguire.runtimes.last_tested'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 8,
  },
])

const schema = computed<PageSchema>(() => ({
  pageCode: 'maguire.runtimes',
  pageName: t('maguire.runtimes.title'),
  exportPermission: 'maguire.mg-runtimes.read',
  batchRemovable: true,
  removePermission: 'maguire.mg-runtimes.manage',
  rowKey: 'id',
  fields: fields.value,
  resource: resource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.runtimes.create_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      permission: 'maguire.mg-runtimes.manage',
    },
    {
      key: 'test',
      title: t('maguire.runtimes.test_btn'),
      scope: 'row',
      icon: 'lucide:activity',
      disabled: row => testingId.value === asRow(row).id,
      permission: 'maguire.mg-runtimes.manage',
    },
    {
      key: 'edit',
      title: t('maguire.common.edit'),
      scope: 'row',
      icon: 'lucide:pencil',
      permission: 'maguire.mg-runtimes.manage',
    },
    {
      key: 'toggle',
      title: t('maguire.common.disable'),
      scope: 'row',
      icon: 'lucide:power',
      confirm: true,
      confirmText: row => `${asRow(row).isEnabled
        ? t('maguire.common.disable')
        : t('maguire.common.enable')}: ${asRow(row).runtimeCode}`,
      visible: row => asRow(row).isEnabled,
      permission: 'maguire.mg-runtimes.manage',
    },
    {
      key: 'enable',
      title: t('maguire.common.enable'),
      scope: 'row',
      icon: 'lucide:power',
      confirm: true,
      confirmText: row => `${t('maguire.common.enable')}: ${asRow(row).runtimeCode}`,
      visible: row => !asRow(row).isEnabled,
      permission: 'maguire.mg-runtimes.manage',
    },
    {
      key: 'delete',
      title: t('maguire.common.delete'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.runtimes.confirm_delete_desc', { code: asRow(row).runtimeCode }),
      permission: 'maguire.mg-runtimes.manage',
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
    case 'test':
      if (row)
        void testConnection(row)
      break
    case 'edit':
      if (row)
        openEditor(row)
      break
    case 'toggle':
    case 'enable':
      if (row)
        void toggleRuntime(row)
      break
    case 'delete':
      if (row)
        void removeRuntime(row)
      break
  }
}

// ── 新建 / 编辑弹窗 ─────────────────────────────────────────────
const editorOpen = ref(false)
const editorSubmitting = ref(false)
const editingId = ref<string | null>(null)
const formId = 'mg-runtime-form'
const form = reactive({
  runtimeCode: '',
  name: '',
  baseUrl: 'http://127.0.0.1:5202',
  authKind: 'apikey',
  credential: '',
  clearCredential: false,
  isEnabled: true,
})

const fieldErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: editingId.value || form.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: form.name.trim()
      ? ''
      : t('maguire.validation.required'),
    baseUrl: /^https?:\/\//i.test(form.baseUrl.trim())
      ? ''
      : t('maguire.runtimes.base_url_invalid'),
  }),
})

// ── 探测结果抽屉 ────────────────────────────────────────────────
const probeDrawerOpen = ref(false)
const probeResult = ref<TestResp | null>(null)

/** 打开新建/编辑运行域连接弹窗 */
function openEditor(row?: RuntimeRow): void {
  editingId.value = row?.id ?? null
  form.runtimeCode = row?.runtimeCode ?? ''
  form.name = row?.name ?? ''
  form.baseUrl = row?.baseUrl ?? 'http://127.0.0.1:5202'
  const normalizedAuth = (row?.authKind ?? 'apikey').toLowerCase()
  form.authKind = ['none', 'bearer', 'apikey'].includes(normalizedAuth)
    ? normalizedAuth
    : 'apikey'
  // 凭证只写不回显明文
  form.credential = ''
  form.clearCredential = false
  form.isEnabled = row?.isEnabled ?? true
  fieldErrors.clear()
  editorOpen.value = true
}

/** 保存运行域连接并同步全局上下文下拉 */
async function onSubmit(): Promise<void> {
  if (!fieldErrors.check())
    return
  editorSubmitting.value = true
  try {
    await runWithToast('save', () => editingId.value
      ? mgRuntimes.update({
          id: editingId.value,
          name: form.name.trim(),
          baseUrl: form.baseUrl.trim(),
          authKind: form.authKind,
          credential: blankToNull(form.credential),
          clearCredential: form.clearCredential,
          isEnabled: form.isEnabled,
        })
      : mgRuntimes.create({
          runtimeCode: form.runtimeCode.trim(),
          name: form.name.trim(),
          baseUrl: form.baseUrl.trim(),
          authKind: form.authKind,
          credential: blankToNull(form.credential),
          isEnabled: form.isEnabled,
        }), () => {
      editorOpen.value = false
      reload()
      void ctx.loadRuntimes(true)
    })
  }
  finally {
    editorSubmitting.value = false
  }
}

/** 切换运行域启用/停用状态并保留原凭证 */
async function toggleRuntime(row: RuntimeRow): Promise<void> {
  await runWithToast('status', () => mgRuntimes.update({
    id: row.id,
    name: row.name,
    baseUrl: row.baseUrl,
    authKind: row.authKind,
    credential: null,
    clearCredential: false,
    isEnabled: !row.isEnabled,
  }), () => {
    reload()
    void ctx.loadRuntimes(true)
  })
}

/** 执行实时连通性与能力探测 */
async function testConnection(row: RuntimeRow): Promise<void> {
  testingId.value = row.id
  try {
    const resp = await mgRuntimes.test({ id: row.id })
    probeResult.value = resp
    probeDrawerOpen.value = true
    if (resp.errorMessage)
      toast.warning(`${resp.runtimeCode}: ${resp.errorMessage}`)
    else
      toast.success(t('maguire.runtimes.test_done', { code: resp.runtimeCode, state: resp.healthState, ms: resp.latencyMs }))
    await Promise.all([
      schemaPageRef.value?.reload(),
      ctx.loadRuntimes(true),
    ])
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    testingId.value = null
  }
}

/** 删除运行域连接 */
async function removeRuntime(row: RuntimeRow): Promise<void> {
  await runWithToast('delete', () => mgRuntimes.delete({ id: row.id }), () => {
    reload()
    void ctx.loadRuntimes(true)
  })
}

/** 从 capabilitiesJson 提取可读能力开关标签 */
const probeCapabilityFlags = computed(() => {
  const parsed = safeParseJson<unknown>(probeResult.value?.capabilitiesJson, null)
  if (!isRecord(parsed))
    return []
  return Object.entries(parsed)
    .filter(([, value]) => typeof value === 'boolean' || typeof value === 'string' || typeof value === 'number')
    .map(([key, value]) => ({
      key,
      enabled: Boolean(value),
      display: typeof value === 'boolean'
        ? key
        : `${key}: ${String(value)}`,
    }))
})

/** 解析结构化 runtimeCapabilities 与 Node.js 24+ 沙箱池、Playwright 状态 */
const probeRuntimeCaps = computed<string[]>(() => {
  const parsed = safeParseJson<unknown>(probeResult.value?.capabilitiesJson, null)
  if (!isRecord(parsed) || !Array.isArray(parsed.runtimeCapabilities))
    return []
  return parsed.runtimeCapabilities.filter((v): v is string => typeof v === 'string' && v.trim() !== '')
})

const probeJsSandbox = computed(() => {
  const parsed = safeParseJson<unknown>(probeResult.value?.capabilitiesJson, null)
  if (!isRecord(parsed) || !isRecord(parsed.jsSandbox))
    return null
  const js = parsed.jsSandbox
  return {
    enabled: Boolean(js.enabled),
    activeProcesses: typeof js.activeProcesses === 'number'
      ? js.activeProcesses
      : 0,
    maxProcesses: typeof js.maxProcesses === 'number'
      ? js.maxProcesses
      : 0,
    maxTimeoutMs: typeof js.maxTimeoutMs === 'number'
      ? js.maxTimeoutMs
      : 0,
    maxMemoryMb: typeof js.maxMemoryMb === 'number'
      ? js.maxMemoryMb
      : 0,
    permissionFlag: js.permissionFlag !== false,
    supportedProfiles: Array.isArray(js.supportedProfiles)
      ? js.supportedProfiles.filter((p): p is string => typeof p === 'string')
      : [],
  }
})

const probePlaywright = computed(() => {
  const parsed = safeParseJson<unknown>(probeResult.value?.capabilitiesJson, null)
  if (!isRecord(parsed) || !isRecord(parsed.playwright))
    return null
  return {
    available: Boolean(parsed.playwright.available),
    detail: typeof parsed.playwright.detail === 'string'
      ? parsed.playwright.detail
      : '',
  }
})

watch(() => ctx.refreshTick, () => {
  reload()
})

defineExpose({ reload })
</script>

<template>
  <SchemaPage ref="schemaPageRef" :schema="schema" @action="onAction">
    <!-- 新建/编辑运行域连接弹窗 -->
    <XEditModal
      v-model:show="editorOpen"
      :title="editingId ? t('maguire.runtimes.edit_title') : t('maguire.runtimes.create_title')"
      :loading="editorSubmitting"
      :form-id="formId"
      :width="620"
    >
      <XhAlertRoot tone="info" variant="subtle" class="mg-alert-gap">
        <XhAlertIndicator>
          <Icon icon="lucide:lock" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.runtimes.credential_write_only_notice') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhAlertRoot v-if="editingId" tone="warning" variant="subtle" class="mg-alert-gap">
        <XhAlertIndicator>
          <Icon icon="lucide:info" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.runtimes.origin_auth_change_hint') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhFormRoot :id="formId" class="xh-edit-form-grid" novalidate @submit="onSubmit">
        <XhFieldRoot :invalid="fieldErrors.invalid('runtimeCode')" :required="!editingId" @focusout="fieldErrors.reveal('runtimeCode')">
          <XFieldLabel>{{ t('maguire.runtimes.runtime_code') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.runtimeCode" :disabled="Boolean(editingId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('name')" required @focusout="fieldErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('baseUrl')" required @focusout="fieldErrors.reveal('baseUrl')">
          <XFieldLabel>{{ t('maguire.runtimes.base_url') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.baseUrl" type="url" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('baseUrl') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.runtimes.auth_kind') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="form.authKind" :options="authKindOptions" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel :help="t('maguire.runtimes.credential_help')">
            {{ t('maguire.runtimes.credential') }}
          </XFieldLabel>
          <XhFieldControl>
            <XInput
              v-model:value="form.credential"
              type="password"
              autocomplete="new-password"
              :placeholder="t('maguire.runtimes.credential_placeholder')"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot v-if="editingId">
          <XFieldLabel>{{ t('maguire.runtimes.clear_credential') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.clearCredential" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.isEnabled" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- 实时连通性与能力探测结果抽屉 -->
    <XhDrawerRoot v-model:open="probeDrawerOpen" placement="right">
      <XhDrawerContent class="w-3xl overflow-hidden">
        <XhDrawerHeader>
          <XhDrawerTitle>{{ t('maguire.runtimes.probe_drawer_title') }} · {{ probeResult?.runtimeCode }}</XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div v-if="probeResult" class="mg-probe-stack">
            <div class="mg-probe-badges">
              <XhTagRoot variant="subtle" size="sm" :tone="healthTone(probeResult.healthState)">
                <XhTagLabel>{{ probeResult.healthState }}</XhTagLabel>
              </XhTagRoot>
              <XhTagRoot variant="outline" size="sm" :tone="coverageTone(probeResult.coverage)">
                <XhTagLabel>{{ probeResult.coverage }}</XhTagLabel>
              </XhTagRoot>
              <XhTagRoot variant="outline" size="sm" tone="neutral">
                <XhTagLabel>HTTP {{ probeResult.httpStatus }} · {{ formatDurationMs(probeResult.latencyMs) }}</XhTagLabel>
              </XhTagRoot>
            </div>

            <XhAlertRoot v-if="probeResult.errorMessage" tone="danger" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:triangle-alert" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>{{ probeResult.errorMessage }}</XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runtimes.db_engine') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ probeResult.dbEngine ?? '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runtimes.schema_version') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ probeResult.schemaVersion ?? '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem :span="2">
                <XhDescriptionsLabel>{{ t('maguire.runtimes.last_tested') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ formatDate(probeResult.testedAtUtc) }}</XhDescriptionsValue>
              </XhDescriptionsItem>
            </XhDescriptionsRoot>

            <div v-if="probeRuntimeCaps.length" class="mg-probe-flags">
              <XhTagRoot
                v-for="cap in probeRuntimeCaps"
                :key="cap"
                variant="subtle"
                size="sm"
                :tone="cap === 'js.node.v1' ? 'success' : (cap === 'transport.playwright.v1' ? 'warning' : 'info')"
              >
                <XhTagLabel>{{ cap === 'js.node.v1' ? 'Node 24+ (js.node.v1)' : (cap === 'transport.playwright.v1' ? 'Playwright (transport.playwright.v1)' : cap) }}</XhTagLabel>
              </XhTagRoot>
            </div>

            <XhDescriptionsRoot v-if="probeJsSandbox" :columns="3" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runtimes.js_sandbox_status') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>
                  <XhTagRoot variant="subtle" size="sm" :tone="probeJsSandbox.enabled ? 'success' : 'neutral'">
                    <XhTagLabel>{{ probeJsSandbox.enabled ? t('maguire.common.enabled') : t('maguire.common.disabled') }}</XhTagLabel>
                  </XhTagRoot>
                </XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runtimes.js_sandbox_slots') }}</XhDescriptionsLabel>
                <XhDescriptionsValue class="mg-mono">
                  {{ probeJsSandbox.activeProcesses }} / {{ probeJsSandbox.maxProcesses }}
                </XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.runtimes.js_sandbox_limits') }}</XhDescriptionsLabel>
                <XhDescriptionsValue class="mg-mono">
                  {{ probeJsSandbox.maxTimeoutMs }} ms · {{ probeJsSandbox.maxMemoryMb }} MiB
                </XhDescriptionsValue>
              </XhDescriptionsItem>
            </XhDescriptionsRoot>

            <XhDescriptionsRoot v-if="probePlaywright" :columns="2" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>Playwright Chromium</XhDescriptionsLabel>
                <XhDescriptionsValue>
                  <XhTagRoot variant="subtle" size="sm" :tone="probePlaywright.available ? 'success' : 'warning'">
                    <XhTagLabel>{{ probePlaywright.available ? t('maguire.common.enabled') : t('maguire.common.disabled') }}</XhTagLabel>
                  </XhTagRoot>
                </XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.common.description') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ probePlaywright.detail || '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
            </XhDescriptionsRoot>

            <div v-if="probeCapabilityFlags.length" class="mg-probe-flags">
              <XhTagRoot
                v-for="flag in probeCapabilityFlags"
                :key="flag.key"
                variant="subtle"
                size="sm"
                :tone="flag.enabled ? 'success' : 'neutral'"
              >
                <XhTagLabel>{{ flag.display }}</XhTagLabel>
              </XhTagRoot>
            </div>

            <XJsonBlock v-if="probeResult.capabilitiesJson" :raw="probeResult.capabilitiesJson" :default-expanded-depth="2" max-height="20rem" />
          </div>
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </SchemaPage>
</template>

<style scoped>
.mg-alert-gap {
  margin-block-end: var(--xh-space-3);
}

.mg-probe-badges,
.mg-probe-flags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-probe-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
}
</style>
