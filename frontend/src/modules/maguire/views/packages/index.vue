<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { HeatmapValue } from '@xihan-ui/headless'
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
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhHeatmapRoot,
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonInput, XPageShell } from '~/components'
import { confirmDanger, dialog, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgPackages } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, formatDate, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  extractRecordList,
  pickBoolean,
  pickNumber,
  pickString,
  statusTone,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type PackageRow = ResponseOf<'mg-packages.list'>['items'][number]

interface MatrixVersionSummary {
  key: string
  packageId: string
  version: string
  contentHash: string
  authoritativeState: string
  isDefaultActive: boolean
  loadedWorkerCount: number
  activeWorkerCount: number
  failedWorkerCount: number
  missingWorkerCount: number
}

interface DriftRow {
  key: string
  workerId: string
  packageVersion: string
  authoritativeState: string
  pluginState: string
  isStale: boolean
  isTelemetryStale: boolean
  sanitizedError: string
  confirmedAtUtc: string
}

const { t, locale } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-packages.manage'))

const loading = ref(false)
const coverage = ref<string | null>(null)
const packages = ref<PackageRow[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = ref(20)
const keyword = ref('')
const rawMatrix = ref<unknown>(null)

const registerOpen = ref(false)
const registerSubmitting = ref(false)
const registerFormId = 'mg-register-package-form'
const form = reactive({
  runtimeCode: '',
  packageCode: '',
  version: '1.0.0',
  contentHash: '',
  spiderIdsJson: '["sample.spider"]',
  entryAssembly: 'Sample.Spiders.dll',
  sdkVersion: '7.0.0',
  artifactPath: '',
  pushToRuntime: true,
})

const fieldErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: form.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    packageCode: form.packageCode.trim()
      ? ''
      : t('maguire.validation.required'),
    version: form.version.trim()
      ? ''
      : t('maguire.validation.required'),
    contentHash: form.contentHash.trim()
      ? ''
      : t('maguire.validation.required'),
    entryAssembly: form.entryAssembly.trim()
      ? ''
      : t('maguire.validation.required'),
    sdkVersion: form.sdkVersion.trim()
      ? ''
      : t('maguire.validation.required'),
    artifactPath: form.pushToRuntime && !form.artifactPath.trim()
      ? t('maguire.packages.push_requires_path')
      : '',
    spiderIdsJson: jsonTextProblem(t, form.spiderIdsJson, 'array'),
  }),
})

/** 拉取制品包分页列表与宿主插件矩阵 */
async function fetchPackages(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const filters = ctx.runtimeCode
      ? [
          { field: 'runtimeCode', operator: 'eq' as const, value: ctx.runtimeCode },
        ]
      : []
    const [listResp, matrixResp] = await Promise.all([
      mgPackages.list({
        page: { index: page.value, size: pageSize.value },
        filters,
        sorts: [],
        keyword: blankToNull(keyword.value),
      }),
      mgPackages.matrix({ runtimeCode: ctx.runtimeCode }),
    ])
    if (!reqGuard.isLatest(seq))
      return
    packages.value = listResp.items
    total.value = listResp.total
    coverage.value = matrixResp.coverage
    rawMatrix.value = matrixResp.matrix ?? null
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

/** 将节点插件状态映射为热力图离散等级（0=Unknown/Missing 1=Loaded/Active 2=Draining 3=Stale/Drift 4=Failed） */
function stateToHeatLevel(pluginState: string, isStale: boolean, isTelemetryStale: boolean): number {
  const normalized = pluginState.toLowerCase()
  if ([
    'unloadfailed',
    'loadfailed',
    'validationfailed',
    'error',
    'failed',
  ].includes(normalized)) {
    return 4
  }
  if (isStale || isTelemetryStale || normalized === 'drift' || normalized === 'mismatch')
    return 3
  if (normalized === 'draining')
    return 2
  if (['loaded', 'active', 'ready'].includes(normalized))
    return 1
  return 0
}

/** 可视化 #4：按宿主 `/v1/cluster/plugins/matrix` 的 `versions[].workerStates[]` 构建 2D 矩阵与异常表 */
const matrixModel = computed(() => {
  const workerSet = new Set<string>()
  const artifactSet = new Set<string>()
  const cells: HeatmapValue[] = []
  const versionSummaries: MatrixVersionSummary[] = []
  const drifts: DriftRow[] = []

  const versionRows = extractRecordList(rawMatrix.value, ['versions'])
  for (const ver of versionRows) {
    const packageId = pickString(ver, ['packageId', 'packageCode'], 'pkg')
    const version = pickString(ver, ['version'], 'unknown')
    const contentHash = pickString(ver, ['contentHash'], '')
    const authoritativeState = pickString(ver, ['authoritativeState', 'state'], 'Unknown')
    const isDefaultActive = pickBoolean(ver, ['isDefaultActive'], false)
    const loadedWorkerCount = pickNumber(ver, ['loadedWorkerCount'], 0) ?? 0
    const activeWorkerCount = pickNumber(ver, ['activeWorkerCount'], 0) ?? 0
    const failedWorkerCount = pickNumber(ver, ['failedWorkerCount'], 0) ?? 0
    const missingWorkerCount = pickNumber(ver, ['missingWorkerCount'], 0) ?? 0
    const artifact = `${packageId} (${version})`
    artifactSet.add(artifact)
    versionSummaries.push({
      key: artifact,
      packageId,
      version,
      contentHash,
      authoritativeState,
      isDefaultActive,
      loadedWorkerCount,
      activeWorkerCount,
      failedWorkerCount,
      missingWorkerCount,
    })

    const workerStates = extractRecordList(ver, ['workerStates'])
    for (const cell of workerStates) {
      const workerId = pickString(cell, ['workerId'], 'worker')
      const pluginState = pickString(cell, ['pluginState', 'state'], 'Unknown')
      const isStale = pickBoolean(cell, ['isStale'], false)
      const isTelemetryStale = pickBoolean(cell, ['isTelemetryStale'], false)
      const sanitizedError = pickString(cell, ['sanitizedError', 'errorMessage', 'error'], '')
      const confirmedAtUtc = pickString(cell, ['confirmedAtUtc'], '')
      workerSet.add(workerId)
      cells.push({
        row: workerId,
        column: artifact,
        value: stateToHeatLevel(pluginState, isStale, isTelemetryStale),
      })

      const isFailed = [
        'unloadfailed',
        'loadfailed',
        'validationfailed',
        'error',
        'failed',
        'missing',
        'unknown',
      ]
        .includes(pluginState.toLowerCase())
      if (isFailed || isStale || isTelemetryStale || sanitizedError) {
        drifts.push({
          key: `${workerId}:${artifact}`,
          workerId,
          packageVersion: artifact,
          authoritativeState,
          pluginState,
          isStale,
          isTelemetryStale,
          sanitizedError,
          confirmedAtUtc,
        })
      }
    }
  }

  return {
    workers: [...workerSet],
    artifacts: [...artifactSet],
    cells,
    versionSummaries,
    drifts,
  }
})

/** 打开注册新 .spider 制品包弹窗 */
function openRegister(): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  form.runtimeCode = ctx.runtimeCode ?? ''
  form.packageCode = ''
  form.version = '1.0.0'
  form.contentHash = ''
  form.spiderIdsJson = '["sample.spider"]'
  form.entryAssembly = 'Sample.Spiders.dll'
  form.sdkVersion = '7.0.0'
  form.artifactPath = ''
  form.pushToRuntime = true
  fieldErrors.clear()
  registerOpen.value = true
}

/** 提交注册新制品包（artifactPath 在后端映射为宿主 sourcePath） */
async function onRegisterSubmit(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  if (!fieldErrors.check())
    return
  registerSubmitting.value = true
  try {
    await runWithToast('save', () => mgPackages.register({
      runtimeCode: form.runtimeCode.trim(),
      packageCode: form.packageCode.trim(),
      version: form.version.trim(),
      contentHash: form.contentHash.trim(),
      spiderIdsJson: form.spiderIdsJson.trim(),
      entryAssembly: form.entryAssembly.trim(),
      sdkVersion: form.sdkVersion.trim(),
      artifactPath: blankToNull(form.artifactPath),
      pushToRuntime: form.pushToRuntime,
    }), () => {
      registerOpen.value = false
      void fetchPackages()
    })
  }
  finally {
    registerSubmitting.value = false
  }
}

/** 带确认护栏执行热插拔生命周期动作，严格把远端错误/UnloadFailed 视为失败 */
async function triggerLifecycle(row: PackageRow, action: 'activate' | 'drain' | 'unload'): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const titleMap = {
    activate: t('maguire.packages.confirm_activate_title'),
    drain: t('maguire.packages.confirm_drain_title'),
    unload: t('maguire.packages.confirm_unload_title'),
  }
  const descMap = {
    activate: t('maguire.packages.confirm_activate_desc', { pkg: `${row.packageCode} (${row.version})` }),
    drain: t('maguire.packages.confirm_drain_desc', { pkg: `${row.packageCode} (${row.version})` }),
    unload: t('maguire.packages.confirm_unload_desc', { pkg: `${row.packageCode} (${row.version})` }),
  }
  const confirmed = action === 'unload'
    ? await confirmDanger({ title: titleMap[action], content: descMap[action] })
    : await dialog.confirm({
        title: titleMap[action],
        content: descMap[action],
        tone: action === 'drain'
          ? 'warning'
          : 'brand',
      })
  if (!confirmed)
    return

  try {
    const resp = action === 'activate'
      ? await mgPackages.activate({ id: row.id, syncRuntime: true })
      : action === 'drain'
        ? await mgPackages.drain({ id: row.id, syncRuntime: true })
        : await mgPackages.unload({ id: row.id, syncRuntime: true })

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
    await fetchPackages()
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

const versionSummaryColumns = computed<XDataTableColumn<MatrixVersionSummary>[]>(() => [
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
    key: 'authoritativeState',
    title: t('maguire.packages.authoritative_state'),
    width: 130,
    render: row => renderTag(row.authoritativeState, statusTone(row.authoritativeState)),
  },
  {
    key: 'contentHash',
    title: t('maguire.packages.content_hash'),
    minWidth: 150,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.contentHash || '-'),
  },
  {
    key: 'missingWorkerCount',
    title: t('maguire.packages.missing_workers'),
    width: 100,
    align: 'right',
    render: row => row.missingWorkerCount > 0
      ? renderTag(String(row.missingWorkerCount), 'danger')
      : String(row.missingWorkerCount),
  },
  {
    key: 'failedWorkerCount',
    title: t('maguire.runs.stage_failed'),
    width: 96,
    align: 'right',
    render: row => row.failedWorkerCount > 0
      ? renderTag(String(row.failedWorkerCount), 'danger')
      : String(row.failedWorkerCount),
  },
])

const packageColumns = computed<XDataTableColumn<PackageRow>[]>(() => [
  {
    key: 'packageCode',
    title: t('maguire.packages.package_code'),
    minWidth: 160,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.packageCode),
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
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 120,
    ellipsis: true,
  },
  {
    key: 'lifecycleState',
    title: t('maguire.packages.lifecycle_state'),
    width: 124,
    render: row => renderTag(row.lifecycleState, statusTone(row.lifecycleState)),
  },
  {
    key: 'sdkVersion',
    title: t('maguire.packages.sdk_version'),
    width: 96,
  },
  {
    key: 'entryAssembly',
    title: t('maguire.packages.entry_assembly'),
    minWidth: 160,
    ellipsis: true,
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
    width: 240,
    fixed: 'right',
    render: row => canManage.value
      ? h('div', { class: 'mg-row-actions' }, [
          h(XhButton, {
            size: 'sm',
            variant: 'subtle',
            disabled: !ctx.hasExplicitRuntime,
            onClick: () => triggerLifecycle(row, 'activate'),
          }, () => t('maguire.packages.action_activate')),
          h(XhButton, {
            size: 'sm',
            variant: 'outline',
            tone: 'warning',
            disabled: !ctx.hasExplicitRuntime,
            onClick: () => triggerLifecycle(row, 'drain'),
          }, () => t('maguire.packages.action_drain')),
          h(XhButton, {
            size: 'sm',
            variant: 'outline',
            tone: 'danger',
            disabled: !ctx.hasExplicitRuntime,
            onClick: () => triggerLifecycle(row, 'unload'),
          }, () => t('maguire.packages.action_unload')),
        ])
      : '-',
  },
])

const driftColumns = computed<XDataTableColumn<DriftRow>[]>(() => [
  {
    key: 'workerId',
    title: t('maguire.cluster.worker_id'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'packageVersion',
    title: t('maguire.packages.deployed_version'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'authoritativeState',
    title: t('maguire.packages.authoritative_state'),
    width: 124,
    render: row => renderTag(row.authoritativeState, statusTone(row.authoritativeState)),
  },
  {
    key: 'pluginState',
    title: t('maguire.common.status'),
    width: 180,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      renderTag(row.pluginState, statusTone(row.pluginState)),
      ...(row.isStale
        ? [
            renderTag(t('maguire.packages.worker_stale'), 'warning'),
          ]
        : []),
      ...(row.isTelemetryStale
        ? [
            renderTag(t('maguire.packages.telemetry_stale'), 'warning'),
          ]
        : []),
    ]),
  },
  {
    key: 'sanitizedError',
    title: t('maguire.common.detail'),
    minWidth: 180,
    ellipsis: true,
  },
])

watch(() => ctx.runtimeCode, () => {
  registerOpen.value = false
  page.value = 1
  rawMatrix.value = null
  void fetchPackages()
})

watch(() => ctx.refreshTick, () => {
  void fetchPackages()
})

onMounted(() => {
  void fetchPackages()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.packages.title')"
        :coverage="coverage"
        :show-range="false"
        :show-tenant="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton
            v-if="canManage"
            size="sm"
            variant="solid"
            :disabled="!ctx.hasExplicitRuntime"
            @click="openRegister"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:upload" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.packages.register_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle">
        <XhAlertIndicator>
          <Icon icon="lucide:triangle-alert" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <!-- Viz #4: Node × Artifact Version 2D Matrix -->
      <MaguirePageCard
        icon="lucide:grid-3x3"
        :title="t('maguire.packages.viz_matrix_title')"
        :subtitle="t('maguire.packages.viz_matrix_desc')"
        :loading="loading"
        :empty="!matrixModel.cells.length"
      >
        <template #extra>
          <div class="mg-legend-pills">
            <XhTagRoot variant="subtle" size="sm" tone="success">
              <XhTagLabel>1: {{ t('maguire.packages.state_loaded') }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="subtle" size="sm" tone="warning">
              <XhTagLabel>2: {{ t('maguire.packages.state_draining') }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="subtle" size="sm" tone="danger">
              <XhTagLabel>3-4: {{ t('maguire.packages.state_drift_error') }}</XhTagLabel>
            </XhTagRoot>
          </div>
        </template>
        <div class="mg-heatmap-scroll">
          <XhHeatmapRoot
            variant="matrix"
            :rows="matrixModel.workers"
            :columns="matrixModel.artifacts"
            :value="matrixModel.cells"
            :levels="5"
            palette="amber"
            :locale="locale"
            :aria-label="t('maguire.packages.viz_matrix_title')"
          />
        </div>
        <XDataTable
          v-if="matrixModel.versionSummaries.length"
          :columns="versionSummaryColumns"
          :data="matrixModel.versionSummaries"
          row-key="key"
          size="sm"
        />
      </MaguirePageCard>

      <!-- 版本漂移、缺失节点与遥测过期异常表 -->
      <MaguirePageCard
        v-if="matrixModel.drifts.length"
        icon="lucide:alert-octagon"
        :title="t('maguire.packages.drift_title')"
        :subtitle="t('maguire.packages.drift_desc')"
        :loading="loading"
      >
        <XDataTable
          :columns="driftColumns"
          :data="matrixModel.drifts"
          row-key="key"
          size="sm"
          :loading="loading"
        />
      </MaguirePageCard>

      <!-- 制品包注册台账 -->
      <MaguirePageCard
        icon="lucide:package"
        :title="t('maguire.packages.registry_title')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="keyword"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.packages.search_placeholder')"
              @enter="fetchPackages"
            />
            <XhButton size="sm" variant="outline" @click="fetchPackages">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XDataTable
          :columns="packageColumns"
          :data="packages"
          row-key="id"
          :loading="loading"
          :pagination="{
            page,
            pageSize,
            itemCount: total,
            onUpdatePage: (next) => { page = next; void fetchPackages() },
            onUpdatePageSize: (next) => { pageSize = next; page = 1; void fetchPackages() },
          }"
        />
      </MaguirePageCard>
    </div>

    <XEditModal
      v-model:show="registerOpen"
      :title="t('maguire.packages.register_title')"
      :loading="registerSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="registerFormId"
      :width="680"
    >
      <XhFormRoot :id="registerFormId" class="xh-edit-form-grid" novalidate @submit="onRegisterSubmit">
        <XhFieldRoot :invalid="fieldErrors.invalid('runtimeCode')" required @focusout="fieldErrors.reveal('runtimeCode')">
          <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.runtimeCode" disabled />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('packageCode')" required @focusout="fieldErrors.reveal('packageCode')">
          <XFieldLabel>{{ t('maguire.packages.package_code') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.packageCode" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('packageCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('version')" required @focusout="fieldErrors.reveal('version')">
          <XFieldLabel>{{ t('maguire.packages.version') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.version" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('version') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('sdkVersion')" required @focusout="fieldErrors.reveal('sdkVersion')">
          <XFieldLabel>{{ t('maguire.packages.sdk_version') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.sdkVersion" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('sdkVersion') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('entryAssembly')" required @focusout="fieldErrors.reveal('entryAssembly')">
          <XFieldLabel>{{ t('maguire.packages.entry_assembly') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.entryAssembly" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('entryAssembly') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('contentHash')" required @focusout="fieldErrors.reveal('contentHash')">
          <XFieldLabel :help="t('maguire.packages.content_hash_help')">
            {{ t('maguire.packages.content_hash') }}
          </XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.contentHash" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('contentHash') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('artifactPath')" :required="form.pushToRuntime" @focusout="fieldErrors.reveal('artifactPath')">
          <XFieldLabel>{{ t('maguire.packages.artifact_path') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.artifactPath" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('artifactPath') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('spiderIdsJson')" required @focusout="fieldErrors.reveal('spiderIdsJson')">
          <XFieldLabel :help="t('maguire.packages.spider_ids_help')">
            {{ t('maguire.packages.spider_ids_json') }}
          </XFieldLabel>
          <XhFieldControl>
            <XJsonInput v-model:value="form.spiderIdsJson" />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('spiderIdsJson') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.packages.push_to_runtime') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.pushToRuntime" />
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

.mg-toolbar,
.mg-legend-pills {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 14rem;
}

.mg-heatmap-scroll {
  overflow-x: auto;
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}

:deep(.mg-cell-inline) {
  display: inline-flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
  align-items: center;
}

:deep(.mg-row-actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
}
</style>
