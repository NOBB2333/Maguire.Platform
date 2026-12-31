<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { TemplatePresetId } from '../../components/NotificationTemplateEditor.vue'
import type { XDataTableColumn, XDataTablePagination } from '~/components'
import type { ResponseOf } from '~/contracts'
import type { SelectOption } from '~/types'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhCheckbox,
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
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
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XNumberInput, XSegmented, XSelect } from '~/components'
import { runWithToast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgAlerts } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import NotificationTemplateEditor, { getTemplatePresetContent } from '../../components/NotificationTemplateEditor.vue'
import {
  pickNumber,
  pickString,
  safeParseJson,
  severityTone,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

defineOptions({ name: 'MaguireAlertsView' })

type RuleRow = ResponseOf<'mg-alerts.rules'>['items'][number]
type IncidentRow = ResponseOf<'mg-alerts.incidents'>['items'][number]
type ChannelRow = ResponseOf<'mg-alerts.channels'>['items'][number]
type ChannelTestResult = ResponseOf<'mg-alerts.test-channel'>
type AnomalyRuleKind = (typeof ANOMALY_RULE_KINDS)[number]
type ChannelKind = 'in_app' | 'email' | 'webhook'
type MainTab = 'alerts' | 'notifications' | 'channels'
type AlertSubTab = 'incidents' | 'rules'
type IntervalPreset = '30' | '60' | '360' | '1440' | 'custom'
type DeleteTarget = { kind: 'rule', row: RuleRow, isNotif: boolean } | { kind: 'channel', row: ChannelRow }

interface DispatchStatusBadge {
  label: string
  tone: 'success' | 'warning' | 'danger' | 'neutral'
}

interface IncidentDispatchMeta {
  email: DispatchStatusBadge & { queuedCount: number }
  webhook: DispatchStatusBadge | null
  summaryText: string
}

const PERIODIC_STATUS_REPORT_KIND = 'periodic_status_report'
const STATUS_REPORT_TARGET_PREFIX = 'status_report:'
const FETCH_PAGE_SIZE = 100
const MAX_RULE_PAGES = 10
const MAX_INCIDENT_PAGES = 5
const MAX_CHANNEL_PAGES = 10

/** 含 @ 的示例占位符放在脚本常量中，避免 i18n 文案出现字面量 @ 触发 vue-i18n linked format 异常 */
const EMAIL_PLACEHOLDER = 'ops@example.com, sre@example.com'
const WEBHOOK_PLACEHOLDER = 'https://open.feishu.cn/open-apis/bot/v2/hook/...'
const PLACEHOLDER_KEY_MARKER = 'YOUR_'

type WebhookPlatformId = 'feishu' | 'dingtalk' | 'wecom' | 'pushplus'

interface WebhookPlatformPreset {
  id: WebhookPlatformId
  labelKey: string
  icon: string
  suggestedName: string
  target: string
  templateId: TemplatePresetId
  isPushPlus?: boolean
}

interface DefaultChannelPreset {
  id: 'in_app' | WebhookPlatformId
  name: string
  channelKind: ChannelKind
  target: string | null
  templateId: TemplatePresetId | null
  description: string
  isEnabled: boolean
  matchTargetFragment?: string
  aliases?: readonly string[]
}

/** 4 大主流 Webhook 平台一键填充预设（模板直接复用 NotificationTemplateEditor 导出的常量） */
const WEBHOOK_PLATFORM_PRESETS: readonly WebhookPlatformPreset[] = [
  {
    id: 'feishu',
    labelKey: 'maguire.alerts.platform_preset_feishu',
    icon: 'lucide:layout-template',
    suggestedName: '飞书机器人（Webhook）',
    target: 'https://open.feishu.cn/open-apis/bot/v2/hook/YOUR_FEISHU_KEY',
    templateId: 'feishu_card',
  },
  {
    id: 'dingtalk',
    labelKey: 'maguire.alerts.platform_preset_dingtalk',
    icon: 'lucide:message-square-text',
    suggestedName: '钉钉机器人（Webhook）',
    target: 'https://oapi.dingtalk.com/robot/send?access_token=YOUR_DINGTALK_TOKEN',
    templateId: 'dingtalk_markdown',
  },
  {
    id: 'wecom',
    labelKey: 'maguire.alerts.platform_preset_wecom',
    icon: 'lucide:messages-square',
    suggestedName: '企业微信群机器人（Webhook）',
    target: 'https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=YOUR_WECOM_KEY',
    templateId: 'wecom_markdown',
  },
  {
    id: 'pushplus',
    labelKey: 'maguire.alerts.platform_preset_pushplus',
    icon: 'lucide:message-circle',
    suggestedName: 'PushPlus 推送加（微信）',
    target: 'https://www.pushplus.plus/send',
    templateId: 'pushplus_markdown',
    isPushPlus: true,
  },
]

/** 「补全默认预设通道」涵盖的 5 个核心内置通道（除站内通知外默认停用，避免假 URL 报错） */
const DEFAULT_CHANNEL_PRESETS: readonly DefaultChannelPreset[] = [
  {
    id: 'in_app',
    name: '站内通知（默认）',
    channelKind: 'in_app',
    target: null,
    templateId: null,
    description: '默认站内表格与详情记录，始终可用',
    isEnabled: true,
  },
  {
    id: 'feishu',
    name: '飞书机器人（Webhook）',
    channelKind: 'webhook',
    target: 'https://open.feishu.cn/open-apis/bot/v2/hook/YOUR_FEISHU_KEY',
    templateId: 'feishu_card',
    description: '填入飞书自定义机器人 Key 并启用后即可推送卡片',
    isEnabled: false,
    matchTargetFragment: 'open.feishu.cn/open-apis/bot/v2/hook',
  },
  {
    id: 'dingtalk',
    name: '钉钉机器人（Webhook）',
    channelKind: 'webhook',
    target: 'https://oapi.dingtalk.com/robot/send?access_token=YOUR_DINGTALK_TOKEN',
    templateId: 'dingtalk_markdown',
    description: '填入钉钉自定义机器人 Token 并启用后即可推送 Markdown',
    isEnabled: false,
    matchTargetFragment: 'oapi.dingtalk.com/robot/send',
  },
  {
    id: 'wecom',
    name: '企业微信群机器人（Webhook）',
    channelKind: 'webhook',
    target: 'https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=YOUR_WECOM_KEY',
    templateId: 'wecom_markdown',
    description: '填入企业微信群机器人 Key 并启用后即可推送群消息',
    isEnabled: false,
    matchTargetFragment: 'qyapi.weixin.qq.com/cgi-bin/webhook/send',
  },
  {
    id: 'pushplus',
    name: 'PushPlus 推送加（微信公众号）',
    channelKind: 'webhook',
    target: 'https://www.pushplus.plus/send',
    templateId: 'pushplus_markdown',
    description: '替换默认模板中的 YOUR_PUSHPLUS_TOKEN 并启用后即可推送微信',
    isEnabled: false,
    matchTargetFragment: 'pushplus.plus/send',
    aliases: ['PushPlus 推送加（微信）'],
  },
]

/** 预设建议名称集合，用于在用户未改名时允许一键切换平台预设同步更新名称 */
const PRESET_SUGGESTED_NAMES = new Set<string>([
  ...WEBHOOK_PLATFORM_PRESETS.map(item => item.suggestedName),
  ...DEFAULT_CHANNEL_PRESETS.map(item => item.name),
])

/** 仅包含真正代表运行异常的 5 类告警规则，排除定时状态汇报 */
const ANOMALY_RULE_KINDS = [
  'runtime_unreachable',
  'failure_rate',
  'queue_wait',
  'worker_offline',
  'quota_exhaustion',
] as const

const ANOMALY_META: Record<AnomalyRuleKind, { icon: string, defaultWindow: number, defaultThreshold: number, usesWindow: boolean, usesThreshold: boolean }> = {
  runtime_unreachable: {
    icon: 'lucide:wifi-off',
    defaultWindow: 5,
    defaultThreshold: 1,
    usesWindow: false,
    usesThreshold: false,
  },
  failure_rate: {
    icon: 'lucide:activity',
    defaultWindow: 5,
    defaultThreshold: 10,
    usesWindow: true,
    usesThreshold: true,
  },
  queue_wait: {
    icon: 'lucide:clock-alert',
    defaultWindow: 5,
    defaultThreshold: 30000,
    usesWindow: true,
    usesThreshold: true,
  },
  worker_offline: {
    icon: 'lucide:server-off',
    defaultWindow: 5,
    defaultThreshold: 1,
    usesWindow: false,
    usesThreshold: true,
  },
  quota_exhaustion: {
    icon: 'lucide:gauge',
    defaultWindow: 5,
    defaultThreshold: 85,
    usesWindow: false,
    usesThreshold: true,
  },
}

const INTERVAL_PRESET_MINUTES: Record<Exclude<IntervalPreset, 'custom'>, number> = {
  30: 30,
  60: 60,
  360: 360,
  1440: 1440,
}

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const auth = useAuthStore()

const canManageAlerts = computed(() => auth.can('maguire.mg-alerts.manage'))

const activeTab = ref<MainTab>('alerts')
const alertSubTab = ref<AlertSubTab>('incidents')

const allRules = ref<RuleRow[]>([])
const allIncidents = ref<IncidentRow[]>([])
const allChannels = ref<ChannelRow[]>([])
const loadingRules = ref(false)
const loadingIncidents = ref(false)
const loadingChannels = ref(false)
const togglingRuleIds = ref<Set<string>>(new Set())
const togglingChannelIds = ref<Set<string>>(new Set())
const testingChannelIds = ref<Set<string>>(new Set())
const seedingDefaultChannels = ref(false)

const loading = computed(() => loadingRules.value || loadingIncidents.value || loadingChannels.value)

const channelById = computed(() => {
  const map = new Map<string, ChannelRow>()
  for (const ch of allChannels.value)
    map.set(ch.id, ch)
  return map
})

/** 判断一条规则是否为定时状态通知（而非异常告警规则） */
function isPeriodicStatusRule(row: Pick<RuleRow, 'ruleKind'>): boolean {
  return row.ruleKind.trim().toLowerCase() === PERIODIC_STATUS_REPORT_KIND
}

/** 判断一条记录是否为定时状态汇报推送日志（而非异常告警事件） */
function isPeriodicStatusIncident(row: Pick<IncidentRow, 'targetKey' | 'payloadJson'>): boolean {
  if (row.targetKey.trim().toLowerCase().startsWith(STATUS_REPORT_TARGET_PREFIX))
    return true
  const parsed = safeParseJson<Record<string, unknown> | null>(row.payloadJson, null)
  return pickString(parsed, ['ruleKind'], '').toLowerCase() === PERIODIC_STATUS_REPORT_KIND
}

/** 规范化通道类型为联合字面量 */
function normalizeChannelKind(kind: string): ChannelKind {
  const lower = kind.trim().toLowerCase()
  if (lower === 'email')
    return 'email'
  if (lower === 'webhook')
    return 'webhook'
  return 'in_app'
}

/** 获取通道类型的视觉色调 */
function channelKindTone(kind: string): 'neutral' | 'info' | 'success' {
  const normalized = normalizeChannelKind(kind)
  if (normalized === 'email')
    return 'info'
  if (normalized === 'webhook')
    return 'success'
  return 'neutral'
}

/** 获取通道类型的可读标签 */
function getChannelKindLabel(kind: string): string {
  const normalized = normalizeChannelKind(kind)
  if (normalized === 'email')
    return t('maguire.alerts.channel_kind_email')
  if (normalized === 'webhook')
    return t('maguire.alerts.channel_kind_webhook')
  return t('maguire.alerts.channel_kind_in_app')
}

/** 获取通道类型图标 */
function getChannelKindIcon(kind: string): string {
  const normalized = normalizeChannelKind(kind)
  if (normalized === 'email')
    return 'lucide:mail'
  if (normalized === 'webhook')
    return 'lucide:webhook'
  return 'lucide:bell'
}

/** 判断通道目标地址或默认模板中是否仍保留 `YOUR_` 占位符，提示用户填入真实 Key/Token */
function channelNeedsKey(row: Pick<ChannelRow, 'target' | 'defaultTemplate'>): boolean {
  return (row.target ?? '').includes(PLACEHOLDER_KEY_MARKER)
    || (row.defaultTemplate ?? '').includes(PLACEHOLDER_KEY_MARKER)
}

/** 判断当前已加载的通道列表中是否已存在某个默认预设（按名称、别名、类型或目标域匹配，避免重复创建） */
function hasDefaultPreset(preset: DefaultChannelPreset): boolean {
  return allChannels.value.some((row) => {
    if (preset.id === 'in_app')
      return normalizeChannelKind(row.channelKind) === 'in_app' || row.name === preset.name
    if (row.name === preset.name)
      return true
    if (preset.aliases?.includes(row.name))
      return true
    if (preset.matchTargetFragment && (row.target ?? '').toLowerCase().includes(preset.matchTargetFragment))
      return true
    return false
  })
}

const missingDefaultPresets = computed(() =>
  DEFAULT_CHANNEL_PRESETS.filter(preset => !hasDefaultPreset(preset)),
)

/** 判断已选通道 ID 列表中是否包含外部通道（邮件或 Webhook） */
function hasExternalChannelSelected(ids: readonly string[]): boolean {
  return ids.some((id) => {
    const ch = channelById.value.get(id)
    if (!ch)
      return false
    const kind = normalizeChannelKind(ch.channelKind)
    return kind === 'email' || kind === 'webhook'
  })
}

/** 切换多选通道数组中的指定通道 ID */
function toggleSelectedChannel(list: string[], channelId: string, checked: boolean): void {
  const idx = list.indexOf(channelId)
  if (checked && idx === -1)
    list.push(channelId)
  else if (!checked && idx !== -1)
    list.splice(idx, 1)
}

/** 将区间分钟数格式化为易读的推送频率文案 */
function formatReportInterval(minutes: number): string {
  const safe = Math.max(1, minutes)
  if (safe === 30)
    return t('maguire.alerts.preset_30m')
  if (safe === 60)
    return t('maguire.alerts.preset_1h')
  if (safe === 360)
    return t('maguire.alerts.preset_6h')
  if (safe === 1440)
    return t('maguire.alerts.preset_1d')
  return t('maguire.alerts.interval_custom_label', { minutes: safe })
}

/** 规则类型语义映射 */
const anomalyKindLabelMap = computed<Record<string, string>>(() => ({
  runtime_unreachable: t('maguire.alerts.kind_runtime_unreachable'),
  failure_rate: t('maguire.alerts.kind_failure_rate'),
  queue_wait: t('maguire.alerts.kind_queue_wait'),
  worker_offline: t('maguire.alerts.kind_worker_offline'),
  quota_exhaustion: t('maguire.alerts.kind_quota_exhaustion'),
}))

const anomalyKindDescMap = computed<Record<string, string>>(() => ({
  runtime_unreachable: t('maguire.alerts.kind_desc_runtime_unreachable'),
  failure_rate: t('maguire.alerts.kind_desc_failure_rate'),
  queue_wait: t('maguire.alerts.kind_desc_queue_wait'),
  worker_offline: t('maguire.alerts.kind_desc_worker_offline'),
  quota_exhaustion: t('maguire.alerts.kind_desc_quota_exhaustion'),
}))

const anomalyKindUnitShortMap = computed<Record<string, string>>(() => ({
  runtime_unreachable: '',
  failure_rate: '%',
  queue_wait: 'ms',
  worker_offline: t('maguire.alerts.unit_short_nodes'),
  quota_exhaustion: '%',
}))

const severityLabelMap = computed<Record<string, string>>(() => ({
  info: t('maguire.alerts.severity_info'),
  warning: t('maguire.alerts.severity_warning'),
  critical: t('maguire.alerts.severity_critical'),
}))

const incidentStatusLabelMap = computed<Record<string, string>>(() => ({
  open: t('maguire.alerts.status_open'),
  acked: t('maguire.alerts.status_acked'),
  resolved: t('maguire.alerts.status_resolved'),
}))

/** 渲染可读规则类型名称 */
function getAnomalyKindLabel(kind: string): string {
  const key = kind.trim().toLowerCase()
  return anomalyKindLabelMap.value[key] ?? kind
}

/** 渲染单条异常告警规则的自然语言触发条件 */
function formatAnomalyFormula(row: RuleRow): string {
  const key = row.ruleKind.trim().toLowerCase()
  const windowMinutes = Math.max(1, row.windowMinutes)
  const threshold = row.threshold
  switch (key) {
    case 'runtime_unreachable':
      return t('maguire.alerts.formula_runtime_unreachable')
    case 'failure_rate':
      return t('maguire.alerts.formula_failure_rate', { window: windowMinutes, threshold })
    case 'queue_wait':
      return t('maguire.alerts.formula_queue_wait', { window: windowMinutes, threshold })
    case 'worker_offline':
      return t('maguire.alerts.formula_worker_offline', { threshold })
    case 'quota_exhaustion':
      return t('maguire.alerts.formula_quota_exhaustion', { threshold })
    default:
      return `${row.ruleKind} (${windowMinutes}m / ${threshold})`
  }
}

/** 解析告警事件或定时汇报载荷 JSON 中的邮件/Webhook 派发状态与摘要 */
function parseIncidentDispatchMeta(row: IncidentRow): IncidentDispatchMeta {
  const parsed = safeParseJson<Record<string, unknown> | null>(row.payloadJson, null)
  const rawEmailStatus = pickString(parsed, ['emailDispatchStatus'], '').toLowerCase()
  const queuedCount = pickNumber(parsed, ['emailQueuedCount'], 0) ?? 0
  let email: IncidentDispatchMeta['email'] = {
    label: t('maguire.alerts.email_status_in_app'),
    tone: 'neutral',
    queuedCount: 0,
  }
  if (rawEmailStatus === 'queued') {
    email = {
      label: t('maguire.alerts.email_status_queued'),
      tone: 'success',
      queuedCount,
    }
  }
  else if (rawEmailStatus === 'partial') {
    email = {
      label: t('maguire.alerts.email_status_partial'),
      tone: 'warning',
      queuedCount,
    }
  }
  else if (rawEmailStatus === 'failed') {
    email = {
      label: t('maguire.alerts.email_status_failed'),
      tone: 'danger',
      queuedCount,
    }
  }
  else if (rawEmailStatus === 'skipped_unconfigured' || rawEmailStatus === 'skipped_no_sender' || rawEmailStatus === 'skipped_no_runner') {
    email = {
      label: t('maguire.alerts.email_status_no_smtp'),
      tone: 'warning',
      queuedCount,
    }
  }
  else if (rawEmailStatus === 'invalid_recipient') {
    email = {
      label: t('maguire.alerts.email_status_invalid'),
      tone: 'danger',
      queuedCount,
    }
  }

  const rawWebhookStatus = pickString(parsed, ['webhookDispatchStatus'], '').toLowerCase()
  let webhook: DispatchStatusBadge | null = null
  if (rawWebhookStatus === 'sent') {
    webhook = {
      label: t('maguire.alerts.webhook_status_sent'),
      tone: 'success',
    }
  }
  else if (rawWebhookStatus === 'partial') {
    webhook = {
      label: t('maguire.alerts.webhook_status_partial'),
      tone: 'warning',
    }
  }
  else if (rawWebhookStatus === 'invalid_url') {
    webhook = {
      label: t('maguire.alerts.webhook_status_invalid'),
      tone: 'danger',
    }
  }
  else if (rawWebhookStatus === 'failed' || rawWebhookStatus.startsWith('http_')) {
    webhook = {
      label: t('maguire.alerts.webhook_status_failed'),
      tone: 'danger',
    }
  }

  const summaryText = pickString(parsed, ['summaryText'], '')
  return { email, webhook, summaryText }
}

/** 渲染规则绑定的发送通道标签组（含自定义模板标记与历史配置兜底） */
function renderRuleChannels(row: RuleRow) {
  const nodes = [
    renderTag(t('maguire.alerts.channel_badge_in_app'), 'neutral'),
  ]
  const boundIds = row.channelIds ?? []
  for (const id of boundIds) {
    const ch = channelById.value.get(id)
    if (ch) {
      const label = ch.isEnabled
        ? ch.name
        : `${ch.name} (${t('maguire.common.disabled')})`
      nodes.push(h('span', { title: ch.target || getChannelKindLabel(ch.channelKind) }, [
        renderTag(label, ch.isEnabled
          ? channelKindTone(ch.channelKind)
          : 'neutral'),
      ]))
    }
    else {
      nodes.push(renderTag(t('maguire.alerts.channel_missing_tag'), 'warning'))
    }
  }
  // 无通道绑定但保留旧 notificationChannel 字段时给出温和提示
  if (boundIds.length === 0 && row.notificationChannel?.trim()) {
    nodes.push(h('span', { title: row.notificationChannel }, [
      renderTag(t('maguire.alerts.channel_badge_legacy'), 'warning'),
    ]))
  }
  if (row.templateContent?.trim()) {
    nodes.push(renderTag(t('maguire.alerts.template_custom_tag'), 'info'))
  }
  return h('div', { class: 'mg-cell-inline mg-badges-wrap' }, nodes)
}

/** 渲染事件/推送记录的送达状态标签组 */
function renderDispatchBadges(row: IncidentRow) {
  const meta = parseIncidentDispatchMeta(row)
  const nodes = []
  // 存在外部通道派发记录时优先展示外部通道状态；仅站内记录则显示中性标签
  if (meta.webhook)
    nodes.push(renderTag(meta.webhook.label, meta.webhook.tone))
  if (meta.email.tone !== 'neutral' || !meta.webhook)
    nodes.push(renderTag(meta.email.label, meta.email.tone))
  return h('div', { class: 'mg-cell-inline mg-badges-wrap' }, nodes)
}

// ── 分页加载全量通道、规则与记录 ──────────────────────────────────

/** 拉取全部可复用的发送通道列表 */
async function fetchAllChannels(): Promise<void> {
  loadingChannels.value = true
  try {
    const collected: ChannelRow[] = []
    for (let page = 1; page <= MAX_CHANNEL_PAGES; page++) {
      const resp = await mgAlerts.channels({
        page: { index: page, size: FETCH_PAGE_SIZE },
        filters: [],
        sorts: [],
      })
      collected.push(...resp.items)
      if (collected.length >= resp.total || resp.items.length < FETCH_PAGE_SIZE)
        break
    }
    allChannels.value = collected
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    loadingChannels.value = false
  }
}

/** 拉取规则列表（保留适用当前运行域以及全局 `*` 规则，确保异常预警与定时通知拆分计数准确） */
async function fetchAllRules(): Promise<void> {
  loadingRules.value = true
  try {
    const collected: RuleRow[] = []
    for (let page = 1; page <= MAX_RULE_PAGES; page++) {
      const resp = await mgAlerts.rules({
        page: { index: page, size: FETCH_PAGE_SIZE },
        filters: [],
        sorts: [],
      })
      collected.push(...resp.items)
      if (collected.length >= resp.total || resp.items.length < FETCH_PAGE_SIZE)
        break
    }
    // 选中具体运行域时同时展示该运行域专属规则与全局 `*` 规则
    const activeRuntime = ctx.runtimeCode?.trim() || ''
    allRules.value = activeRuntime
      ? collected.filter(r => r.runtimeCode === '*' || r.runtimeCode === activeRuntime)
      : collected
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    loadingRules.value = false
  }
}

/** 拉取事件与推送记录列表 */
async function fetchAllIncidents(): Promise<void> {
  loadingIncidents.value = true
  try {
    const collected: IncidentRow[] = []
    const filters = ctx.runtimeCode
      ? [
          { field: 'runtimeCode', operator: 'eq' as const, value: ctx.runtimeCode },
        ]
      : []
    for (let page = 1; page <= MAX_INCIDENT_PAGES; page++) {
      const resp = await mgAlerts.incidents({
        page: { index: page, size: FETCH_PAGE_SIZE },
        filters,
        sorts: [],
      })
      collected.push(...resp.items)
      if (collected.length >= resp.total || resp.items.length < FETCH_PAGE_SIZE)
        break
    }
    allIncidents.value = collected
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    loadingIncidents.value = false
  }
}

/** 并行刷新全部通道、规则与事件数据 */
async function reloadAll(): Promise<void> {
  await Promise.all([
    fetchAllChannels(),
    fetchAllRules(),
    fetchAllIncidents(),
  ])
}

// ── 拆分后的数据集合 ──────────────────────────────────────────────
const anomalyRules = computed(() => allRules.value.filter(row => !isPeriodicStatusRule(row)))
const periodicRules = computed(() => allRules.value.filter(row => isPeriodicStatusRule(row)))
const anomalyIncidents = computed(() => allIncidents.value.filter(row => !isPeriodicStatusIncident(row)))
const periodicReports = computed(() => allIncidents.value.filter(row => isPeriodicStatusIncident(row)))

const openAnomalyCount = computed(() =>
  anomalyIncidents.value.filter(row => row.status === 'open').length,
)

// ── 异常告警筛选与分页 ────────────────────────────────────────────
const incidentFilterKeyword = ref('')
const incidentFilterSeverity = ref<string | null>(null)
const incidentFilterStatus = ref<string | null>(null)
const incidentPage = ref(1)
const incidentPageSize = ref(10)

const filteredAnomalyIncidents = computed(() => {
  const kw = incidentFilterKeyword.value.trim().toLowerCase()
  return anomalyIncidents.value.filter((row) => {
    if (incidentFilterSeverity.value && row.severity !== incidentFilterSeverity.value)
      return false
    if (incidentFilterStatus.value && row.status !== incidentFilterStatus.value)
      return false
    if (kw) {
      const haystack = `${row.runtimeCode} ${row.targetKey} ${row.note ?? ''}`.toLowerCase()
      if (!haystack.includes(kw))
        return false
    }
    return true
  })
})

const pagedAnomalyIncidents = computed(() => {
  const start = (incidentPage.value - 1) * incidentPageSize.value
  return filteredAnomalyIncidents.value.slice(start, start + incidentPageSize.value)
})

const incidentPagination = computed<XDataTablePagination>(() => ({
  page: incidentPage.value,
  pageSize: incidentPageSize.value,
  itemCount: filteredAnomalyIncidents.value.length,
  pageSizes: [10, 20, 50],
  onUpdatePage: (page) => { incidentPage.value = page },
  onUpdatePageSize: (size) => {
    incidentPageSize.value = size
    incidentPage.value = 1
  },
}))

const ruleFilterKeyword = ref('')
const ruleFilterKind = ref<string | null>(null)
const ruleFilterSeverity = ref<string | null>(null)
const ruleFilterEnabled = ref<string | null>(null)
const rulePage = ref(1)
const rulePageSize = ref(10)

const filteredAnomalyRules = computed(() => {
  const kw = ruleFilterKeyword.value.trim().toLowerCase()
  return anomalyRules.value.filter((row) => {
    if (ruleFilterKind.value && row.ruleKind !== ruleFilterKind.value)
      return false
    if (ruleFilterSeverity.value && row.severity !== ruleFilterSeverity.value)
      return false
    if (ruleFilterEnabled.value === 'true' && !row.isEnabled)
      return false
    if (ruleFilterEnabled.value === 'false' && row.isEnabled)
      return false
    if (kw) {
      const haystack = `${row.name} ${row.runtimeCode} ${getAnomalyKindLabel(row.ruleKind)}`.toLowerCase()
      if (!haystack.includes(kw))
        return false
    }
    return true
  })
})

const pagedAnomalyRules = computed(() => {
  const start = (rulePage.value - 1) * rulePageSize.value
  return filteredAnomalyRules.value.slice(start, start + rulePageSize.value)
})

const rulePagination = computed<XDataTablePagination>(() => ({
  page: rulePage.value,
  pageSize: rulePageSize.value,
  itemCount: filteredAnomalyRules.value.length,
  pageSizes: [10, 20, 50],
  onUpdatePage: (page) => { rulePage.value = page },
  onUpdatePageSize: (size) => {
    rulePageSize.value = size
    rulePage.value = 1
  },
}))

const reportPage = ref(1)
const reportPageSize = ref(10)
const pagedPeriodicReports = computed(() => {
  const start = (reportPage.value - 1) * reportPageSize.value
  return periodicReports.value.slice(start, start + reportPageSize.value)
})

const reportPagination = computed<XDataTablePagination>(() => ({
  page: reportPage.value,
  pageSize: reportPageSize.value,
  itemCount: periodicReports.value.length,
  pageSizes: [10, 20, 50],
  onUpdatePage: (page) => { reportPage.value = page },
  onUpdatePageSize: (size) => {
    reportPageSize.value = size
    reportPage.value = 1
  },
}))

// ── 发送通道筛选 ──────────────────────────────────────────────────
const channelFilterKeyword = ref('')
const channelFilterKind = ref<string | null>(null)

const filteredChannels = computed(() => {
  const kw = channelFilterKeyword.value.trim().toLowerCase()
  return allChannels.value.filter((row) => {
    if (channelFilterKind.value && normalizeChannelKind(row.channelKind) !== channelFilterKind.value)
      return false
    if (kw) {
      const haystack = `${row.name} ${row.target ?? ''} ${row.description ?? ''}`.toLowerCase()
      if (!haystack.includes(kw))
        return false
    }
    return true
  })
})

watch([incidentFilterKeyword, incidentFilterSeverity, incidentFilterStatus], () => {
  incidentPage.value = 1
})
watch([
  ruleFilterKeyword,
  ruleFilterKind,
  ruleFilterSeverity,
  ruleFilterEnabled,
], () => {
  rulePage.value = 1
})

// ── 下拉与分段选项 ────────────────────────────────────────────────
const severityOptions = computed<SelectOption[]>(() => [
  {
    label: t('maguire.alerts.severity_info'),
    value: 'info',
  },
  {
    label: t('maguire.alerts.severity_warning'),
    value: 'warning',
  },
  {
    label: t('maguire.alerts.severity_critical'),
    value: 'critical',
  },
])

const incidentStatusOptions = computed<SelectOption[]>(() => [
  {
    label: t('maguire.alerts.status_open'),
    value: 'open',
  },
  {
    label: t('maguire.alerts.status_acked'),
    value: 'acked',
  },
  {
    label: t('maguire.alerts.status_resolved'),
    value: 'resolved',
  },
])

const anomalyKindOptions = computed<SelectOption[]>(() =>
  ANOMALY_RULE_KINDS.map(kind => ({
    label: getAnomalyKindLabel(kind),
    value: kind,
  })),
)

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

const channelKindOptions = computed<SelectOption[]>(() => [
  {
    label: t('maguire.alerts.channel_kind_in_app'),
    value: 'in_app',
  },
  {
    label: t('maguire.alerts.channel_kind_email'),
    value: 'email',
  },
  {
    label: t('maguire.alerts.channel_kind_webhook'),
    value: 'webhook',
  },
])

const channelKindSegmentOptions = computed(() => [
  {
    label: t('maguire.alerts.channel_kind_in_app'),
    value: 'in_app' as ChannelKind,
  },
  {
    label: t('maguire.alerts.channel_kind_email'),
    value: 'email' as ChannelKind,
  },
  {
    label: t('maguire.alerts.channel_kind_webhook'),
    value: 'webhook' as ChannelKind,
  },
])

const alertSubTabOptions = computed(() => [
  { label: `${t('maguire.alerts.tab_incidents')} (${anomalyIncidents.value.length})`, value: 'incidents' as AlertSubTab },
  { label: `${t('maguire.alerts.tab_rules')} (${anomalyRules.value.length})`, value: 'rules' as AlertSubTab },
])

const intervalPresetOptions = computed(() => [
  {
    label: t('maguire.alerts.preset_30m'),
    value: '30' as IntervalPreset,
  },
  {
    label: t('maguire.alerts.preset_1h'),
    value: '60' as IntervalPreset,
  },
  {
    label: t('maguire.alerts.preset_6h'),
    value: '360' as IntervalPreset,
  },
  {
    label: t('maguire.alerts.preset_1d'),
    value: '1440' as IntervalPreset,
  },
  {
    label: t('maguire.alerts.preset_custom'),
    value: 'custom' as IntervalPreset,
  },
])

/** 适用运行域选项（含 `*` 全局匹配与当前编辑项兜底） */
function buildRuntimeOptions(currentCode: string): SelectOption[] {
  const options: SelectOption[] = [
    {
      label: t('maguire.alerts.runtime_all'),
      value: '*',
    },
  ]
  const seen = new Set<string>(['*'])
  for (const rt of ctx.runtimes) {
    if (!seen.has(rt.runtimeCode)) {
      seen.add(rt.runtimeCode)
      options.push({
        label: rt.name
          ? `${rt.name} (${rt.runtimeCode})`
          : rt.runtimeCode,
        value: rt.runtimeCode,
      })
    }
  }
  const clean = currentCode.trim()
  if (clean && !seen.has(clean))
    options.push({ label: clean, value: clean })
  return options
}

// ── 表格列定义 ────────────────────────────────────────────────────
const incidentColumns = computed<XDataTableColumn<IncidentRow>[]>(() => [
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    width: 96,
    render: row => renderTag(severityLabelMap.value[row.severity] ?? row.severity, severityTone(row.severity)),
  },
  {
    key: 'status',
    title: t('maguire.common.status'),
    width: 96,
    render: row => renderTag(incidentStatusLabelMap.value[row.status] ?? row.status, statusTone(row.status)),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 116,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.runtimeCode),
  },
  {
    key: 'targetKey',
    title: t('maguire.alerts.target_key'),
    minWidth: 168,
    ellipsis: true,
  },
  {
    key: 'occurrenceCount',
    title: t('maguire.alerts.merged_occurrences'),
    width: 96,
    render: row => renderTag(`×${row.occurrenceCount}`, row.occurrenceCount > 1
      ? 'warning'
      : 'neutral'),
  },
  {
    key: 'dispatch',
    title: t('maguire.alerts.dispatch_status'),
    minWidth: 160,
    render: row => renderDispatchBadges(row),
  },
  {
    key: 'note',
    title: t('maguire.alerts.disposal_note'),
    minWidth: 160,
    ellipsis: true,
    render: (row) => {
      const meta = parseIncidentDispatchMeta(row)
      return row.note || meta.summaryText || '-'
    },
  },
  {
    key: 'lastOccurredAtUtc',
    title: t('maguire.alerts.last_occurred'),
    width: 164,
    render: row => formatDate(row.lastOccurredAtUtc),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 184,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, [
      h(XhButton, {
        size: 'sm',
        variant: 'ghost',
        onClick: () => openDetail(row),
      }, () => t('maguire.common.inspect')),
      ...(canManageAlerts.value && row.status === 'open'
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'outline',
              onClick: () => openDisposeModal(row, 'ack'),
            }, () => t('maguire.alerts.ack_btn')),
          ]
        : []),
      ...(canManageAlerts.value && row.status !== 'resolved'
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'outline',
              tone: 'success',
              onClick: () => openDisposeModal(row, 'resolve'),
            }, () => t('maguire.alerts.resolve_btn')),
          ]
        : []),
    ]),
  },
])

const anomalyRuleColumns = computed<XDataTableColumn<RuleRow>[]>(() => [
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 112,
    ellipsis: true,
    render: row => row.runtimeCode === '*'
      ? renderTag(t('maguire.alerts.runtime_all'), 'neutral')
      : h('span', { class: 'mg-mono' }, row.runtimeCode),
  },
  {
    key: 'ruleKind',
    title: t('maguire.alerts.anomaly_type_label'),
    width: 148,
    render: row => renderTag(getAnomalyKindLabel(row.ruleKind), 'info'),
  },
  {
    key: 'formula',
    title: t('maguire.alerts.trigger_formula'),
    minWidth: 210,
    ellipsis: true,
    render: row => h('span', { class: 'mg-formula-text' }, formatAnomalyFormula(row)),
  },
  {
    key: 'severity',
    title: t('maguire.alerts.severity'),
    width: 88,
    render: row => renderTag(severityLabelMap.value[row.severity] ?? row.severity, severityTone(row.severity)),
  },
  {
    key: 'channels',
    title: t('maguire.alerts.bound_channels_col'),
    minWidth: 196,
    render: row => renderRuleChannels(row),
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 88,
    render: row => h(XhSwitch, {
      'checked': row.isEnabled,
      'disabled': !canManageAlerts.value || togglingRuleIds.value.has(row.id),
      'onUpdate:checked': () => { void toggleRule(row) },
    }),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 132,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, canManageAlerts.value
      ? [
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => openAnomalyModal(row),
          }, () => t('maguire.common.edit')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            tone: 'danger',
            onClick: () => openDeleteRuleDialog(row, false),
          }, () => t('maguire.common.delete')),
        ]
      : []),
  },
])

const periodicRuleColumns = computed<XDataTableColumn<RuleRow>[]>(() => [
  {
    key: 'name',
    title: t('maguire.alerts.notif_name_label'),
    minWidth: 180,
    ellipsis: true,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 120,
    render: row => row.runtimeCode === '*'
      ? renderTag(t('maguire.alerts.runtime_all'), 'neutral')
      : h('span', { class: 'mg-mono' }, row.runtimeCode),
  },
  {
    key: 'interval',
    title: t('maguire.alerts.notif_frequency_label'),
    width: 136,
    render: row => renderTag(formatReportInterval(row.windowMinutes), 'info'),
  },
  {
    key: 'channels',
    title: t('maguire.alerts.bound_channels_col'),
    minWidth: 220,
    render: row => renderRuleChannels(row),
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 88,
    render: row => h(XhSwitch, {
      'checked': row.isEnabled,
      'disabled': !canManageAlerts.value || togglingRuleIds.value.has(row.id),
      'onUpdate:checked': () => { void toggleRule(row) },
    }),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 132,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, canManageAlerts.value
      ? [
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => openNotifModal(row),
          }, () => t('maguire.common.edit')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            tone: 'danger',
            onClick: () => openDeleteRuleDialog(row, true),
          }, () => t('maguire.common.delete')),
        ]
      : []),
  },
])

const periodicReportColumns = computed<XDataTableColumn<IncidentRow>[]>(() => [
  {
    key: 'lastOccurredAtUtc',
    title: t('maguire.alerts.notif_sent_at'),
    width: 168,
    render: row => formatDate(row.lastOccurredAtUtc),
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 116,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.runtimeCode),
  },
  {
    key: 'summary',
    title: t('maguire.alerts.notif_summary_col'),
    minWidth: 280,
    ellipsis: true,
    render: (row) => {
      const meta = parseIncidentDispatchMeta(row)
      return meta.summaryText || row.targetKey || '-'
    },
  },
  {
    key: 'dispatch',
    title: t('maguire.alerts.notif_delivery_status'),
    minWidth: 168,
    render: row => renderDispatchBadges(row),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 108,
    fixed: 'right',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'ghost',
      onClick: () => openDetail(row),
    }, () => t('maguire.alerts.view_json_digest')),
  },
])

const channelColumns = computed<XDataTableColumn<ChannelRow>[]>(() => [
  {
    key: 'name',
    title: t('maguire.alerts.channel_name_label'),
    minWidth: 230,
    render: (row) => {
      const nodes = [
        h('span', { class: 'mg-channel-name-text' }, row.name),
      ]
      // 对仍含 YOUR_ 占位符的通道给出醒目提示，引导用户填入真实 Key/Token
      if (channelNeedsKey(row))
        nodes.push(renderTag(t('maguire.alerts.channel_needs_key_tag'), 'warning'))
      return h('div', { class: 'mg-cell-inline mg-badges-wrap' }, nodes)
    },
  },
  {
    key: 'channelKind',
    title: t('maguire.alerts.channel_type_label'),
    width: 132,
    render: row => renderTag(getChannelKindLabel(row.channelKind), channelKindTone(row.channelKind)),
  },
  {
    key: 'target',
    title: t('maguire.alerts.channel_target_col'),
    minWidth: 240,
    ellipsis: true,
    render: (row) => {
      if (normalizeChannelKind(row.channelKind) === 'in_app')
        return h('span', { class: 'mg-muted-text' }, t('maguire.alerts.channel_in_app_target_text'))
      return h('span', { class: 'mg-mono' }, row.target || '-')
    },
  },
  {
    key: 'defaultTemplate',
    title: t('maguire.alerts.channel_default_tpl_col'),
    width: 136,
    render: row => row.defaultTemplate?.trim()
      ? renderTag(t('maguire.alerts.channel_has_tpl'), 'info')
      : renderTag(t('maguire.alerts.channel_no_tpl'), 'neutral'),
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 88,
    render: row => h(XhSwitch, {
      'checked': row.isEnabled,
      'disabled': !canManageAlerts.value || togglingChannelIds.value.has(row.id),
      'onUpdate:checked': () => { void toggleChannel(row) },
    }),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 228,
    fixed: 'right',
    render: (row) => {
      if (!canManageAlerts.value)
        return h('div', { class: 'mg-row-actions' })
      const needsKey = channelNeedsKey(row)
      return h('div', { class: 'mg-row-actions' }, [
        h(XhButton, {
          size: 'sm',
          variant: 'outline',
          loading: testingChannelIds.value.has(row.id),
          onClick: () => { void runTestChannel(row) },
        }, () => t('maguire.alerts.channel_test_btn')),
        h(XhButton, {
          size: 'sm',
          variant: needsKey ? 'outline' : 'ghost',
          tone: needsKey ? 'brand' : undefined,
          onClick: () => openChannelModal(row),
        }, () => needsKey
          ? t('maguire.alerts.channel_config_key_btn')
          : t('maguire.common.edit')),
        h(XhButton, {
          size: 'sm',
          variant: 'ghost',
          tone: 'danger',
          onClick: () => openDeleteChannelDialog(row),
        }, () => t('maguire.common.delete')),
      ])
    },
  },
])

// ── 弹窗 1：新建 / 编辑异常预警规则 ───────────────────────────────
const anomalyOpen = ref(false)
const anomalySubmitting = ref(false)
const editingAnomalyId = ref<string | null>(null)
const anomalyLegacyChannel = ref<string | null>(null)
const anomalyTemplateExpanded = ref(false)
const anomalyFormId = 'mg-alert-anomaly-form'

const anomalyForm = reactive({
  runtimeCode: '*',
  name: '',
  ruleKind: 'failure_rate' as AnomalyRuleKind,
  severity: 'warning',
  windowMinutes: 5 as number | null,
  threshold: 10 as number | null,
  channelIds: [] as string[],
  templateContent: '',
  isEnabled: true,
})

const anomalyMeta = computed(() => ANOMALY_META[anomalyForm.ruleKind])
const anomalyUnitShort = computed(() => anomalyKindUnitShortMap.value[anomalyForm.ruleKind] ?? '')
const anomalyRuntimeOptions = computed(() => buildRuntimeOptions(anomalyForm.runtimeCode))
const anomalyHasExternal = computed(() => hasExternalChannelSelected(anomalyForm.channelIds))

/** 切换异常类型时自动填充合理默认窗口与阈值 */
function selectAnomalyKind(kind: AnomalyRuleKind): void {
  if (anomalyForm.ruleKind === kind)
    return
  anomalyForm.ruleKind = kind
  const meta = ANOMALY_META[kind]
  anomalyForm.windowMinutes = meta.defaultWindow
  anomalyForm.threshold = meta.defaultThreshold
}

const anomalyErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: editingAnomalyId.value || anomalyForm.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: anomalyForm.name.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

/** 打开新建或编辑异常预警规则弹窗 */
function openAnomalyModal(row?: RuleRow): void {
  editingAnomalyId.value = row?.id ?? null
  anomalyLegacyChannel.value = row?.notificationChannel ?? null
  const fallbackRuntime = ctx.runtimeCode || ctx.runtimes[0]?.runtimeCode || '*'
  anomalyForm.runtimeCode = row?.runtimeCode ?? fallbackRuntime
  anomalyForm.name = row?.name ?? ''
  const rawKind = (row?.ruleKind ?? 'failure_rate').trim().toLowerCase()
  anomalyForm.ruleKind = (ANOMALY_RULE_KINDS as readonly string[]).includes(rawKind)
    ? rawKind as AnomalyRuleKind
    : 'failure_rate'
  anomalyForm.severity = row?.severity ?? 'warning'
  anomalyForm.windowMinutes = row?.windowMinutes ?? ANOMALY_META[anomalyForm.ruleKind].defaultWindow
  anomalyForm.threshold = row?.threshold ?? ANOMALY_META[anomalyForm.ruleKind].defaultThreshold
  anomalyForm.channelIds = [
    ...(row?.channelIds ?? []),
  ]
  anomalyForm.templateContent = row?.templateContent ?? ''
  anomalyForm.isEnabled = row?.isEnabled ?? true
  // 已填写模板或已绑定外部通道时自动展开模板编辑区，减少点击层级
  anomalyTemplateExpanded.value = Boolean(anomalyForm.templateContent.trim()) || hasExternalChannelSelected(anomalyForm.channelIds)
  anomalyErrors.clear()
  anomalyOpen.value = true
}

/** 勾选异常规则关联通道，并在首次勾选外部通道时自动展开模板区 */
function onToggleAnomalyChannel(channelId: string, checked: boolean): void {
  toggleSelectedChannel(anomalyForm.channelIds, channelId, checked)
  if (checked && hasExternalChannelSelected(anomalyForm.channelIds))
    anomalyTemplateExpanded.value = true
}

/** 提交新建或更新异常预警规则 */
async function onAnomalySubmit(): Promise<void> {
  if (!anomalyErrors.check())
    return
  anomalySubmitting.value = true
  try {
    const meta = ANOMALY_META[anomalyForm.ruleKind]
    const windowMinutes = meta.usesWindow
      ? Math.max(1, anomalyForm.windowMinutes ?? meta.defaultWindow)
      : meta.defaultWindow
    const threshold = meta.usesThreshold
      ? Math.max(0, anomalyForm.threshold ?? meta.defaultThreshold)
      : 1
    const templateContent = blankToNull(anomalyForm.templateContent)
    const channelIds = [...anomalyForm.channelIds]

    await runWithToast('save', () => editingAnomalyId.value
      ? mgAlerts.updateRule({
          id: editingAnomalyId.value,
          name: anomalyForm.name.trim(),
          ruleKind: anomalyForm.ruleKind,
          severity: anomalyForm.severity,
          windowMinutes,
          threshold,
          notificationChannel: anomalyLegacyChannel.value,
          channelIds,
          templateContent,
          isEnabled: anomalyForm.isEnabled,
        })
      : mgAlerts.createRule({
          runtimeCode: anomalyForm.runtimeCode.trim(),
          name: anomalyForm.name.trim(),
          ruleKind: anomalyForm.ruleKind,
          severity: anomalyForm.severity,
          windowMinutes,
          threshold,
          notificationChannel: null,
          channelIds,
          templateContent,
          isEnabled: anomalyForm.isEnabled,
        }), () => {
      anomalyOpen.value = false
      void fetchAllRules()
    })
  }
  finally {
    anomalySubmitting.value = false
  }
}

// ── 弹窗 2：新建 / 编辑定时通知 ───────────────────────────────────
const notifOpen = ref(false)
const notifSubmitting = ref(false)
const editingNotifId = ref<string | null>(null)
const notifLegacyChannel = ref<string | null>(null)
const notifFormId = 'mg-alert-notif-form'
const notifIntervalPreset = ref<IntervalPreset>('60')

const notifForm = reactive({
  runtimeCode: '*',
  name: '',
  customMinutes: 60 as number | null,
  channelIds: [] as string[],
  templateContent: '',
  isEnabled: true,
})

const notifRuntimeOptions = computed(() => buildRuntimeOptions(notifForm.runtimeCode))

/** 根据当前预设或自定义输入框计算实际汇报周期（分钟） */
const resolvedNotifMinutes = computed(() => {
  if (notifIntervalPreset.value !== 'custom')
    return INTERVAL_PRESET_MINUTES[notifIntervalPreset.value]
  return Math.max(5, Math.round(notifForm.customMinutes ?? 60))
})

const notifErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: editingNotifId.value || notifForm.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: notifForm.name.trim()
      ? ''
      : t('maguire.validation.required'),
  }),
})

/** 将分钟数映射回分段按钮预设档位 */
function resolveIntervalPreset(minutes: number): IntervalPreset {
  if (minutes === 30)
    return '30'
  if (minutes === 60)
    return '60'
  if (minutes === 360)
    return '360'
  if (minutes === 1440)
    return '1440'
  return 'custom'
}

/** 打开新建或编辑定时通知弹窗 */
function openNotifModal(row?: RuleRow): void {
  editingNotifId.value = row?.id ?? null
  notifLegacyChannel.value = row?.notificationChannel ?? null
  notifForm.runtimeCode = row?.runtimeCode ?? (ctx.runtimeCode || '*')
  notifForm.name = row?.name ?? ''
  const minutes = row?.windowMinutes ?? 60
  notifIntervalPreset.value = resolveIntervalPreset(minutes)
  notifForm.customMinutes = minutes
  notifForm.channelIds = [
    ...(row?.channelIds ?? []),
  ]
  notifForm.templateContent = row?.templateContent ?? ''
  notifForm.isEnabled = row?.isEnabled ?? true
  notifErrors.clear()
  notifOpen.value = true
}

/** 提交新建或更新定时通知配置 */
async function onNotifSubmit(): Promise<void> {
  if (!notifErrors.check())
    return
  notifSubmitting.value = true
  try {
    const windowMinutes = resolvedNotifMinutes.value
    const templateContent = blankToNull(notifForm.templateContent)
    const channelIds = [...notifForm.channelIds]

    await runWithToast('save', () => editingNotifId.value
      ? mgAlerts.updateRule({
          id: editingNotifId.value,
          name: notifForm.name.trim(),
          ruleKind: PERIODIC_STATUS_REPORT_KIND,
          severity: 'info',
          windowMinutes,
          threshold: 0,
          notificationChannel: notifLegacyChannel.value,
          channelIds,
          templateContent,
          isEnabled: notifForm.isEnabled,
        })
      : mgAlerts.createRule({
          runtimeCode: notifForm.runtimeCode.trim(),
          name: notifForm.name.trim(),
          ruleKind: PERIODIC_STATUS_REPORT_KIND,
          severity: 'info',
          windowMinutes,
          threshold: 0,
          notificationChannel: null,
          channelIds,
          templateContent,
          isEnabled: notifForm.isEnabled,
        }), () => {
      notifOpen.value = false
      void fetchAllRules()
    })
  }
  finally {
    notifSubmitting.value = false
  }
}

// ── 弹窗 3：新建 / 编辑发送通道 ───────────────────────────────────
const channelOpen = ref(false)
const channelSubmitting = ref(false)
const editingChannelId = ref<string | null>(null)
const channelFormId = 'mg-alert-channel-form'

const channelForm = reactive({
  name: '',
  channelKind: 'webhook' as ChannelKind,
  target: '',
  description: '',
  defaultTemplate: '',
  isEnabled: true,
})

const channelErrors = useFieldErrors({
  validate: () => {
    const targetVal = channelForm.target.trim()
    let targetError = ''
    if (channelForm.channelKind === 'email' && !targetVal)
      targetError = t('maguire.alerts.channel_email_required')
    else if (channelForm.channelKind === 'webhook' && !/^https?:\/\/\S+/i.test(targetVal))
      targetError = t('maguire.alerts.channel_webhook_invalid')

    return {
      name: channelForm.name.trim()
        ? ''
        : t('maguire.validation.required'),
      target: targetError,
    }
  },
})

/** 打开新建或编辑发送通道弹窗 */
function openChannelModal(row?: ChannelRow): void {
  editingChannelId.value = row?.id ?? null
  channelForm.name = row?.name ?? ''
  channelForm.channelKind = row
    ? normalizeChannelKind(row.channelKind)
    : 'webhook'
  channelForm.target = row?.target ?? ''
  channelForm.description = row?.description ?? ''
  channelForm.defaultTemplate = row?.defaultTemplate ?? ''
  channelForm.isEnabled = row?.isEnabled ?? true
  channelErrors.clear()
  channelOpen.value = true
}

/** 切换通道类型时清除目标字段校验错误并在站内通道清空目标 */
function onChannelKindChange(kind: ChannelKind): void {
  channelForm.channelKind = kind
  if (kind === 'in_app')
    channelForm.target = ''
  channelErrors.clear()
}

const channelFormHasPlaceholderKey = computed(() =>
  channelForm.channelKind === 'webhook'
  && (channelForm.target.includes(PLACEHOLDER_KEY_MARKER) || channelForm.defaultTemplate.includes(PLACEHOLDER_KEY_MARKER)),
)

const channelFormIsPushPlus = computed(() =>
  channelForm.channelKind === 'webhook'
  && (channelForm.target.toLowerCase().includes('pushplus.plus') || channelForm.defaultTemplate.includes('YOUR_PUSHPLUS_TOKEN')),
)

/** 在新建/编辑 Webhook 通道弹窗中一键填充主流平台地址、默认模板与建议名称 */
function applyWebhookPlatformPreset(preset: WebhookPlatformPreset): void {
  channelForm.channelKind = 'webhook'
  // 名称为空或仍为其他预设建议名时同步切换，避免覆盖用户自定义的群名称
  const currentName = channelForm.name.trim()
  if (!currentName || PRESET_SUGGESTED_NAMES.has(currentName))
    channelForm.name = preset.suggestedName
  channelForm.target = preset.target
  channelForm.defaultTemplate = getTemplatePresetContent(preset.templateId)
  channelErrors.clear()
}

/** 幂等补建缺失的默认预设通道（飞书/钉钉/企微/PushPlus/站内通知） */
async function seedMissingDefaultChannels(): Promise<void> {
  if (seedingDefaultChannels.value || missingDefaultPresets.value.length === 0)
    return
  seedingDefaultChannels.value = true
  try {
    const toCreate = [...missingDefaultPresets.value]
    await runWithToast('save', async () => {
      for (const preset of toCreate) {
        await mgAlerts.createChannel({
          name: preset.name,
          channelKind: preset.channelKind,
          target: preset.target,
          defaultTemplate: preset.templateId
            ? getTemplatePresetContent(preset.templateId)
            : null,
          description: preset.description,
          isEnabled: preset.isEnabled,
        })
      }
    }, () => {
      void fetchAllChannels()
    })
  }
  finally {
    seedingDefaultChannels.value = false
  }
}

/** 提交新建或更新发送通道 */
async function onChannelSubmit(): Promise<void> {
  if (!channelErrors.check())
    return
  channelSubmitting.value = true
  try {
    const target = channelForm.channelKind === 'in_app'
      ? null
      : blankToNull(channelForm.target)
    const defaultTemplate = blankToNull(channelForm.defaultTemplate)
    const description = blankToNull(channelForm.description)

    await runWithToast('save', () => editingChannelId.value
      ? mgAlerts.updateChannel({
          id: editingChannelId.value,
          name: channelForm.name.trim(),
          channelKind: channelForm.channelKind,
          target,
          defaultTemplate,
          description,
          isEnabled: channelForm.isEnabled,
        })
      : mgAlerts.createChannel({
          name: channelForm.name.trim(),
          channelKind: channelForm.channelKind,
          target,
          defaultTemplate,
          description,
          isEnabled: channelForm.isEnabled,
        }), () => {
      channelOpen.value = false
      void fetchAllChannels()
    })
  }
  finally {
    channelSubmitting.value = false
  }
}

/** 快捷切换发送通道启停状态 */
async function toggleChannel(row: ChannelRow): Promise<void> {
  if (togglingChannelIds.value.has(row.id))
    return
  const nextSet = new Set(togglingChannelIds.value)
  nextSet.add(row.id)
  togglingChannelIds.value = nextSet
  try {
    await runWithToast('status', () => mgAlerts.updateChannel({
      id: row.id,
      name: row.name,
      channelKind: row.channelKind,
      target: row.target ?? null,
      defaultTemplate: row.defaultTemplate ?? null,
      description: row.description ?? null,
      isEnabled: !row.isEnabled,
    }), () => {
      void fetchAllChannels()
    })
  }
  finally {
    const doneSet = new Set(togglingChannelIds.value)
    doneSet.delete(row.id)
    togglingChannelIds.value = doneSet
  }
}

// ── 通道测试发送结果弹窗 ──────────────────────────────────────────
const testResultOpen = ref(false)
const testResultChannel = ref<ChannelRow | null>(null)
const testResultData = ref<ChannelTestResult | null>(null)
const previewCopied = ref(false)
let copyResetTimer: ReturnType<typeof setTimeout> | null = null

/** 发起发送通道测试并展示真实渲染预览与状态 */
async function runTestChannel(row: ChannelRow): Promise<void> {
  if (testingChannelIds.value.has(row.id))
    return
  const nextSet = new Set(testingChannelIds.value)
  nextSet.add(row.id)
  testingChannelIds.value = nextSet
  try {
    const res = await mgAlerts.testChannel({ id: row.id })
    testResultChannel.value = row
    testResultData.value = res
    previewCopied.value = false
    testResultOpen.value = true
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    const doneSet = new Set(testingChannelIds.value)
    doneSet.delete(row.id)
    testingChannelIds.value = doneSet
  }
}

/** 复制测试发送渲染出的消息或 JSON 预览 */
async function copyTestPreview(): Promise<void> {
  const text = testResultData.value?.renderedPreview ?? ''
  if (!text)
    return
  try {
    await navigator.clipboard.writeText(text)
    previewCopied.value = true
    if (copyResetTimer)
      clearTimeout(copyResetTimer)
    copyResetTimer = setTimeout(() => {
      previewCopied.value = false
    }, 2000)
  }
  catch {
    previewCopied.value = false
  }
}

/** 从弹窗快捷跳转到「发送通道」页签 */
function jumpToChannelsTab(): void {
  anomalyOpen.value = false
  notifOpen.value = false
  activeTab.value = 'channels'
}

/** 从规则/定时通知弹窗快捷切到「发送通道」页签并直接打开指定通道的编辑弹窗 */
function jumpToChannelEdit(row: ChannelRow): void {
  anomalyOpen.value = false
  notifOpen.value = false
  activeTab.value = 'channels'
  openChannelModal(row)
}

/** 跳转至平台系统发件邮箱 (SMTP) 配置页 */
function goToEmailConfigs(): void {
  channelOpen.value = false
  anomalyOpen.value = false
  notifOpen.value = false
  void router.push('/notification/email-configs')
}

// ── 通用启停与删除确认弹窗 ────────────────────────────────────────
const deleteOpen = ref(false)
const deleteSubmitting = ref(false)
const deleteTarget = ref<DeleteTarget | null>(null)

const deleteDialogTitle = computed(() => {
  if (!deleteTarget.value)
    return ''
  if (deleteTarget.value.kind === 'channel')
    return t('maguire.alerts.confirm_delete_channel_title')
  return deleteTarget.value.isNotif
    ? t('maguire.alerts.confirm_delete_notif_title')
    : t('maguire.alerts.confirm_delete_rule_title')
})

const deleteDialogDesc = computed(() => {
  if (!deleteTarget.value)
    return ''
  if (deleteTarget.value.kind === 'channel')
    return t('maguire.alerts.confirm_delete_channel_desc', { name: deleteTarget.value.row.name })
  return t(
    deleteTarget.value.isNotif
      ? 'maguire.alerts.confirm_delete_notif_desc'
      : 'maguire.alerts.confirm_delete_rule_desc',
    { name: deleteTarget.value.row.name },
  )
})

/** 快捷切换规则或定时通知的启停状态 */
async function toggleRule(row: RuleRow): Promise<void> {
  if (togglingRuleIds.value.has(row.id))
    return
  const nextSet = new Set(togglingRuleIds.value)
  nextSet.add(row.id)
  togglingRuleIds.value = nextSet
  try {
    await runWithToast('status', () => mgAlerts.updateRule({
      id: row.id,
      name: row.name,
      ruleKind: row.ruleKind,
      severity: row.severity,
      windowMinutes: row.windowMinutes,
      threshold: row.threshold,
      notificationChannel: row.notificationChannel ?? null,
      channelIds: [
        ...(row.channelIds ?? []),
      ],
      templateContent: row.templateContent ?? null,
      isEnabled: !row.isEnabled,
    }), () => {
      void fetchAllRules()
    })
  }
  finally {
    const doneSet = new Set(togglingRuleIds.value)
    doneSet.delete(row.id)
    togglingRuleIds.value = doneSet
  }
}

/** 打开删除规则或定时通知确认弹窗 */
function openDeleteRuleDialog(row: RuleRow, isNotif: boolean): void {
  deleteTarget.value = { kind: 'rule', row, isNotif }
  deleteOpen.value = true
}

/** 打开删除发送通道确认弹窗 */
function openDeleteChannelDialog(row: ChannelRow): void {
  deleteTarget.value = { kind: 'channel', row }
  deleteOpen.value = true
}

/** 执行确认删除（按目标类型调用对应接口并刷新） */
async function confirmDelete(): Promise<void> {
  if (!deleteTarget.value)
    return
  deleteSubmitting.value = true
  try {
    const current = deleteTarget.value
    if (current.kind === 'channel') {
      await runWithToast('delete', () => mgAlerts.deleteChannel({ id: current.row.id }), () => {
        deleteOpen.value = false
        deleteTarget.value = null
        void Promise.all([
          fetchAllChannels(),
          fetchAllRules(),
        ])
      })
    }
    else {
      await runWithToast('delete', () => mgAlerts.deleteRule({ id: current.row.id }), () => {
        deleteOpen.value = false
        deleteTarget.value = null
        void fetchAllRules()
      })
    }
  }
  finally {
    deleteSubmitting.value = false
  }
}

// ── 事件确认 / 解决处置弹窗 ───────────────────────────────────────
const disposeOpen = ref(false)
const disposeSubmitting = ref(false)
const disposeAction = ref<'ack' | 'resolve'>('ack')
const disposeIncident = ref<IncidentRow | null>(null)
const disposeNote = ref('')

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
      void fetchAllIncidents()
    })
  }
  finally {
    disposeSubmitting.value = false
  }
}

// ── 事件 / 汇报载荷详情抽屉 ───────────────────────────────────────
const detailOpen = ref(false)
const detailIncident = ref<IncidentRow | null>(null)
const detailIsPeriodic = computed(() =>
  detailIncident.value
    ? isPeriodicStatusIncident(detailIncident.value)
    : false,
)
const detailDispatchMeta = computed(() =>
  detailIncident.value
    ? parseIncidentDispatchMeta(detailIncident.value)
    : null,
)

/** 打开告警事件或定时汇报详情抽屉 */
function openDetail(row: IncidentRow): void {
  detailIncident.value = row
  detailOpen.value = true
}

watch(() => ctx.runtimeCode, () => {
  detailOpen.value = false
  detailIncident.value = null
  disposeOpen.value = false
  disposeIncident.value = null
  incidentPage.value = 1
  rulePage.value = 1
  reportPage.value = 1
  void reloadAll()
})

watch(() => ctx.refreshTick, () => {
  void reloadAll()
})

onMounted(() => {
  const qTab = route.query.tab
  if (qTab === 'notifications') {
    activeTab.value = 'notifications'
  }
  else if (qTab === 'channels') {
    activeTab.value = 'channels'
  }
  else if (qTab === 'rules') {
    activeTab.value = 'alerts'
    alertSubTab.value = 'rules'
  }
  else {
    activeTab.value = 'alerts'
    alertSubTab.value = 'incidents'
  }
  void reloadAll()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.alerts.title')"
      :coverage="null"
      :show-range="false"
      :show-tenant="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <XhTabsRoot v-model:value="activeTab" variant="line" class="mg-schema-tabs">
        <XhTabsList>
          <XhTabsTrigger value="alerts">
            <span class="mg-tab-label">
              <Icon icon="lucide:siren" width="15" height="15" />
              <span>{{ t('maguire.alerts.tab_alerts') }}</span>
              <span class="mg-tab-count" :class="{ 'mg-tab-count--danger': openAnomalyCount > 0 }">
                {{ openAnomalyCount > 0 ? openAnomalyCount : anomalyIncidents.length }}
              </span>
            </span>
          </XhTabsTrigger>

          <XhTabsTrigger value="notifications">
            <span class="mg-tab-label">
              <Icon icon="lucide:bell-ring" width="15" height="15" />
              <span>{{ t('maguire.alerts.tab_notifications') }}</span>
              <span class="mg-tab-count">{{ periodicRules.length }}</span>
            </span>
          </XhTabsTrigger>

          <XhTabsTrigger value="channels">
            <span class="mg-tab-label">
              <Icon icon="lucide:send" width="15" height="15" />
              <span>{{ t('maguire.alerts.tab_channels') }}</span>
              <span class="mg-tab-count">{{ allChannels.length }}</span>
            </span>
          </XhTabsTrigger>

          <XhTabsIndicator />
        </XhTabsList>

        <!-- Tab 1：异常预警（异常告警记录 + 5 类异常预警规则，绑定统一发送通道与自定义模板） -->
        <XhTabsContent value="alerts" class="mg-schema-tab-panel mg-alerts-tab-panel">
          <XhAlertRoot tone="warning" variant="subtle" class="shrink-0">
            <XhAlertIndicator>
              <Icon icon="lucide:siren" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.alerts.alerts_intro_banner') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <div class="mg-subbar">
            <XSegmented v-model:value="alertSubTab" :options="alertSubTabOptions" size="md" />

            <div class="mg-subbar-actions">
              <XhButton variant="outline" size="sm" :loading="loading" @click="reloadAll">
                <Icon icon="lucide:refresh-cw" width="14" height="14" />
                {{ t('maguire.common.refresh') }}
              </XhButton>
              <XhButton
                v-if="alertSubTab === 'rules' && canManageAlerts"
                variant="solid"
                tone="brand"
                size="sm"
                @click="openAnomalyModal()"
              >
                <Icon icon="lucide:plus" width="14" height="14" />
                {{ t('maguire.alerts.create_rule_btn') }}
              </XhButton>
            </div>
          </div>

          <!-- 子视图 A：异常告警记录 -->
          <div v-if="alertSubTab === 'incidents'" class="mg-section-card">
            <div class="mg-filter-bar">
              <XInput
                v-model:value="incidentFilterKeyword"
                class="mg-filter-input"
                clearable
                :placeholder="t('maguire.alerts.search_incidents_placeholder')"
              />
              <XSelect
                v-model:value="incidentFilterSeverity"
                class="mg-filter-select"
                clearable
                :options="severityOptions"
                :placeholder="t('maguire.alerts.severity')"
              />
              <XSelect
                v-model:value="incidentFilterStatus"
                class="mg-filter-select"
                clearable
                :options="incidentStatusOptions"
                :placeholder="t('maguire.common.status')"
              />
            </div>

            <XDataTable
              :columns="incidentColumns"
              :data="pagedAnomalyIncidents"
              row-key="id"
              :loading="loadingIncidents"
              :pagination="incidentPagination"
              :empty-text="t('maguire.alerts.empty_incidents')"
              max-height="none"
            />
          </div>

          <!-- 子视图 B：异常预警规则 -->
          <div v-else class="mg-section-card">
            <div class="mg-filter-bar">
              <XInput
                v-model:value="ruleFilterKeyword"
                class="mg-filter-input"
                clearable
                :placeholder="t('maguire.alerts.search_rules_placeholder')"
              />
              <XSelect
                v-model:value="ruleFilterKind"
                class="mg-filter-select-wide"
                clearable
                :options="anomalyKindOptions"
                :placeholder="t('maguire.alerts.anomaly_type_label')"
              />
              <XSelect
                v-model:value="ruleFilterSeverity"
                class="mg-filter-select"
                clearable
                :options="severityOptions"
                :placeholder="t('maguire.alerts.severity')"
              />
              <XSelect
                v-model:value="ruleFilterEnabled"
                class="mg-filter-select"
                clearable
                :options="enabledOptions"
                :placeholder="t('maguire.common.status')"
              />
            </div>

            <XDataTable
              :columns="anomalyRuleColumns"
              :data="pagedAnomalyRules"
              row-key="id"
              :loading="loadingRules"
              :pagination="rulePagination"
              :empty-text="t('maguire.alerts.empty_rules')"
              max-height="none"
            />
          </div>
        </XhTabsContent>

        <!-- Tab 2：定时通知（周期性主动简报，共用同一套发送通道与自定义模板） -->
        <XhTabsContent value="notifications" class="mg-schema-tab-panel mg-alerts-tab-panel">
          <XhAlertRoot tone="info" variant="subtle" class="shrink-0">
            <XhAlertIndicator>
              <Icon icon="lucide:calendar-clock" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.alerts.notif_intro_banner') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <div class="mg-section-card">
            <div class="mg-section-head">
              <div class="mg-section-head-copy">
                <h3 class="mg-section-heading">
                  {{ t('maguire.alerts.notif_table_title') }}
                </h3>
                <span class="mg-section-sub">{{ t('maguire.alerts.notif_table_desc') }}</span>
              </div>
              <div class="mg-subbar-actions">
                <XhButton variant="outline" size="sm" :loading="loading" @click="reloadAll">
                  <Icon icon="lucide:refresh-cw" width="14" height="14" />
                  {{ t('maguire.common.refresh') }}
                </XhButton>
                <XhButton
                  v-if="canManageAlerts"
                  variant="solid"
                  tone="brand"
                  size="sm"
                  @click="openNotifModal()"
                >
                  <Icon icon="lucide:plus" width="14" height="14" />
                  {{ t('maguire.alerts.create_notif_btn') }}
                </XhButton>
              </div>
            </div>

            <XDataTable
              :columns="periodicRuleColumns"
              :data="periodicRules"
              row-key="id"
              :loading="loadingRules"
              :empty-text="t('maguire.alerts.empty_notif_rules')"
              max-height="none"
            />
          </div>

          <div class="mg-section-card">
            <div class="mg-section-head">
              <div class="mg-section-head-copy">
                <h3 class="mg-section-heading">
                  {{ t('maguire.alerts.notif_history_title') }} ({{ periodicReports.length }})
                </h3>
                <span class="mg-section-sub">{{ t('maguire.alerts.notif_history_desc') }}</span>
              </div>
            </div>

            <XDataTable
              :columns="periodicReportColumns"
              :data="pagedPeriodicReports"
              row-key="id"
              :loading="loadingIncidents"
              :pagination="reportPagination"
              :empty-text="t('maguire.alerts.empty_notif_history')"
              max-height="none"
            />
          </div>
        </XhTabsContent>

        <!-- Tab 3：发送通道（统一管理站内 / 邮件 / Webhook 通道及默认卡片模板） -->
        <XhTabsContent value="channels" class="mg-schema-tab-panel mg-alerts-tab-panel">
          <XhAlertRoot tone="info" variant="subtle" class="shrink-0">
            <XhAlertIndicator>
              <Icon icon="lucide:send" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.alerts.channels_intro_banner') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <div class="mg-section-card">
            <div class="mg-section-head">
              <div class="mg-filter-bar mg-filter-bar--grow">
                <XInput
                  v-model:value="channelFilterKeyword"
                  class="mg-filter-input"
                  clearable
                  :placeholder="t('maguire.alerts.search_channels_placeholder')"
                />
                <XSelect
                  v-model:value="channelFilterKind"
                  class="mg-filter-select"
                  clearable
                  :options="channelKindOptions"
                  :placeholder="t('maguire.alerts.channel_type_label')"
                />
              </div>

              <div class="mg-subbar-actions">
                <XhButton variant="outline" size="sm" :loading="loadingChannels" @click="fetchAllChannels">
                  <Icon icon="lucide:refresh-cw" width="14" height="14" />
                  {{ t('maguire.common.refresh') }}
                </XhButton>
                <XhButton
                  v-if="canManageAlerts && missingDefaultPresets.length > 0"
                  variant="outline"
                  size="sm"
                  :loading="seedingDefaultChannels"
                  @click="seedMissingDefaultChannels"
                >
                  <Icon icon="lucide:sparkles" width="14" height="14" />
                  {{ t('maguire.alerts.seed_default_channels_btn', { count: missingDefaultPresets.length }) }}
                </XhButton>
                <XhButton variant="outline" size="sm" @click="goToEmailConfigs">
                  <Icon icon="lucide:settings" width="14" height="14" />
                  {{ t('maguire.alerts.goto_smtp_btn') }}
                </XhButton>
                <XhButton
                  v-if="canManageAlerts"
                  variant="solid"
                  tone="brand"
                  size="sm"
                  @click="openChannelModal()"
                >
                  <Icon icon="lucide:plus" width="14" height="14" />
                  {{ t('maguire.alerts.create_channel_btn') }}
                </XhButton>
              </div>
            </div>

            <XDataTable
              :columns="channelColumns"
              :data="filteredChannels"
              row-key="id"
              :loading="loadingChannels"
              :empty-text="t('maguire.alerts.empty_channels')"
              max-height="none"
            />
          </div>
        </XhTabsContent>
      </XhTabsRoot>
    </div>

    <!-- 弹窗 1：新建 / 编辑异常预警规则 -->
    <XEditModal
      v-model:show="anomalyOpen"
      :title="editingAnomalyId ? t('maguire.alerts.edit_rule_title') : t('maguire.alerts.create_rule_title')"
      :loading="anomalySubmitting"
      :form-id="anomalyFormId"
      :width="780"
    >
      <XhFormRoot :id="anomalyFormId" class="mg-modal-stack" novalidate @submit="onAnomalySubmit">
        <div class="xh-edit-form-grid">
          <XhFieldRoot :invalid="anomalyErrors.invalid('name')" required @focusout="anomalyErrors.reveal('name')">
            <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
            <XhFieldControl>
              <XInput v-model:value="anomalyForm.name" clearable :placeholder="t('maguire.alerts.rule_name_placeholder')" />
            </XhFieldControl>
            <XhFieldErrorText>{{ anomalyErrors.error('name') }}</XhFieldErrorText>
          </XhFieldRoot>

          <XhFieldRoot :invalid="anomalyErrors.invalid('runtimeCode')" :required="!editingAnomalyId" @focusout="anomalyErrors.reveal('runtimeCode')">
            <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
            <XhFieldControl>
              <XSelect
                v-model:value="anomalyForm.runtimeCode"
                :options="anomalyRuntimeOptions"
                :disabled="Boolean(editingAnomalyId)"
              />
            </XhFieldControl>
            <XhFieldErrorText>{{ anomalyErrors.error('runtimeCode') }}</XhFieldErrorText>
          </XhFieldRoot>
        </div>

        <!-- Step 1：触发条件 -->
        <section class="mg-step-block">
          <div class="mg-step-header">
            <span class="mg-step-badge">1</span>
            <span class="mg-step-title">{{ t('maguire.alerts.step_condition_title') }}</span>
          </div>

          <div class="mg-kind-grid" role="radiogroup">
            <button
              v-for="kind in ANOMALY_RULE_KINDS"
              :key="kind"
              type="button"
              class="mg-kind-card"
              :class="{ 'mg-kind-card--active': anomalyForm.ruleKind === kind }"
              :aria-pressed="anomalyForm.ruleKind === kind"
              @click="selectAnomalyKind(kind)"
            >
              <Icon :icon="ANOMALY_META[kind].icon" width="18" height="18" class="mg-kind-card__icon" />
              <span class="mg-kind-card__title">{{ getAnomalyKindLabel(kind) }}</span>
            </button>
          </div>

          <div class="mg-sentence-card">
            <div class="mg-sentence-row">
              <template v-if="anomalyForm.ruleKind === 'runtime_unreachable'">
                <span class="mg-sentence-text">{{ t('maguire.alerts.sentence_unreachable_prefix') }}</span>
              </template>

              <template v-else-if="anomalyMeta.usesWindow">
                <span class="mg-sentence-text">{{ t('maguire.alerts.sentence_recent') }}</span>
                <XNumberInput
                  v-model:value="anomalyForm.windowMinutes"
                  :min="1"
                  :max="1440"
                  :precision="0"
                  class="mg-inline-num"
                />
                <span class="mg-sentence-text">{{ t('maguire.alerts.sentence_minutes_reach') }}</span>
                <XNumberInput
                  v-model:value="anomalyForm.threshold"
                  :min="0"
                  :precision="2"
                  class="mg-inline-num-wide"
                />
                <span v-if="anomalyUnitShort" class="mg-unit-pill">{{ anomalyUnitShort }}</span>
              </template>

              <template v-else>
                <span class="mg-sentence-text">{{ t('maguire.alerts.sentence_current_reach') }}</span>
                <XNumberInput
                  v-model:value="anomalyForm.threshold"
                  :min="0"
                  :precision="anomalyForm.ruleKind === 'worker_offline' ? 0 : 2"
                  class="mg-inline-num"
                />
                <span v-if="anomalyUnitShort" class="mg-unit-pill">{{ anomalyUnitShort }}</span>
              </template>

              <span class="mg-sentence-arrow">→</span>
              <span class="mg-sentence-text">{{ t('maguire.alerts.sentence_trigger') }}</span>
              <XSelect
                v-model:value="anomalyForm.severity"
                :options="severityOptions"
                class="mg-inline-select"
              />
              <span class="mg-sentence-text">{{ t('maguire.alerts.sentence_alert_suffix') }}</span>
            </div>

            <p class="mg-sentence-hint">
              {{ anomalyKindDescMap[anomalyForm.ruleKind] }}
            </p>
          </div>
        </section>

        <!-- Step 2：绑定发送通道（复用发送通道页签中配置的全部通道） -->
        <section class="mg-step-block">
          <div class="mg-step-head-row">
            <div class="mg-step-header">
              <span class="mg-step-badge">2</span>
              <span class="mg-step-title">{{ t('maguire.alerts.bind_channels_title') }}</span>
            </div>
            <XhButton type="button" size="sm" variant="ghost" @click="jumpToChannelsTab">
              <Icon icon="lucide:external-link" width="13" height="13" />
              {{ t('maguire.alerts.manage_channels_btn') }}
            </XhButton>
          </div>

          <p class="mg-inline-hint">
            {{ t('maguire.alerts.bind_channels_in_app_hint') }}
          </p>
          <p v-if="allChannels.length > 0" class="mg-inline-hint mg-default-channels-tip">
            <Icon icon="lucide:info" width="13" height="13" />
            <span>{{ t('maguire.alerts.bind_default_presets_tip') }}</span>
          </p>

          <div v-if="allChannels.length === 0" class="mg-channel-empty">
            <span>{{ t('maguire.alerts.no_channels_prompt') }}</span>
            <XhButton type="button" size="sm" variant="outline" @click="jumpToChannelsTab">
              <Icon icon="lucide:plus" width="13" height="13" />
              {{ t('maguire.alerts.goto_channels_btn') }}
            </XhButton>
          </div>

          <div v-else class="mg-bind-list">
            <label
              v-for="ch in allChannels"
              :key="ch.id"
              class="mg-bind-item"
              :class="{
                'mg-bind-item--active': anomalyForm.channelIds.includes(ch.id),
                'mg-bind-item--disabled': !ch.isEnabled,
              }"
            >
              <XhCheckbox
                :checked="anomalyForm.channelIds.includes(ch.id)"
                @update:checked="val => onToggleAnomalyChannel(ch.id, Boolean(val))"
              >
                <span class="mg-bind-item__name">
                  <Icon :icon="getChannelKindIcon(ch.channelKind)" width="14" height="14" />
                  <span>{{ ch.name }}</span>
                </span>
              </XhCheckbox>
              <div class="mg-bind-item__meta">
                <span class="mg-kind-pill" :class="`mg-kind-pill--${normalizeChannelKind(ch.channelKind)}`">
                  {{ getChannelKindLabel(ch.channelKind) }}
                </span>
                <span v-if="channelNeedsKey(ch)" class="mg-kind-pill mg-kind-pill--warn">
                  {{ t('maguire.alerts.channel_needs_key_short') }}
                </span>
                <span v-if="!ch.isEnabled" class="mg-kind-pill mg-kind-pill--off">
                  {{ t('maguire.common.disabled') }}
                </span>
                <span v-if="ch.target" class="mg-bind-item__target">{{ ch.target }}</span>
                <XhButton
                  v-if="canManageAlerts && channelNeedsKey(ch)"
                  type="button"
                  size="sm"
                  variant="ghost"
                  tone="brand"
                  class="mg-bind-item__action"
                  @click.stop.prevent="jumpToChannelEdit(ch)"
                >
                  {{ t('maguire.alerts.goto_config_key_btn') }}
                </XhButton>
              </div>
            </label>
          </div>

          <p v-if="anomalyLegacyChannel" class="mg-legacy-note">
            {{ t('maguire.alerts.legacy_channel_preserved', { value: anomalyLegacyChannel }) }}
          </p>

          <XhAlertRoot tone="info" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:shield-check" width="15" height="15" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.alerts.anti_storm_compact') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
        </section>

        <!-- Step 3：自定义外部推送模板（可折叠，勾了外部通道时高亮展开） -->
        <section class="mg-step-block" :class="{ 'mg-step-block--highlight': anomalyHasExternal }">
          <div class="mg-step-head-row">
            <div class="mg-step-header">
              <span class="mg-step-badge">3</span>
              <span class="mg-step-title">{{ t('maguire.alerts.custom_template_title') }}</span>
              <span v-if="anomalyHasExternal" class="mg-kind-pill mg-kind-pill--webhook">
                {{ t('maguire.alerts.custom_template_recommended') }}
              </span>
            </div>
            <XhButton
              type="button"
              size="sm"
              variant="ghost"
              @click="anomalyTemplateExpanded = !anomalyTemplateExpanded"
            >
              <Icon :icon="anomalyTemplateExpanded ? 'lucide:chevron-up' : 'lucide:chevron-down'" width="14" height="14" />
              {{ anomalyTemplateExpanded ? t('maguire.alerts.collapse_template_btn') : t('maguire.alerts.expand_template_btn') }}
            </XhButton>
          </div>

          <p v-if="!anomalyTemplateExpanded" class="mg-inline-hint">
            {{ t('maguire.alerts.tpl_rule_collapsed_hint') }}
          </p>

          <NotificationTemplateEditor
            v-else
            v-model="anomalyForm.templateContent"
            :default-hint="t('maguire.alerts.tpl_rule_default_hint')"
          />
        </section>

        <div class="mg-switch-row">
          <span class="mg-switch-label">{{ t('maguire.alerts.enable_rule_switch') }}</span>
          <XhSwitch v-model:checked="anomalyForm.isEnabled" />
        </div>
      </XhFormRoot>
    </XEditModal>

    <!-- 弹窗 2：新建 / 编辑定时通知（完全复用发送通道 + 自定义模板） -->
    <XEditModal
      v-model:show="notifOpen"
      :title="editingNotifId ? t('maguire.alerts.edit_notif_title') : t('maguire.alerts.create_notif_title')"
      :loading="notifSubmitting"
      :form-id="notifFormId"
      :width="780"
    >
      <XhFormRoot :id="notifFormId" class="mg-modal-stack" novalidate @submit="onNotifSubmit">
        <div class="xh-edit-form-grid">
          <XhFieldRoot :invalid="notifErrors.invalid('name')" required @focusout="notifErrors.reveal('name')">
            <XFieldLabel>{{ t('maguire.alerts.notif_name_label') }}</XFieldLabel>
            <XhFieldControl>
              <XInput v-model:value="notifForm.name" clearable :placeholder="t('maguire.alerts.notif_name_placeholder')" />
            </XhFieldControl>
            <XhFieldErrorText>{{ notifErrors.error('name') }}</XhFieldErrorText>
          </XhFieldRoot>

          <XhFieldRoot :invalid="notifErrors.invalid('runtimeCode')" :required="!editingNotifId" @focusout="notifErrors.reveal('runtimeCode')">
            <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
            <XhFieldControl>
              <XSelect
                v-model:value="notifForm.runtimeCode"
                :options="notifRuntimeOptions"
                :disabled="Boolean(editingNotifId)"
              />
            </XhFieldControl>
            <XhFieldErrorText>{{ notifErrors.error('runtimeCode') }}</XhFieldErrorText>
          </XhFieldRoot>
        </div>

        <!-- 推送频率 -->
        <section class="mg-step-block">
          <div class="mg-step-header">
            <Icon icon="lucide:clock" width="15" height="15" />
            <span class="mg-step-title">{{ t('maguire.alerts.notif_frequency_label') }}</span>
          </div>

          <div class="mg-frequency-row">
            <XSegmented v-model:value="notifIntervalPreset" :options="intervalPresetOptions" size="md" />
            <div v-if="notifIntervalPreset === 'custom'" class="mg-custom-interval">
              <span class="mg-sentence-text">{{ t('maguire.alerts.interval_every') }}</span>
              <XNumberInput
                v-model:value="notifForm.customMinutes"
                :min="5"
                :max="10080"
                :precision="0"
                class="mg-inline-num"
              />
              <span class="mg-sentence-text">{{ t('maguire.alerts.interval_minutes_unit') }}</span>
            </div>
          </div>
        </section>

        <!-- 绑定发送通道（与异常预警完全共用同一套通道清单） -->
        <section class="mg-step-block">
          <div class="mg-step-head-row">
            <div class="mg-step-header">
              <Icon icon="lucide:send" width="15" height="15" />
              <span class="mg-step-title">{{ t('maguire.alerts.bind_channels_title') }}</span>
            </div>
            <XhButton type="button" size="sm" variant="ghost" @click="jumpToChannelsTab">
              <Icon icon="lucide:external-link" width="13" height="13" />
              {{ t('maguire.alerts.manage_channels_btn') }}
            </XhButton>
          </div>

          <p class="mg-inline-hint">
            {{ t('maguire.alerts.bind_channels_notif_hint') }}
          </p>
          <p v-if="allChannels.length > 0" class="mg-inline-hint mg-default-channels-tip">
            <Icon icon="lucide:info" width="13" height="13" />
            <span>{{ t('maguire.alerts.bind_default_presets_tip') }}</span>
          </p>

          <div v-if="allChannels.length === 0" class="mg-channel-empty">
            <span>{{ t('maguire.alerts.no_channels_prompt') }}</span>
            <XhButton type="button" size="sm" variant="outline" @click="jumpToChannelsTab">
              <Icon icon="lucide:plus" width="13" height="13" />
              {{ t('maguire.alerts.goto_channels_btn') }}
            </XhButton>
          </div>

          <div v-else class="mg-bind-list">
            <label
              v-for="ch in allChannels"
              :key="ch.id"
              class="mg-bind-item"
              :class="{
                'mg-bind-item--active': notifForm.channelIds.includes(ch.id),
                'mg-bind-item--disabled': !ch.isEnabled,
              }"
            >
              <XhCheckbox
                :checked="notifForm.channelIds.includes(ch.id)"
                @update:checked="val => toggleSelectedChannel(notifForm.channelIds, ch.id, Boolean(val))"
              >
                <span class="mg-bind-item__name">
                  <Icon :icon="getChannelKindIcon(ch.channelKind)" width="14" height="14" />
                  <span>{{ ch.name }}</span>
                </span>
              </XhCheckbox>
              <div class="mg-bind-item__meta">
                <span class="mg-kind-pill" :class="`mg-kind-pill--${normalizeChannelKind(ch.channelKind)}`">
                  {{ getChannelKindLabel(ch.channelKind) }}
                </span>
                <span v-if="channelNeedsKey(ch)" class="mg-kind-pill mg-kind-pill--warn">
                  {{ t('maguire.alerts.channel_needs_key_short') }}
                </span>
                <span v-if="!ch.isEnabled" class="mg-kind-pill mg-kind-pill--off">
                  {{ t('maguire.common.disabled') }}
                </span>
                <span v-if="ch.target" class="mg-bind-item__target">{{ ch.target }}</span>
                <XhButton
                  v-if="canManageAlerts && channelNeedsKey(ch)"
                  type="button"
                  size="sm"
                  variant="ghost"
                  tone="brand"
                  class="mg-bind-item__action"
                  @click.stop.prevent="jumpToChannelEdit(ch)"
                >
                  {{ t('maguire.alerts.goto_config_key_btn') }}
                </XhButton>
              </div>
            </label>
          </div>

          <p v-if="notifLegacyChannel" class="mg-legacy-note">
            {{ t('maguire.alerts.legacy_channel_preserved', { value: notifLegacyChannel }) }}
          </p>
        </section>

        <!-- 自定义推送内容 / 卡片模板（彻底取代写死的 5 项指标预览） -->
        <section class="mg-step-block">
          <div class="mg-step-header">
            <Icon icon="lucide:file-code-2" width="15" height="15" />
            <span class="mg-step-title">{{ t('maguire.alerts.notif_template_title') }}</span>
          </div>
          <NotificationTemplateEditor
            v-model="notifForm.templateContent"
            :default-hint="t('maguire.alerts.tpl_rule_default_hint')"
          />
        </section>

        <div class="mg-switch-row">
          <span class="mg-switch-label">{{ t('maguire.alerts.enable_notif_switch') }}</span>
          <XhSwitch v-model:checked="notifForm.isEnabled" />
        </div>
      </XhFormRoot>
    </XEditModal>

    <!-- 弹窗 3：新建 / 编辑发送通道 -->
    <XEditModal
      v-model:show="channelOpen"
      :title="editingChannelId ? t('maguire.alerts.edit_channel_title') : t('maguire.alerts.create_channel_title')"
      :loading="channelSubmitting"
      :form-id="channelFormId"
      :width="760"
    >
      <XhFormRoot :id="channelFormId" class="mg-modal-stack" novalidate @submit="onChannelSubmit">
        <div class="xh-edit-form-grid">
          <XhFieldRoot :invalid="channelErrors.invalid('name')" required @focusout="channelErrors.reveal('name')">
            <XFieldLabel>{{ t('maguire.alerts.channel_name_label') }}</XFieldLabel>
            <XhFieldControl>
              <XInput v-model:value="channelForm.name" clearable :placeholder="t('maguire.alerts.channel_name_placeholder')" />
            </XhFieldControl>
            <XhFieldErrorText>{{ channelErrors.error('name') }}</XhFieldErrorText>
          </XhFieldRoot>

          <XhFieldRoot>
            <XFieldLabel>{{ t('maguire.alerts.channel_type_label') }}</XFieldLabel>
            <XhFieldControl>
              <XSegmented
                :value="channelForm.channelKind"
                :options="channelKindSegmentOptions"
                size="md"
                @update:value="val => onChannelKindChange(val as ChannelKind)"
              />
            </XhFieldControl>
          </XhFieldRoot>
        </div>

        <!-- 按通道类型动态显示目标输入 -->
        <XhFieldRoot
          v-if="channelForm.channelKind === 'email'"
          :invalid="channelErrors.invalid('target')"
          required
          @focusout="channelErrors.reveal('target')"
        >
          <div class="mg-step-head-row">
            <XFieldLabel>{{ t('maguire.alerts.channel_email_target') }}</XFieldLabel>
            <XhButton type="button" size="sm" variant="ghost" @click="goToEmailConfigs">
              <Icon icon="lucide:settings" width="13" height="13" />
              {{ t('maguire.alerts.goto_smtp_btn') }}
            </XhButton>
          </div>
          <XhFieldControl>
            <XInput v-model:value="channelForm.target" clearable :placeholder="EMAIL_PLACEHOLDER" />
          </XhFieldControl>
          <XhFieldErrorText>{{ channelErrors.error('target') }}</XhFieldErrorText>
        </XhFieldRoot>

        <div v-else-if="channelForm.channelKind === 'webhook'" class="mg-step-block">
          <div class="mg-platform-presets">
            <span class="mg-platform-presets__label">
              <Icon icon="lucide:wand-2" width="13" height="13" />
              {{ t('maguire.alerts.platform_presets_title') }}
            </span>
            <div class="mg-platform-presets__list">
              <XhButton
                v-for="preset in WEBHOOK_PLATFORM_PRESETS"
                :key="preset.id"
                type="button"
                size="sm"
                variant="outline"
                @click="applyWebhookPlatformPreset(preset)"
              >
                <Icon :icon="preset.icon" width="13" height="13" />
                {{ t(preset.labelKey) }}
              </XhButton>
            </div>
          </div>

          <XhFieldRoot
            :invalid="channelErrors.invalid('target')"
            required
            @focusout="channelErrors.reveal('target')"
          >
            <XFieldLabel>{{ t('maguire.alerts.channel_webhook_target') }}</XFieldLabel>
            <XhFieldControl>
              <XInput v-model:value="channelForm.target" clearable :placeholder="WEBHOOK_PLACEHOLDER" />
            </XhFieldControl>
            <XhFieldErrorText>{{ channelErrors.error('target') }}</XhFieldErrorText>
          </XhFieldRoot>

          <XhAlertRoot v-if="channelFormHasPlaceholderKey" tone="warning" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:key-round" width="15" height="15" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>
                {{ channelFormIsPushPlus ? t('maguire.alerts.platform_pushplus_token_hint') : t('maguire.alerts.platform_replace_key_hint') }}
              </XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
        </div>

        <XhAlertRoot v-else tone="info" variant="subtle">
          <XhAlertIndicator>
            <Icon icon="lucide:database" width="15" height="15" />
          </XhAlertIndicator>
          <XhAlertContent>
            <XhAlertDescription>{{ t('maguire.alerts.channel_in_app_modal_hint') }}</XhAlertDescription>
          </XhAlertContent>
        </XhAlertRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.common.notes') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="channelForm.description" clearable :placeholder="t('maguire.alerts.channel_desc_placeholder')" />
          </XhFieldControl>
        </XhFieldRoot>

        <!-- 通道级默认模板（可选） -->
        <section class="mg-step-block">
          <div class="mg-step-header">
            <Icon icon="lucide:layout-template" width="15" height="15" />
            <span class="mg-step-title">{{ t('maguire.alerts.channel_default_tpl_title') }}</span>
          </div>
          <p class="mg-inline-hint">
            {{ t('maguire.alerts.channel_default_tpl_desc') }}
          </p>
          <NotificationTemplateEditor
            v-model="channelForm.defaultTemplate"
            :default-hint="t('maguire.alerts.tpl_channel_default_hint')"
            :rows="6"
          />
        </section>

        <div class="mg-switch-row">
          <span class="mg-switch-label">{{ t('maguire.alerts.enable_channel_switch') }}</span>
          <XhSwitch v-model:checked="channelForm.isEnabled" />
        </div>
      </XhFormRoot>
    </XEditModal>

    <!-- 测试发送结果反馈弹窗 -->
    <XhDialogRoot v-model:open="testResultOpen">
      <XhDialogContent class="mg-test-dialog">
        <XhDialogHeader>
          <XhDialogTitle>
            {{ t('maguire.alerts.channel_test_result_title') }}
            <span v-if="testResultChannel" class="mg-muted-text">· {{ testResultChannel.name }}</span>
          </XhDialogTitle>
        </XhDialogHeader>
        <XhDialogBody>
          <div v-if="testResultData" class="mg-modal-stack">
            <XhAlertRoot :tone="testResultData.succeeded ? 'success' : 'danger'" variant="subtle">
              <XhAlertIndicator>
                <Icon :icon="testResultData.succeeded ? 'lucide:check-circle-2' : 'lucide:x-circle'" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>
                  {{ testResultData.succeeded ? t('maguire.alerts.channel_test_ok') : t('maguire.alerts.channel_test_failed') }}
                  ({{ testResultData.status }})
                  <span v-if="testResultData.detail"> — {{ testResultData.detail }}</span>
                </XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <div class="mg-test-preview-box">
              <div class="mg-step-head-row">
                <span class="mg-step-title">{{ t('maguire.alerts.channel_test_preview_label') }}</span>
                <XhButton type="button" size="sm" variant="outline" @click="copyTestPreview">
                  <Icon :icon="previewCopied ? 'lucide:check' : 'lucide:copy'" width="13" height="13" />
                  {{ previewCopied ? t('maguire.common.copied') : t('maguire.common.copy') }}
                </XhButton>
              </div>
              <pre class="mg-test-preview-pre">{{ testResultData.renderedPreview }}</pre>
            </div>
          </div>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton variant="solid" tone="brand" @click="testResultOpen = false">
            {{ t('maguire.alerts.channel_test_close_btn') }}
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>

    <!-- 删除确认弹窗 -->
    <XhDialogRoot v-model:open="deleteOpen">
      <XhDialogContent>
        <XhDialogHeader>
          <XhDialogTitle>{{ deleteDialogTitle }}</XhDialogTitle>
        </XhDialogHeader>
        <XhDialogBody>
          <p class="mg-confirm-text">
            {{ deleteDialogDesc }}
          </p>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton variant="outline" :disabled="deleteSubmitting" @click="deleteOpen = false">
            {{ t('common.actions.cancel') }}
          </XhButton>
          <XhButton variant="solid" tone="danger" :loading="deleteSubmitting" @click="confirmDelete">
            {{ t('maguire.common.delete') }}
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>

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

    <!-- 事件 / 汇报载荷详情抽屉 -->
    <XhDrawerRoot v-model:open="detailOpen" placement="right">
      <XhDrawerContent class="w-4xl overflow-hidden">
        <XhDrawerHeader>
          <XhDrawerTitle>
            {{ detailIsPeriodic ? t('maguire.alerts.notif_detail_title') : t('maguire.alerts.incident_detail_title') }}
          </XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div v-if="detailIncident" class="mg-drawer-stack">
            <XhAlertRoot v-if="detailDispatchMeta?.summaryText" tone="info" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:file-text" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>{{ detailDispatchMeta.summaryText }}</XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.common.runtime') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ detailIncident.runtimeCode }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ detailIsPeriodic ? t('maguire.alerts.notif_sent_at') : t('maguire.alerts.target_key') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ detailIsPeriodic ? formatDate(detailIncident.lastOccurredAtUtc) : detailIncident.targetKey }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem v-if="!detailIsPeriodic">
                <XhDescriptionsLabel>{{ t('maguire.alerts.merged_occurrences') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>×{{ detailIncident.occurrenceCount }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.alerts.email_status') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ detailDispatchMeta?.email.label ?? '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem v-if="detailDispatchMeta?.webhook">
                <XhDescriptionsLabel>{{ t('maguire.alerts.webhook_status') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ detailDispatchMeta.webhook.label }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem v-if="!detailIsPeriodic">
                <XhDescriptionsLabel>{{ t('maguire.alerts.acked_by') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ detailIncident.ackedBy ?? '-' }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem v-if="!detailIsPeriodic">
                <XhDescriptionsLabel>{{ t('maguire.alerts.resolved_at') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ formatDate(detailIncident.resolvedAtUtc) }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem v-if="!detailIsPeriodic" :span="detailDispatchMeta?.webhook ? 1 : 2">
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

<style scoped>
.mg-tab-label {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-tab-count {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-inline-size: 1.25rem;
  padding-inline: var(--xh-space-1_5);
  block-size: 1.25rem;
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-radius-full);
}

.mg-tab-count--danger {
  color: var(--xh-fg-danger);
  background-color: color-mix(in oklab, var(--xh-fg-danger) 14%, transparent);
}

.mg-alerts-tab-panel:not([hidden]) {
  gap: var(--xh-space-3);
  padding-block-start: var(--xh-space-3);
  min-block-size: 0;
}

.mg-subbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-subbar-actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-section-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
  min-inline-size: 0;
}

.mg-section-head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-section-head-copy {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0_5);
}

.mg-section-heading {
  margin: 0;
  font-size: var(--xh-font-size-md);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-section-sub {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-filter-bar--grow {
  flex: 1 1 20rem;
}

.mg-filter-input {
  flex: 1 1 14rem;
  max-inline-size: 20rem;
}

.mg-filter-select {
  flex: 0 0 9.5rem;
}

.mg-filter-select-wide {
  flex: 0 0 12.5rem;
}

.mg-muted-text {
  color: var(--xh-fg-muted);
  font-size: var(--xh-text-caption-size);
}

:deep(.mg-badges-wrap) {
  flex-wrap: wrap;
}

:deep(.mg-formula-text) {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-default);
}

/* 弹窗内部布局 */
.mg-modal-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
}

.mg-step-block {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2_5);
}

.mg-step-block--highlight {
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem solid var(--xh-border-default);
  border-radius: var(--xh-shape-inset);
}

.mg-step-head-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-step-header {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  color: var(--xh-fg-default);
}

.mg-step-badge {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  inline-size: 1.375rem;
  block-size: 1.375rem;
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-on-brand);
  background-color: var(--xh-bg-brand);
  border-radius: var(--xh-radius-full);
}

.mg-step-title {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-inline-hint {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-kind-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(7.75rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-kind-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
  align-items: flex-start;
  padding: var(--xh-space-2_5) var(--xh-space-3);
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.mg-kind-card:hover {
  border-color: var(--xh-border-default);
  background-color: var(--xh-bg-subtle);
}

.mg-kind-card--active {
  border-color: var(--xh-fg-brand);
  background-color: var(--xh-bg-brand-subtle);
}

.mg-kind-card__icon {
  color: var(--xh-fg-muted);
}

.mg-kind-card--active .mg-kind-card__icon {
  color: var(--xh-fg-brand);
}

.mg-kind-card__title {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  line-height: 1.35;
}

.mg-sentence-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-sentence-row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-sentence-text {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-default);
}

.mg-sentence-arrow {
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-muted);
}

.mg-inline-num {
  inline-size: 5.5rem;
}

.mg-inline-num-wide {
  inline-size: 7.5rem;
}

.mg-inline-select {
  inline-size: 6.75rem;
}

.mg-unit-pill {
  display: inline-flex;
  align-items: center;
  padding: var(--xh-space-0_5) var(--xh-space-2);
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-radius-sm);
}

.mg-sentence-hint {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

/* 通道多选绑定清单 */
.mg-channel-empty {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-3);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem dashed var(--xh-border-default);
  border-radius: var(--xh-shape-inset);
}

.mg-bind-list {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
}

.mg-bind-item {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--xh-space-2) var(--xh-space-3);
  cursor: pointer;
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.mg-bind-item:hover {
  border-color: var(--xh-border-default);
}

.mg-bind-item--active {
  border-color: var(--xh-fg-brand);
  background-color: var(--xh-bg-brand-subtle);
}

.mg-bind-item--disabled {
  opacity: 0.72;
}

.mg-bind-item__name {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-bind-item__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
  min-inline-size: 0;
}

.mg-bind-item__target {
  max-inline-size: 16rem;
  overflow: hidden;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-kind-pill {
  display: inline-flex;
  align-items: center;
  padding: var(--xh-space-0_5) var(--xh-space-1_5);
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  border-radius: var(--xh-radius-full);
}

.mg-kind-pill--in_app {
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-subtle);
}

.mg-kind-pill--email {
  color: var(--xh-fg-brand);
  background-color: var(--xh-bg-brand-subtle);
}

.mg-kind-pill--webhook {
  color: var(--xh-fg-success);
  background-color: color-mix(in oklab, var(--xh-fg-success) 12%, transparent);
}

.mg-kind-pill--off {
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-subtle);
}

.mg-kind-pill--warn {
  color: var(--xh-fg-warning);
  background-color: color-mix(in oklab, var(--xh-fg-warning) 16%, transparent);
}

.mg-default-channels-tip {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-bind-item__action {
  padding-inline: var(--xh-space-1_5);
}

.mg-platform-presets {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
  padding: var(--xh-space-2_5) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-platform-presets__label {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-platform-presets__list {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
}

:deep(.mg-channel-name-text) {
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-legacy-note {
  margin: 0;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-warning);
}

.mg-frequency-row {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: flex-start;
}

.mg-custom-interval {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-test-dialog {
  max-inline-size: 42rem;
}

.mg-test-preview-box {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
}

.mg-test-preview-pre {
  margin: 0;
  padding: var(--xh-space-2_5) var(--xh-space-3);
  max-block-size: 20rem;
  overflow: auto;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  line-height: 1.5;
  color: var(--xh-fg-default);
  white-space: pre-wrap;
  word-break: break-word;
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-switch-row {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding-block-start: var(--xh-space-2);
  border-block-start: 0.0625rem solid var(--xh-border-subtle);
}

.mg-switch-label {
  font-size: var(--xh-text-secondary-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-confirm-text {
  margin: 0;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-default);
}
</style>
