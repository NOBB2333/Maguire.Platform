<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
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
  XhDescriptionsItem,
  XhDescriptionsLabel,
  XhDescriptionsRoot,
  XhDescriptionsValue,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerRoot,
  XhDrawerTitle,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhSwitch,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonBlock, XPageShell, XSelect } from '~/components'
import { confirmDanger, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgRuntimes } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, formatDate } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import {
  coverageTone,
  createRequestGuard,
  formatDurationMs,
  healthTone,
  isRecord,
  safeParseJson,
} from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type RuntimeRow = ResponseOf<'mg-runtimes.list'>['items'][number]
type TestResp = ResponseOf<'mg-runtimes.test'>

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-runtimes.manage'))

const loading = ref(false)
const items = ref<RuntimeRow[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = ref(20)
const keyword = ref('')

const editorOpen = ref(false)
const editorSubmitting = ref(false)
const editingId = ref<string | null>(null)
const formId = 'mg-runtime-form'
const form = reactive({
  runtimeCode: '',
  name: '',
  baseUrl: 'http://127.0.0.1:5080',
  authKind: 'apikey',
  credential: '',
  clearCredential: false,
  isEnabled: true,
})

const fieldErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: editingId.value || form.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: form.name.trim()
      ? ''
      : t('maguire.validation.required'),
    baseUrl: /^https?:\/\//i.test(form.baseUrl.trim())
      ? ''
      : t('maguire.runtimes.base_url_invalid'),
  }),
})

const testingId = ref<string | null>(null)
const probeDrawerOpen = ref(false)
const probeResult = ref<TestResp | null>(null)

const authKindOptions = [
  { label: 'None', value: 'none' },
  { label: 'ApiKey', value: 'apikey' },
  { label: 'Bearer', value: 'bearer' },
]

/** 拉取多运行域联邦连接清单 */
async function fetchRuntimes(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const resp = await mgRuntimes.list({
      page: { index: page.value, size: pageSize.value },
      filters: [],
      sorts: [],
      keyword: blankToNull(keyword.value),
    })
    if (!reqGuard.isLatest(seq))
      return
    items.value = resp.items
    total.value = resp.total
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

/** 打开新建/编辑运行域连接弹窗 */
function openEditor(row?: RuntimeRow): void {
  editingId.value = row?.id ?? null
  form.runtimeCode = row?.runtimeCode ?? ''
  form.name = row?.name ?? ''
  form.baseUrl = row?.baseUrl ?? 'http://127.0.0.1:5080'
  const normalizedAuth = (row?.authKind ?? 'apikey').toLowerCase()
  form.authKind = ['none', 'bearer', 'apikey'].includes(normalizedAuth)
    ? normalizedAuth
    : 'apikey'
  // 凭证只写不回显明文
  form.credential = ''
  form.clearCredential = false
  form.isEnabled = row?.isEnabled ?? true
  fieldErrors.clear()
  editorOpen.value = true
}

/** 保存运行域连接并同步全局上下文下拉 */
async function onSubmit(): Promise<void> {
  if (!fieldErrors.check())
    return
  editorSubmitting.value = true
  try {
    await runWithToast('save', () => editingId.value
      ? mgRuntimes.update({
          id: editingId.value,
          name: form.name.trim(),
          baseUrl: form.baseUrl.trim(),
          authKind: form.authKind,
          credential: blankToNull(form.credential),
          clearCredential: form.clearCredential,
          isEnabled: form.isEnabled,
        })
      : mgRuntimes.create({
          runtimeCode: form.runtimeCode.trim(),
          name: form.name.trim(),
          baseUrl: form.baseUrl.trim(),
          authKind: form.authKind,
          credential: blankToNull(form.credential),
          isEnabled: form.isEnabled,
        }), () => {
      editorOpen.value = false
      void fetchRuntimes()
      void ctx.loadRuntimes(true)
    })
  }
  finally {
    editorSubmitting.value = false
  }
}

/** 执行实时连通性与能力探测 */
async function testConnection(row: RuntimeRow): Promise<void> {
  testingId.value = row.id
  try {
    const resp = await mgRuntimes.test({ id: row.id })
    probeResult.value = resp
    probeDrawerOpen.value = true
    if (resp.errorMessage)
      toast.warning(`${resp.runtimeCode}: ${resp.errorMessage}`)
    else
      toast.success(t('maguire.runtimes.test_done', { code: resp.runtimeCode, state: resp.healthState, ms: resp.latencyMs }))
    await Promise.all([
      fetchRuntimes(),
      ctx.loadRuntimes(true),
    ])
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    testingId.value = null
  }
}

/** 删除运行域连接 */
async function removeRuntime(row: RuntimeRow): Promise<void> {
  const confirmed = await confirmDanger({
    title: t('maguire.runtimes.confirm_delete_title'),
    content: t('maguire.runtimes.confirm_delete_desc', { code: row.runtimeCode }),
  })
  if (!confirmed)
    return
  await runWithToast('delete', () => mgRuntimes.delete({ id: row.id }), () => {
    void fetchRuntimes()
    void ctx.loadRuntimes(true)
  })
}

/** 从 capabilitiesJson 提取可读能力开关标签 */
const probeCapabilityFlags = computed(() => {
  const parsed = safeParseJson<unknown>(probeResult.value?.capabilitiesJson, null)
  if (!isRecord(parsed))
    return []
  return Object.entries(parsed).map(([key, value]) => ({
    key,
    enabled: Boolean(value),
    display: typeof value === 'boolean'
      ? key
      : `${key}: ${String(value)}`,
  }))
})

const columns = computed<XDataTableColumn<RuntimeRow>[]>(() => [
  {
    key: 'runtimeCode',
    title: t('maguire.runtimes.runtime_code'),
    minWidth: 130,
    render: row => h('span', { class: 'mg-mono' }, row.runtimeCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'baseUrl',
    title: t('maguire.runtimes.base_url'),
    minWidth: 200,
    ellipsis: true,
    render: row => h('span', { class: 'mg-mono' }, row.baseUrl),
  },
  {
    key: 'authKind',
    title: t('maguire.runtimes.auth_kind'),
    width: 130,
    render: row => renderTag(`${row.authKind}${row.hasCredential ? ' · Key' : ''}`, row.hasCredential ? 'info' : 'neutral'),
  },
  {
    key: 'lastHealthState',
    title: t('maguire.runtimes.health_state'),
    width: 112,
    render: row => renderTag(row.lastHealthState || t('maguire.common.unknown'), healthTone(row.lastHealthState)),
  },
  {
    key: 'dbEngine',
    title: t('maguire.runtimes.db_engine'),
    width: 130,
    render: row => row.dbEngine
      ? `${row.dbEngine}${row.schemaVersion
        ? ` (${row.schemaVersion})`
        : ''}`
      : '-',
  },
  {
    key: 'isEnabled',
    title: t('maguire.common.status'),
    width: 90,
    render: row => renderTag(row.isEnabled
      ? t('maguire.common.enabled')
      : t('maguire.common.disabled'), row.isEnabled ? 'success' : 'neutral'),
  },
  {
    key: 'lastTestedAtUtc',
    title: t('maguire.runtimes.last_tested'),
    width: 156,
    render: row => formatDate(row.lastTestedAtUtc),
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
            loading: testingId.value === row.id,
            onClick: () => testConnection(row),
          }, () => t('maguire.runtimes.test_btn')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => openEditor(row),
          }, () => t('maguire.common.edit')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            tone: 'danger',
            onClick: () => removeRuntime(row),
          }, () => t('maguire.common.delete')),
        ])
      : '-',
  },
])

watch(() => ctx.refreshTick, () => {
  void fetchRuntimes()
})

onMounted(() => {
  void fetchRuntimes()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.runtimes.title')"
        :show-range="false"
        :show-tenant="false"
        :loading="loading"
      >
        <template #actions>
          <XhButton v-if="canManage" size="sm" variant="solid" @click="openEditor()">
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.runtimes.create_btn') }}</XhButtonLabel>
          </XhButton>
        </template>
      </MaguireContextBar>
    </template>

    <div class="mg-page">
      <MaguirePageCard
        icon="lucide:server"
        :title="t('maguire.runtimes.list_title')"
        :subtitle="t('maguire.runtimes.list_desc')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="keyword"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.runtimes.search_placeholder')"
              @enter="fetchRuntimes"
            />
            <XhButton size="sm" variant="outline" @click="fetchRuntimes">
              <XhButtonLabel>{{ t('maguire.common.filter') }}</XhButtonLabel>
            </XhButton>
          </div>
        </template>

        <XDataTable
          :columns="columns"
          :data="items"
          row-key="id"
          :loading="loading"
          :pagination="{
            page,
            pageSize,
            itemCount: total,
            onUpdatePage: (next) => { page = next; void fetchRuntimes() },
            onUpdatePageSize: (next) => { pageSize = next; page = 1; void fetchRuntimes() },
          }"
        />
      </MaguirePageCard>
    </div>

    <!-- 新建/编辑运行域连接弹窗 -->
    <XEditModal
      v-model:show="editorOpen"
      :title="editingId ? t('maguire.runtimes.edit_title') : t('maguire.runtimes.create_title')"
      :loading="editorSubmitting"
      :form-id="formId"
      :width="620"
    >
      <XhAlertRoot tone="info" variant="subtle" class="mb-3">
        <XhAlertIndicator>
          <Icon icon="lucide:lock" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.runtimes.credential_write_only_notice') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhAlertRoot v-if="editingId" tone="warning" variant="subtle" class="mb-3">
        <XhAlertIndicator>
          <Icon icon="lucide:info" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ t('maguire.runtimes.origin_auth_change_hint') }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhFormRoot :id="formId" class="xh-edit-form-grid" novalidate @submit="onSubmit">
        <XhFieldRoot :invalid="fieldErrors.invalid('runtimeCode')" :required="!editingId" @focusout="fieldErrors.reveal('runtimeCode')">
          <XFieldLabel>{{ t('maguire.runtimes.runtime_code') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.runtimeCode" :disabled="Boolean(editingId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('name')" required @focusout="fieldErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('baseUrl')" required @focusout="fieldErrors.reveal('baseUrl')">
          <XFieldLabel>{{ t('maguire.runtimes.base_url') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.baseUrl" type="url" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('baseUrl') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.runtimes.auth_kind') }}</XFieldLabel>
          <XhFieldControl>
            <XSelect v-model:value="form.authKind" :options="authKindOptions" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel :help="t('maguire.runtimes.credential_help')">
            {{ t('maguire.runtimes.credential') }}
          </XFieldLabel>
          <XhFieldControl>
            <XInput
              v-model:value="form.credential"
              type="password"
              autocomplete="new-password"
              :placeholder="t('maguire.runtimes.credential_placeholder')"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot v-if="editingId">
          <XFieldLabel>{{ t('maguire.runtimes.clear_credential') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.clearCredential" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.isEnabled" />
          </XhFieldControl>
        </XhFieldRoot>
      </XhFormRoot>
    </XEditModal>

    <!-- 实时连通性与能力探测结果抽屉 -->
    <XhDrawerRoot v-model:open="probeDrawerOpen" placement="right">
      <XhDrawerContent class="w-3xl">
        <XhDrawerTitle>{{ t('maguire.runtimes.probe_drawer_title') }} · {{ probeResult?.runtimeCode }}</XhDrawerTitle>
        <XhDrawerCloseTrigger />
        <div v-if="probeResult" class="mg-probe-stack">
          <div class="mg-probe-badges">
            <XhTagRoot variant="subtle" size="sm" :tone="healthTone(probeResult.healthState)">
              <XhTagLabel>{{ probeResult.healthState }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="outline" size="sm" :tone="coverageTone(probeResult.coverage)">
              <XhTagLabel>{{ probeResult.coverage }}</XhTagLabel>
            </XhTagRoot>
            <XhTagRoot variant="outline" size="sm" tone="neutral">
              <XhTagLabel>HTTP {{ probeResult.httpStatus }} · {{ formatDurationMs(probeResult.latencyMs) }}</XhTagLabel>
            </XhTagRoot>
          </div>

          <XhAlertRoot v-if="probeResult.errorMessage" tone="danger" variant="subtle">
            <XhAlertIndicator>
              <Icon icon="lucide:triangle-alert" width="16" height="16" />
            </XhAlertIndicator>
            <XhAlertContent>
              <XhAlertDescription>{{ probeResult.errorMessage }}</XhAlertDescription>
            </XhAlertContent>
          </XhAlertRoot>

          <XhDescriptionsRoot :columns="2" variant="outline" size="sm">
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.runtimes.db_engine') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ probeResult.dbEngine ?? '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem>
              <XhDescriptionsLabel>{{ t('maguire.runtimes.schema_version') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ probeResult.schemaVersion ?? '-' }}</XhDescriptionsValue>
            </XhDescriptionsItem>
            <XhDescriptionsItem :span="2">
              <XhDescriptionsLabel>{{ t('maguire.runtimes.last_tested') }}</XhDescriptionsLabel>
              <XhDescriptionsValue>{{ formatDate(probeResult.testedAtUtc) }}</XhDescriptionsValue>
            </XhDescriptionsItem>
          </XhDescriptionsRoot>

          <div v-if="probeCapabilityFlags.length" class="mg-probe-flags">
            <XhTagRoot
              v-for="flag in probeCapabilityFlags"
              :key="flag.key"
              variant="subtle"
              size="sm"
              :tone="flag.enabled ? 'success' : 'neutral'"
            >
              <XhTagLabel>{{ flag.display }}</XhTagLabel>
            </XhTagRoot>
          </div>

          <XJsonBlock v-if="probeResult.capabilitiesJson" :raw="probeResult.capabilitiesJson" :default-expanded-depth="2" max-height="20rem" />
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

.mg-toolbar,
.mg-probe-badges,
.mg-probe-flags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 14rem;
}

.mg-probe-stack {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-4);
}

:deep(.mg-mono) {
  font-family: var(--xh-font-family-mono);
}

:deep(.mg-row-actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-1);
}
</style>
