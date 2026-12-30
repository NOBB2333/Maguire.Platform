<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource, XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import type { SelectOption } from '~/types'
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
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, SchemaPage, XDataTable, XEditModal, XFieldLabel, XInput, XJsonInput, XNumberInput, XSelect } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgClients, mgServices, toPageRequest, toSchemaPageResult } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, copyToClipboard, errorText, formatDate, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import { buildOpenGatewayCurl, createRequestGuard } from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

defineOptions({ name: 'MaguireClientsView' })

type ClientRow = ResponseOf<'mg-clients.list'>['items'][number]
type AppRow = ResponseOf<'mg-clients.apps'>['items'][number]
type KeyRow = ResponseOf<'mg-clients.keys'>['items'][number]
type GrantRow = ResponseOf<'mg-clients.grants'>['items'][number]
type ServiceRow = ResponseOf<'mg-services.list'>['items'][number]

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const clientGuard = createRequestGuard()
const appGuard = createRequestGuard()

const schemaPageRef = ref<SchemaPageInstance | null>(null)
const loading = ref(false)
const canManage = computed(() => auth.can('maguire.mg-clients.manage'))
const canReadServices = computed(() => auth.can('maguire.mg-services.read'))

/** 行类型在 SchemaPage 边界放宽成 object，这里按本页行类型取用 */
const asRow = (row: object) => row as ClientRow

/** 重新拉取商户列表 */
function reload(): void {
  void schemaPageRef.value?.reload()
}

// ── 单商户宽幅工作台抽屉状态 ────────────────────────────────────
const drawerOpen = ref(false)
const drawerTab = ref<'keys' | 'grants' | 'quickstart'>('keys')
const selectedClient = ref<ClientRow | null>(null)
const apps = ref<AppRow[]>([])
const selectedApp = ref<AppRow | null>(null)
const keys = ref<KeyRow[]>([])
const grants = ref<GrantRow[]>([])
const serviceCatalog = ref<ServiceRow[]>([])

const billingPlanOptions: SelectOption[] = [
  { label: 'Free', value: 'Free' },
  { label: 'Standard', value: 'Standard' },
  { label: 'Enterprise', value: 'Enterprise' },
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

/** 拉取服务目录用于授权下拉和快速接入示例 */
async function loadServiceCatalog(): Promise<void> {
  if (!canReadServices.value) {
    serviceCatalog.value = []
    return
  }
  try {
    const resp = await mgServices.list({
      page: { index: 1, size: 100 },
      filters: [],
      sorts: [],
      keyword: null,
    })
    serviceCatalog.value = resp.items
  }
  catch {
    serviceCatalog.value = []
  }
}

/** SchemaPage 资源适配器：把筛选条件映射到 mg-clients.list */
const resource: SchemaResource<ClientRow> = {
  page: async (params: SchemaQueryParams) => {
    loading.value = true
    try {
      const req = toPageRequest(params, {
        filters: {
          clientCode: 'eq',
          billingPlan: 'eq',
          isActive: 'eq',
        },
      })
      req.sorts = []
      const [clientResp] = await Promise.all([
        mgClients.list(req),
        loadServiceCatalog(),
      ])
      if (selectedClient.value && drawerOpen.value) {
        const updated = clientResp.items.find(c => c.id === selectedClient.value?.id)
        if (updated)
          selectedClient.value = updated
      }
      return toSchemaPageResult(clientResp, params)
    }
    finally {
      loading.value = false
    }
  },
}

const fields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.clients.search_placeholder'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.clients.search_placeholder'),
    order: 0,
  },
  {
    key: 'clientCode',
    title: t('maguire.clients.client_code'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    exportable: true,
    order: 1,
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn',
      onClick: () => openClientDrawer(asRow(row)),
    }, asRow(row).clientCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    dataType: 'string',
    minWidth: 180,
    ellipsis: true,
    exportable: true,
    order: 2,
  },
  {
    key: 'contactEmail',
    title: t('maguire.clients.contact_email'),
    dataType: 'email',
    minWidth: 180,
    ellipsis: true,
    exportable: true,
    order: 3,
    render: row => asRow(row).contactEmail || '-',
  },
  {
    key: 'billingPlan',
    title: t('maguire.clients.billing_plan'),
    dataType: 'enum',
    searchable: true,
    options: billingPlanOptions,
    searchPlaceholder: t('maguire.clients.billing_plan'),
    width: 120,
    exportable: true,
    order: 4,
    render: row => renderTag(asRow(row).billingPlan, 'info'),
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
      asRow(row).isActive
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asRow(row).isActive
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'createdAt',
    title: t('maguire.common.created_at'),
    dataType: 'datetime',
    minWidth: 160,
    exportable: true,
    order: 6,
  },
])

const schema = computed<PageSchema>(() => ({
  pageCode: 'maguire.clients',
  pageName: t('maguire.clients.title'),
  exportPermission: 'maguire.mg-clients.read',
  rowKey: 'id',
  fields: fields.value,
  resource: resource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.clients.create_client_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      permission: 'maguire.mg-clients.manage',
    },
    {
      key: 'manage',
      title: t('maguire.clients.manage_apps_keys'),
      scope: 'row',
      icon: 'lucide:key-round',
      permission: 'maguire.mg-clients.read',
    },
    {
      key: 'edit',
      title: t('maguire.common.edit'),
      scope: 'row',
      icon: 'lucide:pencil',
      permission: 'maguire.mg-clients.manage',
    },
  ],
}))

/** 分发页面与行操作 */
function onAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRow(payload.row)
    : undefined
  switch (payload.key) {
    case 'create':
      openClientModal()
      break
    case 'manage':
      if (row)
        void openClientDrawer(row)
      break
    case 'edit':
      if (row)
        openClientModal(row)
      break
  }
}

// ── 商户 CRUD ───────────────────────────────────────────────────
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

// ── 应用 CRUD ───────────────────────────────────────────────────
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

// ── API Key 签发与一次性明文揭示 ────────────────────────────────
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

// ── Grant 配额授权 ──────────────────────────────────────────────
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

const serviceOptions = computed(() => serviceCatalog.value.map(svc => ({
  label: `${svc.endpointCode} (${svc.version}) · ${svc.displayName}`,
  value: svc.id,
})))

/** 按绑定 ID 显示可读端点编码与版本 */
function serviceLabel(bindingId: string): string {
  const found = serviceCatalog.value.find(item => item.id === bindingId)
  return found
    ? `${found.endpointCode} (${found.version})`
    : bindingId
}

/** 自动生成当前应用已授权端点的快速接入 cURL 示例 */
const quickstartSnippets = computed(() => {
  const activeKeyPrefix = keys.value.find(k => !k.revokedAtUtc && k.isActive)?.keyPrefix
  const keyHint = activeKeyPrefix
    ? `<API_KEY_${activeKeyPrefix}...>`
    : '<YOUR_API_KEY>'
  return grants.value
    .filter(g => g.isEnabled)
    .map((grant) => {
      const svc = serviceCatalog.value.find(item => item.id === grant.serviceBindingId)
      const endpointCode = svc?.endpointCode ?? grant.serviceBindingId
      const mode = svc?.mode ?? 'RealtimeInvoke'
      const sample = svc?.inputTemplateJson || '{}'
      return {
        id: grant.id,
        title: svc
          ? `${svc.displayName} (${svc.endpointCode})`
          : endpointCode,
        mode,
        curl: buildOpenGatewayCurl(endpointCode, mode, sample, keyHint),
      }
    })
})

/** 打开宽幅商户详情抽屉并加载应用、密钥与配额授权 */
async function openClientDrawer(client: ClientRow): Promise<void> {
  const seq = clientGuard.next()
  appGuard.invalidate()
  selectedClient.value = client
  drawerTab.value = 'keys'
  drawerOpen.value = true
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

/** 切换当前选中的应用并拉取密钥与配额授权 */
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

/** 打开新建或编辑商户弹窗 */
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

/** 提交商户创建或更新 */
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
      reload()
    })
  }
  finally {
    clientSubmitting.value = false
  }
}

/** 打开新建或编辑应用弹窗 */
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

/** 提交应用创建或更新 */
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
        void openClientDrawer(selectedClient.value)
    })
  }
  finally {
    appSubmitting.value = false
  }
}

/** 打开签发 API Key 弹窗 */
function openKeyModal(): void {
  if (!selectedApp.value)
    return
  keyForm.name = ''
  keyForm.expiresInDays = 90
  keyErrors.clear()
  keyModalOpen.value = true
}

/** 打开一次性明文 API Key 揭示模态框 */
function showPlaintextReveal(name: string, plaintext: string): void {
  revealKeyName.value = name
  revealKeyPlaintext.value = plaintext
  revealAcknowledged.value = false
  revealOpen.value = true
}

/** 提交签发新 API Key */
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

/** 轮换 API Key 并弹出新明文 */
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

/** 吊销 API Key */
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

/** 复制文本到剪贴板并提示结果 */
async function copyText(val: string): Promise<void> {
  const ok = await copyToClipboard(val)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 关闭一次性明文密钥弹窗并清空内存明文 */
function closeReveal(): void {
  if (!revealAcknowledged.value)
    return
  revealOpen.value = false
  revealKeyPlaintext.value = ''
}

/** 打开配额授权编辑弹窗 */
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

/** 提交配额授权 Upsert */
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
    width: 140,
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
    minWidth: 200,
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
    width: 100,
    render: row => renderTag(
      row.billOnFailure
        ? t('maguire.common.yes')
        : t('maguire.common.no'),
      row.billOnFailure ? 'warning' : 'neutral',
    ),
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 96,
    render: row => renderTag(
      row.isEnabled
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      row.isEnabled ? 'success' : 'neutral',
    ),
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
  clientGuard.invalidate()
  appGuard.invalidate()
  drawerOpen.value = false
  apps.value = []
  selectedApp.value = null
  keys.value = []
  grants.value = []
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
      :title="t('maguire.clients.title')"
      :show-range="false"
      :show-tenant="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <SchemaPage ref="schemaPageRef" :schema="schema" @action="onAction">
        <!-- 宽幅商户工作台抽屉：应用选择 + Keys + Grants + 快速接入示例 -->
        <XhDrawerRoot v-model:open="drawerOpen" placement="right">
          <XhDrawerContent class="mg-drawer-wide">
            <XhDrawerHeader>
              <XhDrawerTitle>
                {{ selectedClient?.name }} ({{ selectedClient?.clientCode }})
              </XhDrawerTitle>
            </XhDrawerHeader>
            <XhDrawerCloseTrigger />
            <XhDrawerBody class="mg-drawer-body">
              <div v-if="selectedClient" class="mg-drawer-stack">
                <div class="mg-app-strip">
                  <div class="mg-app-pills">
                    <button
                      v-for="app in apps"
                      :key="app.id"
                      type="button"
                      class="mg-app-pill"
                      :class="{ 'is-active': selectedApp?.id === app.id }"
                      @click="selectApp(app)"
                    >
                      <span class="mg-app-pill__name">{{ app.name }}</span>
                      <span class="mg-app-pill__meta mg-mono">{{ app.appCode }} · {{ app.runtimeCode }} / {{ app.targetTenantId }}</span>
                    </button>
                    <span v-if="!apps.length" class="mg-empty-inline">{{ t('maguire.clients.no_apps_hint') }}</span>
                  </div>
                  <div v-if="canManage" class="mg-toolbar">
                    <XhButton v-if="selectedApp" size="sm" variant="ghost" @click="openAppModal(selectedApp)">
                      <XhButtonLabel>{{ t('maguire.clients.edit_app_btn') }}</XhButtonLabel>
                    </XhButton>
                    <XhButton size="sm" variant="outline" @click="openAppModal()">
                      <XhButtonPrefix>
                        <Icon icon="lucide:plus" width="14" height="14" />
                      </XhButtonPrefix>
                      <XhButtonLabel>{{ t('maguire.clients.create_app_btn') }}</XhButtonLabel>
                    </XhButton>
                  </div>
                </div>

                <XhTabsRoot v-model:value="drawerTab" variant="line">
                  <XhTabsList>
                    <XhTabsTrigger value="keys">
                      {{ t('maguire.clients.tab_apps_keys') }} ({{ keys.length }})
                    </XhTabsTrigger>
                    <XhTabsTrigger value="grants">
                      {{ t('maguire.clients.tab_grants') }} ({{ grants.length }})
                    </XhTabsTrigger>
                    <XhTabsTrigger value="quickstart">
                      {{ t('maguire.clients.tab_quickstart') }}
                    </XhTabsTrigger>
                    <XhTabsIndicator />
                  </XhTabsList>

                  <XhTabsContent value="keys" class="mg-tab-body">
                    <div v-if="canManage && selectedApp" class="mg-toolbar">
                      <XhButton size="sm" variant="solid" @click="openKeyModal">
                        <XhButtonPrefix>
                          <Icon icon="lucide:key-round" width="14" height="14" />
                        </XhButtonPrefix>
                        <XhButtonLabel>{{ t('maguire.clients.issue_key_btn') }}</XhButtonLabel>
                      </XhButton>
                    </div>
                    <XDataTable :columns="keyColumns" :data="keys" row-key="id" />
                  </XhTabsContent>

                  <XhTabsContent value="grants" class="mg-tab-body">
                    <div v-if="canManage && selectedApp" class="mg-toolbar">
                      <XhButton size="sm" variant="solid" @click="openGrantModal()">
                        <XhButtonPrefix>
                          <Icon icon="lucide:shield-plus" width="14" height="14" />
                        </XhButtonPrefix>
                        <XhButtonLabel>{{ t('maguire.clients.upsert_grant_btn') }}</XhButtonLabel>
                      </XhButton>
                    </div>
                    <XDataTable :columns="grantColumns" :data="grants" row-key="id" />
                  </XhTabsContent>

                  <XhTabsContent value="quickstart" class="mg-tab-body">
                    <div v-if="!quickstartSnippets.length" class="mg-empty-hint">
                      {{ t('maguire.clients.quickstart_empty') }}
                    </div>
                    <div v-for="snippet in quickstartSnippets" :key="snippet.id" class="mg-snippet-card">
                      <div class="mg-snippet-head">
                        <div class="mg-cell-inline">
                          <strong>{{ snippet.title }}</strong>
                          <XhTagRoot variant="subtle" size="sm" tone="info">
                            <XhTagLabel>{{ snippet.mode }}</XhTagLabel>
                          </XhTagRoot>
                        </div>
                        <XhButton size="sm" variant="outline" @click="copyText(snippet.curl)">
                          <XhButtonPrefix>
                            <Icon icon="lucide:copy" width="14" height="14" />
                          </XhButtonPrefix>
                          <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
                        </XhButton>
                      </div>
                      <pre class="mg-code-pre">{{ snippet.curl }}</pre>
                    </div>
                  </XhTabsContent>
                </XhTabsRoot>
              </div>
            </XhDrawerBody>
          </XhDrawerContent>
        </XhDrawerRoot>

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
            <XhDialogBody class="mg-drawer-stack">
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
                <XhButton size="sm" variant="outline" @click="copyText(revealKeyPlaintext)">
                  <XhButtonPrefix>
                    <Icon icon="lucide:copy" width="14" height="14" />
                  </XhButtonPrefix>
                  <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
                </XhButton>
              </div>

              <XhCheckbox v-model:checked="revealAcknowledged">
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
      </SchemaPage>
    </div>
  </div>
</template>

<style scoped>
.mg-app-strip {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-app-pills {
  display: flex;
  flex: 1 1 16rem;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-app-pill {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
  max-inline-size: 100%;
  padding: var(--xh-space-2) var(--xh-space-3);
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  overflow-wrap: anywhere;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition: border-color var(--xh-motion-duration-micro);
}

.mg-app-pill.is-active {
  border-color: var(--xh-fg-brand);
}

.mg-app-pill__name {
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
}

.mg-app-pill__meta {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-empty-inline {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-snippet-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-snippet-head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
}

.mg-reveal-dialog {
  max-inline-size: 36rem;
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
</style>
