<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import { Icon } from '@iconify/vue'
import { XhButton } from '@xihan-ui/vue'
import { computed, nextTick, ref } from 'vue'
import { useI18n } from 'vue-i18n'

/**
 * 可复用的自定义通知内容与卡片模板编辑器：提供 19 个标准变量胶囊插入、5 套常用平台预设与实时渲染校验预览
 */
defineOptions({ name: 'NotificationTemplateEditor' })

const props = withDefaults(defineProps<{
  /** 当前模板文本 */
  modelValue: string
  /** 留空时的默认回退说明文案 */
  defaultHint?: string
  /** 文本域行数 */
  rows?: number
  /** 可选自定义占位提示 */
  placeholder?: string
}>(), {
  defaultHint: '',
  rows: 7,
  placeholder: '',
})

const emit = defineEmits<{
  'update:modelValue': [value: string]
}>()

const { t } = useI18n()
const textareaRef = ref<HTMLTextAreaElement | null>(null)

const variableGroups = computed(() => [
  {
    id: 'basic' as TemplateVariableGroup,
    title: t('maguire.alerts.tpl_group_basic'),
    items: NOTIFICATION_TEMPLATE_VARIABLES.filter(item => item.group === 'basic'),
  },
  {
    id: 'runtime' as TemplateVariableGroup,
    title: t('maguire.alerts.tpl_group_runtime'),
    items: NOTIFICATION_TEMPLATE_VARIABLES.filter(item => item.group === 'runtime'),
  },
  {
    id: 'alert' as TemplateVariableGroup,
    title: t('maguire.alerts.tpl_group_alert'),
    items: NOTIFICATION_TEMPLATE_VARIABLES.filter(item => item.group === 'alert'),
  },
])

const preview = computed(() => renderNotificationTemplate(props.modelValue))

const effectiveDefaultHint = computed(() =>
  props.defaultHint || t('maguire.alerts.tpl_default_hint'),
)

const effectivePlaceholder = computed(() =>
  props.placeholder || t('maguire.alerts.tpl_textarea_placeholder'),
)

/** 格式化变量占位符文案供模板胶囊展示 */
function formatVarToken(key: string): string {
  return `{{${key}}}`
}

/** 处理文本域原生输入并同步给父组件 */
function onInput(event: Event): void {
  const target = event.target as HTMLTextAreaElement
  emit('update:modelValue', target.value)
}

/** 一键套用内置预设模板并聚焦编辑器 */
function applyPreset(content: string): void {
  emit('update:modelValue', content)
  void nextTick(() => {
    textareaRef.value?.focus()
  })
}

/** 清空模板，恢复沿用通道默认模板或系统默认格式 */
function clearTemplate(): void {
  emit('update:modelValue', '')
}

/** 点击变量胶囊，在文本域当前光标处（或末尾）插入 `{{变量名}}` */
function insertVariable(variableKey: string): void {
  const el = textareaRef.value
  const start = el ? el.selectionStart : null
  const end = el ? el.selectionEnd : null
  const { nextValue, nextCursor } = insertVariableAtCursor(props.modelValue, variableKey, start, end)
  emit('update:modelValue', nextValue)
  // DOM 更新后恢复焦点并把光标移动到插入的变量之后，方便连续点击拼装
  void nextTick(() => {
    if (!textareaRef.value)
      return
    textareaRef.value.focus()
    textareaRef.value.setSelectionRange(nextCursor, nextCursor)
  })
}
</script>

<script lang="ts">
export type TemplateVariableGroup = 'basic' | 'runtime' | 'alert'

export interface TemplateVariableDef {
  key: string
  group: TemplateVariableGroup
  labelKey: string
}

export type TemplatePresetId = 'plain_text' | 'feishu_card' | 'dingtalk_markdown' | 'wecom_markdown' | 'pushplus_markdown'

export interface TemplatePresetDef {
  id: TemplatePresetId
  labelKey: string
  icon: string
  content: string
}

export interface TemplateRenderResult {
  rendered: string
  isJsonCandidate: boolean
  jsonValid: boolean
  jsonError: string
}

/** 后端支持的 19 个标准通知模板变量（与 MaguireAlertEvaluatorJob.BuildSampleVariables 严格对齐） */
export const NOTIFICATION_TEMPLATE_VARIABLES: readonly TemplateVariableDef[] = [
  { key: 'runtimeCode', group: 'basic', labelKey: 'maguire.alerts.tpl_var_runtimeCode' },
  { key: 'ruleName', group: 'basic', labelKey: 'maguire.alerts.tpl_var_ruleName' },
  { key: 'ruleKind', group: 'basic', labelKey: 'maguire.alerts.tpl_var_ruleKind' },
  { key: 'severity', group: 'basic', labelKey: 'maguire.alerts.tpl_var_severity' },
  { key: 'generatedAtUtc', group: 'basic', labelKey: 'maguire.alerts.tpl_var_generatedAtUtc' },
  { key: 'healthState', group: 'runtime', labelKey: 'maguire.alerts.tpl_var_healthState' },
  { key: 'activeWorkers', group: 'runtime', labelKey: 'maguire.alerts.tpl_var_activeWorkers' },
  { key: 'activeRuns', group: 'runtime', labelKey: 'maguire.alerts.tpl_var_activeRuns' },
  { key: 'queueWaitMs', group: 'runtime', labelKey: 'maguire.alerts.tpl_var_queueWaitMs' },
  { key: 'succeededTasks', group: 'runtime', labelKey: 'maguire.alerts.tpl_var_succeededTasks' },
  { key: 'deadTasks', group: 'runtime', labelKey: 'maguire.alerts.tpl_var_deadTasks' },
  { key: 'windowCallsTotal', group: 'alert', labelKey: 'maguire.alerts.tpl_var_windowCallsTotal' },
  { key: 'windowCallsFailed', group: 'alert', labelKey: 'maguire.alerts.tpl_var_windowCallsFailed' },
  { key: 'failureRatePercent', group: 'alert', labelKey: 'maguire.alerts.tpl_var_failureRatePercent' },
  { key: 'windowMinutes', group: 'alert', labelKey: 'maguire.alerts.tpl_var_windowMinutes' },
  { key: 'occurrenceCount', group: 'alert', labelKey: 'maguire.alerts.tpl_var_occurrenceCount' },
  { key: 'summaryText', group: 'alert', labelKey: 'maguire.alerts.tpl_var_summaryText' },
  { key: 'incidentId', group: 'alert', labelKey: 'maguire.alerts.tpl_var_incidentId' },
  { key: 'targetKey', group: 'alert', labelKey: 'maguire.alerts.tpl_var_targetKey' },
]

/** 实时预览示例变量值（放在脚本常量中，避免污染 i18n 文案） */
export const NOTIFICATION_TEMPLATE_SAMPLE_VALUES: Readonly<Record<string, string>> = {
  runtimeCode: 'prod-cluster',
  ruleName: '生产域失败率超限',
  ruleKind: 'failure_rate',
  severity: 'warning',
  incidentId: '00000000-0000-0000-0000-000000000001',
  targetKey: 'failure_rate:prod-cluster',
  healthState: 'healthy',
  activeWorkers: '3',
  activeRuns: '2',
  queueWaitMs: '128.5',
  windowCallsTotal: '120',
  windowCallsFailed: '6',
  failureRatePercent: '5.0',
  succeededTasks: '480',
  deadTasks: '1',
  occurrenceCount: '1',
  windowMinutes: '5',
  summaryText: '运行域 prod-cluster：状态 healthy，在线节点 3，近 5 分钟调用 120 次（失败率 5.0%）。',
  generatedAtUtc: '2026-12-31T15:00:00Z',
}

/** 5 套内置外部通知模板预设 */
export const NOTIFICATION_TEMPLATE_PRESETS: readonly TemplatePresetDef[] = [
  {
    id: 'plain_text',
    labelKey: 'maguire.alerts.tpl_preset_plain',
    icon: 'lucide:align-left',
    content: [
      '[{{severity}}] {{ruleName}} ({{runtimeCode}})',
      '状态：{{healthState}} | 在线节点：{{activeWorkers}} | 活跃运行：{{activeRuns}}',
      '队列等待：{{queueWaitMs}} ms | 窗口调用：{{windowCallsTotal}}（失败 {{windowCallsFailed}}，{{failureRatePercent}}%）',
      '任务统计：成功 {{succeededTasks}}，死信 {{deadTasks}} | 累计次数：{{occurrenceCount}}',
      '摘要：{{summaryText}}',
      '时间：{{generatedAtUtc}}',
    ].join('\n'),
  },
  {
    id: 'feishu_card',
    labelKey: 'maguire.alerts.tpl_preset_feishu',
    icon: 'lucide:layout-template',
    content: JSON.stringify({
      msg_type: 'interactive',
      card: {
        header: {
          template: 'orange',
          title: {
            tag: 'plain_text',
            content: '[{{severity}}] {{ruleName}}',
          },
        },
        elements: [
          {
            tag: 'markdown',
            content: '**运行域**：{{runtimeCode}}\n**规则类型**：{{ruleKind}}（窗口 {{windowMinutes}} 分钟）\n**摘要**：{{summaryText}}',
          },
          {
            tag: 'div',
            fields: [
              {
                is_short: true,
                text: {
                  tag: 'lark_md',
                  content: '**健康状态**：{{healthState}}',
                },
              },
              {
                is_short: true,
                text: {
                  tag: 'lark_md',
                  content: '**在线节点**：{{activeWorkers}}',
                },
              },
              {
                is_short: true,
                text: {
                  tag: 'lark_md',
                  content: '**失败率**：{{failureRatePercent}}% ({{windowCallsFailed}}/{{windowCallsTotal}})',
                },
              },
              {
                is_short: true,
                text: {
                  tag: 'lark_md',
                  content: '**队列等待**：{{queueWaitMs}} ms',
                },
              },
            ],
          },
          {
            tag: 'note',
            elements: [
              {
                tag: 'plain_text',
                content: '事件 {{incidentId}} · 累计 {{occurrenceCount}} 次 · {{generatedAtUtc}}',
              },
            ],
          },
        ],
      },
    }, null, 2),
  },
  {
    id: 'dingtalk_markdown',
    labelKey: 'maguire.alerts.tpl_preset_dingtalk',
    icon: 'lucide:message-square-text',
    content: JSON.stringify({
      msgtype: 'markdown',
      markdown: {
        title: '[{{severity}}] {{runtimeCode}} - {{ruleName}}',
        text: '### [{{severity}}] {{ruleName}}\n\n- **运行域**：{{runtimeCode}}\n- **健康状态**：{{healthState}}（在线节点 {{activeWorkers}} / 活跃运行 {{activeRuns}}）\n- **近 {{windowMinutes}} 分钟调用**：{{windowCallsTotal}} 次，失败 {{windowCallsFailed}} 次（{{failureRatePercent}}%）\n- **队列等待 / 死信**：{{queueWaitMs}} ms / {{deadTasks}}\n- **摘要**：{{summaryText}}\n\n> {{generatedAtUtc}}',
      },
    }, null, 2),
  },
  {
    id: 'wecom_markdown',
    labelKey: 'maguire.alerts.tpl_preset_wecom',
    icon: 'lucide:messages-square',
    content: JSON.stringify({
      msgtype: 'markdown',
      markdown: {
        content: '### [{{severity}}] {{ruleName}}\n> 运行域：<font color="info">{{runtimeCode}}</font>\n> 健康状态：{{healthState}} | 在线节点：{{activeWorkers}} | 活跃运行：{{activeRuns}}\n> 窗口调用：{{windowCallsTotal}} 次（失败 {{windowCallsFailed}}，失败率 {{failureRatePercent}}%）\n> 队列等待：{{queueWaitMs}} ms | 成功任务：{{succeededTasks}} | 死信：{{deadTasks}}\n> 摘要：{{summaryText}}\n> 时间：{{generatedAtUtc}}',
      },
    }, null, 2),
  },
  {
    id: 'pushplus_markdown',
    labelKey: 'maguire.alerts.tpl_preset_pushplus',
    icon: 'lucide:message-circle',
    content: JSON.stringify({
      token: 'YOUR_PUSHPLUS_TOKEN',
      title: '[{{runtimeCode}}] {{ruleName}}',
      content: '### {{ruleName}}\n- 运行域：{{runtimeCode}}（{{healthState}}）\n- 在线节点：{{activeWorkers}} · 活跃运行：{{activeRuns}}\n- 任务统计：成功 {{succeededTasks}} / 死信 {{deadTasks}} · 队列等待：{{queueWaitMs}} ms\n- 近 {{windowMinutes}} 分钟调用：{{windowCallsTotal}} 次（失败率 {{failureRatePercent}}%）\n- 摘要：{{summaryText}}\n- 时间：{{generatedAtUtc}}',
      template: 'markdown',
    }, null, 2),
  },
]

/** 根据预设 ID 获取内置模板内容，供发送通道预设按钮与默认通道初始化直接复用 */
export function getTemplatePresetContent(id: TemplatePresetId): string {
  return NOTIFICATION_TEMPLATE_PRESETS.find(item => item.id === id)?.content ?? ''
}

const PLACEHOLDER_RE = /\{\{\s*(\w+)\s*\}\}/g
const JSON_ARRAY_PREFIX_RE = /^\[\s*(?:\{(?!\{)|["[\]]|true\b|false\b|null\b|-?\d)/

/** 判断模板文本是否应视为 JSON 卡片候选（避免把 `{{var}}` 或 `[warning]` 误判为 JSON） */
function isJsonTemplateCandidate(trimmedStart: string): boolean {
  if (trimmedStart.startsWith('{') && !trimmedStart.startsWith('{{'))
    return true
  if (trimmedStart.startsWith('[') && !trimmedStart.startsWith('[{{'))
    return JSON_ARRAY_PREFIX_RE.test(trimmedStart)
  return false
}

/** 将字符串转义为可安全嵌入 JSON 字符串字面量的片段（不带外层双引号） */
function escapeJsonStringValue(value: string): string {
  return JSON.stringify(value).slice(1, -1)
}

/** 渲染通知模板并在 JSON 卡片场景自动做 JSON 转义与语法校验（与后端 RenderJsonAwareTemplate 对齐） */
export function renderNotificationTemplate(
  template: string,
  variables: Readonly<Record<string, string>> = NOTIFICATION_TEMPLATE_SAMPLE_VALUES,
): TemplateRenderResult {
  const source = template ?? ''
  // 空模板直接返回空状态，交由调用方提示默认回退策略
  if (!source.trim()) {
    return {
      rendered: '',
      isJsonCandidate: false,
      jsonValid: false,
      jsonError: '',
    }
  }

  const isJsonCandidate = isJsonTemplateCandidate(source.trimStart())

  // JSON 候选模板先转义变量值，避免引号或换行破坏卡片语法
  const rendered = source.replace(PLACEHOLDER_RE, (match, key: string) => {
    if (!Object.hasOwn(variables, key))
      return match
    const rawValue = variables[key] ?? ''
    return isJsonCandidate
      ? escapeJsonStringValue(rawValue)
      : rawValue
  })

  if (!isJsonCandidate) {
    return {
      rendered,
      isJsonCandidate: false,
      jsonValid: false,
      jsonError: '',
    }
  }

  // 解析校验渲染后的 JSON，供预览区实时提示卡片合法性
  try {
    const parsed: unknown = JSON.parse(rendered)
    return {
      rendered: JSON.stringify(parsed, null, 2),
      isJsonCandidate: true,
      jsonValid: true,
      jsonError: '',
    }
  }
  catch (error) {
    return {
      rendered,
      isJsonCandidate: true,
      jsonValid: false,
      jsonError: error instanceof Error
        ? error.message
        : String(error),
    }
  }
}

/** 在指定光标区间插入 `{{变量名}}` 并计算插入后的光标位置 */
export function insertVariableAtCursor(
  current: string,
  variableKey: string,
  selectionStart: number | null,
  selectionEnd: number | null,
): { nextValue: string, nextCursor: number } {
  const token = `{{${variableKey}}}`
  const safeStart = selectionStart === null
    ? current.length
    : Math.max(0, Math.min(selectionStart, current.length))
  const safeEnd = selectionEnd === null
    ? safeStart
    : Math.max(safeStart, Math.min(selectionEnd, current.length))
  const nextValue = `${current.slice(0, safeStart)}${token}${current.slice(safeEnd)}`
  return {
    nextValue,
    nextCursor: safeStart + token.length,
  }
}
</script>

<template>
  <div class="mg-tpl-editor">
    <!-- 预设快捷栏 -->
    <div class="mg-tpl-toolbar">
      <div class="mg-tpl-presets">
        <XhButton
          v-for="preset in NOTIFICATION_TEMPLATE_PRESETS"
          :key="preset.id"
          type="button"
          size="sm"
          variant="outline"
          @click="applyPreset(preset.content)"
        >
          <Icon :icon="preset.icon" width="13" height="13" />
          {{ t(preset.labelKey) }}
        </XhButton>
      </div>
      <XhButton
        v-if="modelValue.trim().length > 0"
        type="button"
        size="sm"
        variant="ghost"
        tone="neutral"
        @click="clearTemplate"
      >
        <Icon icon="lucide:rotate-ccw" width="13" height="13" />
        {{ t('maguire.alerts.tpl_clear_btn') }}
      </XhButton>
    </div>

    <!-- 可点击插入的变量胶囊 -->
    <div class="mg-tpl-vars">
      <p class="mg-tpl-vars-hint">
        <Icon icon="lucide:sparkles" width="13" height="13" />
        <span>{{ t('maguire.alerts.tpl_vars_hint') }}</span>
      </p>
      <div v-for="group in variableGroups" :key="group.id" class="mg-tpl-var-group">
        <span class="mg-tpl-var-group__title">{{ group.title }}</span>
        <div class="mg-tpl-var-list">
          <button
            v-for="item in group.items"
            :key="item.key"
            type="button"
            class="mg-tpl-chip"
            :title="`{{${item.key}}}`"
            @click="insertVariable(item.key)"
          >
            <span class="mg-tpl-chip__label">{{ t(item.labelKey) }}</span>
            <code class="mg-tpl-chip__code">{{ formatVarToken(item.key) }}</code>
          </button>
        </div>
      </div>
    </div>

    <!-- 模板编辑文本域 -->
    <textarea
      ref="textareaRef"
      class="mg-tpl-textarea"
      :rows="rows"
      :value="modelValue"
      :placeholder="effectivePlaceholder"
      spellcheck="false"
      @input="onInput"
    />

    <!-- 实时渲染预览区 -->
    <div class="mg-tpl-preview">
      <div class="mg-tpl-preview__head">
        <span class="mg-tpl-preview__title">
          <Icon icon="lucide:eye" width="13" height="13" />
          {{ t('maguire.alerts.tpl_preview_title') }}
        </span>
        <span
          v-if="!modelValue.trim()"
          class="mg-tpl-status mg-tpl-status--neutral"
        >
          {{ t('maguire.alerts.tpl_status_default') }}
        </span>
        <span
          v-else-if="preview.isJsonCandidate && preview.jsonValid"
          class="mg-tpl-status mg-tpl-status--success"
        >
          <Icon icon="lucide:check-circle-2" width="12" height="12" />
          {{ t('maguire.alerts.tpl_status_json_valid') }}
        </span>
        <span
          v-else-if="preview.isJsonCandidate && !preview.jsonValid"
          class="mg-tpl-status mg-tpl-status--danger"
        >
          <Icon icon="lucide:alert-circle" width="12" height="12" />
          {{ t('maguire.alerts.tpl_status_json_invalid') }}
        </span>
        <span
          v-else
          class="mg-tpl-status mg-tpl-status--info"
        >
          {{ t('maguire.alerts.tpl_status_plain') }}
        </span>
      </div>

      <p v-if="!modelValue.trim()" class="mg-tpl-empty-hint">
        {{ effectiveDefaultHint }}
      </p>
      <template v-else>
        <p v-if="preview.isJsonCandidate && !preview.jsonValid" class="mg-tpl-json-err">
          {{ preview.jsonError }}
        </p>
        <pre class="mg-tpl-preview-pre">{{ preview.rendered }}</pre>
      </template>
    </div>
  </div>
</template>

<style scoped>
.mg-tpl-editor {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2_5);
}

.mg-tpl-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-tpl-presets {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-tpl-vars {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-2_5);
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-tpl-vars-hint {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-tpl-var-group {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-tpl-var-group__title {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-muted);
}

.mg-tpl-var-list {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
}

.mg-tpl-chip {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  padding: var(--xh-space-0_5) var(--xh-space-1_5);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
  cursor: pointer;
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-radius-sm);
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.mg-tpl-chip:hover {
  border-color: var(--xh-fg-brand);
  background-color: var(--xh-bg-brand-subtle);
}

.mg-tpl-chip__label {
  font-weight: var(--xh-font-weight-medium);
}

.mg-tpl-chip__code {
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-brand);
}

.mg-tpl-textarea {
  inline-size: 100%;
  min-block-size: 8.5rem;
  padding: var(--xh-space-2_5) var(--xh-space-3);
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  line-height: 1.55;
  color: var(--xh-fg-default);
  resize: vertical;
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-default);
  border-radius: var(--xh-shape-inset);
  outline: none;
  transition: border-color 0.15s ease;
}

.mg-tpl-textarea:focus {
  border-color: var(--xh-fg-brand);
}

.mg-tpl-textarea::placeholder {
  color: var(--xh-fg-muted);
}

.mg-tpl-preview {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1_5);
  padding: var(--xh-space-2_5) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-tpl-preview__head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-tpl-preview__title {
  display: inline-flex;
  gap: var(--xh-space-1_5);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-tpl-status {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  padding: var(--xh-space-0_5) var(--xh-space-2);
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  border-radius: var(--xh-radius-full);
}

.mg-tpl-status--neutral {
  color: var(--xh-fg-muted);
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
}

.mg-tpl-status--info {
  color: var(--xh-fg-brand);
  background-color: var(--xh-bg-brand-subtle);
}

.mg-tpl-status--success {
  color: var(--xh-fg-success);
  background-color: color-mix(in oklab, var(--xh-fg-success) 12%, transparent);
}

.mg-tpl-status--danger {
  color: var(--xh-fg-danger);
  background-color: color-mix(in oklab, var(--xh-fg-danger) 12%, transparent);
}

.mg-tpl-empty-hint {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-tpl-json-err {
  margin: 0;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-danger);
}

.mg-tpl-preview-pre {
  margin: 0;
  padding: var(--xh-space-2);
  max-block-size: 13rem;
  overflow: auto;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  line-height: 1.5;
  color: var(--xh-fg-default);
  white-space: pre-wrap;
  word-break: break-word;
  background-color: var(--xh-bg-surface);
  border: 0.0625rem solid var(--xh-border-subtle);
  border-radius: var(--xh-radius-sm);
}
</style>
