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
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhSwitch,
} from '@xihan-ui/vue'
import { computed, h, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, XDataTable, XEditModal, XFieldLabel, XInput, XJsonInput, XNumberInput, XPageShell } from '~/components'
import { confirmDanger, runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgDatasources } from '~/contracts'
import { useAuthStore } from '~/stores'
import { blankToNull, formatDate, jsonTextProblem } from '~/utils'
import MaguireContextBar from '../../components/MaguireContextBar.vue'
import MaguirePageCard from '../../components/MaguirePageCard.vue'
import { createRequestGuard, safeParseJson } from '../../composables/maguire-helpers'
import { useMaguireContext } from '../../composables/useMaguireContext'

type DataSourceRow = ResponseOf<'mg-datasources.list'>['items'][number]

const { t } = useI18n()
const ctx = useMaguireContext()
const auth = useAuthStore()
const reqGuard = createRequestGuard()

const canManage = computed(() => auth.can('maguire.mg-datasources.manage'))

const loading = ref(false)
const items = ref<DataSourceRow[]>([])
const total = ref(0)
const page = ref(1)
const pageSize = ref(20)
const keyword = ref('')

const editorOpen = ref(false)
const editorSubmitting = ref(false)
const editingId = ref<string | null>(null)
const formId = 'mg-datasource-form'
const form = reactive({
  runtimeCode: '',
  sourceCode: '',
  name: '',
  allowedDomainsJson: '["example.com"]',
  secretRef: '',
  maxConcurrency: 8 as number | null,
  isActive: true,
})

const fieldErrors = useFieldErrors({
  validate: () => ({
    runtimeCode: editingId.value || form.runtimeCode.trim()
      ? ''
      : t('maguire.validation.required'),
    sourceCode: editingId.value || form.sourceCode.trim()
      ? ''
      : t('maguire.validation.required'),
    name: form.name.trim()
      ? ''
      : t('maguire.validation.required'),
    allowedDomainsJson: jsonTextProblem(t, form.allowedDomainsJson, 'array'),
  }),
})

/** 拉取授权数据源分页列表 */
async function fetchDatasources(): Promise<void> {
  const seq = reqGuard.next()
  loading.value = true
  try {
    const filters = ctx.runtimeCode
      ? [
          { field: 'runtimeCode', operator: 'eq' as const, value: ctx.runtimeCode },
        ]
      : []
    const resp = await mgDatasources.list({
      page: { index: page.value, size: pageSize.value },
      filters,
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

/** 打开新建或编辑授权数据源弹窗（密钥引用只写不回显明文） */
function openEditor(row?: DataSourceRow): void {
  if (!row && !ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  editingId.value = row?.id ?? null
  form.runtimeCode = row?.runtimeCode ?? ctx.runtimeCode ?? ''
  form.sourceCode = row?.sourceCode ?? ''
  form.name = row?.name ?? ''
  form.allowedDomainsJson = row?.allowedDomainsJson ?? '["example.com"]'
  // 密钥槽位只写不回显，留空表示保留现存密文引用
  form.secretRef = ''
  form.maxConcurrency = row?.maxConcurrency ?? 8
  form.isActive = row?.isActive ?? true
  fieldErrors.clear()
  editorOpen.value = true
}

/** 提交新建或更新授权数据源 */
async function onSubmit(): Promise<void> {
  if (!fieldErrors.check())
    return
  editorSubmitting.value = true
  try {
    const maxConcurrency = Math.max(1, form.maxConcurrency ?? 8)
    await runWithToast('save', () => editingId.value
      ? mgDatasources.update({
          id: editingId.value,
          name: form.name.trim(),
          allowedDomainsJson: form.allowedDomainsJson.trim(),
          secretRef: blankToNull(form.secretRef),
          maxConcurrency,
          isActive: form.isActive,
        })
      : mgDatasources.create({
          runtimeCode: form.runtimeCode.trim(),
          sourceCode: form.sourceCode.trim(),
          name: form.name.trim(),
          allowedDomainsJson: form.allowedDomainsJson.trim(),
          secretRef: blankToNull(form.secretRef),
          maxConcurrency,
          isActive: form.isActive,
        }), () => {
      editorOpen.value = false
      void fetchDatasources()
    })
  }
  finally {
    editorSubmitting.value = false
  }
}

/** 启停切换 */
async function toggleActive(row: DataSourceRow): Promise<void> {
  await runWithToast('status', () => mgDatasources.update({
    id: row.id,
    name: row.name,
    allowedDomainsJson: row.allowedDomainsJson,
    secretRef: row.secretRef ?? null,
    maxConcurrency: row.maxConcurrency,
    isActive: !row.isActive,
  }), () => {
    void fetchDatasources()
  })
}

/** 删除数据源 */
async function removeDatasource(row: DataSourceRow): Promise<void> {
  const confirmed = await confirmDanger({
    title: t('maguire.datasources.confirm_delete_title'),
    content: t('maguire.datasources.confirm_delete_desc', { code: row.sourceCode }),
  })
  if (!confirmed)
    return
  await runWithToast('delete', () => mgDatasources.delete({ id: row.id }), () => {
    void fetchDatasources()
  })
}

const columns = computed<XDataTableColumn<DataSourceRow>[]>(() => [
  {
    key: 'sourceCode',
    title: t('maguire.datasources.source_code'),
    minWidth: 140,
    render: row => h('span', { class: 'mg-mono' }, row.sourceCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    minWidth: 150,
    ellipsis: true,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    width: 120,
    ellipsis: true,
  },
  {
    key: 'allowedDomainsJson',
    title: t('maguire.datasources.allowed_domains'),
    minWidth: 200,
    render: (row) => {
      const domains = safeParseJson<string[]>(row.allowedDomainsJson, [])
      return domains.length
        ? domains.join(', ')
        : '-'
    },
  },
  {
    key: 'maxConcurrency',
    title: t('maguire.datasources.max_concurrency'),
    width: 110,
    align: 'right',
  },
  {
    key: 'policyRevision',
    title: t('maguire.runs.revision'),
    width: 84,
    align: 'right',
  },
  {
    key: 'secretRef',
    title: t('maguire.datasources.secret_vault'),
    width: 140,
    render: row => renderTag(
      row.secretRef
        ? t('maguire.datasources.secret_bound')
        : t('maguire.datasources.secret_none'),
      row.secretRef ? 'info' : 'neutral',
    ),
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    width: 100,
    render: row => renderTag(row.isActive
      ? t('maguire.common.enabled')
      : t('maguire.common.disabled'), row.isActive ? 'success' : 'neutral'),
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
    width: 220,
    fixed: 'right',
    render: row => canManage.value
      ? h('div', { class: 'mg-row-actions' }, [
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => openEditor(row),
          }, () => t('maguire.common.edit')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            onClick: () => toggleActive(row),
          }, () => row.isActive
            ? t('maguire.common.disable')
            : t('maguire.common.enable')),
          h(XhButton, {
            size: 'sm',
            variant: 'ghost',
            tone: 'danger',
            onClick: () => removeDatasource(row),
          }, () => t('maguire.common.delete')),
        ])
      : '-',
  },
])

watch(() => ctx.runtimeCode, () => {
  editorOpen.value = false
  page.value = 1
  void fetchDatasources()
})

watch(() => ctx.refreshTick, () => {
  void fetchDatasources()
})

onMounted(() => {
  void fetchDatasources()
})
</script>

<template>
  <XPageShell>
    <template #header>
      <MaguireContextBar
        :title="t('maguire.datasources.title')"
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
            @click="openEditor()"
          >
            <XhButtonPrefix>
              <Icon icon="lucide:plus" width="14" height="14" />
            </XhButtonPrefix>
            <XhButtonLabel>{{ t('maguire.datasources.create_btn') }}</XhButtonLabel>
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

      <MaguirePageCard
        icon="lucide:database"
        :title="t('maguire.datasources.list_title')"
        :subtitle="t('maguire.datasources.list_desc')"
        :loading="loading"
      >
        <template #extra>
          <div class="mg-toolbar">
            <XInput
              v-model:value="keyword"
              clearable
              class="mg-filter-input"
              :placeholder="t('maguire.datasources.search_placeholder')"
              @enter="fetchDatasources"
            />
            <XhButton size="sm" variant="outline" @click="fetchDatasources">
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
            onUpdatePage: (next) => { page = next; void fetchDatasources() },
            onUpdatePageSize: (next) => { pageSize = next; page = 1; void fetchDatasources() },
          }"
        />
      </MaguirePageCard>
    </div>

    <XEditModal
      v-model:show="editorOpen"
      :title="editingId ? t('maguire.datasources.edit_title') : t('maguire.datasources.create_title')"
      :loading="editorSubmitting"
      :form-id="formId"
      :width="640"
    >
      <XhAlertRoot tone="info" variant="subtle" class="mb-3">
        <XhAlertIndicator>
          <Icon icon="lucide:lock" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>
            {{ t('maguire.datasources.secret_write_only_notice') }}
          </XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <XhFormRoot :id="formId" class="xh-edit-form-grid" novalidate @submit="onSubmit">
        <XhFieldRoot :invalid="fieldErrors.invalid('runtimeCode')" :required="!editingId" @focusout="fieldErrors.reveal('runtimeCode')">
          <XFieldLabel>{{ t('maguire.common.runtime') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.runtimeCode" :disabled="Boolean(editingId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('runtimeCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('sourceCode')" :required="!editingId" @focusout="fieldErrors.reveal('sourceCode')">
          <XFieldLabel>{{ t('maguire.datasources.source_code') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.sourceCode" :disabled="Boolean(editingId)" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('sourceCode') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot :invalid="fieldErrors.invalid('name')" required @focusout="fieldErrors.reveal('name')">
          <XFieldLabel>{{ t('maguire.common.name') }}</XFieldLabel>
          <XhFieldControl>
            <XInput v-model:value="form.name" clearable />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('name') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot>
          <XFieldLabel>{{ t('maguire.datasources.max_concurrency') }}</XFieldLabel>
          <XhFieldControl>
            <XNumberInput v-model:value="form.maxConcurrency" :min="1" :precision="0" />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel :help="t('maguire.datasources.secret_ref_help')">
            {{ t('maguire.datasources.secret_ref') }}
          </XFieldLabel>
          <XhFieldControl>
            <XInput
              v-model:value="form.secretRef"
              type="password"
              autocomplete="new-password"
              :placeholder="t('maguire.datasources.secret_ref_placeholder')"
            />
          </XhFieldControl>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2" :invalid="fieldErrors.invalid('allowedDomainsJson')" required @focusout="fieldErrors.reveal('allowedDomainsJson')">
          <XFieldLabel :help="t('maguire.datasources.allowed_domains_help')">
            {{ t('maguire.datasources.allowed_domains') }}
          </XFieldLabel>
          <XhFieldControl>
            <XJsonInput v-model:value="form.allowedDomainsJson" />
          </XhFieldControl>
          <XhFieldErrorText>{{ fieldErrors.error('allowedDomainsJson') }}</XhFieldErrorText>
        </XhFieldRoot>

        <XhFieldRoot class="xh-span-2">
          <XFieldLabel>{{ t('maguire.common.enabled') }}</XFieldLabel>
          <XhFieldControl>
            <XhSwitch v-model:checked="form.isActive" />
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

.mg-toolbar {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-filter-input {
  inline-size: 14rem;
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
