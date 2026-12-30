<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFormRoot,
  XhSwitch,
} from '@xihan-ui/vue'
import { computed, h, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, SchemaPage, XEditModal, XFieldLabel, XInput, XJsonInput, XNumberInput } from '~/components'
import { runWithToast, toast, useFieldErrors } from '~/composables'
import { mgDatasources, toSchemaPageResult } from '~/contracts'
import { blankToNull, formatDate, jsonTextProblem } from '~/utils'
import { safeParseJson } from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'

type DataSourceRow = ResponseOf<'mg-datasources.list'>['items'][number]

/**
 * 目标域名白名单与并发策略 SchemaPage 面板
 */
defineOptions({ name: 'DomainPolicyPanel' })

const emit = defineEmits<{
  'update:loading': [value: boolean]
}>()

const { t } = useI18n()
const ctx = useMaguireContext()
const schemaPageRef = ref<SchemaPageInstance | null>(null)
const loading = ref(false)

const asRow = (row: object) => row as DataSourceRow

const editorOpen = ref(false)
const editorSubmitting = ref(false)
const editingId = ref<string | null>(null)
const formId = 'mg-domain-policy-form'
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

/** 刷新策略列表 */
function reload(): void {
  void schemaPageRef.value?.reload()
}

/** SchemaPage 资源适配器 */
const resource: SchemaResource<DataSourceRow> = {
  page: async (params: SchemaQueryParams) => {
    loading.value = true
    emit('update:loading', true)
    try {
      const filters = ctx.runtimeCode
        ? [
            { field: 'runtimeCode', operator: 'eq' as const, value: ctx.runtimeCode },
          ]
        : []
      const keyword = typeof params.filters.keyword === 'string'
        ? blankToNull(params.filters.keyword)
        : null
      const resp = await mgDatasources.list({
        page: { index: params.page, size: params.pageSize },
        filters,
        sorts: [],
        keyword,
      })
      return toSchemaPageResult(resp, params)
    }
    finally {
      loading.value = false
      emit('update:loading', false)
    }
  },
}

const fields = computed<ListFieldSchema[]>(() => [
  {
    key: 'keyword',
    title: t('maguire.common.name'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.datasources.search_placeholder'),
    order: 0,
  },
  {
    key: 'sourceCode',
    title: t('maguire.datasources.source_code'),
    dataType: 'string',
    minWidth: 140,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asRow(row).sourceCode),
  },
  {
    key: 'name',
    title: t('maguire.common.name'),
    dataType: 'string',
    minWidth: 150,
    ellipsis: true,
    order: 2,
  },
  {
    key: 'runtimeCode',
    title: t('maguire.common.runtime'),
    dataType: 'string',
    width: 120,
    ellipsis: true,
    order: 3,
  },
  {
    key: 'allowedDomainsJson',
    title: t('maguire.datasources.allowed_domains'),
    dataType: 'string',
    minWidth: 220,
    order: 4,
    render: (row) => {
      const domains = safeParseJson<string[]>(asRow(row).allowedDomainsJson, [])
      return domains.length
        ? domains.join(', ')
        : '-'
    },
  },
  {
    key: 'maxConcurrency',
    title: t('maguire.datasources.max_concurrency'),
    dataType: 'number',
    width: 110,
    order: 5,
  },
  {
    key: 'policyRevision',
    title: t('maguire.runs.revision'),
    dataType: 'number',
    visible: false,
    width: 88,
    order: 6,
  },
  {
    key: 'secretRef',
    title: t('maguire.datasources.secret_vault'),
    dataType: 'enum',
    width: 124,
    order: 7,
    render: row => renderTag(
      asRow(row).secretRef
        ? t('maguire.datasources.secret_bound')
        : t('maguire.datasources.secret_none'),
      asRow(row).secretRef
        ? 'info'
        : 'neutral',
    ),
  },
  {
    key: 'isActive',
    title: t('maguire.common.status'),
    dataType: 'enum',
    width: 96,
    order: 8,
    render: row => renderTag(
      asRow(row).isActive
        ? t('maguire.common.enabled')
        : t('maguire.common.disabled'),
      asRow(row).isActive
        ? 'success'
        : 'neutral',
    ),
  },
  {
    key: 'createdAt',
    title: t('maguire.common.created_at'),
    dataType: 'datetime',
    minWidth: 160,
    order: 9,
    render: row => formatDate(asRow(row).createdAt),
  },
])

const schema = computed<PageSchema>(() => ({
  pageCode: 'maguire.resources.policies',
  pageName: t('maguire.datasources.title'),
  rowKey: 'id',
  fields: fields.value,
  resource: resource as unknown as PageSchema['resource'],
  actions: [
    {
      key: 'create',
      title: t('maguire.datasources.create_btn'),
      scope: 'page',
      tone: 'brand',
      icon: 'lucide:plus',
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-datasources.manage',
    },
    {
      key: 'edit',
      title: t('maguire.common.edit'),
      scope: 'row',
      icon: 'lucide:pencil',
      permission: 'maguire.mg-datasources.manage',
    },
    {
      key: 'enable',
      title: t('maguire.common.enable'),
      scope: 'row',
      icon: 'lucide:power',
      permission: 'maguire.mg-datasources.manage',
      visible: row => !asRow(row).isActive,
    },
    {
      key: 'disable',
      title: t('maguire.common.disable'),
      scope: 'row',
      icon: 'lucide:power-off',
      permission: 'maguire.mg-datasources.manage',
      visible: row => asRow(row).isActive,
    },
    {
      key: 'delete',
      title: t('maguire.common.delete'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.datasources.confirm_delete_desc', { code: asRow(row).sourceCode }),
      permission: 'maguire.mg-datasources.manage',
    },
  ],
}))

/** 打开新建或编辑弹窗 */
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
  form.secretRef = ''
  form.maxConcurrency = row?.maxConcurrency ?? 8
  form.isActive = row?.isActive ?? true
  fieldErrors.clear()
  editorOpen.value = true
}

/** 保存域名与并发策略 */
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
      reload()
    })
  }
  finally {
    editorSubmitting.value = false
  }
}

/** 启停切换 */
async function toggleActive(row: DataSourceRow, next: boolean): Promise<void> {
  await runWithToast('status', () => mgDatasources.update({
    id: row.id,
    name: row.name,
    allowedDomainsJson: row.allowedDomainsJson,
    secretRef: row.secretRef ?? null,
    maxConcurrency: row.maxConcurrency,
    isActive: next,
  }), reload)
}

/** 删除策略 */
async function removePolicy(row: DataSourceRow): Promise<void> {
  await runWithToast('delete', () => mgDatasources.delete({ id: row.id }), reload)
}

/** 分发 SchemaPage 操作事件 */
function onAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRow(payload.row)
    : undefined
  switch (payload.key) {
    case 'create':
      openEditor()
      break
    case 'edit':
      if (row)
        openEditor(row)
      break
    case 'enable':
      if (row)
        void toggleActive(row, true)
      break
    case 'disable':
      if (row)
        void toggleActive(row, false)
      break
    case 'delete':
      if (row)
        void removePolicy(row)
      break
  }
}

watch(() => ctx.runtimeCode, () => {
  editorOpen.value = false
  reload()
})

watch(() => ctx.refreshTick, () => {
  reload()
})

defineExpose({ openEditor, reload })
</script>

<template>
  <SchemaPage ref="schemaPageRef" :schema="schema" @action="onAction">
    <XEditModal
      v-model:show="editorOpen"
      :title="editingId ? t('maguire.datasources.edit_title') : t('maguire.datasources.create_title')"
      :loading="editorSubmitting"
      :form-id="formId"
      :width="640"
    >
      <XhAlertRoot tone="info" variant="subtle" class="mg-secret-notice">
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
  </SchemaPage>
</template>

<style scoped>
.mg-secret-notice {
  margin-block-end: var(--xh-space-3);
}
</style>
