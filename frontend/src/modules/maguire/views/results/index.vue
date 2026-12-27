<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { JsonRecord } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import {
  XhButton,
  XhButtonLabel,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerRoot,
  XhDrawerTitle,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XInput, XJsonBlock, XPageShell } from '~/components'
import { toastLoadFailed } from '~/composables'
import { mgDashboard, mgResults, mgRuns } from '~/contracts'
import { formatDate, formatFileSize } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  extractRecordList,
  formatCount,
  formatPercent,
  isActionableId,
  normalizeRunItem,
  pickNumber,
  pickString,
  statusTone,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type OutputStatsResp = ResponseOf<'mg-dashboard.output-stats'>

interface ResultRow {
  rowKey: string
  itemId: string
  schemaId: string
  businessKey: string
  createdAt: string
  preview: string
  raw: JsonRecord
}

/** 严格脱敏后的 CAS 资产行：绝不读取或展示底层对象存储 objectKey */
interface CasAssetRow {
  rowKey: string
  referenceId: string
  safeFileName: string
  sha256Digest: string
  lengthBytes: number
  availabilityState: string
}

const { t } = useI18n()
const ctx = useMaguireContext()
const reqGuard = createRequestGuard()

const loading = ref(false)
const coverage = ref<string | null>(null)
const activeTab = ref<'records' | 'assets'>('records')
const runId = ref('')
const businessKeyFilter = ref('')

const outputStats = ref<OutputStatsResp | null>(null)
const records = ref<ResultRow[]>([])
const assets = ref<CasAssetRow[]>([])

const payloadOpen = ref(false)
const activeRecord = ref<ResultRow | null>(null)

/** 初始化通过 `normalizeRunItem` 自动回填最新真实 runId，随后拉取产出统计、结果记录与脱敏资产 */
async function fetchAll(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const query = ctx.queryContext()
    if (!isActionableId(runId.value)) {
      const runsResp = await mgRuns.list({ ...query, limit: 1 })
      if (!reqGuard.isLatest(seq))
        return
      const firstEntry = extractRecordList(runsResp.data, ['items', 'runs', 'data'])[0]
      const normalizedRun = normalizeRunItem(firstEntry)
      if (normalizedRun)
        runId.value = normalizedRun.runId
    }

    const activeRun = runId.value.trim()
    const statsResp = await mgDashboard.outputStats({
      ...query,
      runId: isActionableId(activeRun)
        ? activeRun
        : null,
    })
    if (!reqGuard.isLatest(seq))
      return
    outputStats.value = statsResp
    coverage.value = statsResp.coverage

    if (!isActionableId(activeRun)) {
      records.value = []
      assets.value = []
      return
    }

    const [resResp, assetResp] = await Promise.all([
      mgResults.list({
        ...query,
        runId: activeRun,
        businessKey: businessKeyFilter.value.trim() || null,
        limit: 100,
      }),
      mgResults.assets({
        ...query,
        runId: activeRun,
        limit: 100,
      }),
    ])
    if (!reqGuard.isLatest(seq))
      return

    coverage.value = resResp.coverage
    records.value = extractRecordList(resResp.data, ['items', 'results', 'records', 'data']).map((item: JsonRecord, idx: number) => ({
      rowKey: pickString(item, ['itemId', 'resultId', 'id'], `res-${idx}`),
      itemId: pickString(item, ['itemId', 'resultId', 'id'], `res-${idx}`),
      schemaId: pickString(item, ['schemaId', 'itemType', 'schema'], '-'),
      businessKey: pickString(item, ['businessKey'], '-'),
      createdAt: pickString(item, ['committedAtUtc', 'createdAtUtc', 'createdAt'], ''),
      preview: JSON.stringify(item.payload ?? item.data ?? item).slice(0, 120),
      raw: item,
    }))

    assets.value = extractRecordList(assetResp.data, ['items', 'assets', 'files', 'data']).map((item: JsonRecord, idx: number) => ({
      rowKey: pickString(item, ['referenceId', 'id'], `asset-${idx}`),
      referenceId: pickString(item, ['referenceId', 'id'], '-'),
      safeFileName: pickString(item, ['safeFileName', 'fileName', 'name'], '-'),
      sha256Digest: pickString(item, ['sha256Digest', 'sha256', 'digest'], '-'),
      lengthBytes: pickNumber(item, ['lengthBytes', 'sizeBytes', 'length'], 0) ?? 0,
      availabilityState: pickString(item, ['availabilityState', 'state', 'status'], 'Available'),
    }))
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

/** 统一产出统计条指标（对齐宿主 OutputsSummaryDto） */
const kpiSummary = computed(() => {
  const raw = outputStats.value?.summary
  const validRecordCount = pickNumber(raw, ['validRecordCount'], records.value.length) ?? records.value.length
  const totalJsonBytes = pickNumber(raw, ['totalJsonBytes'], 0) ?? 0
  const fileReferenceCount = pickNumber(raw, ['fileReferenceCount'], assets.value.length) ?? assets.value.length
  const totalLogicalBytes = pickNumber(raw, ['totalLogicalBytes'], 0) ?? 0
  const deduplicatedPhysicalBytes = pickNumber(raw, ['deduplicatedPhysicalBytes'], 0) ?? 0
  const dedupSavingsBytes = pickNumber(raw, ['dedupSavingsBytes'], Math.max(0, totalLogicalBytes - deduplicatedPhysicalBytes)) ?? 0
  const savedPct = totalLogicalBytes > 0
    ? Math.max(0, (dedupSavingsBytes / totalLogicalBytes) * 100)
    : 0
  return {
    validRecordCount,
    totalJsonBytes,
    fileReferenceCount,
    deduplicatedPhysicalBytes,
    dedupSavingsBytes,
    savedPct,
  }
})

/** 打开 JSON 载荷抽屉 */
function inspectPayload(row: ResultRow): void {
  activeRecord.value = row
  payloadOpen.value = true
}

const recordColumns = computed<XDataTableColumn<ResultRow>[]>(() => [
  {
    key: 'itemId',
    title: t('maguire.results.item_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.itemId),
  },
  {
    key: 'schemaId',
    title: t('maguire.results.schema_id'),
    width: 150,
    render: row => renderTag(row.schemaId, 'info'),
  },
  {
    key: 'businessKey',
    title: t('maguire.failures.business_key'),
    minWidth: 130,
    ellipsis: true,
  },
  {
    key: 'preview',
    title: t('maguire.results.payload_preview'),
    minWidth: 220,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.preview),
  },
  {
    key: 'createdAt',
    title: t('maguire.common.created_at'),
    width: 156,
    render: row => formatDate(row.createdAt),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 108,
    fixed: 'right',
    render: row => h(XhButton, {
      size: 'sm',
      variant: 'subtle',
      onClick: () => inspectPayload(row),
    }, () => t('maguire.common.inspect')),
  },
])

const assetColumns = computed<XDataTableColumn<CasAssetRow>[]>(() => [
  {
    key: 'referenceId',
    title: t('maguire.results.reference_id'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.referenceId),
  },
  {
    key: 'safeFileName',
    title: t('maguire.results.safe_file_name'),
    minWidth: 180,
    ellipsis: true,
  },
  {
    key: 'sha256Digest',
    title: t('maguire.results.sha256'),
    minWidth: 200,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.sha256Digest),
  },
  {
    key: 'lengthBytes',
    title: t('maguire.results.length_bytes'),
    width: 120,
    align: 'right',
    render: row => formatFileSize(row.lengthBytes),
  },
  {
    key: 'availabilityState',
    title: t('maguire.results.availability'),
    width: 120,
    render: row => renderTag(row.availabilityState, statusTone(row.availabilityState)),
  },
])

watch(() => ctx.runtimeCode, () => {
  // 切换运行域时清空上一运行域的 runId、结果与详情抽屉
  runId.value = ''
  records.value = []
  assets.value = []
  outputStats.value = null
  payloadOpen.value = false
  activeRecord.value = null
  void fetchAll()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchAll()
})

onMounted(() => {
  void fetchAll()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.results.title')"
        :coverage="coverage"
        :show-range="false"
        :loading="loading"
      />
    </template>

    <div class="mg-page">
      <!-- 统一产出统计条 -->
      <section class="mg-kpi-grid" :aria-label="t('maguire.overview.viz_output_summary')">
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.overview.output_json_records') }}</span>
          <strong class="mg-tile__value">{{ formatCount(kpiSummary.validRecordCount) }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.overview.output_json_bytes') }}</span>
          <strong class="mg-tile__value">{{ formatFileSize(kpiSummary.totalJsonBytes) }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.overview.output_asset_files') }}</span>
          <strong class="mg-tile__value">{{ formatCount(kpiSummary.fileReferenceCount) }}</strong>
        </div>
        <div class="mg-tile">
          <span class="mg-tile__label">{{ t('maguire.overview.output_dedup_storage') }}</span>
          <strong class="mg-tile__value">{{ formatFileSize(kpiSummary.deduplicatedPhysicalBytes) }}</strong>
          <span class="mg-tile__meta">{{ t('maguire.results.dedup_savings') }}: {{ formatFileSize(kpiSummary.dedupSavingsBytes) }} ({{ formatPercent(kpiSummary.savedPct) }})</span>
        </div>
      </section>

      <MaguirePageCard
        icon="lucide:table-2"
        :title="t('maguire.results.explorer_title')"
        :subtitle="t('maguire.results.explorer_desc')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="runId"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.failures.run_id_placeholder')"
              @enter="fetchAll"
            />
            <XInput
              v-model:value="businessKeyFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.results.business_key_placeholder')"
              @enter="fetchAll"
            />
            <XhButton size="sm" variant="outline" @click="fetchAll">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XhTabsRoot v-model:value="activeTab" variant="line">
          <XhTabsList>
            <XhTabsTrigger value="records">
              {{ t('maguire.results.tab_records') }} ({{ records.length }})
            </XhTabsTrigger>
            <XhTabsTrigger value="assets">
              {{ t('maguire.results.tab_assets') }} ({{ assets.length }})
            </XhTabsTrigger>
            <XhTabsIndicator />
          </XhTabsList>

          <XhTabsContent value="records" class="mg-tab-body">
            <XDataTable
              :columns="recordColumns"
              :data="records"
              row-key="rowKey"
              :loading="loading"
            />
          </XhTabsContent>

          <XhTabsContent value="assets" class="mg-tab-body">
            <XDataTable
              :columns="assetColumns"
              :data="assets"
              row-key="rowKey"
              :loading="loading"
            />
          </XhTabsContent>
        </XhTabsRoot>
      </MaguirePageCard>
    </div>

    <XhDrawerRoot v-model:open="payloadOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.results.payload_drawer_title') }} · {{ activeRecord?.itemId }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <XJsonBlock v-if="activeRecord" :raw="toPrettyJson(activeRecord.raw)" :default-expanded-depth="3" max-height="36rem" />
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

.mg-kpi-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(13rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-tile {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  padding: var(--xh-space-3) var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-tile__label {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-tile__value {
  font-size: var(--xh-font-size-lg);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-tile__meta {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-success);
}

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 13rem;
}

.mg-tab-body {
  padding-block-start: var(--xh-space-3);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}
</style>
