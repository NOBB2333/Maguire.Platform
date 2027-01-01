<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { NormalizedRunItem } from '../../composables/maguire-helpers'
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource, XDataTableColumn } from '~/components'
import {
  XhButton,
  XhButtonLabel,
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
  XhSpinner,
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
import { renderRowActionMenu, renderTag, SchemaPage, XDataTable, XSelect } from '~/components'
import { confirmDanger, dialog, toast, toastLoadFailed } from '~/composables'
import { mgPackages, mgRuns, mgSpiders, toSchemaPageResult } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import PackageDocsViewer from '../../components/PackageDocsViewer.vue'
import PackageRegistryPanel from '../../components/PackageRegistryPanel.vue'
import PlanListPanel from '../../components/PlanListPanel.vue'
import {
  createRequestGuard,
  extractRecordList,
  isActionableId,
  normalizeRunItem,
  pickBoolean,
  pickNumber,
  pickString,
  pickStringArray,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'
import { extractSpiderDisplayNames, useSpiderDisplayNames } from '../../composables/useSpiderDisplayNames'

interface SpiderJsBundleInfo {
  id: string
  root: string
  entry: string
  exportName: string
  format: string
  envProfile: string
  timeoutMs: number
  memoryLimitMb: number
  sha256: string
}

interface SpiderVersionDeployment {
  packageId: string
  version: string
  contentHash: string
  sdkVersion: string
  state: string
  isDefaultActive: boolean
  revision: number
  updatedAtUtc: string
  manifestVersion: number
  requiredCapabilities: string[]
  jsBundles: SpiderJsBundleInfo[]
}

interface SpiderRow {
  spiderId: string
  displayName: string
  packageId: string
  defaultVersion: string
  versions: string[]
  versionsCount: number
  deployments: SpiderVersionDeployment[]
  status: string
  description: string
  manifestVersion: number
  requiredCapabilities: string[]
  jsBundles: SpiderJsBundleInfo[]
}

interface SpiderOperationItem {
  operationId: string
  inputType: string
  outputType: string
  hasTypedInput: boolean
  hasTypedOutput: boolean
  isOpenApi: boolean
  isRetryable: boolean
  description: string
}

/**
 * 爬虫管理单视图 SchemaPage：逻辑 Spider 目录、直达上传与制品包台账抽屉
 */
defineOptions({ name: 'MaguireSpidersView' })

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const ctx = useMaguireContext()
const spiderNames = useSpiderDisplayNames()
const auth = useAuthStore()

const opGuard = createRequestGuard()
const runsGuard = createRequestGuard()

const canReadPlans = computed(() => auth.can('maguire.mg-plans.read'))
const canManagePlans = computed(() => auth.can('maguire.mg-plans.manage'))
const canManageRuns = computed(() => auth.can('maguire.mg-runs.manage'))
const canReadPackages = computed(() => auth.can('maguire.mg-packages.read'))
const canManagePackages = computed(() => auth.can('maguire.mg-packages.manage'))

const catalogPageRef = ref<SchemaPageInstance | null>(null)
const packagePanelRef = ref<InstanceType<typeof PackageRegistryPanel> | null>(null)

const packagesDrawerOpen = ref(false)
const loading = ref(false)
const coverage = ref<string | null>(null)
const deploymentPackageIds = ref<Record<string, string>>({})

const asRow = (row: object) => row as SpiderRow

const drawerOpen = ref(false)
const detailTab = ref<'contracts' | 'runs' | 'docs'>('contracts')
const opsLoading = ref(false)
const runsLoading = ref(false)
const activeSpider = ref<SpiderRow | null>(null)
const selectedVersion = ref<string | null>(null)
const operations = ref<SpiderOperationItem[]>([])
const spiderRuns = ref<NormalizedRunItem[]>([])
const runsPage = ref(1)
const runsPageSize = ref(10)

/** 当前选中版本对应的制品包部署元数据（随版本下拉切换实时更新能力与 JS Bundle 清单） */
const selectedDeployment = computed<SpiderVersionDeployment | null>(() => {
  const spider = activeSpider.value
  if (!spider)
    return null
  const targetVersion = selectedVersion.value || spider.defaultVersion
  return spider.deployments.find(dep => dep.version === targetVersion) ?? spider.deployments[0] ?? null
})

/** 当前选中版本对应的制品包编码（用于说明文档读取，兼容多包部署同 ID Spider） */
const activeDocsPackageId = computed(() => selectedDeployment.value?.packageId || activeSpider.value?.packageId || '')

const pagedSpiderRuns = computed(() => {
  if (spiderRuns.value.length <= 10)
    return spiderRuns.value
  const start = (runsPage.value - 1) * runsPageSize.value
  return spiderRuns.value.slice(start, start + runsPageSize.value)
})

/** 刷新 Spider 目录 SchemaPage */
function reloadCatalog(): void {
  void catalogPageRef.value?.reload()
}

/** 解析宿主返回的 JS Bundle 列表 */
function parseJsBundles(raw: unknown): SpiderJsBundleInfo[] {
  if (!Array.isArray(raw))
    return []
  return raw
    .filter((b): b is Record<string, unknown> => Boolean(b && typeof b === 'object'))
    .map(b => ({
      id: pickString(b, ['id'], '-'),
      root: pickString(b, ['root'], '-'),
      entry: pickString(b, ['entry'], '-'),
      exportName: pickString(b, ['export'], '-'),
      format: pickString(b, ['format'], 'commonjs'),
      envProfile: pickString(b, ['envProfile'], 'js.node.v1'),
      timeoutMs: pickNumber(b, ['timeoutMs'], 0) ?? 0,
      memoryLimitMb: pickNumber(b, ['memoryLimitMb'], 0) ?? 0,
      sha256: pickString(b, ['sha256'], ''),
    }))
}

/** 渲染能力徽标文本与色调 */
function capabilityLabel(cap: string): { text: string, tone: 'info' | 'success' | 'warning' | 'neutral' } {
  if (cap === 'js.node.v1')
    return { text: 'Node 24+', tone: 'success' }
  if (cap === 'transport.playwright.v1')
    return { text: 'Playwright', tone: 'warning' }
  if (cap === 'http')
    return { text: 'HTTP', tone: 'neutral' }
  return { text: cap, tone: 'info' }
}

/** 聚合宿主 `/v1/spiders` 响应为按 spiderId 索引的逻辑 Spider 列表 */
function aggregateSpiderRows(rawData: unknown): SpiderRow[] {
  const bySpider = new Map<string, SpiderRow>()
  const displayNameMap = extractSpiderDisplayNames(rawData)
  for (const item of extractRecordList(rawData, ['items', 'spiders', 'data'])) {
    const packageId = pickString(item, ['packageId', 'packageCode'], '-')
    const version = pickString(item, ['version', 'defaultVersion'], '')
    const contentHash = pickString(item, ['contentHash'], '')
    const sdkVersion = pickString(item, ['sdkVersion'], '')
    const state = pickString(item, ['state', 'status'], 'Active')
    const isDefaultActive = pickBoolean(item, ['isDefaultActive'], false)
    const revision = pickNumber(item, ['revision'], 0) ?? 0
    const updatedAtUtc = pickString(item, ['updatedAtUtc'], '')
    const displayNameFallback = pickString(item, ['displayName', 'name'], '')
    const description = pickString(item, ['description', 'summary'], '')
    const manifestVersion = pickNumber(item, ['manifestVersion'], 1) ?? 1
    const requiredCapabilities = pickStringArray(item, ['requiredCapabilities'])
    const jsBundles = parseJsBundles(item.jsBundles)

    const expandedIds = pickStringArray(item, ['spiderIds'])
    const targetIds = expandedIds.length > 0
      ? expandedIds
      : [
          pickString(item, ['spiderId', 'id'], ''),
        ].filter(Boolean)

    for (const spiderId of targetIds) {
      const resolvedDisplayName = displayNameMap[spiderId] || displayNameFallback || spiderId
      const existing = bySpider.get(spiderId) ?? {
        spiderId,
        displayName: resolvedDisplayName,
        packageId,
        defaultVersion: version || 'unknown',
        versions: [],
        versionsCount: 0,
        deployments: [],
        status: state,
        description,
        manifestVersion,
        requiredCapabilities,
        jsBundles,
      }
      if (existing.displayName === spiderId && resolvedDisplayName !== spiderId)
        existing.displayName = resolvedDisplayName
      if (version && !existing.versions.includes(version))
        existing.versions.push(version)
      const depKey = `${packageId}@${version}`
      if (!existing.deployments.some(d => `${d.packageId}@${d.version}` === depKey)) {
        existing.deployments.push({
          packageId,
          version: version || 'unknown',
          contentHash,
          sdkVersion,
          state,
          isDefaultActive,
          revision,
          updatedAtUtc,
          manifestVersion,
          requiredCapabilities,
          jsBundles,
        })
      }
      if (isDefaultActive && version) {
        existing.defaultVersion = version
        existing.packageId = packageId
        existing.status = state
        existing.manifestVersion = manifestVersion
        existing.requiredCapabilities = requiredCapabilities
        existing.jsBundles = jsBundles
      }
      if (!existing.description && description)
        existing.description = description
      existing.versionsCount = existing.versions.length
      bySpider.set(spiderId, existing)
    }
  }
  return [
    ...bySpider.values(),
  ].sort((a, b) => a.spiderId.localeCompare(b.spiderId))
}

/** 聚合宿主 `/v1/spiders` 多版本制品条目为逻辑 Spider 目录 */
const catalogResource: SchemaResource<SpiderRow> = {
  page: async (params: SchemaQueryParams) => {
    loading.value = true
    try {
      const packageIdFilter = typeof params.filters.packageId === 'string'
        ? params.filters.packageId.trim() || null
        : null
      const kw = typeof params.filters.keyword === 'string'
        ? params.filters.keyword.trim().toLowerCase()
        : ''
      const targetCacheKey = spiderNames.currentCacheKey.value
      const resp = await mgSpiders.list({
        ...ctx.queryContext(),
        packageId: packageIdFilter,
      })
      coverage.value = resp.coverage
      spiderNames.registerFromResponse(resp, targetCacheKey, !packageIdFilter && resp.coverage === 'complete')

      let rows = aggregateSpiderRows(resp.data)
      if (kw) {
        rows = rows.filter(row =>
          row.spiderId.toLowerCase().includes(kw)
          || row.displayName.toLowerCase().includes(kw)
          || row.packageId.toLowerCase().includes(kw),
        )
      }
      const start = (params.page - 1) * params.pageSize
      return toSchemaPageResult({
        items: rows.slice(start, start + params.pageSize),
        total: rows.length,
        page: { index: params.page, size: params.pageSize },
      }, params)
    }
    finally {
      loading.value = false
    }
  },
}

const fields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.spiders.spider_id'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.spiders.search_placeholder'),
    order: 0,
  },
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    dataType: 'string',
    minWidth: 200,
    ellipsis: true,
    order: 1,
    render: (row) => {
      const r = asRow(row)
      return spiderNames.renderSpiderCell(r.spiderId, () => openWorkbench(r))
    },
  },
  {
    key: 'packageId',
    title: t('maguire.spiders.package_id'),
    dataType: 'string',
    searchable: true,
    searchPlaceholder: t('maguire.spiders.package_filter_placeholder'),
    minWidth: 150,
    ellipsis: true,
    order: 2,
  },
  {
    key: 'defaultVersion',
    title: t('maguire.spiders.default_version'),
    dataType: 'string',
    width: 120,
    order: 3,
    render: row => renderTag(asRow(row).defaultVersion, 'info'),
  },
  {
    key: 'versionsCount',
    title: t('maguire.spiders.versions_count'),
    dataType: 'number',
    width: 96,
    order: 4,
  },
  {
    key: 'status',
    title: t('maguire.common.status'),
    dataType: 'enum',
    width: 112,
    order: 5,
    render: row => renderTag(asRow(row).status, statusTone(asRow(row).status)),
  },
  {
    key: 'capabilities',
    title: t('maguire.spiders.capabilities_label'),
    dataType: 'string',
    minWidth: 160,
    order: 6,
    render: (row) => {
      const r = asRow(row)
      const caps = r.requiredCapabilities.length > 0
        ? r.requiredCapabilities
        : ['http']
      return h('div', { class: 'mg-cap-tags' }, caps.map((cap) => {
        const meta = capabilityLabel(cap)
        return renderTag(meta.text, meta.tone)
      }))
    },
  },
  {
    key: 'description',
    title: t('maguire.common.description'),
    dataType: 'string',
    visible: false,
    minWidth: 200,
    ellipsis: true,
    order: 7,
  },
])

const catalogSchema = computed<PageSchema>(() => ({
  pageCode: 'maguire.spiders.catalog',
  pageName: t('maguire.spiders.catalog_title'),
  rowKey: 'spiderId',
  fields: fields.value,
  resource: catalogResource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'upload',
      title: t('maguire.packages.upload_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:upload',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-packages.manage',
    },
    {
      key: 'packages',
      title: t('maguire.packages.registry_title'),
      scope: 'page',
      icon: 'lucide:package',
      permission: 'maguire.mg-packages.read',
    },
    {
      key: 'inspect',
      title: t('maguire.spiders.inspect_schema'),
      scope: 'row',
      icon: 'lucide:file-code',
    },
    {
      key: 'launchRun',
      title: t('maguire.spiders.launch_run'),
      scope: 'row',
      icon: 'lucide:play',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-runs.manage',
    },
    {
      key: 'plans',
      title: t('maguire.spiders.tab_plans'),
      scope: 'row',
      icon: 'lucide:calendar-clock',
      permission: 'maguire.mg-plans.read',
    },
  ],
}))

/** 分发 Spider 目录 SchemaPage 操作事件 */
function onCatalogAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRow(payload.row)
    : undefined
  switch (payload.key) {
    case 'upload':
      packagePanelRef.value?.openUpload('upload')
      break
    case 'packages':
      packagesDrawerOpen.value = true
      break
    case 'inspect':
      if (row)
        void openWorkbench(row, 'contracts')
      break
    case 'launchRun':
      if (row)
        launchRun(row)
      break
    case 'plans':
      if (row)
        void openWorkbench(row, 'runs')
      break
  }
}

/** 打开指定 Spider 的宽幅详情工作台抽屉 */
async function openWorkbench(row: SpiderRow, initialTab: 'contracts' | 'runs' | 'docs' = 'contracts'): Promise<void> {
  activeSpider.value = row
  selectedVersion.value = row.defaultVersion
  operations.value = []
  detailTab.value = initialTab
  runsPage.value = 1
  drawerOpen.value = true
  await Promise.all([
    loadOperations(row.spiderId, row.defaultVersion),
    loadSpiderRuns(row.spiderId),
    loadDeploymentPackageIds(),
  ])
}

/** 映射当前运行域制品包 (packageCode@version) → 平台记录 ID，供抽屉内直接启停卸载 */
async function loadDeploymentPackageIds(): Promise<void> {
  if (!canReadPackages.value && !canManagePackages.value) {
    deploymentPackageIds.value = {}
    return
  }
  try {
    const resp = await mgPackages.list({
      page: { index: 1, size: 100 },
      filters: ctx.runtimeCode
        ? [
            { field: 'runtimeCode', operator: 'eq', value: ctx.runtimeCode },
          ]
        : [],
      sorts: [],
    })
    const map: Record<string, string> = {}
    for (const pkg of resp.items) {
      map[`${pkg.packageCode}@${pkg.version}`] = pkg.id
    }
    deploymentPackageIds.value = map
  }
  catch {
    deploymentPackageIds.value = {}
  }
}

/** 按运行域与包编码精准查找平台制品包记录 ID，兼容自动同步与超过百条记录的场景 */
async function findPlatformPackageId(dep: SpiderVersionDeployment): Promise<string | null> {
  const key = `${dep.packageId}@${dep.version}`
  const cached = deploymentPackageIds.value[key]
  if (cached)
    return cached
  try {
    const resp = await mgPackages.list({
      page: { index: 1, size: 100 },
      filters: [
        ...(ctx.runtimeCode
          ? [
              { field: 'runtimeCode', operator: 'eq' as const, value: ctx.runtimeCode },
            ]
          : []),
        { field: 'packageCode', operator: 'eq' as const, value: dep.packageId },
      ],
      sorts: [],
    })
    const matched = resp.items.find(pkg => pkg.packageCode === dep.packageId && pkg.version === dep.version)
    if (matched) {
      deploymentPackageIds.value = {
        ...deploymentPackageIds.value,
        [key]: matched.id,
      }
      return matched.id
    }
    return null
  }
  catch {
    return null
  }
}

/** 重新拉取当前打开 Spider 的最新聚合状态与版本部署列表 */
async function refreshActiveSpider(): Promise<void> {
  const target = activeSpider.value
  if (!drawerOpen.value || !target)
    return
  try {
    const resp = await mgSpiders.list({
      ...ctx.queryContext(),
      packageId: null,
    })
    coverage.value = resp.coverage
    const updated = aggregateSpiderRows(resp.data).find(row => row.spiderId === target.spiderId)
    if (updated && activeSpider.value?.spiderId === target.spiderId) {
      activeSpider.value = updated
      if (selectedVersion.value && !updated.versions.includes(selectedVersion.value))
        selectedVersion.value = updated.defaultVersion
    }
  }
  catch {
    // 抽屉内刷新失败时保留本地最新值，目录页仍会同步重载
  }
}

/** 制品包上传或生命周期变更后同步刷新目录、抽屉状态与包 ID 映射 */
function onPackagesChanged(): void {
  reloadCatalog()
  if (drawerOpen.value && activeSpider.value) {
    void loadDeploymentPackageIds()
    void refreshActiveSpider()
  }
}

/** 在 Spider 详情抽屉内直接执行指定版本的激活 / 排空 / 卸载 */
async function triggerDeploymentLifecycle(row: SpiderVersionDeployment, action: 'activate' | 'drain' | 'unload'): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const pkgId = await findPlatformPackageId(row)
  if (!pkgId) {
    packagesDrawerOpen.value = true
    return
  }

  const label = `${row.packageId} (${row.version})`
  const confirmed = action === 'unload'
    ? await confirmDanger({
        title: t('maguire.packages.confirm_unload_title'),
        content: t('maguire.packages.confirm_unload_desc', { pkg: label }),
      })
    : await dialog.confirm({
        title: action === 'activate'
          ? t('maguire.packages.confirm_activate_title')
          : t('maguire.packages.confirm_drain_title'),
        content: action === 'activate'
          ? t('maguire.packages.confirm_activate_desc', { pkg: label })
          : t('maguire.packages.confirm_drain_desc', { pkg: label }),
        badge: 'warning',
      })
  if (!confirmed)
    return

  try {
    const resp = action === 'activate'
      ? await mgPackages.activate({ id: pkgId, syncRuntime: true })
      : action === 'drain'
        ? await mgPackages.drain({ id: pkgId, syncRuntime: true })
        : await mgPackages.unload({ id: pkgId, syncRuntime: true })

    const stateLower = resp.package.lifecycleState.toLowerCase()
    const failedState = [
      'unloadfailed',
      'loadfailed',
      'validationfailed',
      'failed',
    ].includes(stateLower)
    if (resp.runtimeError || failedState) {
      toast.danger(t('maguire.packages.remote_failed', {
        msg: resp.runtimeError || resp.package.lifecycleState,
      }))
    }
    else {
      toast.success(t('maguire.packages.lifecycle_done', {
        state: resp.package.lifecycleState,
        coverage: resp.runtimeCoverage,
      }))
    }
    if (activeSpider.value) {
      row.state = resp.package.lifecycleState
      row.isDefaultActive = resp.package.isDefaultActive
    }
    onPackagesChanged()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

/** 查询指定 Spider 与版本的真实 Operation 契约 */
async function loadOperations(spiderId: string, version: string | null): Promise<void> {
  const seq = opGuard.next()
  opsLoading.value = true
  try {
    const resp = await mgSpiders.operations({
      ...ctx.queryContext(),
      spiderId,
      version,
    })
    if (!opGuard.isLatest(seq))
      return
    operations.value = extractRecordList(resp.data, ['operations', 'items', 'data']).map(op => ({
      operationId: pickString(op, ['operationId', 'name', 'id'], '-'),
      inputType: pickString(op, ['inputType'], ''),
      outputType: pickString(op, ['outputType'], ''),
      hasTypedInput: pickBoolean(op, ['hasTypedInput'], false),
      hasTypedOutput: pickBoolean(op, ['hasTypedOutput'], false),
      isOpenApi: pickBoolean(op, ['isOpenApi'], false),
      isRetryable: pickBoolean(op, ['isRetryable'], false),
      description: pickString(op, ['description', 'summary'], ''),
    }))
  }
  catch (error) {
    if (!opGuard.isLatest(seq))
      return
    toastLoadFailed(error)
    operations.value = []
  }
  finally {
    if (opGuard.isLatest(seq))
      opsLoading.value = false
  }
}

/** 查询当前 Spider 的近期运行历史 */
async function loadSpiderRuns(spiderId: string): Promise<void> {
  if (!auth.can('maguire.mg-runs.read')) {
    spiderRuns.value = []
    return
  }
  const seq = runsGuard.next()
  runsLoading.value = true
  try {
    const resp = await mgRuns.list({
      ...ctx.queryContext(),
      spiderId,
      limit: 20,
    })
    if (!runsGuard.isLatest(seq))
      return
    spiderRuns.value = extractRecordList(resp.data, ['items', 'runs', 'data'])
      .map(normalizeRunItem)
      .filter((item): item is NormalizedRunItem => item !== null)
  }
  catch {
    if (!runsGuard.isLatest(seq))
      return
    spiderRuns.value = []
  }
  finally {
    if (runsGuard.isLatest(seq))
      runsLoading.value = false
  }
}

const versionOptions = computed(() => (activeSpider.value?.versions ?? []).map(ver => ({
  label: ver,
  value: ver,
})))

function onVersionChange(val: string | number | Array<string | number> | null): void {
  const next = typeof val === 'string'
    ? val
    : null
  selectedVersion.value = next
  if (activeSpider.value)
    void loadOperations(activeSpider.value.spiderId, next)
}

function launchRun(row: SpiderRow, operationId?: string): void {
  const query: Record<string, string> = {
    action: 'create',
    spiderId: row.spiderId,
  }
  const sameActive = activeSpider.value?.spiderId === row.spiderId
  if (sameActive && selectedVersion.value && selectedVersion.value !== row.defaultVersion)
    query.version = selectedVersion.value
  const resolvedOp = operationId ?? (sameActive && !opsLoading.value
    ? operations.value[0]?.operationId
    : undefined)
  if (resolvedOp && isActionableId(resolvedOp))
    query.operationId = resolvedOp
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

function launchCreatePlan(row: SpiderRow, operationId?: string): void {
  const query: Record<string, string> = {
    action: 'create',
    spiderId: row.spiderId,
  }
  const sameActive = activeSpider.value?.spiderId === row.spiderId
  if (sameActive && selectedVersion.value && selectedVersion.value !== row.defaultVersion)
    query.version = selectedVersion.value
  const resolvedOp = operationId ?? (sameActive && !opsLoading.value
    ? operations.value[0]?.operationId
    : undefined)
  if (resolvedOp && isActionableId(resolvedOp))
    query.operationId = resolvedOp
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/plans', query })
}

function jumpToRun(runId: string): void {
  if (!isActionableId(runId))
    return
  const query: Record<string, string> = { runId }
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

const spiderRunColumns = computed<XDataTableColumn<NormalizedRunItem>[]>(() => [
  {
    key: 'runId',
    title: t('maguire.runs.run_id'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn',
      onClick: () => jumpToRun(row.runId),
    }, row.runId),
  },
  {
    key: 'spiderVersion',
    title: t('maguire.packages.version'),
    width: 100,
    render: row => row.spiderVersion || '-',
  },
  {
    key: 'state',
    title: t('maguire.common.status'),
    width: 116,
    render: row => renderTag(row.state, statusTone(row.state)),
  },
  {
    key: 'progress',
    title: t('maguire.runs.progress'),
    width: 160,
    render: row => t('maguire.runs.progress_summary', {
      ok: row.succeededCount,
      total: row.totalMaterializedTaskCount,
    }),
  },
  {
    key: 'startedAtUtc',
    title: t('maguire.runs.started_at'),
    width: 156,
    render: row => formatDate(row.startedAtUtc || row.createdAtUtc),
  },
])

const deploymentColumns = computed<XDataTableColumn<SpiderVersionDeployment>[]>(() => [
  {
    key: 'packageId',
    title: t('maguire.packages.package_code'),
    minWidth: 140,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.packageId),
  },
  {
    key: 'version',
    title: t('maguire.packages.version'),
    width: 140,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('span', { class: 'mg-mono' }, row.version),
      ...(row.isDefaultActive
        ? [
            renderTag(t('maguire.packages.default_active'), 'success'),
          ]
        : []),
    ]),
  },
  {
    key: 'state',
    title: t('maguire.packages.lifecycle_state'),
    width: 110,
    render: row => renderTag(row.state, statusTone(row.state)),
  },
  {
    key: 'sdkVersion',
    title: t('maguire.spiders.sdk_version'),
    width: 96,
  },
  {
    key: 'contentHash',
    title: t('maguire.spiders.content_hash'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.contentHash || '-'),
  },
  {
    key: 'updatedAtUtc',
    title: t('maguire.common.updated_at'),
    width: 150,
    render: row => formatDate(row.updatedAtUtc),
  },
  ...(canManagePackages.value
    ? [
        {
          key: 'actions',
          title: t('maguire.common.actions'),
          width: 88,
          fixed: 'right' as const,
          render: (row: SpiderVersionDeployment) => renderRowActionMenu(
            [
              {
                key: 'activate',
                title: t('maguire.packages.action_activate'),
                icon: 'lucide:zap',
                disabled: !ctx.hasExplicitRuntime,
              },
              {
                key: 'drain',
                title: t('maguire.packages.action_drain'),
                icon: 'lucide:pause-circle',
                tone: 'warning',
                disabled: !ctx.hasExplicitRuntime,
              },
              {
                key: 'unload',
                title: t('maguire.packages.action_unload'),
                icon: 'lucide:trash-2',
                tone: 'danger',
                disabled: !ctx.hasExplicitRuntime,
              },
            ],
            t('component.schema_page.more'),
            (key) => {
              if (key === 'activate' || key === 'drain' || key === 'unload')
                void triggerDeploymentLifecycle(row, key)
            },
          ),
        },
      ]
    : []),
])

watch(() => ctx.runtimeCode, () => {
  opGuard.invalidate()
  runsGuard.invalidate()
  drawerOpen.value = false
  activeSpider.value = null
  operations.value = []
  spiderRuns.value = []
  reloadCatalog()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  reloadCatalog()
})

onMounted(() => {
  if (route.query.tab === 'packages' && canReadPackages.value)
    packagesDrawerOpen.value = true
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.spiders.title')"
      :coverage="coverage"
      :show-range="false"
      :loading="loading"
    />

    <div class="mg-schema-body">
      <SchemaPage ref="catalogPageRef" :schema="catalogSchema" @action="onCatalogAction" />
    </div>

    <!-- 制品包台账抽屉与独立上传弹窗 -->
    <PackageRegistryPanel
      ref="packagePanelRef"
      drawer
      :drawer-open="packagesDrawerOpen"
      @update:drawer-open="val => packagesDrawerOpen = val"
      @changed="onPackagesChanged"
    />

    <!-- Spider 宽幅详情工作台抽屉 -->
    <XhDrawerRoot v-model:open="drawerOpen" placement="right">
      <XhDrawerContent class="mg-drawer-wide">
        <XhDrawerHeader>
          <XhDrawerTitle>{{ t('maguire.spiders.detail_drawer_title') }} · {{ spiderNames.formatSpiderLabel(activeSpider?.spiderId) }}</XhDrawerTitle>
        </XhDrawerHeader>
        <XhDrawerCloseTrigger />
        <XhDrawerBody class="mg-drawer-body">
          <div v-if="activeSpider" class="mg-drawer-stack">
            <div class="mg-drawer-header">
              <div class="mg-drawer-identity">
                <strong class="mg-mono">{{ activeSpider.spiderId }}</strong>
                <XhTagRoot variant="outline" size="sm" tone="neutral">
                  <XhTagLabel>{{ activeSpider.packageId }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot variant="subtle" size="sm" :tone="statusTone(activeSpider.status)">
                  <XhTagLabel>{{ activeSpider.status }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot
                  v-for="cap in ((selectedDeployment?.requiredCapabilities?.length ?? 0) > 0 ? selectedDeployment!.requiredCapabilities : ['http'])"
                  :key="cap"
                  variant="subtle"
                  size="sm"
                  :tone="capabilityLabel(cap).tone"
                >
                  <XhTagLabel>{{ capabilityLabel(cap).text }}</XhTagLabel>
                </XhTagRoot>
                <XhTagRoot v-if="(selectedDeployment?.manifestVersion ?? activeSpider.manifestVersion) >= 2" variant="outline" size="sm" tone="info">
                  <XhTagLabel>manifest v{{ selectedDeployment?.manifestVersion ?? activeSpider.manifestVersion }}</XhTagLabel>
                </XhTagRoot>
              </div>
              <div class="mg-drawer-actions">
                <XSelect
                  :value="selectedVersion"
                  :options="versionOptions"
                  class="mg-ver-select"
                  :aria-label="t('maguire.spiders.version_label')"
                  @update:value="onVersionChange"
                />
                <XhButton
                  v-if="canManageRuns"
                  size="sm"
                  variant="solid"
                  class="mg-nowrap-btn"
                  :disabled="!ctx.hasExplicitRuntime || opsLoading"
                  @click="launchRun(activeSpider)"
                >
                  <XhButtonLabel>{{ t('maguire.spiders.launch_run') }}</XhButtonLabel>
                </XhButton>
                <XhButton
                  v-if="canManagePlans"
                  size="sm"
                  variant="outline"
                  class="mg-nowrap-btn"
                  :disabled="!ctx.hasExplicitRuntime || opsLoading"
                  @click="launchCreatePlan(activeSpider)"
                >
                  <XhButtonLabel>{{ t('maguire.spiders.create_plan') }}</XhButtonLabel>
                </XhButton>
              </div>
            </div>

            <XhDescriptionsRoot :columns="4" variant="outline" size="sm">
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.spiders.default_version') }}</XhDescriptionsLabel>
                <XhDescriptionsValue class="mg-mono">
                  {{ activeSpider.defaultVersion }}
                </XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.spiders.package_id') }}</XhDescriptionsLabel>
                <XhDescriptionsValue class="mg-mono">
                  {{ activeSpider.packageId }}
                </XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.spiders.versions_count') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ activeSpider.versions.length }}</XhDescriptionsValue>
              </XhDescriptionsItem>
              <XhDescriptionsItem>
                <XhDescriptionsLabel>{{ t('maguire.common.status') }}</XhDescriptionsLabel>
                <XhDescriptionsValue>{{ activeSpider.status }}</XhDescriptionsValue>
              </XhDescriptionsItem>
            </XhDescriptionsRoot>

            <XhTabsRoot v-model:value="detailTab" variant="line">
              <XhTabsList>
                <XhTabsTrigger value="contracts">
                  {{ t('maguire.spiders.tab_contracts_versions') }} ({{ operations.length }} / {{ activeSpider.deployments.length }})
                </XhTabsTrigger>
                <XhTabsTrigger value="runs">
                  {{ t('maguire.spiders.tab_runs_plans') }} ({{ spiderRuns.length }})
                </XhTabsTrigger>
                <XhTabsTrigger value="docs">
                  {{ t('maguire.spiders.tab_docs') }}
                </XhTabsTrigger>
                <XhTabsIndicator />
              </XhTabsList>

              <XhTabsContent value="contracts" class="mg-tab-body">
                <section v-if="(selectedDeployment?.jsBundles?.length ?? 0) > 0" class="mg-drawer-section">
                  <h4 class="mg-section-heading">
                    {{ t('maguire.spiders.js_bundles_title') }} ({{ selectedDeployment!.jsBundles.length }})
                  </h4>
                  <div v-for="bundle in selectedDeployment!.jsBundles" :key="bundle.id" class="mg-op-card">
                    <div class="mg-op-card__head">
                      <div class="mg-toolbar">
                        <strong class="mg-mono">{{ bundle.id }}</strong>
                        <XhTagRoot variant="subtle" size="sm" tone="success">
                          <XhTagLabel>{{ bundle.envProfile }}</XhTagLabel>
                        </XhTagRoot>
                        <XhTagRoot variant="outline" size="sm" tone="neutral">
                          <XhTagLabel>{{ bundle.format }}</XhTagLabel>
                        </XhTagRoot>
                      </div>
                      <span class="mg-mono mg-op-card__desc">{{ bundle.timeoutMs }} ms · {{ bundle.memoryLimitMb }} MiB</span>
                    </div>
                    <p class="mg-op-card__desc mg-mono">
                      {{ bundle.entry }} → {{ bundle.exportName }}()
                      <span v-if="bundle.sha256"> · {{ bundle.sha256.slice(0, 19) }}…</span>
                    </p>
                  </div>
                </section>

                <section class="mg-drawer-section">
                  <h4 class="mg-section-heading">
                    {{ t('maguire.spiders.tab_operations') }} ({{ operations.length }})
                  </h4>
                  <div class="xh-loading-stage mg-ops-stage" :class="{ 'is-loading': opsLoading }">
                    <div class="xh-loading-stage__veil">
                      <XhSpinner />
                    </div>
                    <div v-if="!operations.length && !opsLoading" class="mg-empty-hint">
                      {{ t('maguire.spiders.no_operations') }}
                    </div>
                    <div v-for="op in operations" :key="op.operationId" class="mg-op-card">
                      <div class="mg-op-card__head">
                        <div class="mg-toolbar">
                          <strong class="mg-mono">{{ op.operationId }}</strong>
                          <XhTagRoot v-if="op.isOpenApi" variant="subtle" size="sm" tone="info">
                            <XhTagLabel>{{ t('maguire.spiders.open_api') }}</XhTagLabel>
                          </XhTagRoot>
                          <XhTagRoot variant="subtle" size="sm" :tone="op.isRetryable ? 'success' : 'neutral'">
                            <XhTagLabel>{{ t('maguire.spiders.retryable') }}: {{ op.isRetryable ? t('maguire.common.yes') : t('maguire.common.no') }}</XhTagLabel>
                          </XhTagRoot>
                        </div>
                        <div class="mg-toolbar">
                          <XhButton
                            v-if="canManageRuns"
                            size="sm"
                            variant="subtle"
                            class="mg-nowrap-btn"
                            :disabled="!ctx.hasExplicitRuntime"
                            @click="launchRun(activeSpider, op.operationId)"
                          >
                            <XhButtonLabel>{{ t('maguire.spiders.run_with_op') }}</XhButtonLabel>
                          </XhButton>
                          <XhButton
                            v-if="canManagePlans"
                            size="sm"
                            variant="ghost"
                            class="mg-nowrap-btn"
                            :disabled="!ctx.hasExplicitRuntime"
                            @click="launchCreatePlan(activeSpider, op.operationId)"
                          >
                            <XhButtonLabel>{{ t('maguire.spiders.plan_with_op') }}</XhButtonLabel>
                          </XhButton>
                        </div>
                      </div>
                      <p v-if="op.description" class="mg-op-card__desc">
                        {{ op.description }}
                      </p>
                      <div class="mg-contract-pair">
                        <div class="mg-contract-col">
                          <span class="mg-schema-label">{{ t('maguire.spiders.input_type') }}</span>
                          <code class="mg-type-box">{{ op.hasTypedInput && op.inputType ? op.inputType : t('maguire.common.no_schema') }}</code>
                        </div>
                        <div class="mg-contract-col">
                          <span class="mg-schema-label">{{ t('maguire.spiders.output_type') }}</span>
                          <code class="mg-type-box">{{ op.hasTypedOutput && op.outputType ? op.outputType : t('maguire.common.no_schema') }}</code>
                        </div>
                      </div>
                    </div>
                  </div>
                </section>

                <section class="mg-drawer-section">
                  <h4 class="mg-section-heading">
                    {{ t('maguire.spiders.tab_versions') }} ({{ activeSpider.deployments.length }})
                  </h4>
                  <XDataTable
                    :columns="deploymentColumns"
                    :data="activeSpider.deployments"
                    row-key="version"
                  />
                </section>
              </XhTabsContent>

              <XhTabsContent value="runs" class="mg-tab-body">
                <section class="mg-drawer-section">
                  <h4 class="mg-section-heading">
                    {{ t('maguire.spiders.tab_runs') }} ({{ spiderRuns.length }})
                  </h4>
                  <div v-if="!spiderRuns.length && !runsLoading" class="mg-empty-hint">
                    {{ t('maguire.spiders.no_runs') }}
                  </div>
                  <XDataTable
                    v-else
                    :columns="spiderRunColumns"
                    :data="pagedSpiderRuns"
                    row-key="runId"
                    :loading="runsLoading"
                    :pagination="spiderRuns.length > 10
                      ? {
                        page: runsPage,
                        pageSize: runsPageSize,
                        itemCount: spiderRuns.length,
                        pageSizes: [10, 20, 50],
                        compact: true,
                        onUpdatePage: (next: number) => { runsPage = next },
                        onUpdatePageSize: (next: number) => { runsPageSize = next; runsPage = 1 },
                      }
                      : undefined"
                  />
                </section>

                <section v-if="canReadPlans" class="mg-drawer-section">
                  <h4 class="mg-section-heading">
                    {{ t('maguire.spiders.tab_plans') }}
                  </h4>
                  <PlanListPanel
                    :spider-id="activeSpider.spiderId"
                    :default-operation-id="operations[0]?.operationId ?? ''"
                    compact
                  />
                </section>
              </XhTabsContent>

              <XhTabsContent value="docs" class="mg-tab-body">
                <PackageDocsViewer
                  v-if="drawerOpen && activeDocsPackageId && (selectedVersion || activeSpider.defaultVersion)"
                  :package-id="activeDocsPackageId"
                  :version="selectedVersion || activeSpider.defaultVersion"
                  :runtime-code="ctx.runtimeCode"
                  :target-tenant-id="ctx.normalizedTenantId"
                />
              </XhTabsContent>
            </XhTabsRoot>
          </div>
        </XhDrawerBody>
      </XhDrawerContent>
    </XhDrawerRoot>
  </div>
</template>

<style scoped>
.mg-ver-select {
  flex-shrink: 0;
  inline-size: 12rem;
}

.mg-drawer-header {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  min-inline-size: 0;
}

.mg-drawer-identity {
  display: flex;
  flex: 1 1 16rem;
  flex-wrap: wrap;
  gap: var(--xh-space-1_5);
  align-items: center;
  min-inline-size: 0;
}

.mg-drawer-actions {
  display: flex;
  flex-shrink: 0;
  flex-wrap: nowrap;
  gap: var(--xh-space-2);
  align-items: center;
  white-space: nowrap;
}

.mg-nowrap-btn {
  flex-shrink: 0;
  white-space: nowrap;
}

.mg-drawer-section {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
}

.mg-section-heading {
  margin: 0;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-ops-stage {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
}

.mg-op-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-op-card__head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
}

.mg-op-card__desc {
  margin: 0;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-contract-pair {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--xh-space-2);
}

.mg-contract-col {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}

.mg-schema-label {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-cap-tags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

.mg-type-box {
  padding: var(--xh-space-2);
  overflow-wrap: anywhere;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}
</style>
