<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { NormalizedRunItem } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import { Icon } from '@iconify/vue'
import {
  XhButton,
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
import { useRouter } from 'vue-router'
import { renderTag, XDataTable, XInput, XPageShell, XSelect } from '~/components'
import { toastLoadFailed } from '~/composables'
import { mgRuns, mgSpiders } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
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

interface SpiderVersionDeployment {
  packageId: string
  version: string
  contentHash: string
  sdkVersion: string
  state: string
  isDefaultActive: boolean
  revision: number
  updatedAtUtc: string
}

interface SpiderRow {
  spiderId: string
  displayName: string
  packageId: string
  defaultVersion: string
  versions: string[]
  deployments: SpiderVersionDeployment[]
  status: string
  description: string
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

const { t } = useI18n()
const router = useRouter()
const ctx = useMaguireContext()
const auth = useAuthStore()

const listGuard = createRequestGuard()
const opGuard = createRequestGuard()
const runsGuard = createRequestGuard()

const canReadPlans = computed(() => auth.can('maguire.mg-plans.read'))
const canManagePlans = computed(() => auth.can('maguire.mg-plans.manage'))
const canManageRuns = computed(() => auth.can('maguire.mg-runs.manage'))

const loading = ref(false)
const coverage = ref<string | null>(null)
const packageFilter = ref('')
const keyword = ref('')
const rows = ref<SpiderRow[]>([])

const drawerOpen = ref(false)
const detailTab = ref<'overview' | 'operations' | 'plans' | 'runs' | 'versions'>('overview')
const opsLoading = ref(false)
const runsLoading = ref(false)
const activeSpider = ref<SpiderRow | null>(null)
const selectedVersion = ref<string | null>(null)
const operations = ref<SpiderOperationItem[]>([])
const spiderRuns = ref<NormalizedRunItem[]>([])

/** 拉取宿主 `/v1/spiders` 多版本制品条目并按 `spiderIds[]` 聚合为逻辑 Spider 目录 */
async function fetchSpiders(): Promise<void> {
  const seq = listGuard.next()
  loading.value = true
  try {
    const resp = await mgSpiders.list({
      ...ctx.queryContext(),
      packageId: packageFilter.value.trim() || null,
    })
    if (!listGuard.isLatest(seq))
      return
    coverage.value = resp.coverage

    const bySpider = new Map<string, SpiderRow>()
    for (const item of extractRecordList(resp.data, ['items', 'spiders', 'data'])) {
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

      const expandedIds = pickStringArray(item, ['spiderIds'])
      const targetIds = expandedIds.length > 0
        ? expandedIds
        : [
            pickString(item, ['spiderId', 'id'], ''),
          ].filter(Boolean)

      for (const spiderId of targetIds) {
        const existing = bySpider.get(spiderId) ?? {
          spiderId,
          displayName: displayNameFallback || spiderId,
          packageId,
          defaultVersion: version || 'unknown',
          versions: [],
          deployments: [],
          status: state,
          description,
        }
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
          })
        }
        if (isDefaultActive && version) {
          existing.defaultVersion = version
          existing.packageId = packageId
          existing.status = state
        }
        if (!existing.description && description)
          existing.description = description
        bySpider.set(spiderId, existing)
      }
    }

    rows.value = [
      ...bySpider.values(),
    ].sort((a, b) => a.spiderId.localeCompare(b.spiderId))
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

/** 按关键字过滤本地逻辑目录 */
const filteredRows = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  if (!kw)
    return rows.value
  return rows.value.filter(row =>
    row.spiderId.toLowerCase().includes(kw)
    || row.displayName.toLowerCase().includes(kw)
    || row.packageId.toLowerCase().includes(kw),
  )
})

/** 打开指定 Spider 的详情工作台抽屉 */
async function openWorkbench(row: SpiderRow, initialTab: 'overview' | 'operations' | 'plans' | 'runs' | 'versions' = 'overview'): Promise<void> {
  activeSpider.value = row
  selectedVersion.value = row.defaultVersion
  detailTab.value = initialTab
  drawerOpen.value = true
  await Promise.all([
    loadOperations(row.spiderId, row.defaultVersion),
    loadSpiderRuns(row.spiderId),
  ])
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

/** 切换版本时重新拉取对应版本的 Operation 契约 */
function onVersionChange(val: string | number | Array<string | number> | null): void {
  const next = typeof val === 'string'
    ? val
    : null
  selectedVersion.value = next
  if (activeSpider.value)
    void loadOperations(activeSpider.value.spiderId, next)
}

/** 携带 spiderId 与真实 operationId 跳转到运行中心发起采集任务 */
function launchRun(row: SpiderRow, operationId?: string): void {
  const query: Record<string, string> = {
    action: 'create',
    spiderId: row.spiderId,
  }
  const resolvedOp = operationId ?? operations.value[0]?.operationId
  if (resolvedOp && isActionableId(resolvedOp))
    query.operationId = resolvedOp
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/runs', query })
}

/** 携带 spiderId 与真实 operationId 跳转到调度计划页新建计划 */
function launchCreatePlan(row: SpiderRow, operationId?: string): void {
  const query: Record<string, string> = {
    action: 'create',
    spiderId: row.spiderId,
  }
  const resolvedOp = operationId ?? operations.value[0]?.operationId
  if (resolvedOp && isActionableId(resolvedOp))
    query.operationId = resolvedOp
  if (ctx.runtimeCode)
    query.runtimeCode = ctx.runtimeCode
  if (ctx.normalizedTenantId)
    query.targetTenantId = ctx.normalizedTenantId
  void router.push({ path: '/maguire/plans', query })
}

/** 从运行历史跳到对应 Run 详情 */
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

/** 快捷跳转到制品包管理页 */
function jumpToPackages(): void {
  void router.push('/maguire/packages')
}

const columns = computed<XDataTableColumn<SpiderRow>[]>(() => [
  {
    key: 'spiderId',
    title: t('maguire.spiders.spider_id'),
    minWidth: 180,
    ellipsis: true,
    render: row => h('button', {
      type: 'button',
      class: 'mg-link-btn',
      onClick: () => openWorkbench(row),
    }, row.spiderId),
  },
  {
    key: 'packageId',
    title: t('maguire.spiders.package_id'),
    minWidth: 140,
    ellipsis: true,
  },
  {
    key: 'defaultVersion',
    title: t('maguire.spiders.default_version'),
    width: 120,
    render: row => renderTag(row.defaultVersion, 'info'),
  },
  {
    key: 'versionsCount',
    title: t('maguire.spiders.versions_count'),
    width: 88,
    align: 'right',
    render: row => String(row.versions.length),
  },
  {
    key: 'status',
    title: t('maguire.common.status'),
    width: 110,
    render: row => renderTag(row.status, statusTone(row.status)),
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 280,
    fixed: 'right',
    render: row => h('div', { class: 'mg-row-actions' }, [
      h(XhButton, {
        size: 'sm',
        variant: 'subtle',
        onClick: () => openWorkbench(row, 'operations'),
      }, () => t('maguire.spiders.inspect_schema')),
      ...(canManageRuns.value
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'outline',
              disabled: !ctx.hasExplicitRuntime,
              onClick: () => launchRun(row),
            }, () => t('maguire.spiders.launch_run')),
          ]
        : []),
      ...(canManagePlans.value
        ? [
            h(XhButton, {
              size: 'sm',
              variant: 'ghost',
              disabled: !ctx.hasExplicitRuntime,
              onClick: () => launchCreatePlan(row),
            }, () => t('maguire.spiders.create_plan')),
          ]
        : []),
    ]),
  },
])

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
    width: 112,
    render: row => renderTag(row.state, statusTone(row.state)),
  },
  {
    key: 'progress',
    title: t('maguire.runs.progress'),
    width: 140,
    render: row => `${row.succeededCount} / ${row.totalMaterializedTaskCount} (${row.deadCount})`,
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
    width: 120,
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
])

watch(() => ctx.runtimeCode, () => {
  opGuard.invalidate()
  runsGuard.invalidate()
  drawerOpen.value = false
  activeSpider.value = null
  operations.value = []
  spiderRuns.value = []
  void fetchSpiders()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchSpiders()
})

onMounted(() => {
  void fetchSpiders()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.spiders.title')"
        :coverage="coverage"
        :show-range="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton size="sm" variant="subtle" @click="jumpToPackages">
            <XhButtonPrefix>
              <Icon icon="lucide:package" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.packages.title') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <MaguirePageCard
        icon="lucide:bug"
        :title="t('maguire.spiders.catalog_title')"
        :subtitle="t('maguire.spiders.catalog_desc')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="keyword"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.spiders.search_placeholder')"
            />
            <XInput
              v-model:value="packageFilter"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.spiders.package_filter_placeholder')"
              @enter="fetchSpiders"
            />
            <XhButton size="sm" variant="outline" @click="fetchSpiders">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XDataTable
          :columns="columns"
          :data="filteredRows"
          row-key="spiderId"
          :loading="loading"
        />
      </MaguirePageCard>
    </div>

    <!-- Spider 详情工作台抽屉：概览 | 操作契约 | 调度计划 | 运行历史 | 版本部署 -->
    <XhDrawerRoot v-model:open="drawerOpen" placement="right">
      <XhDrawerContent class="w-4xl">
        <XhDrawerTitle>{{ t('maguire.spiders.detail_drawer_title') }} · {{ activeSpider?.spiderId }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div v-if="activeSpider" class="mg-drawer-stack">
          <div class="mg-drawer-header">
            <div class="mg-drawer-meta">
              <strong class="mg-mono">{{ activeSpider.spiderId }}</strong>
              <XhTagRoot variant="outline" size="sm" tone="neutral">
                <XhTagLabel>{{ activeSpider.packageId }}</XhTagLabel>
              </XhTagRoot>
              <XhTagRoot variant="subtle" size="sm" :tone="statusTone(activeSpider.status)">
                <XhTagLabel>{{ activeSpider.status }}</XhTagLabel>
              </XhTagRoot>
            </div>
            <div class="mg-version-picker">
              <XSelect
                :value="selectedVersion"
                :options="versionOptions"
                :aria-label="t('maguire.spiders.version_label')"
                @update:value="onVersionChange"
              />
              <XhButton
                v-if="canManageRuns"
                size="sm"
                variant="solid"
                :disabled="!ctx.hasExplicitRuntime"
                @click="launchRun(activeSpider)"
              >
                <XhButtonLabel>{{ t('maguire.spiders.launch_run') }}</XhButtonLabel>
              </XhButton>
              <XhButton
                v-if="canManagePlans"
                size="sm"
                variant="outline"
                :disabled="!ctx.hasExplicitRuntime"
                @click="launchCreatePlan(activeSpider)"
              >
                <XhButtonLabel>{{ t('maguire.spiders.create_plan') }}</XhButtonLabel>
              </XhButton>
            </div>
          </div>

          <XhTabsRoot v-model:value="detailTab" variant="line">
            <XhTabsList>
              <XhTabsTrigger value="overview">
                {{ t('maguire.spiders.tab_overview') }}
              </XhTabsTrigger>
              <XhTabsTrigger value="operations">
                {{ t('maguire.spiders.tab_operations') }} ({{ operations.length }})
              </XhTabsTrigger>
              <XhTabsTrigger v-if="canReadPlans" value="plans">
                {{ t('maguire.spiders.tab_plans') }}
              </XhTabsTrigger>
              <XhTabsTrigger value="runs">
                {{ t('maguire.spiders.tab_runs') }} ({{ spiderRuns.length }})
              </XhTabsTrigger>
              <XhTabsTrigger value="versions">
                {{ t('maguire.spiders.tab_versions') }} ({{ activeSpider.deployments.length }})
              </XhTabsTrigger>
              <XhTabsIndicator />
            </XhTabsList>

            <XhTabsContent value="overview" class="mg-tab-body">
              <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.spiders.spider_id') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>{{ activeSpider.spiderId }}</XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.spiders.default_version') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>{{ activeSpider.defaultVersion }}</XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.spiders.package_id') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>{{ activeSpider.packageId }}</XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem>
                  <XhDescriptionsLabel>{{ t('maguire.spiders.versions_count') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>{{ activeSpider.versions.length }}</XhDescriptionsValue>
                </XhDescriptionsItem>
                <XhDescriptionsItem v-if="activeSpider.description" :span="2">
                  <XhDescriptionsLabel>{{ t('maguire.common.description') }}</XhDescriptionsLabel>
                  <XhDescriptionsValue>{{ activeSpider.description }}</XhDescriptionsValue>
                </XhDescriptionsItem>
              </XhDescriptionsRoot>
            </XhTabsContent>

            <XhTabsContent value="operations" class="mg-tab-body xh-loading-stage" :class="{ 'is-loading': opsLoading }">
              <div class="xh-loading-stage__veil">
                <XhSpinner />
              </div>
              <div v-if="!operations.length && !opsLoading" class="mg-empty-hint">
                {{ t('maguire.spiders.no_operations') }}
              </div>
              <div v-for="op in operations" :key="op.operationId" class="mg-op-card">
                <div class="mg-op-card__head">
                  <div class="mg-op-badges">
                    <strong class="mg-mono">{{ op.operationId }}</strong>
                    <XhTagRoot v-if="op.isOpenApi" variant="subtle" size="sm" tone="info">
                      <XhTagLabel>{{ t('maguire.spiders.open_api') }}</XhTagLabel>
                    </XhTagRoot>
                    <XhTagRoot variant="subtle" size="sm" :tone="op.isRetryable ? 'success' : 'neutral'">
                      <XhTagLabel>{{ t('maguire.spiders.retryable') }}: {{ op.isRetryable ? t('maguire.common.yes') : t('maguire.common.no') }}</XhTagLabel>
                    </XhTagRoot>
                  </div>
                  <div class="mg-op-actions">
                    <XhButton
                      v-if="canManageRuns"
                      size="sm"
                      variant="subtle"
                      :disabled="!ctx.hasExplicitRuntime"
                      @click="launchRun(activeSpider, op.operationId)"
                    >
                      <XhButtonLabel>{{ t('maguire.spiders.run_with_op') }}</XhButtonLabel>
                    </XhButton>
                    <XhButton
                      v-if="canManagePlans"
                      size="sm"
                      variant="ghost"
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
            </XhTabsContent>

            <XhTabsContent v-if="canReadPlans" value="plans" class="mg-tab-body">
              <PlanListPanel
                :spider-id="activeSpider.spiderId"
                :default-operation-id="operations[0]?.operationId ?? ''"
                compact
              />
            </XhTabsContent>

            <XhTabsContent value="runs" class="mg-tab-body">
              <div v-if="!spiderRuns.length && !runsLoading" class="mg-empty-hint">
                {{ t('maguire.spiders.no_runs') }}
              </div>
              <XDataTable
                v-else
                :columns="spiderRunColumns"
                :data="spiderRuns"
                row-key="runId"
                size="sm"
                :loading="runsLoading"
              />
            </XhTabsContent>

            <XhTabsContent value="versions" class="mg-tab-body">
              <XDataTable
                :columns="deploymentColumns"
                :data="activeSpider.deployments"
                row-key="version"
                size="sm"
              />
            </XhTabsContent>
          </XhTabsRoot>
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

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 13rem;
}

.mg-drawer-stack,
.mg-tab-body {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  padding-block-start: var(--xh-space-2);
}

.mg-drawer-header {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-3);
  align-items: center;
  justify-content: space-between;
}

.mg-drawer-meta,
.mg-version-picker,
.mg-op-badges,
.mg-op-actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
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
  gap: var(--xh-space-3);
}

@media (max-width: 48rem) {
  .mg-contract-pair {
    grid-template-columns: minmax(0, 1fr);
  }
}

.mg-contract-col {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  min-inline-size: 0;
}

.mg-schema-label {
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-muted);
}

.mg-type-box {
  padding: var(--xh-space-2) var(--xh-space-3);
  overflow-x: auto;
  font-family: var(--xh-font-family-mono);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-default);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-empty-hint {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}

:deep(.mg-cell-inline) {
  display: inline-flex;
  gap: var(--xh-space-1);
  align-items: center;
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
