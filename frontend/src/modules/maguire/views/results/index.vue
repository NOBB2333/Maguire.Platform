<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { DatasetColumnMeta } from '../../composables/dataset-metadata'
import type { JsonRecord } from '../../composables/maguire-helpers'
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
  XhMenuRoot,
  XhSwitch,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { renderTag, XDataTable, XInput, XJsonBlock, XSegmented, XSelect } from '~/components'
import { toast, toastLoadFailed } from '~/composables'
import { mgResults, mgRuns } from '~/contracts'
import { copyToClipboard, formatDate, formatFileSize } from '~/utils'
import HttpTraceInspector from '../../components/HttpTraceInspector.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import {
  buildColumnMetaMap,
  filterDatasetColumns,
  formatColumnLabel,
  formatColumnTooltip,
  formatDatasetCellValue,
  lookupColumnMeta,
  resolveValueMapLabel,
} from '../../composables/dataset-metadata'
import {
  buildSqlPreview,
  createRequestGuard,
  extractRecordList,
  formatCount,
  isActionableId,
  normalizeRunItem,
  pickNumber,
  pickString,
  statusTone,
  toPrettyJson,
  triggerTextDownload,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type DatasetSummary = ResponseOf<'mg-results.datasets'>['items'][number]
type DatasetDatabaseInfo = NonNullable<ResponseOf<'mg-results.datasets'>['database']>
type DatasetRecord = ResponseOf<'mg-results.dataset-records'>['items'][number]

interface FallbackResultRow {
  rowKey: string
  itemId: string
  schemaId: string
  businessKey: string
  createdAt: string
  preview: string
  raw: JsonRecord
}

interface CasAssetRow {
  rowKey: string
  referenceId: string
  safeFileName: string
  sha256Digest: string
  lengthBytes: number
  availabilityState: string
}

interface ProvenanceFieldRow {
  key: string
  label: string
  rawValue: string
  mappedLabel: string
  description: string
}

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const catalogGuard = createRequestGuard()
const recordsGuard = createRequestGuard()
const assetsGuard = createRequestGuard()

const loading = ref(false)
const recordsLoading = ref(false)
const assetsLoading = ref(false)
const exporting = ref<'csv' | 'jsonl' | null>(null)
const exportingDict = ref(false)
const coverage = ref<string | null>(null)
const activeTab = ref<'datasets' | 'assets'>('datasets')

const databaseInfo = ref<DatasetDatabaseInfo | null>(null)
const datasets = ref<DatasetSummary[]>([])
const selectedScopeKey = ref<string>('')
const catalogSearch = ref('')
const selectedSchemaId = ref<string>('')
const datasetColumns = ref<string[]>([])
const columnMetadata = ref<DatasetColumnMeta[]>([])
const visibleColumns = ref<string[]>([])
const columnPickerOpen = ref(false)
const columnSearch = ref('')
const showSemanticLabels = ref(true)
const records = ref<DatasetRecord[]>([])
const totalCount = ref(0)
const page = ref(1)
const pageSize = ref(20)
const latestOnly = ref(true)
const runIdFilter = ref('')
const keywordFilter = ref('')

// 无数据集时的按运行原始记录兜底
const fallbackRecords = ref<FallbackResultRow[]>([])
const fallbackPage = ref(1)
const fallbackPageSize = ref(10)
const assets = ref<CasAssetRow[]>([])
const assetsPage = ref(1)
const assetsPageSize = ref(10)

const modeOptions = computed<Array<{ label: string, value: 'datasets' | 'assets' }>>(() => [
  {
    value: 'datasets',
    label: `${t('maguire.results.tab_datasets')} (${datasets.value.length})`,
  },
  {
    value: 'assets',
    label: `${t('maguire.results.tab_assets')} (${assets.value.length})`,
  },
])

const selectedDataset = computed<DatasetSummary | null>(() =>
  datasets.value.find(item => item.schemaId === selectedSchemaId.value) ?? null,
)

const columnMetaMap = computed(() =>
  buildColumnMetaMap(columnMetadata.value.length > 0
    ? columnMetadata.value
    : selectedDataset.value?.columnMetadata),
)

const filteredPickerColumns = computed(() =>
  filterDatasetColumns(datasetColumns.value, columnMetaMap.value, columnSearch.value),
)

const hasDatasets = computed(() => datasets.value.length > 0)

const scopeOptions = computed<Array<{ label: string, value: string }>>(() => {
  const counts = new Map<string, { label: string, count: number }>()
  for (const ds of datasets.value) {
    const pkg = ds.packageId?.trim()
    const spider = ds.spiderId?.trim()
    const key = pkg
      ? `pkg:${pkg}`
      : spider
        ? `spider:${spider}`
        : ''
    if (!key)
      continue
    const baseLabel = pkg || spider || ''
    const current = counts.get(key)
    if (current)
      current.count += 1
    else
      counts.set(key, { label: baseLabel, count: 1 })
  }
  const items = Array.from(counts.entries())
    .sort((a, b) => a[1].label.localeCompare(b[1].label))
    .map(([value, info]) => ({
      value,
      label: `${info.label} (${info.count})`,
    }))
  return [
    {
      value: '',
      label: t('maguire.results.all_spiders_packages'),
    },
    ...items,
  ]
})

const selectedScopeFilter = computed<{ spiderId?: string, packageId?: string }>(() => {
  const key = selectedScopeKey.value
  if (key.startsWith('pkg:')) {
    return {
      packageId: key.slice(4),
    }
  }
  if (key.startsWith('spider:')) {
    return {
      spiderId: key.slice(7),
    }
  }
  return {}
})

const scopeFilteredDatasets = computed(() => {
  const { packageId, spiderId } = selectedScopeFilter.value
  if (packageId)
    return datasets.value.filter(ds => (ds.packageId || '').toLowerCase() === packageId.toLowerCase())
  if (spiderId)
    return datasets.value.filter(ds => (ds.spiderId || '').toLowerCase() === spiderId.toLowerCase())
  return datasets.value
})

const filteredDatasets = computed(() => {
  const kw = catalogSearch.value.trim().toLowerCase()
  if (!kw)
    return scopeFilteredDatasets.value
  return scopeFilteredDatasets.value.filter(ds =>
    (ds.displayName || '').toLowerCase().includes(kw)
    || ds.tableName.toLowerCase().includes(kw)
    || (ds.spiderId || '').toLowerCase().includes(kw)
    || (ds.packageId || '').toLowerCase().includes(kw),
  )
})

const dictionaryMenuOptions = computed(() => {
  const items = [
    {
      label: t('maguire.results.dict_export_md'),
      value: 'scope:markdown',
    },
    {
      label: t('maguire.results.dict_export_csv'),
      value: 'scope:csv',
    },
    {
      label: t('maguire.results.dict_export_json'),
      value: 'scope:json',
    },
  ]
  if (selectedDataset.value) {
    items.push({
      label: t('maguire.results.dict_export_table_md'),
      value: 'table:markdown',
    })
  }
  return items
})

const dbEngineLabel = computed(() => {
  const db = databaseInfo.value
  if (!db)
    return ''
  const engineText = db.serverVersion
    ? db.serverVersion.split(/\s+/).slice(0, 2).join(' ')
    : db.engine
  const location = db.schemaName
    ? `${db.databaseName} · ${db.schemaName}`
    : db.databaseName
  return `${engineText} (${location})`
})

const displayTableCount = computed(() =>
  databaseInfo.value?.tableCount ?? datasets.value.length,
)

const displayTotalRows = computed(() =>
  databaseInfo.value?.totalRowCount ?? datasets.value.reduce((sum, item) => sum + item.rowCount, 0),
)

const displayDatasetsTotalSize = computed(() =>
  databaseInfo.value?.datasetsTotalSizeBytes ?? datasets.value.reduce((sum, item) => sum + (item.totalSizeBytes || 0), 0),
)

const selectedDatasetMeta = computed(() => {
  const ds = selectedDataset.value
  if (!ds)
    return ''
  const parts = [ds.spiderId || '-']
  if (ds.packageId)
    parts.push(ds.packageId)
  parts.push(t('maguire.results.dataset_rows_label', {
    count: formatCount(ds.rowCount),
  }))
  const colCount = (ds.columnCount ?? 0) > 0
    ? (ds.columnCount ?? 0)
    : datasetColumns.value.length
  parts.push(t('maguire.results.dataset_cols_label', { count: colCount }))
  const totalSize = ds.totalSizeBytes ?? 0
  if (totalSize > 0) {
    parts.push(t('maguire.results.dataset_size_breakdown', {
      total: formatFileSize(totalSize),
      table: formatFileSize(ds.tableSizeBytes ?? 0),
      index: formatFileSize(ds.indexSizeBytes ?? 0),
    }))
  }
  return parts.join(' · ')
})

const pagedFallbackRecords = computed(() => {
  if (fallbackRecords.value.length <= 10)
    return fallbackRecords.value
  const start = (fallbackPage.value - 1) * fallbackPageSize.value
  return fallbackRecords.value.slice(start, start + fallbackPageSize.value)
})

const pagedAssets = computed(() => {
  if (assets.value.length <= 10)
    return assets.value
  const start = (assetsPage.value - 1) * assetsPageSize.value
  return assets.value.slice(start, start + assetsPageSize.value)
})

const sqlModalOpen = ref(false)

const provenanceOpen = ref(false)
const provenanceTab = ref<'fields' | 'trace'>('fields')
const fieldsViewMode = ref<'table' | 'json'>('table')
const activeRecord = ref<DatasetRecord | null>(null)
const activeFallback = ref<FallbackResultRow | null>(null)

const fieldsViewOptions = computed<Array<{ label: string, value: 'table' | 'json' }>>(() => [
  {
    value: 'table',
    label: t('maguire.results.fields_view_table'),
  },
  {
    value: 'json',
    label: t('maguire.results.fields_view_json'),
  },
])

const sqlPreviewText = computed(() =>
  buildSqlPreview(selectedDataset.value?.tableName, datasetColumns.value),
)

/** 加载数据集目录并同步刷新当前选中表的数据或原始结果兜底 */
async function fetchCatalog(): Promise<void> {
  const seq = catalogGuard.next()
  loading.value = true
  try {
    const query = ctx.queryContext()
    const dsResp = await mgResults.datasets({
      runtimeCode: query.runtimeCode,
      targetTenantId: query.targetTenantId,
    })
    if (!catalogGuard.isLatest(seq))
      return
    coverage.value = dsResp.coverage
    databaseInfo.value = dsResp.database ?? null
    datasets.value = dsResp.items

    if (selectedScopeKey.value && !scopeOptions.value.some(opt => opt.value === selectedScopeKey.value))
      selectedScopeKey.value = ''

    const candidates = scopeFilteredDatasets.value
    if (candidates.length > 0) {
      const stillExists = candidates.some(item => item.schemaId === selectedSchemaId.value)
      if (!stillExists)
        selectedSchemaId.value = candidates[0]!.schemaId
      await fetchDatasetRecords()
    }
    else {
      selectedSchemaId.value = ''
      records.value = []
      totalCount.value = 0
      datasetColumns.value = []
      await fetchFallbackResults()
    }
  }
  catch (error) {
    if (!catalogGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (catalogGuard.isLatest(seq))
      loading.value = false
  }
}

/** 按当前选中数据集加载真实动态字段表格记录 */
async function fetchDatasetRecords(): Promise<void> {
  if (!selectedSchemaId.value)
    return
  const seq = recordsGuard.next()
  recordsLoading.value = true
  try {
    const resp = await mgResults.datasetRecords({
      schemaId: selectedSchemaId.value,
      runtimeCode: ctx.runtimeCode,
      targetTenantId: ctx.normalizedTenantId,
      latestOnly: latestOnly.value,
      runId: isActionableId(runIdFilter.value)
        ? runIdFilter.value.trim()
        : null,
      keyword: keywordFilter.value.trim() || null,
      limit: pageSize.value,
      offset: (page.value - 1) * pageSize.value,
    })
    if (!recordsGuard.isLatest(seq))
      return
    coverage.value = resp.coverage
    const cols = resp.columns.length > 0
      ? resp.columns
      : (selectedDataset.value?.columns ?? [])
    columnMetadata.value = resp.columnMetadata ?? selectedDataset.value?.columnMetadata ?? []
    const changed = cols.join('|') !== datasetColumns.value.join('|')
    datasetColumns.value = cols
    if (changed || visibleColumns.value.length === 0)
      visibleColumns.value = cols.slice(0, 8)
    records.value = resp.items
    totalCount.value = resp.totalCount
  }
  catch (error) {
    if (!recordsGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (recordsGuard.isLatest(seq))
      recordsLoading.value = false
  }
}

/** 兜底：若当前运行域暂无 Dataset 目录，则按运行拉取原始结构化结果 */
async function fetchFallbackResults(): Promise<void> {
  const seq = recordsGuard.next()
  recordsLoading.value = true
  try {
    let targetRun = runIdFilter.value.trim()
    if (!isActionableId(targetRun)) {
      const runsResp = await mgRuns.list({
        ...ctx.queryContext(),
        limit: 1,
      })
      if (!recordsGuard.isLatest(seq))
        return
      const firstEntry = extractRecordList(runsResp.data, ['items', 'runs', 'data'])[0]
      const normalized = normalizeRunItem(firstEntry)
      if (normalized)
        targetRun = normalized.runId
    }
    if (!isActionableId(targetRun)) {
      fallbackRecords.value = []
      return
    }
    const resResp = await mgResults.list({
      ...ctx.queryContext(),
      runId: targetRun,
      businessKey: keywordFilter.value.trim() || null,
      limit: 100,
    })
    if (!recordsGuard.isLatest(seq))
      return
    coverage.value = resResp.coverage
    fallbackRecords.value = extractRecordList(resResp.data, ['items', 'results', 'records', 'data']).map((item: JsonRecord, idx: number) => ({
      rowKey: pickString(item, ['itemId', 'resultId', 'id'], `res-${idx}`),
      itemId: pickString(item, ['itemId', 'resultId', 'id'], `res-${idx}`),
      schemaId: pickString(item, ['schemaId', 'itemType', 'schema'], '-'),
      businessKey: pickString(item, ['businessKey'], '-'),
      createdAt: pickString(item, ['committedAtUtc', 'createdAtUtc', 'createdAt'], ''),
      preview: JSON.stringify(item.payload ?? item.data ?? item).slice(0, 120),
      raw: item,
    }))
  }
  catch (error) {
    if (!recordsGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (recordsGuard.isLatest(seq))
      recordsLoading.value = false
  }
}

/** 按当前 runId 或最新运行拉取 CAS 脱敏附件资产 */
async function fetchAssets(): Promise<void> {
  const seq = assetsGuard.next()
  assetsLoading.value = true
  try {
    let targetRun = runIdFilter.value.trim()
    if (!isActionableId(targetRun))
      targetRun = selectedDataset.value?.latestRunId ?? ''
    if (!isActionableId(targetRun)) {
      const runsResp = await mgRuns.list({
        ...ctx.queryContext(),
        limit: 1,
      })
      if (!assetsGuard.isLatest(seq))
        return
      const firstEntry = extractRecordList(runsResp.data, ['items', 'runs', 'data'])[0]
      targetRun = normalizeRunItem(firstEntry)?.runId ?? ''
    }
    if (!isActionableId(targetRun)) {
      assets.value = []
      return
    }
    const resp = await mgResults.assets({
      ...ctx.queryContext(),
      runId: targetRun,
      limit: 100,
    })
    if (!assetsGuard.isLatest(seq))
      return
    assets.value = extractRecordList(resp.data, ['items', 'assets', 'files', 'data']).map((item: JsonRecord, idx: number) => ({
      rowKey: pickString(item, ['referenceId', 'id'], `asset-${idx}`),
      referenceId: pickString(item, ['referenceId', 'id'], '-'),
      safeFileName: pickString(item, ['safeFileName', 'fileName', 'name'], '-'),
      sha256Digest: pickString(item, ['sha256Digest', 'sha256', 'digest'], '-'),
      lengthBytes: pickNumber(item, ['lengthBytes', 'sizeBytes', 'length'], 0) ?? 0,
      availabilityState: pickString(item, ['availabilityState', 'state', 'status'], 'Available'),
    }))
  }
  catch (error) {
    if (!assetsGuard.isLatest(seq))
      return
    toastLoadFailed(error)
  }
  finally {
    if (assetsGuard.isLatest(seq))
      assetsLoading.value = false
  }
}

/** 切换爬虫 / 制品包筛选并同步选中表 */
function handleScopeChange(value: string | number | Array<string | number> | null): void {
  const next = typeof value === 'string'
    ? value
    : ''
  selectedScopeKey.value = next
  const candidates = scopeFilteredDatasets.value
  if (candidates.length > 0 && !candidates.some(item => item.schemaId === selectedSchemaId.value)) {
    selectedSchemaId.value = candidates[0]!.schemaId
    page.value = 1
    visibleColumns.value = []
    columnMetadata.value = []
    columnSearch.value = ''
    columnPickerOpen.value = false
    void fetchDatasetRecords()
  }
}

/** 导出当前筛选范围或当前表的数据字典 */
async function exportDictionary(action: string): Promise<void> {
  const isTableOnly = action.startsWith('table:')
  const formatRaw = action.split(':')[1] ?? 'markdown'
  const format: 'markdown' | 'csv' | 'json' = formatRaw === 'csv' || formatRaw === 'json'
    ? formatRaw
    : 'markdown'
  if (isTableOnly && !selectedDataset.value)
    return

  exportingDict.value = true
  try {
    const resp = await mgResults.datasetDictionary({
      runtimeCode: ctx.runtimeCode,
      targetTenantId: ctx.normalizedTenantId,
      format,
      schemaId: isTableOnly
        ? selectedDataset.value?.schemaId
        : null,
      spiderId: isTableOnly
        ? null
        : (selectedScopeFilter.value.spiderId ?? null),
      packageId: isTableOnly
        ? null
        : (selectedScopeFilter.value.packageId ?? null),
    })
    if (resp.errorMessage) {
      toast.danger(resp.errorMessage)
      return
    }
    triggerTextDownload(resp.fileName, resp.content, resp.contentType)
    toast.success(t('maguire.results.export_done', { file: resp.fileName }))
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    exportingDict.value = false
  }
}

/** 去除左侧表目录中冗余的 datasets. 模式前缀，悬停提示与右侧详情仍保留完整限定表名 */
function shortDatasetTableName(tableName: string): string {
  // 仅剥离前导 datasets. 前缀，避免误伤包含同名片段的表名
  return tableName.startsWith('datasets.')
    ? tableName.slice('datasets.'.length)
    : tableName
}

/** 切换选中的数据集表并重置分页与列选择 */
function selectDataset(schemaId: string): void {
  if (!schemaId || schemaId === selectedSchemaId.value)
    return
  selectedSchemaId.value = schemaId
  page.value = 1
  visibleColumns.value = []
  columnMetadata.value = []
  columnSearch.value = ''
  columnPickerOpen.value = false
  void fetchDatasetRecords()
}

/** 执行筛选并回到第一页 */
function applyFilters(): void {
  page.value = 1
  void (hasDatasets.value
    ? fetchDatasetRecords()
    : fetchFallbackResults())
}

/** 切换动态列可见性，至少保留一列 */
function toggleColumnVisibility(column: string, checked: boolean): void {
  if (checked) {
    if (!visibleColumns.value.includes(column))
      visibleColumns.value = [...visibleColumns.value, column]
  }
  else if (visibleColumns.value.length > 1) {
    visibleColumns.value = visibleColumns.value.filter(item => item !== column)
  }
}

/** 一键全选当前数据集的所有列 */
function selectAllColumns(): void {
  visibleColumns.value = [...datasetColumns.value]
}

/** 仅显示前 8 个核心业务列 */
function selectCoreColumns(): void {
  visibleColumns.value = datasetColumns.value.slice(0, 8)
}

/** 重置列选择为默认前 8 列并清空搜索词 */
function resetDefaultColumns(): void {
  columnSearch.value = ''
  visibleColumns.value = datasetColumns.value.slice(0, 8)
}

/** 导出当前数据集为 CSV 或 JSONL */
async function exportDataset(format: 'csv' | 'jsonl'): Promise<void> {
  if (!selectedSchemaId.value)
    return
  exporting.value = format
  try {
    const resp = await mgResults.datasetExport({
      schemaId: selectedSchemaId.value,
      format,
      runtimeCode: ctx.runtimeCode,
      targetTenantId: ctx.normalizedTenantId,
      latestOnly: latestOnly.value,
      runId: isActionableId(runIdFilter.value)
        ? runIdFilter.value.trim()
        : null,
      keyword: keywordFilter.value.trim() || null,
    })
    if (resp.errorMessage) {
      toast.danger(resp.errorMessage)
      return
    }
    triggerTextDownload(resp.fileName, resp.content, resp.contentType)
    toast.success(t('maguire.results.export_done', { file: resp.fileName }))
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    exporting.value = null
  }
}

/** 复制 SQL 查库示例 */
async function copySql(): Promise<void> {
  const ok = await copyToClipboard(sqlPreviewText.value)
  if (ok)
    toast.success(t('maguire.common.copied'))
  else
    toast.warning(t('maguire.common.copy_failed'))
}

/** 打开数据集记录的溯源与抓包抽屉 */
function openProvenance(row: DatasetRecord): void {
  activeRecord.value = row
  activeFallback.value = null
  provenanceTab.value = 'fields'
  fieldsViewMode.value = 'table'
  provenanceOpen.value = true
}

/** 打开兜底原始记录抽屉 */
function openFallbackProvenance(row: FallbackResultRow): void {
  activeRecord.value = null
  activeFallback.value = row
  provenanceTab.value = 'fields'
  provenanceOpen.value = true
}

/** 构建整行点击属性，避免劫持文本选择与行内按钮点击 */
function datasetRowProps(row: DatasetRecord): Record<string, unknown> {
  return {
    class: 'mg-clickable-row',
    onClick: (event: MouseEvent) => {
      const target = event.target as HTMLElement | null
      if (target?.closest('button, a, input'))
        return
      if (window.getSelection()?.toString())
        return
      openProvenance(row)
    },
  }
}

/** 跳转到对应运行详情 */
function jumpToRun(runId: string | null | undefined): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

const dynamicColumns = computed<XDataTableColumn<DatasetRecord>[]>(() => {
  const activeCols = visibleColumns.value.length > 0
    ? datasetColumns.value.filter(col => visibleColumns.value.includes(col))
    : datasetColumns.value.slice(0, 8)

  const cols: XDataTableColumn<DatasetRecord>[] = activeCols.map((col) => {
    const meta = lookupColumnMeta(columnMetaMap.value, col)
    return {
      key: `f:${col}`,
      title: formatColumnLabel(col, meta, showSemanticLabels.value),
      titleTooltip: formatColumnTooltip(col, meta, t('maguire.results.enum_label')),
      minWidth: 150,
      ellipsis: true,
      render: row => formatDatasetCellValue(row.fields?.[col], meta, showSemanticLabels.value),
    }
  })

  cols.push(
    {
      key: 'collectedAtUtc',
      title: t('maguire.results.collected_at'),
      width: 156,
      render: row => formatDate(row.collectedAtUtc),
    },
    {
      key: 'actions',
      title: t('maguire.common.actions'),
      width: 96,
      fixed: 'right',
      render: row => h(XhButton, {
        size: 'sm',
        variant: 'subtle',
        onClick: () => openProvenance(row),
      }, () => t('maguire.results.provenance_btn')),
    },
  )
  return cols
})

const fallbackColumns = computed<XDataTableColumn<FallbackResultRow>[]>(() => [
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
      onClick: () => openFallbackProvenance(row),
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

const activeFieldEntries = computed(() =>
  Object.entries(activeRecord.value?.fields ?? {}),
)

const activeFieldRows = computed<ProvenanceFieldRow[]>(() =>
  activeFieldEntries.value.map(([key, val]) => {
    const meta = lookupColumnMeta(columnMetaMap.value, key)
    const rawValue = val === null || val === undefined || val === ''
      ? '-'
      : String(val)
    const mapped = resolveValueMapLabel(val, meta)
    return {
      key,
      label: meta?.label?.trim() || '',
      rawValue,
      mappedLabel: mapped ?? '',
      description: meta?.description?.trim() || '',
    }
  }),
)

const provenanceFieldColumns = computed<XDataTableColumn<ProvenanceFieldRow>[]>(() => [
  {
    key: 'key',
    title: t('maguire.results.field_col_name'),
    minWidth: 180,
    ellipsis: true,
    render: row => row.label
      ? h('div', { class: 'mg-field-name-cell' }, [
          h('span', { class: 'mg-field-name-cell__label' }, row.label),
          h('span', { class: 'mg-mono mg-field-name-cell__code' }, row.key),
        ])
      : h('span', { class: 'mg-mono' }, row.key),
  },
  {
    key: 'rawValue',
    title: t('maguire.results.field_col_raw'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.rawValue),
  },
  {
    key: 'mappedLabel',
    title: t('maguire.results.field_col_meaning'),
    minWidth: 130,
    ellipsis: true,
    render: row => row.mappedLabel
      ? renderTag(row.mappedLabel, 'info')
      : '-',
  },
  {
    key: 'description',
    title: t('maguire.results.field_col_desc'),
    minWidth: 200,
    ellipsis: true,
    render: row => row.description || '-',
  },
])

// 切换到附件资产视图时按需加载当前运行域 CAS 资产
watch(activeTab, (tab) => {
  if (tab === 'assets')
    void fetchAssets()
})

// 切换运行域后清空本地目录与筛选状态并重新加载
watch(() => ctx.runtimeCode, () => {
  selectedSchemaId.value = ''
  selectedScopeKey.value = ''
  catalogSearch.value = ''
  databaseInfo.value = null
  datasets.value = []
  datasetColumns.value = []
  columnMetadata.value = []
  visibleColumns.value = []
  columnSearch.value = ''
  columnPickerOpen.value = false
  records.value = []
  fallbackRecords.value = []
  fallbackPage.value = 1
  assets.value = []
  assetsPage.value = 1
  provenanceOpen.value = false
  page.value = 1
  void fetchCatalog()
})

// 租户或全局刷新信号变化时重新同步目录及当前视图
watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchCatalog()
  if (activeTab.value === 'assets')
    void fetchAssets()
})

onMounted(() => {
  const qRuntime = typeof route.query.runtimeCode === 'string'
    ? route.query.runtimeCode
    : null
  if (qRuntime && qRuntime !== ctx.runtimeCode)
    ctx.setRuntimeCode(qRuntime)
  const qTenant = typeof route.query.targetTenantId === 'string'
    ? route.query.targetTenantId
    : null
  if (qTenant)
    ctx.setTargetTenantId(qTenant)
  if (typeof route.query.runId === 'string' && isActionableId(route.query.runId)) {
    runIdFilter.value = route.query.runId
    latestOnly.value = false
  }
  void fetchCatalog()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.results.title')"
      :coverage="coverage"
      :show-range="false"
      :loading="loading || recordsLoading || assetsLoading"
    >
      <template #actions>
        <XSegmented v-model:value="activeTab" :options="modeOptions" />
      </template>
    </MaguireContextBar>

    <!-- 单行紧凑数据库概览条与数据字典导出 -->
    <div v-if="activeTab === 'datasets' && (hasDatasets || databaseInfo)" class="mg-db-bar">
      <div class="mg-db-bar__info">
        <template v-if="databaseInfo">
          <span class="mg-db-bar__item">
            <span>{{ t('maguire.results.db_info_database') }}:</span>
            <strong class="mg-db-bar__value mg-mono">{{ dbEngineLabel }}</strong>
          </span>
          <span class="mg-db-bar__sep" aria-hidden="true">|</span>
          <span class="mg-db-bar__item">
            <span>{{ t('maguire.results.db_info_size') }}:</span>
            <strong class="mg-db-bar__value">{{ formatFileSize(databaseInfo.databaseSizeBytes) }}</strong>
          </span>
          <span class="mg-db-bar__sep" aria-hidden="true">|</span>
        </template>
        <span class="mg-db-bar__item">
          <span>{{ t('maguire.results.db_info_dataset_size') }}:</span>
          <strong class="mg-db-bar__value">{{ formatFileSize(displayDatasetsTotalSize) }}</strong>
        </span>
        <span class="mg-db-bar__sep" aria-hidden="true">|</span>
        <span class="mg-db-bar__item">
          <span>{{ t('maguire.results.db_info_tables') }}:</span>
          <strong class="mg-db-bar__value">{{ t('maguire.results.db_info_tables_unit', { count: displayTableCount }) }}</strong>
        </span>
        <span class="mg-db-bar__sep" aria-hidden="true">|</span>
        <span class="mg-db-bar__item">
          <span>{{ t('maguire.results.db_info_total_rows') }}:</span>
          <strong class="mg-db-bar__value">{{ t('maguire.results.dataset_rows_label', { count: formatCount(displayTotalRows) }) }}</strong>
        </span>
      </div>
      <div class="mg-db-bar__actions">
        <XhMenuRoot
          trigger-as-child
          :collection="dictionaryMenuOptions"
          placement="bottom-end"
          @item-select="(details: { value: string }) => void exportDictionary(details.value)"
        >
          <template #trigger>
            <XhButton size="sm" variant="outline" :loading="exportingDict">
              <XhButtonPrefix>
                <Icon icon="lucide:book-open" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.results.dict_export_btn') }}</XhButtonLabel>
            </XhButton>
          </template>
        </XhMenuRoot>
      </div>
    </div>

    <!-- 业务数据集：左侧表目录 + 右侧数据浏览器；兜底模式与 CAS 资产自动铺满全宽 -->
    <div v-if="activeTab === 'datasets'" class="mg-results-layout">
      <aside v-if="hasDatasets" class="mg-results-catalog" :aria-label="t('maguire.results.dataset_select_aria')">
        <div class="mg-results-catalog__filter">
          <XSelect
            class="mg-results-catalog__select"
            :value="selectedScopeKey"
            :options="scopeOptions"
            :aria-label="t('maguire.results.spider_package_filter_aria')"
            @update:value="handleScopeChange"
          />
        </div>
        <div class="mg-results-catalog__search">
          <XInput
            v-model:value="catalogSearch"
            clearable
            :placeholder="t('maguire.results.dataset_select_placeholder')"
            :aria-label="t('maguire.results.dataset_select_aria')"
          />
        </div>
        <div class="mg-results-catalog__list" role="listbox" :aria-label="t('maguire.results.dataset_select_aria')">
          <button
            v-for="ds in filteredDatasets"
            :key="ds.schemaId"
            type="button"
            role="option"
            :aria-selected="ds.schemaId === selectedSchemaId"
            class="mg-catalog-item"
            :class="{ 'is-active': ds.schemaId === selectedSchemaId }"
            @click="selectDataset(ds.schemaId)"
          >
            <span class="mg-catalog-item__top">
              <span class="mg-catalog-item__title">{{ ds.displayName || ds.tableName }}</span>
              <span class="mg-catalog-item__count">{{ t('maguire.results.dataset_rows_label', { count: formatCount(ds.rowCount) }) }}</span>
            </span>
            <span class="mg-catalog-item__table mg-mono" :title="ds.tableName">
              {{ shortDatasetTableName(ds.tableName) }}<template v-if="(ds.totalSizeBytes ?? 0) > 0"> · {{ formatFileSize(ds.totalSizeBytes ?? 0) }}</template>
            </span>
          </button>
          <div v-if="filteredDatasets.length === 0" class="mg-empty-hint">
            {{ t('maguire.common.empty_hint') }}
          </div>
        </div>
      </aside>

      <section class="mg-results-pane">
        <header v-if="selectedDataset" class="mg-results-pane__head">
          <div class="mg-results-pane__identity">
            <strong class="mg-mono mg-results-pane__table">{{ selectedDataset.tableName }}</strong>
            <span class="mg-results-pane__meta">{{ selectedDatasetMeta }}</span>
            <p v-if="selectedDataset.description" class="mg-results-pane__desc">
              {{ selectedDataset.description }}
            </p>
          </div>
          <div class="mg-results-pane__actions">
            <XhButton
              size="sm"
              variant="outline"
              :loading="exporting === 'csv'"
              @click="exportDataset('csv')"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:download" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.results.export_csv') }}</XhButtonLabel>
            </XhButton>
            <XhButton
              size="sm"
              variant="outline"
              :loading="exporting === 'jsonl'"
              @click="exportDataset('jsonl')"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:file-json" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.results.export_jsonl') }}</XhButtonLabel>
            </XhButton>
            <XhButton
              size="sm"
              variant="subtle"
              @click="sqlModalOpen = true"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:database" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.results.sql_guide_btn') }}</XhButtonLabel>
            </XhButton>
            <XhButton
              v-if="datasetColumns.length > 0"
              size="sm"
              variant="ghost"
              class="mg-col-picker-toggle"
              @click="columnPickerOpen = !columnPickerOpen"
            >
              <XhButtonPrefix>
                <Icon icon="lucide:columns-3" width="14" height="14" />
              </XhButtonPrefix>
              <XhButtonLabel>{{ t('maguire.results.columns_picker') }} ({{ visibleColumns.length }}/{{ datasetColumns.length }})</XhButtonLabel>
            </XhButton>
          </div>
        </header>

        <div class="mg-filter-bar shrink-0">
          <label v-if="hasDatasets" class="mg-switch-inline">
            <XhSwitch
              v-model:checked="latestOnly"
              size="sm"
              @update:checked="applyFilters"
            />
            <span>{{ t('maguire.results.latest_only') }}</span>
          </label>
          <label v-if="hasDatasets" class="mg-switch-inline mg-semantic-switch">
            <XhSwitch
              v-model:checked="showSemanticLabels"
              size="sm"
            />
            <span>{{ t('maguire.results.semantic_labels_switch') }}</span>
          </label>
          <XInput
            v-model:value="runIdFilter"
            clearable
            class="mg-filter-input"
            :placeholder="t('maguire.failures.run_id_placeholder')"
            @enter="applyFilters"
          />
          <XInput
            v-model:value="keywordFilter"
            clearable
            class="mg-filter-input"
            :placeholder="t('maguire.results.keyword_placeholder')"
            @enter="applyFilters"
          />
          <XhButton size="sm" variant="outline" @click="applyFilters">
            <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
          </XhButton>
        </div>

        <div v-if="columnPickerOpen && datasetColumns.length > 0" class="mg-col-picker shrink-0">
          <div class="mg-col-picker__toolbar">
            <div class="mg-col-picker__actions">
              <XhButton size="sm" variant="subtle" @click="selectAllColumns">
                <XhButtonLabel>{{ t('maguire.results.columns_select_all') }}</XhButtonLabel>
              </XhButton>
              <XhButton size="sm" variant="ghost" @click="selectCoreColumns">
                <XhButtonLabel>{{ t('maguire.results.columns_core_eight') }}</XhButtonLabel>
              </XhButton>
              <XhButton size="sm" variant="ghost" @click="resetDefaultColumns">
                <XhButtonLabel>{{ t('maguire.results.columns_reset_default') }}</XhButtonLabel>
              </XhButton>
            </div>
            <XInput
              v-model:value="columnSearch"
              clearable
              class="mg-col-picker__search"
              :placeholder="t('maguire.results.columns_search_placeholder')"
              :aria-label="t('maguire.results.columns_search_placeholder')"
            />
          </div>
          <div v-if="filteredPickerColumns.length > 0" class="mg-col-picker__grid">
            <XhCheckbox
              v-for="col in filteredPickerColumns"
              :key="col"
              :checked="visibleColumns.includes(col)"
              :title="formatColumnTooltip(col, lookupColumnMeta(columnMetaMap, col), t('maguire.results.enum_label'))"
              @update:checked="checked => toggleColumnVisibility(col, Boolean(checked))"
            >
              <span class="mg-col-picker__label">
                <template v-if="lookupColumnMeta(columnMetaMap, col)?.label">
                  <span>{{ lookupColumnMeta(columnMetaMap, col)?.label }}</span>
                  <span class="mg-mono mg-col-picker__code">({{ col }})</span>
                </template>
                <span v-else class="mg-mono">{{ col }}</span>
              </span>
            </XhCheckbox>
          </div>
          <div v-else class="mg-col-picker__empty">
            {{ t('maguire.results.columns_no_match') }}
          </div>
        </div>

        <XDataTable
          v-if="hasDatasets"
          class="mg-results-table"
          :columns="dynamicColumns"
          :data="records"
          row-key="resultId"
          max-height="100%"
          :loading="recordsLoading"
          :row-props="datasetRowProps"
          :pagination="{
            page,
            pageSize,
            itemCount: totalCount,
            onUpdatePage: (next) => { page = next; void fetchDatasetRecords() },
            onUpdatePageSize: (next) => { pageSize = next; page = 1; void fetchDatasetRecords() },
          }"
        />
        <template v-else>
          <XhAlertRoot tone="info" variant="subtle" class="shrink-0">
            <XhAlertIndicator>
              <Icon icon="lucide:info" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.results.fallback_notice') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>
          <XDataTable
            class="mg-results-table"
            :columns="fallbackColumns"
            :data="pagedFallbackRecords"
            row-key="rowKey"
            max-height="100%"
            :loading="recordsLoading"
            :pagination="fallbackRecords.length > 10
              ? {
                page: fallbackPage,
                pageSize: fallbackPageSize,
                itemCount: fallbackRecords.length,
                pageSizes: [10, 20, 50],
                onUpdatePage: (next: number) => { fallbackPage = next },
                onUpdatePageSize: (next: number) => { fallbackPageSize = next; fallbackPage = 1 },
              }
              : undefined"
          />
        </template>
      </section>
    </div>

    <div v-else class="mg-results-layout">
      <section class="mg-results-pane">
        <XDataTable
          class="mg-results-table"
          :columns="assetColumns"
          :data="pagedAssets"
          row-key="rowKey"
          max-height="100%"
          :loading="assetsLoading"
          :pagination="assets.length > 10
            ? {
              page: assetsPage,
              pageSize: assetsPageSize,
              itemCount: assets.length,
              pageSizes: [10, 20, 50],
              onUpdatePage: (next: number) => { assetsPage = next },
              onUpdatePageSize: (next: number) => { assetsPageSize = next; assetsPage = 1 },
            }
            : undefined"
        />
      </section>
    </div>

    <!-- SQL / 查库说明弹窗 -->
    <XhDialogRoot v-model:open="sqlModalOpen">
      <XhDialogContent class="mg-sql-dialog">
        <XhDialogHeader>
          <XhDialogTitle>{{ t('maguire.results.sql_guide_title') }}</XhDialogTitle>
        </XhDialogHeader>
        <XhDialogBody class="mg-drawer-stack">
          <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.results.sql_database') }}</XhDescriptionsLabel>
              <XhDescriptionsValue class="mg-mono">
                {{ databaseInfo?.databaseName || 'maguire_runtime' }}
              </XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.results.sql_table') }}</XhDescriptionsLabel>
              <XhDescriptionsValue class="mg-mono">
                {{ selectedDataset?.tableName || '-' }}
              </XhDescriptionsValue>
            </XhDescriptionsItem>
          </XhDescriptionsRoot>
          <pre class="mg-code-pre">{{ sqlPreviewText }}</pre>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton size="sm" variant="outline" @click="copySql">
            <XhButtonPrefix>
              <Icon icon="lucide:copy" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.results.copy_sql') }}</XhButtonLabel>
          </XhButton>
          <XhButton size="sm" variant="solid" @click="sqlModalOpen = false">
            <XhButtonLabel>{{ t('maguire.results.close') }}</XhButtonLabel>
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>

    <!-- 溯源与抓包宽幅抽屉 -->
    <XhDrawerRoot v-model:open="provenanceOpen" placement="right">
      <XhDrawerContent class="mg-drawer-wide">
        <XhDrawerHeader>
          <XhDrawerTitle>
            {{ t('maguire.results.provenance_drawer_title') }} · {{ activeRecord?.resultId || activeFallback?.itemId }}
          </XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div class="mg-drawer-stack">
            <XhTabsRoot v-model:value="provenanceTab" variant="line">
              <XhTabsList>
                <XhTabsTrigger value="fields">
                  {{ t('maguire.results.tab_fields_json') }}
                </XhTabsTrigger>
                <XhTabsTrigger v-if="activeRecord" value="trace">
                  {{ t('maguire.results.tab_provenance_trace') }}
                </XhTabsTrigger>
                <XhTabsIndicator />
              </XhTabsList>

              <XhTabsContent value="fields" class="mg-tab-body">
                <template v-if="activeRecord">
                  <div v-if="activeFieldRows.length > 0" class="mg-fields-view-bar">
                    <XSegmented v-model:value="fieldsViewMode" :options="fieldsViewOptions" />
                  </div>
                  <XDataTable
                    v-if="fieldsViewMode === 'table' && activeFieldRows.length > 0"
                    :columns="provenanceFieldColumns"
                    :data="activeFieldRows"
                    row-key="key"
                  />
                  <XJsonBlock
                    v-else
                    :raw="toPrettyJson(activeRecord.rawPayloadJson)"
                    :default-expanded-depth="2"
                    max-height="28rem"
                  />
                </template>
                <XJsonBlock
                  v-else-if="activeFallback"
                  :raw="toPrettyJson(activeFallback.raw)"
                  :default-expanded-depth="3"
                  max-height="32rem"
                />
              </XhTabsContent>

              <XhTabsContent v-if="activeRecord" value="trace" class="mg-tab-body">
                <XhDescriptionsRoot :columns="3" variant="outline" size="sm">
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.runs.run_id') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue>
                      <button
                        v-if="isActionableId(activeRecord.runId)"
                        type="button"
                        class="mg-link-btn"
                        @click="jumpToRun(activeRecord.runId)"
                      >
                        {{ activeRecord.runId }}
                      </button>
                      <span v-else>-</span>
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.failures.task_id') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue class="mg-mono">
                      {{ activeRecord.taskId || '-' }}
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.failures.attempt_epoch') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue class="mg-mono">
                      #{{ activeRecord.attemptEpoch ?? '-' }}
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.failures.business_key') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue class="mg-mono">
                      {{ activeRecord.businessKey || '-' }}
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.results.collected_at') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue>{{ formatDate(activeRecord.collectedAtUtc) }}</XhDescriptionsValue>
                  </XhDescriptionsItem>
                  <XhDescriptionsItem>
                    <XhDescriptionsLabel>{{ t('maguire.traces.exchange_id') }}</XhDescriptionsLabel>
                    <XhDescriptionsValue class="mg-mono">
                      {{ activeRecord.exchangeId || '-' }}
                    </XhDescriptionsValue>
                  </XhDescriptionsItem>
                </XhDescriptionsRoot>

                <HttpTraceInspector
                  v-if="isActionableId(activeRecord.taskId)"
                  task-only
                  inline-detail
                  :task-id="activeRecord.taskId"
                  :initial-exchange-id="activeRecord.exchangeId"
                />
                <XhTagRoot v-else variant="outline" size="sm" tone="neutral">
                  <XhTagLabel>{{ t('maguire.results.no_trace_link') }}</XhTagLabel>
                </XhTagRoot>
              </XhTabsContent>
            </XhTabsRoot>
          </div>
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>

<style scoped>
.mg-db-bar {
  display: flex;
  flex-shrink: 0;
  flex-wrap: wrap;
  gap: var(--xh-space-2) var(--xh-space-3);
  align-items: center;
  justify-content: space-between;
  padding-block: var(--xh-space-2);
  padding-inline: var(--xh-space-3);
  margin-block-start: var(--xh-space-3);
  margin-inline: var(--xh-space-3);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-db-bar__info {
  display: flex;
  flex: 1 1 24rem;
  flex-wrap: wrap;
  gap: var(--xh-space-1) var(--xh-space-2);
  align-items: center;
  min-inline-size: 0;
  font-size: var(--xh-text-secondary-size);
  font-variant-numeric: tabular-nums;
  color: var(--xh-fg-muted);
}

.mg-db-bar__item {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: baseline;
  white-space: nowrap;
}

.mg-db-bar__value {
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-db-bar__sep {
  color: var(--xh-border-default);
  user-select: none;
}

.mg-db-bar__actions {
  display: flex;
  flex-shrink: 0;
  align-items: center;
}

.mg-results-layout {
  display: flex;
  flex: 1 1 0;
  gap: var(--xh-space-3);
  min-block-size: 42rem;
  min-inline-size: 0;
  padding: var(--xh-space-3);
}

.mg-results-catalog {
  display: flex;
  flex: 0 0 16.5rem;
  flex-direction: column;
  inline-size: 16.5rem;
  min-block-size: 0;
  overflow: hidden;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-results-catalog__filter {
  flex-shrink: 0;
  padding-block-start: var(--xh-space-2);
  padding-inline: var(--xh-space-2);
}

.mg-results-catalog__select {
  inline-size: 100%;
}

.mg-results-catalog__search {
  flex-shrink: 0;
  padding: var(--xh-space-2);
  border-block-end: 1px solid var(--xh-border-subtle);
}

.mg-results-catalog__list {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-block-size: 0;
  padding: var(--xh-space-1_5);
  overflow-y: auto;
}

.mg-catalog-item {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0_5);
  inline-size: 100%;
  padding-block: var(--xh-space-2);
  padding-inline: var(--xh-space-2_5);
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  background-color: transparent;
  border: 0;
  border-inline-start: 2px solid transparent;
  border-radius: var(--xh-shape-inset);
  transition:
    background-color 140ms ease,
    color 140ms ease,
    border-color 140ms ease;
}

.mg-catalog-item:hover {
  background-color: var(--xh-bg-subtle);
}

.mg-catalog-item.is-active {
  color: var(--xh-fg-brand);
  background-color: color-mix(in oklch, var(--xh-fg-brand) 8%, var(--xh-bg-surface));
  border-inline-start-color: var(--xh-fg-brand);
}

.mg-catalog-item:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-catalog-item__top {
  display: flex;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
}

.mg-catalog-item__title {
  flex: 1 1 0;
  min-inline-size: 0;
  overflow: hidden;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-catalog-item__count {
  flex-shrink: 0;
  font-size: var(--xh-text-caption-size);
  font-variant-numeric: tabular-nums;
  color: var(--xh-fg-muted);
}

.mg-catalog-item__table {
  overflow: hidden;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-results-pane {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-block-size: 0;
  min-inline-size: 0;
  padding: var(--xh-space-3);
  overflow: hidden;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-results-pane__head {
  display: flex;
  flex-shrink: 0;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
  padding-block-end: var(--xh-space-2);
  border-block-end: 1px solid var(--xh-border-subtle);
}

.mg-results-pane__identity {
  display: flex;
  flex: 1 1 16rem;
  flex-wrap: wrap;
  gap: var(--xh-space-1) var(--xh-space-2);
  align-items: baseline;
  min-inline-size: 0;
}

.mg-results-pane__table {
  min-inline-size: 0;
  max-inline-size: 100%;
  overflow: hidden;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-results-pane__meta {
  min-inline-size: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  overflow-wrap: anywhere;
}

.mg-results-pane__desc {
  flex: 1 0 100%;
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-results-pane__actions {
  display: flex;
  flex-shrink: 0;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
}

.mg-results-table {
  flex: 1 1 0;
  min-block-size: 0;
}

.mg-results-table :deep(.mg-clickable-row) {
  cursor: pointer;
}

.mg-switch-inline {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
  white-space: nowrap;
}

.mg-filter-input {
  inline-size: 13rem;
}

.mg-col-picker {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-2) var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-col-picker__toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-col-picker__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-col-picker__search {
  inline-size: 15rem;
}

.mg-col-picker__grid {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2) var(--xh-space-3);
  max-block-size: 12rem;
  overflow-y: auto;
}

.mg-col-picker__label {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: baseline;
  font-size: var(--xh-text-secondary-size);
}

.mg-col-picker__code {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-col-picker__empty {
  padding-block: var(--xh-space-2);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-fields-view-bar {
  display: flex;
  align-items: center;
  justify-content: flex-end;
}

.mg-field-name-cell {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-0_5);
  min-inline-size: 0;
}

.mg-field-name-cell__label {
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-field-name-cell__code {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-sql-dialog {
  max-inline-size: 44rem;
}

@media (max-width: 60rem) {
  .mg-results-layout {
    flex-direction: column;
  }

  .mg-results-catalog {
    flex: 0 0 auto;
    inline-size: 100%;
    max-block-size: 16rem;
  }
}
</style>
