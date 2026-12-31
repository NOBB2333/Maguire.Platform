<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhButton,
  XhButtonLabel,
  XhButtonPrefix,
  XhButtonSuffix,
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhMenuRoot,
  XhSpinner,
  XhSwitch,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { XDataTable, XJsonBlock } from '~/components'
import { toast } from '~/composables'
import { copyToClipboard, formatFileSize } from '~/utils'
import {
  buildCSharpHttpClientSnippet,
  buildCurlCommand,
  buildPythonRequestsSnippet,
} from '../composables/http-trace-codegen'
import {
  formatDurationMs,
  isJsonPayload,
  statusCodeTone,
  toPrettyJson,
} from '../composables/maguire-helpers'

type TraceDetail = ResponseOf<'mg-traces.get'>

interface HeaderRow {
  name: string
  value: string
}

/**
 * 单次 HTTP 交互详情面板：供抓包检查器在抽屉模式与内联模式下共用
 */
defineOptions({ name: 'HttpTraceDetailPane' })

const props = withDefaults(defineProps<{
  /** 已加载的 HTTP 抓包详情 */
  detail: TraceDetail | null
  /** 是否正在加载详情 */
  loading?: boolean
  /** 内联模式下在面板顶部展示方法与状态码标题栏 */
  showHeader?: boolean
  /** 是否将 URL 按 percent 编码解码为可读文本（与外层工具栏双向同步） */
  decodeUrl?: boolean
}>(), {
  loading: false,
  showHeader: false,
  decodeUrl: false,
})

const emit = defineEmits<{
  'update:decodeUrl': [value: boolean]
}>()

const { t } = useI18n()

const detailTab = ref<'overview' | 'request' | 'response'>('overview')
const localDecodeUrl = ref(props.decodeUrl)

// 同步外层检查器工具栏传来的解码开关状态
watch(() => props.decodeUrl, (next) => {
  localDecodeUrl.value = next
})

/** 更新详情面板内 URL 解码开关并向上同步 */
function onToggleDecodeUrl(checked: boolean): void {
  localDecodeUrl.value = checked
  emit('update:decodeUrl', checked)
}

const displayUrl = computed(() =>
  props.detail
    ? formatTraceUrl(props.detail.url, localDecodeUrl.value)
    : '',
)

const displayFinalUrl = computed(() =>
  props.detail
    ? formatTraceUrl(props.detail.finalUrl || props.detail.url, localDecodeUrl.value)
    : '',
)

/** 切换抓包记录时重置详情页签为概览 */
watch(() => props.detail?.exchangeId, () => {
  detailTab.value = 'overview'
})

/** 转换请求/响应头字典为表格行 */
function toHeaderRows(map: Record<string, string> | undefined): HeaderRow[] {
  if (!map)
    return []
  return Object.entries(map)
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([name, value]) => ({ name, value }))
}

const requestHeaderRows = computed<HeaderRow[]>(() => toHeaderRows(props.detail?.requestHeaders))
const responseHeaderRows = computed<HeaderRow[]>(() => toHeaderRows(props.detail?.responseHeaders))

const copyMenuOptions = computed(() => [
  {
    label: t('maguire.traces.copy_curl'),
    value: 'curl',
  },
  {
    label: t('maguire.traces.copy_python'),
    value: 'python',
  },
  {
    label: t('maguire.traces.copy_csharp'),
    value: 'csharp',
  },
  {
    label: t('maguire.traces.copy_url'),
    value: 'url',
  },
])

/** 复制任意文本并弹提示 */
async function copyText(value: string | null | undefined, successMessage?: string): Promise<void> {
  if (!value)
    return
  const ok = await copyToClipboard(value)
  if (ok)
    toast.success(successMessage ?? t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 根据所选格式生成并复制请求代码片段或 URL */
function copyFormatted(format: string): void {
  if (!props.detail)
    return
  switch (format) {
    case 'curl':
      void copyText(buildCurlCommand(props.detail), t('maguire.traces.code_copied', { format: 'cURL' }))
      break
    case 'python':
      void copyText(buildPythonRequestsSnippet(props.detail), t('maguire.traces.code_copied', { format: 'Python' }))
      break
    case 'csharp':
      void copyText(buildCSharpHttpClientSnippet(props.detail), t('maguire.traces.code_copied', { format: 'C#' }))
      break
    case 'url':
      void copyText(props.detail.url)
      break
  }
}

/** 计算阶段耗时占比宽度，用于渲染 DevTools 风格时间轴条 */
function timingBarWidth(part: number | null | undefined, total: number | null | undefined): string {
  if (!part || !total || total <= 0)
    return '0%'
  const pct = Math.max(2, Math.min(100, Math.round((part / total) * 100)))
  return `${pct}%`
}

const headerColumns = computed<XDataTableColumn<HeaderRow>[]>(() => [
  {
    key: 'name',
    title: t('maguire.traces.header_name'),
    minWidth: 180,
    render: row => h('span', { class: 'mg-mono' }, row.name),
  },
  {
    key: 'value',
    title: t('maguire.traces.header_value'),
    minWidth: 240,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.value),
  },
])
</script>

<script lang="ts">
/** 按开关将 URL 解码为可读文本，遇到非法 percent 编码时安全回退原值 */
export function formatTraceUrl(rawUrl: string, decode: boolean): string {
  // 未开启解码或为空字符串时直接原样返回
  if (!decode || !rawUrl)
    return rawUrl
  try {
    return decodeURIComponent(rawUrl)
  }
  catch {
    // 含非法 % 序列时回退原始 URL，避免渲染抛错
    return rawUrl
  }
}
</script>

<template>
  <div class="mg-drawer-stack xh-loading-stage mg-trace-detail-pane" :class="{ 'is-loading': props.loading }">
    <div class="xh-loading-stage__veil">
      <XhSpinner />
    </div>

    <template v-if="props.detail">
      <div v-if="props.showHeader" class="mg-trace-detail-head">
        <XhTagRoot variant="subtle" size="sm" :tone="statusCodeTone(props.detail.statusCode)">
          <XhTagLabel>{{ props.detail.method }} {{ props.detail.statusCode ?? t('maguire.traces.status_error') }}</XhTagLabel>
        </XhTagRoot>
        <strong class="mg-trace-detail-title">{{ t('maguire.traces.detail_title') }}</strong>
        <span class="mg-mono mg-trace-detail-id">{{ props.detail.exchangeId }}</span>
      </div>

      <div class="mg-trace-url-bar">
        <code class="mg-mono mg-trace-url-text">{{ displayUrl }}</code>
        <div class="mg-trace-url-actions">
          <label class="mg-trace-decode-switch">
            <XhSwitch
              :checked="localDecodeUrl"
              size="sm"
              @update:checked="checked => onToggleDecodeUrl(Boolean(checked))"
            />
            <span>{{ t('maguire.traces.decode_url') }}</span>
          </label>
          <XhButton size="sm" variant="outline" @click="copyFormatted('curl')">
            <XhButtonPrefix>
              <Icon icon="lucide:terminal" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.traces.copy_curl') }}</XhButtonLabel>
          </XhButton>
          <XhMenuRoot
            trigger-as-child
            :collection="copyMenuOptions"
            placement="bottom-end"
            @item-select="(details: { value: string }) => copyFormatted(details.value)"
          >
            <template #trigger>
              <XhButton size="sm" variant="subtle">
                <XhButtonLabel>{{ t('maguire.traces.copy_code') }}</XhButtonLabel>
                <XhButtonSuffix>
                  <Icon icon="lucide:chevron-down" width="14" height="14" />
                </XhButtonSuffix>
              </XhButton>
            </template>
          </XhMenuRoot>
        </div>
      </div>

      <XhTabsRoot v-model:value="detailTab" variant="line">
        <XhTabsList>
          <XhTabsTrigger value="overview">
            {{ t('maguire.traces.tab_overview') }}
          </XhTabsTrigger>
          <XhTabsTrigger value="request">
            {{ t('maguire.traces.tab_request') }}
          </XhTabsTrigger>
          <XhTabsTrigger value="response">
            {{ t('maguire.traces.tab_response') }}
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="overview" class="mg-tab-body">
          <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
            <XhDescriptionsItem :span="2">
              <XhDescriptionsLabel>{{ t('maguire.traces.final_url') }}</XhDescriptionsLabel>
              <XhDescriptionsValue class="mg-mono">
                {{ displayFinalUrl }}
              </XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.traces.scheme_protocol') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ props.detail.scheme || '-' }} / {{ props.detail.protocolVersion || '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.traces.remote_ip') }}</XhDescriptionsLabel>
              <XhDescriptionsValue class="mg-mono">
                {{ props.detail.remoteIp || '-' }}
              </XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.traces.worker') }}</XhDescriptionsLabel>
              <XhDescriptionsValue class="mg-mono">
                {{ props.detail.workerId || '-' }}
              </XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.traces.worker_host_ip') }}</XhDescriptionsLabel>
              <XhDescriptionsValue class="mg-mono">
                {{ props.detail.workerHost || '-' }} / {{ props.detail.workerIp || '-' }}
                <template v-if="props.detail.partitionId !== null && props.detail.partitionId !== undefined">
                  · P{{ props.detail.partitionId }}
                </template>
              </XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.traces.request_size') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ props.detail.requestBytes !== null && props.detail.requestBytes !== undefined ? formatFileSize(props.detail.requestBytes) : '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.traces.response_size') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ props.detail.responseBytes !== null && props.detail.responseBytes !== undefined ? formatFileSize(props.detail.responseBytes) : '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem v-if="props.detail.errorCategory || props.detail.errorMessage" :span="2">
              <XhDescriptionsLabel>{{ t('maguire.traces.error') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>
                {{ props.detail.errorCategory || '' }} {{ props.detail.errorMessage || '' }}
              </XhDescriptionsValue>
            </XhDescriptionsItem>
          </XhDescriptionsRoot>

          <div class="mg-timing-card">
            <div class="mg-timing-head">
              <strong>{{ t('maguire.traces.timing_breakdown') }}</strong>
              <span class="mg-mono">{{ formatDurationMs(props.detail.durationMs) }}</span>
            </div>
            <div class="mg-timing-row">
              <span class="mg-timing-label">{{ t('maguire.traces.timing_admission') }}</span>
              <div class="mg-timing-track">
                <div class="mg-timing-bar mg-timing-bar--wait" :style="{ inlineSize: timingBarWidth(props.detail.admissionWaitMs, props.detail.durationMs) }" />
              </div>
              <span class="mg-mono">{{ formatDurationMs(props.detail.admissionWaitMs) }}</span>
            </div>
            <div class="mg-timing-row">
              <span class="mg-timing-label">{{ t('maguire.traces.timing_connect') }}</span>
              <div class="mg-timing-track">
                <div class="mg-timing-bar mg-timing-bar--connect" :style="{ inlineSize: timingBarWidth(props.detail.connectHeadersMs, props.detail.durationMs) }" />
              </div>
              <span class="mg-mono">{{ formatDurationMs(props.detail.connectHeadersMs) }}</span>
            </div>
            <div class="mg-timing-row">
              <span class="mg-timing-label">{{ t('maguire.traces.timing_body') }}</span>
              <div class="mg-timing-track">
                <div class="mg-timing-bar mg-timing-bar--body" :style="{ inlineSize: timingBarWidth(props.detail.bodyReadMs, props.detail.durationMs) }" />
              </div>
              <span class="mg-mono">{{ formatDurationMs(props.detail.bodyReadMs) }}</span>
            </div>
          </div>
        </XhTabsContent>

        <XhTabsContent value="request" class="mg-tab-body">
          <div class="mg-section-head">
            <strong>{{ t('maguire.traces.headers') }} ({{ requestHeaderRows.length }})</strong>
          </div>
          <XDataTable :columns="headerColumns" :data="requestHeaderRows" row-key="name" />

          <div class="mg-section-head">
            <div class="mg-cell-inline">
              <strong>{{ t('maguire.traces.body') }}</strong>
              <XhTagRoot v-if="props.detail.requestBodyTruncated" variant="subtle" size="sm" tone="warning">
                <XhTagLabel>{{ t('maguire.traces.truncated') }}</XhTagLabel>
              </XhTagRoot>
            </div>
            <XhButton
              v-if="props.detail.requestBody"
              size="sm"
              variant="outline"
              @click="copyText(props.detail.requestBody)"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:copy" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
            </XhButton>
          </div>
          <div v-if="!props.detail.requestBody" class="mg-empty-hint">
            {{ t('maguire.traces.empty_body') }}
          </div>
          <XJsonBlock
            v-else-if="isJsonPayload(props.detail.requestBody)"
            :raw="toPrettyJson(props.detail.requestBody)"
            :default-expanded-depth="2"
            max-height="24rem"
          />
          <pre v-else class="mg-code-pre">{{ props.detail.requestBody }}</pre>
        </XhTabsContent>

        <XhTabsContent value="response" class="mg-tab-body">
          <div class="mg-section-head">
            <strong>{{ t('maguire.traces.headers') }} ({{ responseHeaderRows.length }})</strong>
          </div>
          <XDataTable :columns="headerColumns" :data="responseHeaderRows" row-key="name" />

          <div class="mg-section-head">
            <div class="mg-cell-inline">
              <strong>{{ t('maguire.traces.body') }}</strong>
              <XhTagRoot v-if="props.detail.responseBodyTruncated" variant="subtle" size="sm" tone="warning">
                <XhTagLabel>{{ t('maguire.traces.truncated') }}</XhTagLabel>
              </XhTagRoot>
            </div>
            <XhButton
              v-if="props.detail.responseBody"
              size="sm"
              variant="outline"
              @click="copyText(props.detail.responseBody)"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:copy" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.common.copy') }}</XhButtonLabel>
            </XhButton>
          </div>
          <div v-if="!props.detail.responseBody" class="mg-empty-hint">
            {{ t('maguire.traces.empty_body') }}
          </div>
          <XJsonBlock
            v-else-if="isJsonPayload(props.detail.responseBody)"
            :raw="toPrettyJson(props.detail.responseBody)"
            :default-expanded-depth="2"
            max-height="28rem"
          />
          <pre v-else class="mg-code-pre">{{ props.detail.responseBody }}</pre>
        </XhTabsContent>
      </XhTabsRoot>
    </template>
  </div>
</template>

<style scoped>
.mg-trace-detail-pane {
  min-block-size: 0;
  min-inline-size: 0;
}

.mg-trace-detail-head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
}

.mg-trace-detail-title {
  font-size: var(--xh-font-size-sm);
  color: var(--xh-fg-default);
}

.mg-trace-detail-id {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  overflow-wrap: anywhere;
}

.mg-trace-url-bar {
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

.mg-trace-url-text {
  flex: 1 1 18rem;
  min-inline-size: 0;
  overflow-wrap: anywhere;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
}

.mg-trace-url-actions {
  display: flex;
  flex-shrink: 0;
  flex-wrap: nowrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-trace-decode-switch {
  display: inline-flex;
  flex-shrink: 0;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
  cursor: pointer;
}

.mg-timing-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-timing-head,
.mg-section-head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-timing-row {
  display: grid;
  grid-template-columns: 9rem minmax(0, 1fr) 5rem;
  gap: var(--xh-space-2);
  align-items: center;
  font-size: var(--xh-text-caption-size);
}

.mg-timing-label {
  color: var(--xh-fg-muted);
}

.mg-timing-track {
  block-size: var(--xh-space-2);
  overflow: hidden;
  background-color: var(--xh-bg-surface);
  border-radius: var(--xh-shape-inset);
}

.mg-timing-bar {
  block-size: 100%;
  border-radius: var(--xh-shape-inset);
}

.mg-timing-bar--wait {
  background-color: var(--xh-fg-warning);
}

.mg-timing-bar--connect {
  background-color: var(--xh-fg-info);
}

.mg-timing-bar--body {
  background-color: var(--xh-fg-success);
}
</style>
