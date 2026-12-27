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
  XhCheckbox,
  XhDialogBody,
  XhDialogContent,
  XhDialogFooter,
  XhDialogHeader,
  XhDialogRoot,
  XhDialogTitle,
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
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonInput, XNumberInput, XPageShell, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgClients, mgServices } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, copyToClipboard, errorText, formatDate, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import { createRequestGuard } from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type ClientRow = ResponseOf<'mg-clients.list'>['items'][number]
type AppRow = ResponseOf<'mg-clients.apps'>['items'][number]
type KeyRow = ResponseOf<'mg-clients.keys'>['items'][number]
type GrantRow = ResponseOf<'mg-clients.grants'>['items'][number]
type ServiceRow = ResponseOf<'mg-services.list'>['items'][number]

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const listGuard = createRequestGuard()
const clientGuard = createRequestGuard()
const appGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-clients.manage'))
const canReadServices = computed(() => auth.can('maguire.mg-services.read'))

const loading = ref(false)
const clients = ref<ClientRow[]>([])
const clientTotal = ref(0)
const clientPage = ref(1)
const clientPageSize = ref(20)
const keyword = ref('')

const selectedClient = ref<ClientRow | null>(null)
const apps = ref<AppRow[]>([])
const selectedApp = ref<AppRow | null>(null)
const appTab = ref<'keys' | 'grants'>('keys')
const keys = ref<KeyRow[]>([])
const grants = ref<GrantRow[]>([])
const serviceCatalog = ref<ServiceRow[]>([])

// 商户 CRUD
const clientModalOpen = ref(false)
const clientSubmitting = ref(false)
const editingClientId = ref<string | null>(null)
const clientFormId = 'mg-client-form'
const clientForm = reactive({
  clientCode: '',
  name: '',
  contactEmail: '',
  billingPlan: 'Standard',
  isActive: true,
  notes: '',
})
const clientErrors = useFieldErrors({
  validate: () => ({
    clientCode: editingClientId.value || clientForm.clientCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: clientForm.name.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

// 应用 CRUD
const appModalOpen = ref(false)
const appSubmitting = ref(false)
const editingAppId = ref<string | null>(null)
const appFormId = 'mg-app-form'
const appForm = reactive({
  appCode: '',
  name: '',
  runtimeCode: '',
  targetTenantId: 'default',
  callbackWebhookUrl: '',
  isActive: true,
})
const appErrors = useFieldErrors({
  validate: () => ({
    appCode: editingAppId.value || appForm.appCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: appForm.name.trim()
      ? ''
      : t('maguire.validation.required'),
    runtimeCode: appForm.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

// API Key 签发与一次性明文揭示模态框
const keyModalOpen = ref(false)
const keySubmitting = ref(false)
const keyFormId = 'mg-key-form'
const keyForm = reactive({
  name: '',
  expiresInDays: 90 as number | null,
})
const keyErrors = useFieldErrors({
  validate: () => ({
    name: keyForm.name.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

const revealOpen = ref(false)
const revealKeyPlaintext = ref('')
const revealKeyName = ref('')
const revealAcknowledged = ref(false)

// Grant 配额授权
const grantModalOpen = ref(false)
const grantSubmitting = ref(false)
const grantFormId = 'mg-grant-form'
const grantForm = reactive({
  serviceBindingId: '',
  rpmLimit: 60 as number | null,
  dailyQuota: 10000 as number | null,
  monthlyQuota: 200000 as number | null,
  quotaTimeZone: 'UTC',
  billOnFailure: false,
  allowedTenantsJson: '["default"]',
  isEnabled: true,
})
const grantErrors = useFieldErrors({
  validate: () => ({
    serviceBindingId: grantForm.serviceBindingId.trim()
      ? ''
      : t('maguire.validation.required'),
    allowedTenantsJson: jsonTextProblem(t, grantForm.allowedTenantsJson, 'array'),
  }),
})

const billingPlanOptions = [
  { label: 'Free', value: 'Free' },
  { label: 'Standard', value: 'Standard' },
  { label: 'Enterprise', value: 'Enterprise' },
]

const serviceOptions = computed(() => serviceCatalog.value.map(svc => ({
  label: `${svc.endpointCode} (${svc.version}) · ${svc.displayName}`,
  value: svc.id,
})))

/** 按服务 ID 映射可读标签 */
function serviceLabel(bindingId: string): string {
  const found = serviceCatalog.value.find(item => item.id === bindingId)
  return found
    ? `${found.endpointCode} (${found.version})`
    : bindingId
}

/** 拉取商户分页与（有权限时）服务目录 */
async function fetchClients(): Promise<void> {
  const seq = listGuard.next()
  loading.value = true
  try {
    const [clientResp, svcResp] = await Promise.all([
      mgClients.list({
        page: { index: clientPage.value, size: clientPageSize.value },
        filters: [],
        sorts: [],
        keyword: blankToNull(keyword.value),
      }),
      canReadServices.value
        ? mgServices.list({
            page: { index: 1, size: 100 },
            filters: [],
            sorts: [],
            keyword: null,
          })
        : Promise.resolve(null),
    ])
    if (!listGuard.isLatest(seq))
      return
    clients.value = clientResp.items
    clientTotal.value = clientResp.total
    serviceCatalog.value = svcResp?.items ?? []

    // 自动选中首个商户以展开 4 层结构
    if (!selectedClient.value && clientResp.items.length > 0) {
      await selectClient(clientResp.items[0]!)
    }
    else if (selectedClient.value) {
      const updated = clientResp.items.find(c => c.id === selectedClient.value?.id)
      if (updated) {
        await selectClient(updated)
      }
      else {
        selectedClient.value = null
        apps.value = []
        selectedApp.value = null
        keys.value = []
        grants.value = []
      }
    }
  }
  catch (error) {
    if (!listGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (listGuard.isLatest(seq))
      loading.value = false
  }
}

/** 选中商户并加载其下属应用，先清空旧子级避免串号 */
async function selectClient(client: ClientRow): Promise<void> {
  const seq = clientGuard.next()
  appGuard.invalidate()
  selectedClient.value = client
  apps.value = []
  selectedApp.value = null
  keys.value = []
  grants.value = []
  try {
    const resp = await mgClients.apps({ clientId: client.id, runtimeCode: ctx.runtimeCode })
    if (!clientGuard.isLatest(seq))
      return
    apps.value = resp.items
    if (resp.items.length > 0)
      await selectApp(resp.items[0]!)
  }
  catch (error) {
    if (!clientGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
}

/** 选中应用并加载密钥列表与配额授权矩阵，先清空旧子级避免串号 */
async function selectApp(app: AppRow): Promise<void> {
  const seq = appGuard.next()
  selectedApp.value = app
  keys.value = []
  grants.value = []
  try {
    const [keyResp, grantResp] = await Promise.all([
      mgClients.keys({ appId: app.id, includeRevoked: true }),
      mgClients.grants({ appId: app.id }),
    ])
    if (!appGuard.isLatest(seq))
      return
    keys.value = keyResp.items
    grants.value = grantResp.items
  }
  catch (error) {
    if (!appGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
}

/** 打开新建/编辑商户弹窗 */
function openClientModal(row?: ClientRow): void {
  editingClientId.value = row?.id ?? null
  clientForm.clientCode = row?.clientCode ?? ''
  clientForm.name = row?.name ?? ''
  clientForm.contactEmail = row?.contactEmail ?? ''
  clientForm.billingPlan = row?.billingPlan ?? 'Standard'
  clientForm.isActive = row?.isActive ?? true
  clientForm.notes = row?.notes ?? ''
  clientErrors.clear()
  clientModalOpen.value = true
}

/** 保存商户 */
async function onClientSubmit(): Promise<void> {
  if (!clientErrors.check())
    return
  clientSubmitting.value = true
  try {
    await runWithToast('save', () => editingClientId.value
      ? mgClients.update({
          id: editingClientId.value,
          name: clientForm.name.trim(),
          contactEmail: blankToNull(clientForm.contactEmail),
          billingPlan: clientForm.billingPlan,
          isActive: clientForm.isActive,
          notes: blankToNull(clientForm.notes),
        })
      : mgClients.create({
          clientCode: clientForm.clientCode.trim(),
          name: clientForm.name.trim(),
          contactEmail: blankToNull(clientForm.contactEmail),
          billingPlan: clientForm.billingPlan,
          isActive: clientForm.isActive,
          notes: blankToNull(clientForm.notes),
        }), () => {
      clientModalOpen.value = false
      void fetchClients()
    })
  }
  finally {
    clientSubmitting.value = false
  }
}

/** 打开新建/编辑应用弹窗 */
function openAppModal(row?: AppRow): void {
  if (!selectedClient.value)
    return
  editingAppId.value = row?.id ?? null
  appForm.appCode = row?.appCode ?? ''
  appForm.name = row?.name ?? ''
  appForm.runtimeCode = row?.runtimeCode ?? ctx.runtimeCode ?? ctx.runtimes[0]?.runtimeCode ?? ''
  appForm.targetTenantId = row?.targetTenantId ?? (ctx.normalizedTenantId || 'default')
  appForm.callbackWebhookUrl = row?.callbackWebhookUrl ?? ''
  appForm.isActive = row?.isActive ?? true
  appErrors.clear()
  appModalOpen.value = true
}

/** 保存应用 */
async function onAppSubmit(): Promise<void> {
  if (!selectedClient.value || !appErrors.check())
    return
  appSubmitting.value = true
  try {
    await runWithToast('save', () => editingAppId.value
      ? mgClients.updateApp({
          id: editingAppId.value,
          name: appForm.name.trim(),
          runtimeCode: appForm.runtimeCode.trim(),
          targetTenantId: appForm.targetTenantId.trim() || 'default',
          callbackWebhookUrl: blankToNull(appForm.callbackWebhookUrl),
          isActive: appForm.isActive,
        })
      : mgClients.createApp({
          clientId: selectedClient.value!.id,
          appCode: appForm.appCode.trim(),
          name: appForm.name.trim(),
          runtimeCode: appForm.runtimeCode.trim(),
          targetTenantId: appForm.targetTenantId.trim() || 'default',
          callbackWebhookUrl: blankToNull(appForm.callbackWebhookUrl),
          isActive: appForm.isActive,
        }), () => {
      appModalOpen.value = false
      if (selectedClient.value)
        void selectClient(selectedClient.value)
    })
  }
  finally {
    appSubmitting.value = false
  }
}

/** 打开签发新 API Key 弹窗 */
function openKeyModal(): void {
  if (!selectedApp.value)
    return
  keyForm.name = ''
  keyForm.expiresInDays = 90
  keyErrors.clear()
  keyModalOpen.value = true
}

/** 弹出一次性明文密钥揭示框 */
function showPlaintextReveal(name: string, plaintext: string): void {
  revealKeyName.value = name
  revealKeyPlaintext.value = plaintext
  revealAcknowledged.value = false
  revealOpen.value = true
}

/** 提交签发新 API Key 并强制一次性明文展示 */
async function onKeySubmit(): Promise<void> {
  if (!selectedApp.value || !keyErrors.check())
    return
  keySubmitting.value = true
  try {
    const resp = await mgClients.createKey({
      appId: selectedApp.value.id,
      name: keyForm.name.trim(),
      expiresInDays: keyForm.expiresInDays,
    })
    keyModalOpen.value = false
    showPlaintextReveal(resp.key.name, resp.plaintextKey)
    await selectApp(selectedApp.value)
  }
  catch (error) {
    toast.danger(errorText(error) || t('common.messages.save_failed'))
  }
  finally {
    keySubmitting.value = false
  }
}

/** 轮换密钥并展示新密钥一次性明文 */
async function rotateKey(row: KeyRow): Promise<void> {
  const confirmed = await dialog.confirm({
    title: t('maguire.clients.confirm_rotate_title'),
    content: t('maguire.clients.confirm_rotate_desc', { name: row.name }),
    tone: 'warning',
  })
  if (!confirmed)
    return
  try {
    const resp = await mgClients.rotateKey({ keyId: row.id, newName: `${row.name}-rotated`, expiresInDays: 90 })
    showPlaintextReveal(resp.key.name, resp.plaintextKey)
    if (selectedApp.value)
      await selectApp(selectedApp.value)
  }
  catch (error) {
    toast.danger(errorText(error) || t('common.messages.operation_failed'))
  }
}

/** 带确认护栏吊销密钥 */
async function revokeKey(row: KeyRow): Promise<void> {
  const confirmed = await confirmDanger({
    title: t('maguire.clients.confirm_revoke_title'),
    content: t('maguire.clients.confirm_revoke_desc', { name: row.name, prefix: row.keyPrefix }),
  })
  if (!confirmed)
    return
  try {
    await mgClients.revokeKey({ keyId: row.id })
    toast.success(t('maguire.clients.key_revoked'))
    if (selectedApp.value)
      await selectApp(selectedApp.value)
  }
  catch (error) {
    toast.danger(errorText(error) || t('common.messages.operation_failed'))
  }
}

/** 复制一次性明文 API Key */
async function copyPlaintextKey(): Promise<void> {
  const ok = await copyToClipboard(revealKeyPlaintext.value)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 关闭一次性明文弹窗并清零内存中的明文 */
function closeReveal(): void {
  if (!revealAcknowledged.value)
    return
  revealOpen.value = false
  revealKeyPlaintext.value = ''
}

/** 打开新增/编辑服务授权弹窗 */
function openGrantModal(row?: GrantRow): void {
  if (!selectedApp.value)
    return
  grantForm.serviceBindingId = row?.serviceBindingId ?? serviceCatalog.value[0]?.id ?? ''
  grantForm.rpmLimit = row?.rpmLimit ?? 60
  grantForm.dailyQuota = row?.dailyQuota ?? 10000
  grantForm.monthlyQuota = row?.monthlyQuota ?? 200000
  grantForm.quotaTimeZone = row?.quotaTimeZone ?? 'UTC'
  grantForm.billOnFailure = row?.billOnFailure ?? false
  grantForm.allowedTenantsJson = row?.allowedTenantsJson ?? '["default"]'
  grantForm.isEnabled = row?.isEnabled ?? true
  grantErrors.clear()
  grantModalOpen.value = true
}

/** 保存服务授权与配额策略 */
async function onGrantSubmit(): Promise<void> {
  if (!selectedApp.value || !grantErrors.check())
    return
  grantSubmitting.value = true
  try {
    await runWithToast('save', () => mgClients.upsertGrant({
      appId: selectedApp.value!.id,
      serviceBindingId: grantForm.serviceBindingId.trim(),
      rpmLimit: Math.max(1, grantForm.rpmLimit ?? 60),
      dailyQuota: Math.max(0, grantForm.dailyQuota ?? 0),
      monthlyQuota: Math.max(0, grantForm.monthlyQuota ?? 0),
      quotaTimeZone: grantForm.quotaTimeZone.trim() || 'UTC',
      billOnFailure: grantForm.billOnFailure,
      allowedTenantsJson: grantForm.allowedTenantsJson.trim(),
      isEnabled: grantForm.isEnabled,
    }), () => {
      grantModalOpen.value = false
      if (selectedApp.value)
        void selectApp(selectedApp.value)
    })
  }
  finally {
    grantSubmitting.value = false
  }
}

const clientColumns = computed<XDataTableColumn<ClientRow>[]>(() => [
  {
    key: 'clientCode',
    title: t('maguire.clients.client_code'),
    minWidth: 130,
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn',
      onClick: () => selectClient(row),
    }, row.clientCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'billingPlan',
    title: t('maguire.clients.billing_plan'),
    width: 110,
    render: row => renderTag(row.billingPlan, 'info'),
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    width: 90,
    render: row => renderTag(row.isActive
      ? t('maguire.common.enabled')
      : t('maguire.common.disabled'), row.isActive ? 'success' : 'neutral'),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 140,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, [
      h(XhButton, {
        size: 'sm',
        variant: 'subtle',
        onClick: () => selectClient(row),
      }, () => t('maguire.common.select')),
      ...(canManage.value
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'ghost',
              onClick: () => openClientModal(row),
            }, () => t('maguire.common.edit')),
          ]
        : []),
    ]),
  },
])

const appColumns = computed<XDataTableColumn<AppRow>[]>(() => [
  {
    key: 'appCode',
    title: t('maguire.clients.app_code'),
    minWidth: 130,
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn',
      onClick: () => selectApp(row),
    }, row.appCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 110,
  },
  {
    key: 'targetTenantId',
    title: t('maguire.clients.target_tenant'),
    width: 110,
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    width: 90,
    render: row => renderTag(row.isActive
      ? t('maguire.common.enabled')
      : t('maguire.common.disabled'), row.isActive ? 'success' : 'neutral'),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 150,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, [
      h(XhButton, {
        size: 'sm',
        variant: 'subtle',
        onClick: () => selectApp(row),
      }, () => t('maguire.common.select')),
      ...(canManage.value
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'ghost',
              onClick: () => openAppModal(row),
            }, () => t('maguire.common.edit')),
          ]
        : []),
    ]),
  },
])

const keyColumns = computed<XDataTableColumn<KeyRow>[]>(() => [
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'keyPrefix',
    title: t('maguire.clients.key_prefix'),
    width: 130,
    render: row => h('span', { class: 'mg-mono' }, `${row.keyPrefix}***`),
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    width: 100,
    render: row => renderTag(
      row.revokedAtUtc
        ? t('maguire.clients.key_state_revoked')
        : (row.isActive
            ? t('maguire.common.enabled')
            : t('maguire.common.disabled')),
      row.revokedAtUtc
        ? 'danger'
        : (row.isActive ? 'success' : 'neutral'),
    ),
  },
  {
    key: 'expiresAtUtc',
    title: t('maguire.clients.expires_at'),
    width: 156,
    render: row => formatDate(row.expiresAtUtc),
  },
  {
    key: 'lastUsedAtUtc',
    title: t('maguire.clients.last_used'),
    width: 156,
    render: row => formatDate(row.lastUsedAtUtc),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 170,
    fixed: 'right',
    render: row => canManage.value && !row.revokedAtUtc
      ? h('div', { class: 'mg-row-actions' }, [
          h(XhButton, {
            size: 'sm',
            variant: 'outline',
            onClick: () => rotateKey(row),
          }, () => t('maguire.clients.rotate_key')),
          h(XhButton, {
            size: 'sm',
            variant: 'outline',
            tone: 'danger',
            onClick: () => revokeKey(row),
          }, () => t('maguire.clients.revoke_key')),
        ])
      : '-',
  },
])

const grantColumns = computed<XDataTableColumn<GrantRow>[]>(() => [
  {
    key: 'serviceBindingId',
    title: t('maguire.services.endpoint_code'),
    minWidth: 180,
    ellipsis: true,
    render: row => serviceLabel(row.serviceBindingId),
  },
  {
    key: 'rpmLimit',
    title: 'RPM',
    width: 84,
    align: 'right',
  },
  {
    key: 'dailyQuota',
    title: t('maguire.clients.daily_quota'),
    width: 110,
    align: 'right',
  },
  {
    key: 'monthlyQuota',
    title: t('maguire.clients.monthly_quota'),
    width: 120,
    align: 'right',
  },
  {
    key: 'quotaTimeZone',
    title: t('maguire.plans.timezone'),
    width: 100,
  },
  {
    key: 'billOnFailure',
    title: t('maguire.clients.bill_on_failure'),
    width: 110,
    render: row => renderTag(row.billOnFailure
      ? t('maguire.common.yes')
      : t('maguire.common.no'), row.billOnFailure ? 'warning' : 'neutral'),
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 90,
    render: row => renderTag(row.isEnabled
      ? t('maguire.common.enabled')
      : t('maguire.common.disabled'), row.isEnabled ? 'success' : 'neutral'),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 96,
    fixed: 'right',
    render: row => canManage.value
      ? h(XhButton, {
          size: 'sm',
          variant: 'ghost',
          onClick: () => openGrantModal(row),
        }, () => t('maguire.common.edit'))
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  // 切换运行域时清空下级选择并作废在途子请求，防止跨运行域串号
  clientGuard.invalidate()
  appGuard.invalidate()
  apps.value = []
  selectedApp.value = null
  keys.value = []
  grants.value = []
  void fetchClients()
})

watch(() => ctx.refreshTick, () => {
  void fetchClients()
})

onMounted(() => {
  void fetchClients()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.clients.title')"
        :show-range="false"
        :show-tenant="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton v-if="canManage" size="sm" variant="solid" @click="openClientModal()">
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.clients.create_client_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <div class="mg-grid-2">
        <!-- Tier 1: 商户 -->
        <MaguirePageCard
          icon="lucide:building-2"
          :title="t('maguire.clients.tier_clients')"
          :loading="loading"
        >
          <template #extra>
            <XInput
              v-model:value="keyword"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.clients.search_placeholder')"
              @enter="fetchClients"
            />
          </template>
          <XDataTable
            :columns="clientColumns"
            :data="clients"
            row-key="id"
            size="sm"
            :loading="loading"
            :pagination="{
              page: clientPage,
              pageSize: clientPageSize,
              itemCount: clientTotal,
              compact: true,
              onUpdatePage: (next) => { clientPage = next; void fetchClients() },
            }"
          />
        </MaguirePageCard>

        <!-- Tier 2: 应用 -->
        <MaguirePageCard
          icon="lucide:app-window"
          :title="t('maguire.clients.tier_apps')"
          :subtitle="selectedClient ? `${selectedClient.name} (${selectedClient.clientCode})` : t('maguire.clients.select_client_hint')"
        >
          <template #extra>
            <XhButton v-if="canManage && selectedClient" size="sm" variant="subtle" @click="openAppModal()">
              <XhButtonPrefix>
                <Icon icon="lucide:plus" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.clients.create_app_btn') }}</XhButtonLabel>
            </XhButton>
          </template>
          <XDataTable
            :columns="appColumns"
            :data="apps"
            row-key="id"
            size="sm"
          />
        </MaguirePageCard>
      </div>

      <!-- Tier 3 & Tier 4: API Key 生命周期与配额授权矩阵 -->
      <MaguirePageCard
        icon="lucide:key-round"
        :title="t('maguire.clients.tier_keys_grants')"
        :subtitle="selectedApp ? `${selectedApp.name} (${selectedApp.appCode}) · ${selectedApp.runtimeCode} / ${selectedApp.targetTenantId}` : t('maguire.clients.select_app_hint')"
      >
        <template #extra>
          <div v-if="canManage && selectedApp" class="mg-toolbar">
            <XhButton size="sm" variant="solid" @click="openKeyModal">
              <XhButtonPrefix>
                <Icon icon="lucide:key-round" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.clients.issue_key_btn') }}</XhButtonLabel>
            </XhButton>
            <XhButton size="sm" variant="outline" @click="openGrantModal()">
              <XhButtonPrefix>
                <Icon icon="lucide:shield-plus" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.clients.upsert_grant_btn') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XhTabsRoot v-model:value="appTab" variant="line">
          <XhTabsList>
            <XhTabsTrigger value="keys">
              {{ t('maguire.clients.tab_keys') }} ({{ keys.length }})
            </XhTabsTrigger>
            <XhTabsTrigger value="grants">
              {{ t('maguire.clients.tab_grants') }} ({{ grants.length }})
            </XhTabsTrigger>
            <XhTabsIndicator />
          </XhTabsList>

          <XhTabsContent value="keys" class="mg-tab-body">
            <XDataTable :columns="keyColumns" :data="keys" row-key="id" size="sm" />
          </XhTabsContent>

          <XhTabsContent value="grants" class="mg-tab-body">
            <XDataTable :columns="grantColumns" :data="grants" row-key="id" size="sm" />
          </XhTabsContent>
        </XhTabsRoot>
      </MaguirePageCard>
    </div>

    <!-- 商户弹窗 -->
    <XEditModal
      v-model:show="clientModalOpen"
      :title="editingClientId ? t('maguire.clients.edit_client_title') : t('maguire.clients.create_client_title')"
      :loading="clientSubmitting"
      :form-id="clientFormId"
      :width="600"
    >
      <XhFormRoot :id="clientFormId" class="xh-edit-form-grid" novalidate @submit="onClientSubmit">
        <XhFieldRoot :invalid="clientErrors.invalid('clientCode')" :required="!editingClientId" @focusout="clientErrors.reveal('clientCode')">
          <XFieldLabel>{{ t('maguire.clients.client_code') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="clientForm.clientCode" :disabled="Boolean(editingClientId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ clientErrors.error('clientCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="clientErrors.invalid('name')" required @focusout="clientErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="clientForm.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ clientErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.clients.contact_email') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="clientForm.contactEmail" type="email" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.clients.billing_plan') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="clientForm.billingPlan" :options="billingPlanOptions" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.common.notes') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="clientForm.notes" type="textarea" :rows="2" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="clientForm.isActive" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- 应用弹窗 -->
    <XEditModal
      v-model:show="appModalOpen"
      :title="editingAppId ? t('maguire.clients.edit_app_title') : t('maguire.clients.create_app_title')"
      :loading="appSubmitting"
      :form-id="appFormId"
      :width="620"
    >
      <XhFormRoot :id="appFormId" class="xh-edit-form-grid" novalidate @submit="onAppSubmit">
        <XhFieldRoot :invalid="appErrors.invalid('appCode')" :required="!editingAppId" @focusout="appErrors.reveal('appCode')">
          <XFieldLabel>{{ t('maguire.clients.app_code') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="appForm.appCode" :disabled="Boolean(editingAppId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ appErrors.error('appCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="appErrors.invalid('name')" required @focusout="appErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="appForm.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ appErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="appErrors.invalid('runtimeCode')" required @focusout="appErrors.reveal('runtimeCode')">
          <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="appForm.runtimeCode" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ appErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.clients.target_tenant') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="appForm.targetTenantId" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.clients.callback_webhook') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="appForm.callbackWebhookUrl" type="url" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="appForm.isActive" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- 签发 API Key 弹窗 -->
    <XEditModal
      v-model:show="keyModalOpen"
      :title="t('maguire.clients.issue_key_title')"
      :loading="keySubmitting"
      :form-id="keyFormId"
      :width="520"
    >
      <XhFormRoot :id="keyFormId" class="xh-edit-form-grid" novalidate @submit="onKeySubmit">
        <XhFieldRoot class="xh-span-2" :invalid="keyErrors.invalid('name')" required @focusout="keyErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="keyForm.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ keyErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.clients.expires_in_days') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="keyForm.expiresInDays" :min="1" :max="3650" :precision="0" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- 一次性明文 API Key 揭示模态框 -->
    <XhDialogRoot
      :open="revealOpen"
      :close-on-escape="false"
      :close-on-interact-outside="false"
      @update:open="(open: boolean) => { if (!open) closeReveal() }"
    >
      <XhDialogContent class="mg-reveal-dialog">
        <XhDialogHeader>
          <XhDialogTitle>{{ t('maguire.clients.reveal_title') }}</XhDialogTitle>
        </XhDialogHeader>
        <XhDialogBody class="mg-reveal-body">
          <XhAlertRoot tone="warning" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:shield-alert" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.clients.reveal_warning') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <XhTagRoot variant="outline" size="sm" tone="neutral">
            <XhTagLabel>{{ revealKeyName }}</XhTagLabel>
          </XhTagRoot>

          <div class="mg-reveal-key">
            <code class="mg-mono">{{ revealKeyPlaintext }}</code>
            <XhButton size="sm" variant="outline" @click="copyPlaintextKey">
              <XhButtonPrefix>
                <Icon icon="lucide:copy" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
            </XhButton>
          </div>

          <XhCheckbox v-model:checked="revealAcknowledged" class="mg-ack-row">
            {{ t('maguire.clients.reveal_ack_checkbox') }}
          </XhCheckbox>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton size="sm" variant="solid" :disabled="!revealAcknowledged" @click="closeReveal">
            <XhButtonLabel>{{ t('maguire.clients.reveal_done_btn') }}</XhButtonLabel>
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>

    <!-- Upsert Grant 配额授权弹窗 -->
    <XEditModal
      v-model:show="grantModalOpen"
      :title="t('maguire.clients.upsert_grant_title')"
      :loading="grantSubmitting"
      :form-id="grantFormId"
      :width="640"
    >
      <XhFormRoot :id="grantFormId" class="xh-edit-form-grid" novalidate @submit="onGrantSubmit">
        <XhFieldRoot class="xh-span-2" :invalid="grantErrors.invalid('serviceBindingId')" required @focusout="grantErrors.reveal('serviceBindingId')">
          <XFieldLabel>{{ t('maguire.services.endpoint_code') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="grantForm.serviceBindingId" :options="serviceOptions" />
          </XhFieldControl>
          <XhFieldErrorText>{{ grantErrors.error('serviceBindingId') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>RPM</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="grantForm.rpmLimit" :min="1" :precision="0" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.clients.daily_quota') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="grantForm.dailyQuota" :min="0" :precision="0" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.clients.monthly_quota') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="grantForm.monthlyQuota" :min="0" :precision="0" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.plans.timezone') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="grantForm.quotaTimeZone" clearable />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="grantErrors.invalid('allowedTenantsJson')" required @focusout="grantErrors.reveal('allowedTenantsJson')">
          <XFieldLabel>{{ t('maguire.clients.allowed_tenants_json') }}</XFieldLabel>
          <XhFieldControl>
            <XJsonInput v-model:value="grantForm.allowedTenantsJson" />
          </XhFieldControl>
          <XhFieldErrorText>{{ grantErrors.error('allowedTenantsJson') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.clients.bill_on_failure') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="grantForm.billOnFailure" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="grantForm.isEnabled" />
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

.mg-grid-2 {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-4);
}

@media (max-width: 64rem) {
  .mg-grid-2 {
    grid-template-columns: minmax(0, 1fr);
  }
}

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 12rem;
}

.mg-tab-body {
  padding-block-start: var(--xh-space-3);
}

.mg-reveal-dialog {
  max-inline-size: 36rem;
}

.mg-reveal-body {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
}

.mg-reveal-key {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-strong);
  border-radius: var(--xh-shape-inset);
  word-break: break-all;
}

.mg-ack-row {
  display: inline-flex;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-default);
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
