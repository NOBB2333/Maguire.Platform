<!--
  Copyright (c) 2021-Present XiHanFun and contributors.
  Licensed under the MIT License. See LICENSE in the project root for license information.
-->

<script setup lang="ts">
import type { components } from '~/contracts'
import { Icon } from '@iconify/vue'
import {
  XhAlertContent,
  XhAlertDescription,
  XhAlertIndicator,
  XhAlertRoot,
  XhButton,
  XhButtonLabel,
  XhDialogBody,
  XhDialogCloseTrigger,
  XhDialogContent,
  XhDialogFooter,
  XhDialogHeader,
  XhDialogRoot,
  XhDialogTitle,
  XhSpinner,
  XhTagLabel,
  XhTagRoot,
} from '@xihan-ui/vue'
import { computed, onBeforeUnmount, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { XMdEditor } from '~/components'
import { mgPackages } from '~/contracts'
import { formatFileSize } from '~/utils'
import { createRequestGuard } from '../composables/maguire-helpers'
import {
  base64ToBlobUrl,
  extractMarkdownImagePaths,
  makeDocCacheKey,
  normalizeDocPath,
  rewriteMarkdownImages,
} from '../composables/package-docs'

type PackageDocFileItem = components['schemas']['MgPackageDocFileItem']

/**
 * 爬虫制品包内嵌说明文档阅读器：支持多 Markdown 目录切换、鉴权图片 Blob 代理与附图灯箱预览
 */
defineOptions({ name: 'PackageDocsViewer' })

const props = withDefaults(defineProps<{
  /** 爬虫制品包编码 */
  packageId: string
  /** 爬虫制品包版本号 */
  version: string
  /** 可选目标运行域编码 */
  runtimeCode?: string | null
  /** 可选目标租户 ID */
  targetTenantId?: string | null
}>(), {
  runtimeCode: null,
  targetTenantId: null,
})

const { t } = useI18n()
const editorId = `mg-pkg-doc-${useId()}`

const indexGuard = createRequestGuard()
const contentGuard = createRequestGuard()

const loading = ref(false)
const contentLoading = ref(false)
const errorMessage = ref('')
const hasDocumentation = ref(false)
const docFiles = ref<PackageDocFileItem[]>([])
const activePath = ref('')
const rawMarkdown = ref('')

/** 缓存已解码的包内图片 Blob URL：key = packageId@version::path */
const imageUrlCache = new Map<string, string>()
/** 响应式映射：path -> blobUrl（随当前包切换与图片加载完成后刷新） */
const imageUrls = ref<Record<string, string>>({})
/** 失败的图片路径集合，避免重复请求 */
const failedImagePaths = new Set<string>()
/** 正在拉取的图片 Promise，避免并发重复请求同一文件 */
const inflightImages = new Map<string, Promise<string | null>>()

const lightboxOpen = ref(false)
const lightboxFile = ref<PackageDocFileItem | null>(null)

const markdownFiles = computed(() =>
  docFiles.value.filter(file => file.kind.toLowerCase() === 'markdown'),
)

const imageFiles = computed(() =>
  docFiles.value.filter(file => file.kind.toLowerCase() === 'image'),
)

const availableImagePathSet = computed(() =>
  new Set(imageFiles.value.map(file => normalizeDocPath(file.path))),
)

const hasMultipleDocs = computed(() => markdownFiles.value.length > 1)

/** 将 Markdown 正文中的相对图片引用改写为已鉴权缓存的 blob: URL */
const renderedMarkdown = computed(() => {
  if (!rawMarkdown.value)
    return ''
  const lookup = new Map<string, string>(Object.entries(imageUrls.value))
  return rewriteMarkdownImages(rawMarkdown.value, activePath.value, lookup)
})

const lightboxUrl = computed(() => {
  if (!lightboxFile.value)
    return ''
  return imageUrls.value[normalizeDocPath(lightboxFile.value.path)] ?? ''
})

/** 释放当前组件持有的全部图片 Blob URL 并清空缓存 */
function revokeAllCachedImages(): void {
  for (const url of imageUrlCache.values()) {
    URL.revokeObjectURL(url)
  }
  imageUrlCache.clear()
  inflightImages.clear()
  failedImagePaths.clear()
  imageUrls.value = {}
}

/** 写入单张图片的响应式 blob: 映射 */
function setResolvedImageUrl(normalizedPath: string, blobUrl: string): void {
  if (imageUrls.value[normalizedPath] === blobUrl)
    return
  imageUrls.value = {
    ...imageUrls.value,
    [normalizedPath]: blobUrl,
  }
}

/** 拉取单个包内图片文件并转换为可安全渲染的 Blob Object URL */
async function ensureImageBlobUrl(filePath: string, scopeTicket: number): Promise<string | null> {
  const normalizedPath = normalizeDocPath(filePath)
  const cacheKey = makeDocCacheKey(props.packageId, props.version, normalizedPath)

  // 优先命中本地缓存
  const cached = imageUrlCache.get(cacheKey)
  if (cached) {
    setResolvedImageUrl(normalizedPath, cached)
    return cached
  }
  if (failedImagePaths.has(cacheKey))
    return null

  // 合并同文件的并发请求
  const inflight = inflightImages.get(cacheKey)
  if (inflight)
    return inflight

  const task = (async () => {
    try {
      const resp = await mgPackages.docFile({
        packageId: props.packageId,
        version: props.version,
        path: normalizedPath,
        runtimeCode: props.runtimeCode ?? null,
        targetTenantId: props.targetTenantId ?? null,
      })
      // 若外层包/版本已切换则丢弃结果，避免内存泄漏
      if (!indexGuard.isLatest(scopeTicket))
        return null
      if (resp.errorMessage || !resp.base64Content) {
        failedImagePaths.add(cacheKey)
        return null
      }
      const blobUrl = base64ToBlobUrl(resp.base64Content, resp.contentType)
      imageUrlCache.set(cacheKey, blobUrl)
      setResolvedImageUrl(normalizedPath, blobUrl)
      return blobUrl
    }
    catch {
      if (indexGuard.isLatest(scopeTicket))
        failedImagePaths.add(cacheKey)
      return null
    }
    finally {
      inflightImages.delete(cacheKey)
    }
  })()

  inflightImages.set(cacheKey, task)
  return task
}

/** 为当前 Markdown 中引用到的包内图片批量补齐 Blob URL */
async function hydrateMarkdownImages(markdown: string, docPath: string, scopeTicket: number): Promise<void> {
  const refs = extractMarkdownImagePaths(markdown, docPath, availableImagePathSet.value)
  if (refs.length === 0)
    return
  await Promise.all(refs.map(refPath => ensureImageBlobUrl(refPath, scopeTicket)))
}

/** 预加载包内附图缩略图（与正文引用共享同一份缓存） */
async function hydrateAttachmentThumbnails(scopeTicket: number): Promise<void> {
  if (imageFiles.value.length === 0)
    return
  await Promise.all(imageFiles.value.map(file => ensureImageBlobUrl(file.path, scopeTicket)))
}

/** 记录当前索引请求对应的最新票据，供切换文档后补拉图片时校验归属 */
let currentScopeTicket = 0

/** 拉取指定爬虫包版本的文档索引及默认入口正文 */
async function refreshIndex(): Promise<void> {
  const pkg = props.packageId.trim()
  const ver = props.version.trim()
  // 缺少必要包标识时直接回到空态并清理旧缓存
  if (!pkg || !ver) {
    indexGuard.invalidate()
    contentGuard.invalidate()
    revokeAllCachedImages()
    hasDocumentation.value = false
    docFiles.value = []
    activePath.value = ''
    rawMarkdown.value = ''
    errorMessage.value = ''
    return
  }

  const seq = indexGuard.next()
  currentScopeTicket = seq
  contentGuard.invalidate()
  revokeAllCachedImages()
  loading.value = true
  errorMessage.value = ''
  lightboxOpen.value = false
  lightboxFile.value = null

  try {
    const resp = await mgPackages.docs({
      packageId: pkg,
      version: ver,
      runtimeCode: props.runtimeCode ?? null,
      targetTenantId: props.targetTenantId ?? null,
    })
    if (!indexGuard.isLatest(seq))
      return

    if (resp.errorMessage) {
      errorMessage.value = resp.errorMessage
      hasDocumentation.value = false
      docFiles.value = []
      activePath.value = ''
      rawMarkdown.value = ''
      return
    }

    hasDocumentation.value = resp.hasDocumentation
    docFiles.value = resp.files ?? []
    activePath.value = resp.activePath ?? resp.entry ?? markdownFiles.value[0]?.path ?? ''
    rawMarkdown.value = resp.activeContent ?? ''

    // 并行拉取正文内联图片与底部附图缩略图
    if (rawMarkdown.value && activePath.value) {
      void hydrateMarkdownImages(rawMarkdown.value, activePath.value, seq)
    }
    void hydrateAttachmentThumbnails(seq)
  }
  catch (error) {
    if (!indexGuard.isLatest(seq))
      return
    errorMessage.value = error instanceof Error
      ? error.message
      : t('maguire.packages.docs_load_failed')
    hasDocumentation.value = false
    docFiles.value = []
    activePath.value = ''
    rawMarkdown.value = ''
  }
  finally {
    if (indexGuard.isLatest(seq))
      loading.value = false
  }
}

/** 切换当前阅读的 Markdown 文档并按需解析该篇正文引用的图片 */
async function selectDocument(file: PackageDocFileItem): Promise<void> {
  if (!file.path || file.path === activePath.value)
    return
  const activeScope = currentScopeTicket
  const seq = contentGuard.next()
  activePath.value = file.path
  contentLoading.value = true
  errorMessage.value = ''

  try {
    const resp = await mgPackages.docs({
      packageId: props.packageId,
      version: props.version,
      path: file.path,
      runtimeCode: props.runtimeCode ?? null,
      targetTenantId: props.targetTenantId ?? null,
    })
    if (!contentGuard.isLatest(seq))
      return
    if (resp.errorMessage) {
      errorMessage.value = resp.errorMessage
      rawMarkdown.value = ''
      return
    }
    rawMarkdown.value = resp.activeContent ?? ''
    if (rawMarkdown.value) {
      void hydrateMarkdownImages(rawMarkdown.value, file.path, activeScope)
    }
  }
  catch (error) {
    if (!contentGuard.isLatest(seq))
      return
    errorMessage.value = error instanceof Error
      ? error.message
      : t('maguire.packages.docs_load_failed')
  }
  finally {
    if (contentGuard.isLatest(seq))
      contentLoading.value = false
  }
}

/** 打开包内附图灯箱查看原图 */
function openImageLightbox(file: PackageDocFileItem): void {
  lightboxFile.value = file
  lightboxOpen.value = true
  void ensureImageBlobUrl(file.path, currentScopeTicket)
}

watch(
  [
    () => props.packageId,
    () => props.version,
    () => props.runtimeCode,
    () => props.targetTenantId,
  ],
  () => {
    void refreshIndex()
  },
  { immediate: true },
)

onBeforeUnmount(() => {
  indexGuard.invalidate()
  contentGuard.invalidate()
  revokeAllCachedImages()
})

defineExpose({
  refresh: refreshIndex,
})
</script>

<template>
  <div class="mg-docs-viewer">
    <div v-if="loading" class="mg-docs-state">
      <XhSpinner size="md" />
      <span>{{ t('maguire.packages.docs_loading') }}</span>
    </div>

    <XhAlertRoot v-else-if="errorMessage && !docFiles.length" tone="danger" variant="subtle">
      <XhAlertIndicator>
        <Icon icon="lucide:alert-circle" width="16" height="16" />
      </XhAlertIndicator>
      <XhAlertContent>
        <XhAlertDescription>{{ errorMessage }}</XhAlertDescription>
      </XhAlertContent>
    </XhAlertRoot>

    <div v-else-if="!hasDocumentation || markdownFiles.length === 0" class="mg-docs-empty">
      <Icon icon="lucide:book-open-text" width="28" height="28" class="mg-docs-empty__icon" />
      <p class="mg-docs-empty__text">
        {{ t('maguire.packages.docs_empty') }}
      </p>
    </div>

    <template v-else>
      <XhAlertRoot v-if="errorMessage" tone="danger" variant="subtle" class="shrink-0">
        <XhAlertIndicator>
          <Icon icon="lucide:alert-circle" width="16" height="16" />
        </XhAlertIndicator>
        <XhAlertContent>
          <XhAlertDescription>{{ errorMessage }}</XhAlertDescription>
        </XhAlertContent>
      </XhAlertRoot>

      <div class="mg-docs-layout" :class="{ 'has-sidebar': hasMultipleDocs }">
        <aside v-if="hasMultipleDocs" class="mg-docs-outline" :aria-label="t('maguire.packages.docs_outline_aria')">
          <div class="mg-docs-outline__list" role="listbox" :aria-label="t('maguire.packages.docs_outline_aria')">
            <button
              v-for="file in markdownFiles"
              :key="file.path"
              type="button"
              role="option"
              :aria-selected="file.path === activePath"
              class="mg-docs-outline__item"
              :class="{ 'is-active': file.path === activePath }"
              @click="selectDocument(file)"
            >
              <span class="mg-docs-outline__title">{{ file.title || file.path }}</span>
              <span class="mg-docs-outline__path mg-mono">{{ file.path }}</span>
            </button>
          </div>
        </aside>

        <article class="mg-docs-article">
          <div class="mg-docs-article__meta">
            <span class="mg-mono">{{ activePath }}</span>
            <XhTagRoot variant="outline" size="sm" tone="neutral">
              <XhTagLabel>{{ props.packageId }}@{{ props.version }}</XhTagLabel>
            </XhTagRoot>
          </div>

          <div class="xh-loading-stage mg-docs-markdown" :class="{ 'is-loading': contentLoading }">
            <div class="xh-loading-stage__veil">
              <XhSpinner />
            </div>
            <XMdEditor preview-only :editor-id="editorId" :model-value="renderedMarkdown" />
          </div>
        </article>
      </div>

      <section v-if="imageFiles.length > 0" class="mg-docs-gallery">
        <h4 class="mg-docs-gallery__title">
          {{ t('maguire.packages.docs_images_title', { count: imageFiles.length }) }}
        </h4>
        <div class="mg-docs-gallery__strip">
          <button
            v-for="img in imageFiles"
            :key="img.path"
            type="button"
            class="mg-docs-thumb"
            @click="openImageLightbox(img)"
          >
            <div class="mg-docs-thumb__media">
              <img
                v-if="imageUrls[normalizeDocPath(img.path)]"
                :src="imageUrls[normalizeDocPath(img.path)]"
                :alt="img.title || img.path"
                class="mg-docs-thumb__img"
              >
              <Icon v-else icon="lucide:image" width="20" height="20" class="mg-docs-thumb__placeholder" />
            </div>
            <span class="mg-docs-thumb__name">{{ img.title || img.path }}</span>
            <span class="mg-docs-thumb__size mg-mono">{{ formatFileSize(img.sizeBytes) }}</span>
          </button>
        </div>
      </section>
    </template>

    <XhDialogRoot v-model:open="lightboxOpen">
      <XhDialogContent style="--xh-dialog-max-w: 80vw">
        <XhDialogHeader>
          <XhDialogTitle>{{ lightboxFile?.title || t('maguire.packages.docs_image_preview_title') }}</XhDialogTitle>
        </XhDialogHeader>
        <XhDialogCloseTrigger />
        <XhDialogBody class="mg-docs-lightbox-body">
          <div v-if="lightboxUrl" class="mg-docs-lightbox-wrap">
            <img :src="lightboxUrl" :alt="lightboxFile?.title || lightboxFile?.path || ''" class="mg-docs-lightbox-img">
          </div>
          <div v-else class="mg-docs-state">
            <XhSpinner size="md" />
            <span>{{ t('maguire.packages.docs_image_load_failed') }}</span>
          </div>
          <p v-if="lightboxFile" class="mg-docs-lightbox-meta mg-mono">
            {{ lightboxFile.path }} · {{ formatFileSize(lightboxFile.sizeBytes) }}
          </p>
        </XhDialogBody>
        <XhDialogFooter>
          <XhButton size="sm" variant="solid" @click="lightboxOpen = false">
            <XhButtonLabel>{{ t('maguire.results.close') }}</XhButtonLabel>
          </XhButton>
        </XhDialogFooter>
      </XhDialogContent>
    </XhDialogRoot>
  </div>
</template>

<style scoped>
.mg-docs-viewer {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-3);
  min-inline-size: 0;
}

.mg-docs-state {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: center;
  min-block-size: 14rem;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-docs-empty {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: center;
  min-block-size: 14rem;
  padding: var(--xh-space-5);
  text-align: center;
  background-color: var(--xh-bg-subtle);
  border: 1px dashed var(--xh-border-default);
  border-radius: var(--xh-shape-surface);
}

.mg-docs-empty__icon {
  color: var(--xh-fg-muted);
}

.mg-docs-empty__text {
  margin: 0;
  font-size: var(--xh-text-secondary-size);
  color: var(--xh-fg-muted);
}

.mg-docs-layout {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: var(--xh-space-3);
  min-inline-size: 0;
}

.mg-docs-layout.has-sidebar {
  grid-template-columns: 15rem minmax(0, 1fr);
}

.mg-docs-outline {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
  padding: var(--xh-space-1_5);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-docs-outline__list {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
}

.mg-docs-outline__item {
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

.mg-docs-outline__item:hover {
  background-color: var(--xh-bg-surface);
}

.mg-docs-outline__item.is-active {
  color: var(--xh-fg-brand);
  background-color: color-mix(in oklch, var(--xh-fg-brand) 8%, var(--xh-bg-surface));
  border-inline-start-color: var(--xh-fg-brand);
}

.mg-docs-outline__item:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-docs-outline__title {
  overflow: hidden;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-docs-outline__path {
  overflow: hidden;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-docs-article {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  min-inline-size: 0;
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-docs-article__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--xh-space-2);
  align-items: center;
  justify-content: space-between;
  padding-block-end: var(--xh-space-2);
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
  border-block-end: 1px solid var(--xh-border-subtle);
}

.mg-docs-markdown {
  min-inline-size: 0;
}

/* 预览融入卡片：去掉编辑器自带的底色与内边距，跟随主题表面色 */
.mg-docs-markdown :deep(.md-editor),
.mg-docs-markdown :deep(.md-editor-preview-wrapper),
.mg-docs-markdown :deep(.md-editor-preview) {
  background-color: transparent;
}

.mg-docs-markdown :deep(.md-editor-preview-wrapper) {
  padding: 0;
}

.mg-docs-markdown :deep(img) {
  max-inline-size: 100%;
  border-radius: var(--xh-shape-inset);
}

.mg-docs-gallery {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  padding: var(--xh-space-3);
  background-color: var(--xh-bg-subtle);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-surface);
}

.mg-docs-gallery__title {
  margin: 0;
  font-size: var(--xh-font-size-sm);
  font-weight: var(--xh-font-weight-semibold);
  color: var(--xh-fg-default);
}

.mg-docs-gallery__strip {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(9.5rem, 1fr));
  gap: var(--xh-space-2);
}

.mg-docs-thumb {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-1);
  padding: var(--xh-space-1_5);
  color: var(--xh-fg-default);
  text-align: start;
  cursor: pointer;
  background-color: var(--xh-bg-surface);
  border: 1px solid var(--xh-border-subtle);
  border-radius: var(--xh-shape-inset);
  transition: border-color 140ms ease;
}

.mg-docs-thumb:hover {
  border-color: var(--xh-fg-brand);
}

.mg-docs-thumb:focus-visible {
  outline: var(--xh-ring-width) solid var(--xh-ring-focus);
  outline-offset: var(--xh-ring-offset);
}

.mg-docs-thumb__media {
  display: flex;
  align-items: center;
  justify-content: center;
  block-size: 5.5rem;
  overflow: hidden;
  background-color: var(--xh-bg-subtle);
  border-radius: var(--xh-shape-inset);
}

.mg-docs-thumb__img {
  inline-size: 100%;
  block-size: 100%;
  object-fit: cover;
}

.mg-docs-thumb__placeholder {
  color: var(--xh-fg-muted);
}

.mg-docs-thumb__name {
  overflow: hidden;
  font-size: var(--xh-text-caption-size);
  font-weight: var(--xh-font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mg-docs-thumb__size {
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

.mg-docs-lightbox-body {
  display: flex;
  flex-direction: column;
  gap: var(--xh-space-2);
  align-items: center;
}

.mg-docs-lightbox-wrap {
  display: flex;
  align-items: center;
  justify-content: center;
  max-block-size: 70vh;
  overflow: auto;
}

.mg-docs-lightbox-img {
  max-inline-size: 100%;
  max-block-size: 68vh;
  object-fit: contain;
  border-radius: var(--xh-shape-inset);
}

.mg-docs-lightbox-meta {
  margin: 0;
  font-size: var(--xh-text-caption-size);
  color: var(--xh-fg-muted);
}

@media (max-width: 52rem) {
  .mg-docs-layout.has-sidebar {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
