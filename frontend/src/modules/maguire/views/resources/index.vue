<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { CartesianSeries } from '@xihan-ui/headless'
import type { NormalizedResourceScope } from '../../composables/maguire-helpers'
import type { XDataTableColumn } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhCartesianChartRoot,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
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
import { useRoute } from 'vue-router'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonInput } from '~/components'
import { runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgResources } from '~/contracts'
import { useAuthStore } from '~/stores'
import { formatFileSize, jsonTextProblem } from '~/utils'
import DomainPolicyPanel from '../../components/DomainPolicyPanel.vue'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  createRequestGuard,
  formatCount,
  formatOptionalDurationMs,
  normalizeBlockingEntries,
  normalizeResourceScopes,
  toPrettyJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type SnapshotResp = ResponseOf<'mg-resources.snapshot'>
type BlockingResp = ResponseOf<'mg-resources.blocking'>

const { t, locale } = useI18n()
const route = useRoute()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-resources.manage'))
const canReadPolicies = computed(() => auth.can('maguire.mg-datasources.read'))

const activeTopTab = ref<'quotas' | 'policies'>('quotas')
const policiesLoading = ref(false)
const loading = ref(false)
const runIdFilter = ref('')
const snapshot = ref<SnapshotResp | null>(null)
const blocking = ref<BlockingResp | null>(null)

const patchOpen = ref(false)
const patchSubmitting = ref(false)
const patchFormId = 'mg-patch-policy-form'
const patchForm = reactive({
  scope: '',
  scopeId: '',
  policyPatchJson: '{}',
})

const patchErrors = useFieldErrors({
  validate: () => ({
    scope: patchForm.scope.trim()
      ? ''
      : t('maguire.validation.required'),
    scopeId: patchForm.scopeId.trim()
      ? ''
      : t('maguire.validation.required'),
    policyPatchJson: jsonTextProblem(t, patchForm.policyPatchJson, 'object'),
  }),
})

/** 拉取资源快照与结构化多维阻塞诊断 */
async function fetchResources(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const query = {
      ...ctx.queryContext(),
      runId: runIdFilter.value.trim() || null,
    }
    const [snap, blk] = await Promise.all([
      mgResources.snapshot(query),
      mgResources.blocking(query),
    ])
    if (!reqGuard.isLatest(seq))
      return
    snapshot.value = snap
    blocking.value = blk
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

/** 对齐宿主 `ResourcesSnapshotDto` 的真实汇总与作用域列表 */
const normalizedSnapshot = computed(() => normalizeResourceScopes(snapshot.value?.snapshot))

/** 真实资源作用域表（无虚假 9 行默认配额占位） */
const scopeRows = computed<NormalizedResourceScope[]>(() => normalizedSnapshot.value.scopes)

/** Viz #8：严格读取平台结构化 `blocking.entries[]`（缺省回退至真实快照 scopes） */
const blockingRows = computed(() =>
  normalizeBlockingEntries(blocking.value?.entries, blocking.value?.rawSnapshot).slice(0, 12),
)

const blockingSeries = computed<CartesianSeries[]>(() => [
  {
    id: 'currentWaiting',
    mark: 'bar',
    x: 'target',
    y: 'currentWaiting',
    name: t('maguire.resources.waiting_tasks'),
    tone: 'warning',
    labels: 'end',
  },
])

/** 打开内联策略 Revision 调整弹窗，严格预填当前行真实值 */
function openPatchModal(row: NormalizedResourceScope): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  const initialPatch: Record<string, unknown> = {}
  if (row.maxConcurrency !== null)
    initialPatch.maxConcurrency = row.maxConcurrency
  if (row.policyRevision !== null)
    initialPatch.expectedRevision = row.policyRevision

  patchForm.scope = row.scope
  patchForm.scopeId = row.scopeId
  patchForm.policyPatchJson = toPrettyJson(initialPatch) || '{}'
  patchErrors.clear()
  patchOpen.value = true
}

/** 提交策略补丁（自然排空收敛） */
async function onPatchSubmit(): Promise<void> {
  if (!ctx.hasExplicitRuntime || !patchErrors.check())
    return
  patchSubmitting.value = true
  try {
    await runWithToast('save', () => mgResources.patchPolicy({
      ...ctx.queryContext(),
      scope: patchForm.scope.trim(),
      scopeId: patchForm.scopeId.trim(),
      policyPatchJson: patchForm.policyPatchJson.trim(),
    }), () => {
      patchOpen.value = false
      void fetchResources()
    })
  }
  finally {
    patchSubmitting.value = false
  }
}

const uncollectedLabel = computed(() => t('maguire.common.uncollected'))

const scopeColumns = computed<XDataTableColumn<NormalizedResourceScope>[]>(() => [
  {
    key: 'scope',
    title: t('maguire.resources.dimension'),
    width: 120,
    render: row => renderTag(row.scope, 'info'),
  },
  {
    key: 'scopeId',
    title: t('maguire.resources.scope_id'),
    minWidth: 160,
    ellipsis: true,
  },
  {
    key: 'inUseConcurrency',
    title: t('maguire.resources.in_flight'),
    width: 96,
    align: 'right',
    render: row => formatCount(row.inUseConcurrency),
  },
  {
    key: 'maxConcurrency',
    title: t('maguire.resources.limit'),
    width: 96,
    align: 'right',
    render: row => formatCount(row.maxConcurrency),
  },
  {
    key: 'availableConcurrency',
    title: t('maguire.resources.available_concurrency'),
    width: 96,
    align: 'right',
    render: row => formatCount(row.availableConcurrency),
  },
  {
    key: 'currentWaiting',
    title: t('maguire.resources.waiting_tasks'),
    width: 96,
    align: 'right',
  },
  {
    key: 'policyRevision',
    title: t('maguire.runs.revision'),
    width: 84,
    align: 'right',
    render: row => formatCount(row.policyRevision),
  },
  {
    key: 'primaryWaitCondition',
    title: t('maguire.resources.primary_wait_condition'),
    width: 140,
    ellipsis: true,
  },
  {
    key: 'actions',
    title: t('maguire.common.actions'),
    width: 124,
    fixed: 'right',
    render: row => canManage.value
      ? h(XhButton, {
          size: 'sm',
          variant: 'subtle',
          disabled: !ctx.hasExplicitRuntime,
          onClick: () => openPatchModal(row),
        }, () => t('maguire.resources.patch_btn'))
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  patchOpen.value = false
  void fetchResources()
})

watch([
  () => ctx.normalizedTenantId,
  () => ctx.refreshTick,
], () => {
  void fetchResources()
})

onMounted(() => {
  if (route.query.tab === 'policies' && canReadPolicies.value)
    activeTopTab.value = 'policies'
  void fetchResources()
})
</script>

<template>
  <div class="mg-schema-shell">
    <MaguireContextBar
      class="shrink-0"
      :title="t('maguire.resources.title')"
      :coverage="snapshot?.coverage ?? blocking?.coverage ?? null"
      :show-range="false"
      :loading="activeTopTab === 'policies' ? policiesLoading : loading"
    >
      <template #actions>
        <XInput
          v-if="activeTopTab === 'quotas'"
          v-model:value="runIdFilter"
          clearable
          class="mg-run-input"
          :placeholder="t('maguire.failures.run_id_placeholder')"
          @enter="fetchResources"
        />
      </template>
    </MaguireContextBar>

    <div class="mg-schema-body">
      <XhTabsRoot v-model:value="activeTopTab" variant="line" class="mg-schema-tabs">
        <XhTabsList class="shrink-0">
          <XhTabsTrigger value="quotas">
            {{ t('maguire.resources.tab_quotas') }}
          </XhTabsTrigger>
          <XhTabsTrigger v-if="canReadPolicies" value="policies">
            {{ t('maguire.resources.tab_domain_policies') }}
          </XhTabsTrigger>
          <XhTabsIndicator />
        </XhTabsList>

        <XhTabsContent value="quotas" class="mg-schema-tab-panel mg-scroll-panel">
          <XhAlertRoot v-if="canManage && !ctx.hasExplicitRuntime" tone="warning" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:triangle-alert" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ t('maguire.context.explicit_runtime_required') }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <!-- 真实五阶段资源负载卡片 -->
          <section class="mg-stage-grid" :aria-label="t('maguire.resources.stages_title')">
            <div class="mg-stage-card">
              <span class="mg-stage-card__label">{{ t('maguire.resources.stage_http') }}</span>
              <strong class="mg-stage-card__value">{{ formatCount(normalizedSnapshot.totalHttpInUse) }}</strong>
              <span class="mg-stage-card__meta">{{ t('maguire.resources.waiting_tasks') }}: {{ formatCount(normalizedSnapshot.totalHttpWaiters) }}</span>
            </div>

            <div class="mg-stage-card">
              <span class="mg-stage-card__label">{{ t('maguire.resources.stage_playwright') }}</span>
              <strong class="mg-stage-card__value">{{ formatCount(normalizedSnapshot.activeBrowserSessionCount ?? blocking?.browserActiveSessions) }}</strong>
              <span class="mg-stage-card__meta">
                {{ t('maguire.resources.browser_processes') }}: {{ formatCount(normalizedSnapshot.totalBrowserProcessCount) }} · {{ t('maguire.resources.browser_sessions') }}: {{ formatCount(normalizedSnapshot.activeBrowserSessionCount ?? blocking?.browserActiveSessions) }}
              </span>
            </div>

            <div class="mg-stage-card">
              <span class="mg-stage-card__label">{{ t('maguire.resources.stage_downloads') }}</span>
              <strong class="mg-stage-card__value">{{ formatCount(normalizedSnapshot.totalDownloadsInUse) }}</strong>
            </div>

            <div class="mg-stage-card">
              <span class="mg-stage-card__label">{{ t('maguire.resources.stage_byte_buffer') }}</span>
              <strong class="mg-stage-card__value">{{ normalizedSnapshot.currentWorkerBufferedBytes !== null ? formatFileSize(normalizedSnapshot.currentWorkerBufferedBytes) : '-' }}</strong>
              <span class="mg-stage-card__meta">{{ t('maguire.resources.limit') }}: {{ normalizedSnapshot.maxBufferedBytesPerWorker !== null ? formatFileSize(normalizedSnapshot.maxBufferedBytesPerWorker) : '-' }}</span>
            </div>

            <div class="mg-stage-card">
              <span class="mg-stage-card__label">{{ t('maguire.resources.stage_waiters') }}</span>
              <strong class="mg-stage-card__value">{{ formatCount(blocking?.waiterCount) }}</strong>
              <span class="mg-stage-card__meta">{{ t('maguire.resources.queue_wait') }}: {{ formatOptionalDurationMs(blocking?.queueWaitMs, uncollectedLabel) }}</span>
            </div>
          </section>

          <!-- Viz #8: Multi-Dimensional Resource Blocking Analysis -->
          <MaguirePageCard
            icon="lucide:bar-chart-3"
            :title="t('maguire.resources.viz_blocking_title')"
            :subtitle="t('maguire.resources.viz_blocking_desc')"
            :loading="loading"
            :empty="!blockingRows.length"
          >
            <div class="mg-blocking-tags">
              <XhTagRoot
                v-for="item in blockingRows.slice(0, 6)"
                :key="item.target"
                variant="subtle"
                size="sm"
                tone="warning"
              >
                <XhTagLabel>{{ item.target }} · {{ item.primaryWaitCondition }} ({{ item.currentWaiting }})</XhTagLabel>
              </XhTagRoot>
            </div>
            <div class="mg-chart-box">
              <XhCartesianChartRoot
                :data="blockingRows"
                :series="blockingSeries"
                orientation="horizontal"
                :locale="locale"
                :aria-label="t('maguire.resources.viz_blocking_title')"
              />
            </div>
          </MaguirePageCard>

          <!-- 真实作用域配额表（无伪造 9 行占位） -->
          <MaguirePageCard
            icon="lucide:gauge"
            :title="t('maguire.resources.quotas_title')"
            :loading="loading"
            :empty="!scopeRows.length"
            :empty-text="t('maguire.resources.empty_policies')"
          >
            <XhAlertRoot tone="warning" variant="subtle">
              <XhAlertIndicator>
                <Icon icon="lucide:triangle-alert" width="16" height="16" />
              </XhAlertIndicator>
              <XhAlertContent>
                <XhAlertDescription>
                  {{ t('maguire.resources.non_additive_warning') }}
                </XhAlertDescription>
              </XhAlertContent>
            </XhAlertRoot>

            <XDataTable
              :columns="scopeColumns"
              :data="scopeRows"
              row-key="rowKey"
              :loading="loading"
            />
          </MaguirePageCard>
        </XhTabsContent>

        <XhTabsContent v-if="canReadPolicies" value="policies" class="mg-schema-tab-panel">
          <DomainPolicyPanel @update:loading="val => policiesLoading = val" />
        </XhTabsContent>
      </XhTabsRoot>
    </div>

    <XEditModal
      v-model:show="patchOpen"
      :title="t('maguire.resources.patch_modal_title')"
      :loading="patchSubmitting"
      :save-disabled="!ctx.hasExplicitRuntime"
      :form-id="patchFormId"
      :width="620"
    >
      <XhAlertRoot tone="info" variant="subtle" class="mg-patch-hint">
        <XhAlertIndicator>
          <Icon icon="lucide:info" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.resources.patch_hint_no_defaults') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhFormRoot :id="patchFormId" class="xh-edit-form-grid" novalidate @submit="onPatchSubmit">
        <XhFieldRoot :invalid="patchErrors.invalid('scope')" required @focusout="patchErrors.reveal('scope')">
          <XFieldLabel>{{ t('maguire.resources.dimension') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="patchForm.scope" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ patchErrors.error('scope') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="patchErrors.invalid('scopeId')" required @focusout="patchErrors.reveal('scopeId')">
          <XFieldLabel>{{ t('maguire.resources.scope_id') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="patchForm.scopeId" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ patchErrors.error('scopeId') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="patchErrors.invalid('policyPatchJson')" required @focusout="patchErrors.reveal('policyPatchJson')">
          <XFieldLabel :help="t('maguire.resources.policy_patch_help')">
            {{ t('maguire.resources.policy_patch_json') }}
          </XFieldLabel>
          <XhFieldControl>
            <XJsonInput v-model:value="patchForm.policyPatchJson" />
          </XhFieldControl>
          <XhFieldErrorText>{{ patchErrors.error('policyPatchJson') }}</XhFieldErrorText>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>
  </div>
</template>

<style scoped>
.mg-scroll-panel:not([hidden]) {
  overflow-y: auto;
}
.mg-page {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
  padding: var(--xh-space-4);
}

.mg-run-input {
  inline-size: 13rem;
}

.mg-stage-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr));
  gap: var(--xh-space-3);
}

.mg-stage-card {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  padding: var(--xh-space-3) var(--xh-space-4);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-stage-card__label {
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-stage-card__value {
  font-size: var(--xh-font-size-lg);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-stage-card__meta {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-blocking-tags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
}

.mg-chart-box {
  min-block-size: 16rem;
}

.mg-patch-hint {
  margin-block-end: var(--xh-space-3);
}
</style>
