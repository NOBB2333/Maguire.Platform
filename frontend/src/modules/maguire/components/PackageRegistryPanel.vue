<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { ListFieldSchema, PageSchema, SchemaActionPayload, SchemaPageInstance, SchemaQueryParams, SchemaResource } from '~/components'
import type { ResponseOf } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhDrawerBody,
  XhDrawerCloseTrigger,
  XhDrawerContent,
  XhDrawerHeader,
  XhDrawerRoot,
  XhDrawerTitle,
  XhFieldControl,
  XhFieldErrorText,
  XhFieldRoot,
  XhFileUploadDropzone,
  XhFileUploadHiddenInput,
  XhFileUploadItem,
  XhFileUploadItemDeleteTrigger,
  XhFileUploadItemName,
  XhFileUploadItemSizeText,
  XhFileUploadList,
  XhFileUploadRoot,
  XhFileUploadTrigger,
  XhFormRoot,
  XhSwitch,
  XhTabsContent,
  XhTabsIndicator,
  XhTabsList,
  XhTabsRoot,
  XhTabsTrigger,
} from '@xihan-ui/vue'
import { computed, h, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { renderTag, SchemaPage, XEditModal, XFieldLabel, XInput, XJsonInput } from '~/components'
import { runWithToast, toast, toastLoadFailed, useFieldErrors } from '~/composables'
import { mgPackages, toSchemaPageResult } from '~/contracts'
import { blankToNull, formatDate, jsonTextProblem } from '~/utils'
import { fileToBase64, statusTone } from '../composables/maguire-helpers'
import { useMaguireContext } from '../composables/useMaguireContext'
import PackageDocsViewer from './PackageDocsViewer.vue'

type PackageRow = ResponseOf<'mg-packages.list'>['items'][number]

/**
 * 制品包注册台账 SchemaPage 与原生拖拽 `.spider` 上传弹窗（节点 × 版本矩阵已迁移至集群拓扑页）
 */
defineOptions({ name: 'PackageRegistryPanel' })

const props = withDefaults(defineProps<{
  /** 是否以宽幅抽屉承载台账表格（上传弹窗始终独立挂载） */
  drawer?: boolean
  /** 抽屉开关状态（仅 drawer 模式下生效） */
  drawerOpen?: boolean
}>(), {
  drawer: false,
  drawerOpen: false,
})

const emit = defineEmits<{
  'update:coverage': [value: string | null]
  'update:loading': [value: boolean]
  'update:drawerOpen': [value: boolean]
  /** 上传或生命周期变更完成后通知宿主刷新 */
  'changed': []
}>()

const { t } = useI18n()
const ctx = useMaguireContext()
const schemaPageRef = ref<SchemaPageInstance | null>(null)
const loading = ref(false)

const asRow = (row: object) => row as PackageRow

const uploadOpen = ref(false)
const uploadMode = ref<'upload' | 'path'>('upload')
const uploadSubmitting = ref(false)
const docsDrawerOpen = ref(false)
const docsTarget = ref<{ packageId: string, version: string, runtimeCode: string | null } | null>(null)
const uploadFiles = ref<File[]>([])
const selectedFile = computed<File | null>(() => uploadFiles.value[0] ?? null)
const activateAfterUpload = ref(true)
const uploadFormId = 'mg-upload-package-form'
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

/** 刷新 SchemaPage 列表 */
function reload(): void {
  void schemaPageRef.value?.reload()
}

/** SchemaPage 资源适配器：拉取制品包分页列表 */
const resource: SchemaResource<PackageRow> = {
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
      const listResp = await mgPackages.list({
        page: { index: params.page, size: params.pageSize },
        filters,
        sorts: [],
        keyword,
      })
      emit('update:coverage', 'complete')
      return toSchemaPageResult(listResp, params)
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
    title: t('maguire.packages.package_code'),
    dataType: 'string',
    visible: false,
    searchable: true,
    searchPlaceholder: t('maguire.packages.search_placeholder'),
    order: 0,
  },
  {
    key: 'packageCode',
    title: t('maguire.packages.package_code'),
    dataType: 'string',
    minWidth: 160,
    ellipsis: true,
    order: 1,
    render: row => h('span', { class: 'mg-mono' }, asRow(row).packageCode),
  },
  {
    key: 'version',
    title: t('maguire.packages.version'),
    dataType: 'string',
    width: 150,
    order: 2,
    render: row => h('div', { class: 'mg-cell-inline' }, [
      h('span', { class: 'mg-mono' }, asRow(row).version),
      ...(asRow(row).isDefaultActive
        ? [
            renderTag(t('maguire.packages.default_active'), 'success'),
          ]
        : []),
    ]),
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
    key: 'lifecycleState',
    title: t('maguire.packages.lifecycle_state'),
    dataType: 'enum',
    width: 128,
    order: 4,
    render: row => renderTag(asRow(row).lifecycleState, statusTone(asRow(row).lifecycleState)),
  },
  {
    key: 'sdkVersion',
    title: t('maguire.packages.sdk_version'),
    dataType: 'string',
    width: 96,
    order: 5,
  },
  {
    key: 'entryAssembly',
    title: t('maguire.packages.entry_assembly'),
    dataType: 'string',
    visible: false,
    minWidth: 160,
    ellipsis: true,
    order: 6,
  },
  {
    key: 'createdAt',
    title: t('maguire.common.created_at'),
    dataType: 'datetime',
    minWidth: 160,
    order: 7,
    render: row => formatDate(asRow(row).createdAt),
  },
])

const schema = computed<PageSchema>(() => ({
  pageCode: 'maguire.spiders.packages',
  pageName: t('maguire.packages.registry_title'),
  rowKey: 'id',
  fields: fields.value,
  resource: resource as unknown as PageSchema['resource'],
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
      key: 'docs',
      title: t('maguire.packages.action_docs'),
      scope: 'row',
      icon: 'lucide:book-open',
      permission: 'maguire.mg-packages.read',
    },
    {
      key: 'activate',
      title: t('maguire.packages.action_activate'),
      scope: 'row',
      icon: 'lucide:zap',
      confirm: true,
      confirmText: row => t('maguire.packages.confirm_activate_desc', { pkg: `${asRow(row).packageCode} (${asRow(row).version})` }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-packages.manage',
    },
    {
      key: 'drain',
      title: t('maguire.packages.action_drain'),
      scope: 'row',
      icon: 'lucide:pause-circle',
      tone: 'warning',
      confirm: true,
      confirmText: row => t('maguire.packages.confirm_drain_desc', { pkg: `${asRow(row).packageCode} (${asRow(row).version})` }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-packages.manage',
    },
    {
      key: 'unload',
      title: t('maguire.packages.action_unload'),
      scope: 'row',
      icon: 'lucide:trash-2',
      tone: 'danger',
      confirm: true,
      confirmText: row => t('maguire.packages.confirm_unload_desc', { pkg: `${asRow(row).packageCode} (${asRow(row).version})` }),
      disabled: () => !ctx.hasExplicitRuntime,
      permission: 'maguire.mg-packages.manage',
    },
  ],
}))

/** 打开上传/注册 .spider 制品包弹窗 */
function openUpload(mode: 'upload' | 'path' = 'upload'): void {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  uploadMode.value = mode
  uploadFiles.value = []
  activateAfterUpload.value = true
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
  uploadOpen.value = true
}

/** 同步原生拖拽组件的文件集合（单文件模式） */
function onFilesUpdate(files: File[]): void {
  uploadFiles.value = files.slice(-1)
}

/** 拒绝不支持的扩展名或异常文件时给出提示 */
function onFileReject(): void {
  toast.warning(t('maguire.packages.file_required'))
}

/** 提交直接上传 .spider 文件 */
async function onUploadSubmit(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  if (!selectedFile.value) {
    toast.warning(t('maguire.packages.file_required'))
    return
  }
  uploadSubmitting.value = true
  try {
    const file = selectedFile.value
    const base64Content = await fileToBase64(file)
    const resp = await mgPackages.upload({
      runtimeCode: ctx.runtimeCode!,
      fileName: file.name,
      base64Content,
      activate: activateAfterUpload.value,
    })
    if (resp.runtimeError) {
      toast.danger(t('maguire.packages.remote_failed', { msg: resp.runtimeError }))
    }
    else {
      toast.success(t('maguire.packages.upload_done', {
        name: file.name,
        state: resp.package.lifecycleState,
      }))
    }
    uploadOpen.value = false
    uploadFiles.value = []
    reload()
    emit('changed')
  }
  catch (error) {
    toastLoadFailed(error)
  }
  finally {
    uploadSubmitting.value = false
  }
}

/** 提交高级路径注册 */
async function onRegisterSubmit(): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
  if (!fieldErrors.check())
    return
  uploadSubmitting.value = true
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
      uploadOpen.value = false
      reload()
      emit('changed')
    })
  }
  finally {
    uploadSubmitting.value = false
  }
}

/** 执行热插拔生命周期动作（SchemaPage 已在 confirm: true 时完成二次确认） */
async function triggerLifecycle(row: PackageRow, action: 'activate' | 'drain' | 'unload'): Promise<void> {
  if (!ctx.hasExplicitRuntime) {
    toast.warning(t('maguire.context.explicit_runtime_required'))
    return
  }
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
    reload()
    emit('changed')
  }
  catch (error) {
    toastLoadFailed(error)
  }
}

/** 打开指定制品包版本的内嵌说明文档抽屉 */
function openPackageDocs(row: PackageRow): void {
  docsTarget.value = {
    packageId: row.packageCode,
    version: row.version,
    runtimeCode: row.runtimeCode || ctx.runtimeCode,
  }
  docsDrawerOpen.value = true
}

/** 分发 SchemaPage 操作事件 */
function onAction(payload: SchemaActionPayload): void {
  const row = payload.row
    ? asRow(payload.row)
    : undefined
  switch (payload.key) {
    case 'upload':
      openUpload('upload')
      break
    case 'docs':
      if (row)
        openPackageDocs(row)
      break
    case 'activate':
      if (row)
        void triggerLifecycle(row, 'activate')
      break
    case 'drain':
      if (row)
        void triggerLifecycle(row, 'drain')
      break
    case 'unload':
      if (row)
        void triggerLifecycle(row, 'unload')
      break
  }
}

watch(() => ctx.runtimeCode, () => {
  uploadOpen.value = false
  if (!props.drawer || props.drawerOpen)
    reload()
})

watch(() => ctx.refreshTick, () => {
  if (!props.drawer || props.drawerOpen)
    reload()
})

defineExpose({
  openUpload,
  refresh: reload,
})
</script>

<template>
  <XhDrawerRoot
    v-if="props.drawer"
    :open="props.drawerOpen"
    placement="right"
    @update:open="val => emit('update:drawerOpen', val)"
  >
    <XhDrawerContent class="mg-drawer-wide">
      <XhDrawerHeader>
        <XhDrawerTitle>{{ t('maguire.packages.registry_title') }}</XhDrawerTitle>
      </XhDrawerHeader>
      <XhDrawerCloseTrigger />
      <XhDrawerBody class="mg-drawer-body mg-pkg-drawer-body">
        <SchemaPage ref="schemaPageRef" :schema="schema" @action="onAction" />
      </XhDrawerBody>
    </XhDrawerContent>
  </XhDrawerRoot>
  <SchemaPage v-else ref="schemaPageRef" :schema="schema" @action="onAction" />

  <!-- 上传 .spider 制品包（主） / 高级路径注册（辅）弹窗：独立于抽屉挂载，确保任意入口都能直接打开 -->
  <XEditModal
    v-model:show="uploadOpen"
    :title="t('maguire.packages.upload_modal_title')"
    :loading="uploadSubmitting"
    :save-disabled="!ctx.hasExplicitRuntime || (uploadMode === 'upload' && !selectedFile)"
    :form-id="uploadMode === 'upload' ? uploadFormId : registerFormId"
    :width="680"
  >
    <XhTabsRoot v-model:value="uploadMode" variant="line">
      <XhTabsList>
        <XhTabsTrigger value="upload">
          {{ t('maguire.packages.tab_direct_upload') }}
        </XhTabsTrigger>
        <XhTabsTrigger value="path">
          {{ t('maguire.packages.tab_path_register') }}
        </XhTabsTrigger>
        <XhTabsIndicator />
      </XhTabsList>

      <XhTabsContent value="upload" class="mg-tab-body">
        <XhFormRoot :id="uploadFormId" class="xh-edit-form-grid" novalidate @submit="onUploadSubmit">
          <XhFieldRoot class="xh-span-2" required>
            <XFieldLabel :help="t('maguire.packages.upload_file_help')">
              {{ t('maguire.packages.upload_file_label') }}
            </XFieldLabel>
            <XhFieldControl>
              <XhFileUploadRoot
                accept=".spider,.zip"
                :max-files="1"
                :auto-upload="false"
                :files="uploadFiles"
                @update:files="onFilesUpdate"
                @file-reject="onFileReject"
              >
                <XhFileUploadHiddenInput />
                <XhFileUploadDropzone>
                  <div class="mg-dropzone-content">
                    <Icon icon="lucide:cloud-upload" width="32" height="32" class="mg-dropzone-icon" />
                    <span class="mg-dropzone-title">{{ t('maguire.packages.dropzone_title') }}</span>
                    <span class="mg-dropzone-hint">{{ t('maguire.packages.dropzone_hint') }}</span>
                    <XhFileUploadTrigger>
                      {{ t('maguire.packages.dropzone_browse') }}
                    </XhFileUploadTrigger>
                  </div>
                </XhFileUploadDropzone>
                <XhFileUploadList v-if="uploadFiles.length">
                  <XhFileUploadItem
                    v-for="(file, idx) in uploadFiles"
                    :key="`${file.name}-${file.size}-${file.lastModified}`"
                    :file="file"
                    :index="idx"
                  >
                    <XhFileUploadItemName />
                    <XhFileUploadItemSizeText />
                    <XhFileUploadItemDeleteTrigger />
                  </XhFileUploadItem>
                </XhFileUploadList>
              </XhFileUploadRoot>
            </XhFieldControl>
          </XhFieldRoot>

          <XhFieldRoot class="xh-span-2">
            <XFieldLabel>{{ t('maguire.packages.activate_after_upload') }}</XFieldLabel>
            <XhFieldControl>
              <XhSwitch v-model:checked="activateAfterUpload" />
            </XhFieldControl>
          </XhFieldRoot>
        </XhFormRoot>
      </XhTabsContent>

      <XhTabsContent value="path" class="mg-tab-body">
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
      </XhTabsContent>
    </XhTabsRoot>
  </XEditModal>

  <!-- 制品包内嵌说明文档宽幅只读抽屉 -->
  <XhDrawerRoot v-model:open="docsDrawerOpen" placement="right">
    <XhDrawerContent class="mg-drawer-wide">
      <XhDrawerHeader>
        <XhDrawerTitle>
          {{ t('maguire.packages.docs_drawer_title') }}<template v-if="docsTarget">
            · {{ docsTarget.packageId }}@{{ docsTarget.version }}
          </template>
        </XhDrawerTitle>
      </XhDrawerHeader>
      <XhDrawerCloseTrigger />
      <XhDrawerBody class="mg-drawer-body">
        <PackageDocsViewer
          v-if="docsDrawerOpen && docsTarget"
          :package-id="docsTarget.packageId"
          :version="docsTarget.version"
          :runtime-code="docsTarget.runtimeCode"
          :target-tenant-id="ctx.normalizedTenantId"
        />
      </XhDrawerBody>
    </XhDrawerContent>
  </XhDrawerRoot>
</template>

<style scoped>
.mg-pkg-drawer-body {
  display: flex;
  flex: 1 1 0;
  flex-direction: column;
  min-block-size: 0;
  min-inline-size: 0;
  overflow: hidden;
}

.mg-pkg-drawer-body > :has(> .xh-schema-card) {
  flex: 1 1 0;
  block-size: auto;
  min-block-size: 0;
}

.mg-dropzone-content {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: center;
  padding: var(--xh-space-5) var(--xh-space-4);
  text-align: center;
}

.mg-dropzone-icon {
  color: var(--xh-fg-brand);
}

.mg-dropzone-title {
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-medium);
  color: var(--xh-fg-default);
}

.mg-dropzone-hint {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}
</style>
