/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

const EXTERNAL_SCHEME_RE = /^(?:[a-z][a-z\d+.-]*:|\/\/|#)/i
const FENCED_CODE_RE = /```[\s\S]*?```|~~~[\s\S]*?~~~/g
const MARKDOWN_IMAGE_RE = /!\[([^\]]*)\]\(\s*(?:<([^>\n]+)>|([^\s)"']+))(\s+(?:"[^"]*"|'[^']*'))?\s*\)/g
const HTML_IMG_TAG_RE = /<img\b[^>]*>/gi
const HTML_SRC_ATTR_RE = /(\ssrc\s*=\s*)(["'])([^"']+)\2/i

/** 规范化文档内相对路径，统一斜杠并折叠 `.` / `..` 防止越界 */
export function normalizeDocPath(rawPath: string): string {
  const cleaned = rawPath.replace(/\\/g, '/').trim().replace(/^\/+/, '')
  const segments: string[] = []
  for (const part of cleaned.split('/')) {
    // 跳过空段与当前目录占位
    if (!part || part === '.')
      continue
    // 遇到父目录时只允许在包根范围内回退
    if (part === '..') {
      if (segments.length > 0)
        segments.pop()
      continue
    }
    segments.push(part)
  }
  return segments.join('/')
}

/** 构造包文档资产缓存键（按 packageId + version + 规范化路径隔离） */
export function makeDocCacheKey(packageId: string, version: string, path: string): string {
  return `${packageId}@${version}::${normalizeDocPath(path)}`
}

/** 去除引用 URL 的查询参数与锚点，并对路径段做安全 URL 解码 */
function stripQueryHashAndDecode(rawRef: string): string {
  const trimmed = rawRef.trim()
  const hashIdx = trimmed.indexOf('#')
  const withoutHash = hashIdx >= 0
    ? trimmed.slice(0, hashIdx)
    : trimmed
  const queryIdx = withoutHash.indexOf('?')
  const cleanPath = queryIdx >= 0
    ? withoutHash.slice(0, queryIdx)
    : withoutHash
  try {
    return decodeURIComponent(cleanPath)
  }
  catch {
    return cleanPath
  }
}

/**
 * 将 Markdown 中引用的图片路径解析为包内规范化相对路径；
 * 外链、data/blob URL 与锚点返回 null。
 */
export function resolveDocRelativePath(baseDocPath: string | null | undefined, relativeRef: string): string | null {
  const trimmed = relativeRef.trim()
  if (!trimmed || EXTERNAL_SCHEME_RE.test(trimmed))
    return null

  const decoded = stripQueryHashAndDecode(trimmed).replace(/\\/g, '/')
  if (!decoded)
    return null

  // 包根绝对路径（如 /docs/images/01.png）直接按包根规范化
  if (decoded.startsWith('/'))
    return normalizeDocPath(decoded)

  // 取当前 Markdown 文件所在父目录进行相对解析
  const normalizedBase = baseDocPath
    ? normalizeDocPath(baseDocPath)
    : ''
  const slashIdx = normalizedBase.lastIndexOf('/')
  const baseDir = slashIdx >= 0
    ? normalizedBase.slice(0, slashIdx)
    : ''
  return normalizeDocPath(baseDir
    ? `${baseDir}/${decoded}`
    : decoded)
}

/** 在指定映射表中尝试匹配已解析的文档路径（兼容精确路径与忽略 `docs/` 前缀） */
function matchAvailablePath(resolved: string, lookup: (candidate: string) => boolean): string | null {
  if (lookup(resolved))
    return resolved
  // 若引用写为 images/a.png 而包内索引为 docs/images/a.png，则仅做安全单层补全
  if (!resolved.startsWith('docs/') && lookup(`docs/${resolved}`))
    return `docs/${resolved}`
  return null
}

/** 对非围栏代码块文本应用回调转换，避免误改示例代码 */
function transformOutsideCodeFences(markdown: string, transform: (chunk: string) => string): string {
  let result = ''
  let lastIndex = 0
  FENCED_CODE_RE.lastIndex = 0
  let match = FENCED_CODE_RE.exec(markdown)
  while (match !== null) {
    result += transform(markdown.slice(lastIndex, match.index))
    result += match[0]
    lastIndex = match.index + match[0].length
    match = FENCED_CODE_RE.exec(markdown)
  }
  result += transform(markdown.slice(lastIndex))
  return result
}

/**
 * 提取 Markdown 正文（含 `![alt](url)` 与 `<img src="url">`）中引用的包内图片路径，
 * 仅返回存在于 availableImagePaths 中的规范化路径并去重。
 */
export function extractMarkdownImagePaths(
  markdown: string,
  activePath: string | null | undefined,
  availableImagePaths: ReadonlySet<string>,
): string[] {
  if (!markdown || availableImagePaths.size === 0)
    return []

  const found: string[] = []
  const seen = new Set<string>()
  const lookup = (candidate: string) => availableImagePaths.has(candidate)

  /** 记录命中的包内图片路径 */
  const collect = (rawRef: string | undefined): void => {
    if (!rawRef)
      return
    const resolved = resolveDocRelativePath(activePath, rawRef)
    if (!resolved)
      return
    const matched = matchAvailablePath(resolved, lookup)
    if (matched && !seen.has(matched)) {
      seen.add(matched)
      found.push(matched)
    }
  }

  transformOutsideCodeFences(markdown, (chunk) => {
    MARKDOWN_IMAGE_RE.lastIndex = 0
    let mdMatch = MARKDOWN_IMAGE_RE.exec(chunk)
    while (mdMatch !== null) {
      collect(mdMatch[2] ?? mdMatch[3])
      mdMatch = MARKDOWN_IMAGE_RE.exec(chunk)
    }
    HTML_IMG_TAG_RE.lastIndex = 0
    let htmlMatch = HTML_IMG_TAG_RE.exec(chunk)
    while (htmlMatch !== null) {
      const srcMatch = HTML_SRC_ATTR_RE.exec(htmlMatch[0])
      if (srcMatch)
        collect(srcMatch[3])
      htmlMatch = HTML_IMG_TAG_RE.exec(chunk)
    }
    return chunk
  })

  return found
}

/**
 * 将 Markdown 中匹配到 blob URL 缓存的图片引用替换为对应的 `blob:` 地址，
 * 保留 alt 文本、可选标题与 HTML 属性。
 */
export function rewriteMarkdownImages(
  markdown: string,
  activePath: string | null | undefined,
  blobUrlByPath: ReadonlyMap<string, string>,
): string {
  if (!markdown || blobUrlByPath.size === 0)
    return markdown

  const lookup = (candidate: string) => blobUrlByPath.has(candidate)

  return transformOutsideCodeFences(markdown, (chunk) => {
    // 1. 替换标准 Markdown 图片语法
    const afterMd = chunk.replace(MARKDOWN_IMAGE_RE, (full, alt: string, angleUrl?: string, bareUrl?: string, titlePart = '') => {
      const target = angleUrl ?? bareUrl ?? ''
      const resolved = resolveDocRelativePath(activePath, target)
      if (!resolved)
        return full
      const matched = matchAvailablePath(resolved, lookup)
      const blobUrl = matched
        ? blobUrlByPath.get(matched)
        : undefined
      if (!blobUrl)
        return full
      return `![${alt}](${blobUrl}${titlePart})`
    })

    // 2. 替换内嵌 HTML <img src="..."> 标签
    return afterMd.replace(HTML_IMG_TAG_RE, (tag) => {
      return tag.replace(HTML_SRC_ATTR_RE, (full, prefix: string, quote: string, src: string) => {
        const resolved = resolveDocRelativePath(activePath, src)
        if (!resolved)
          return full
        const matched = matchAvailablePath(resolved, lookup)
        const blobUrl = matched
          ? blobUrlByPath.get(matched)
          : undefined
        if (!blobUrl)
          return full
        return `${prefix}${quote}${blobUrl}${quote}`
      })
    })
  })
}

/** 将后端返回的 Base64 图片字节解码为浏览器可渲染的 Blob Object URL */
export function base64ToBlobUrl(base64Content: string, contentType: string): string {
  const commaIdx = base64Content.indexOf(',')
  const cleanBase64 = (commaIdx >= 0
    ? base64Content.slice(commaIdx + 1)
    : base64Content).replace(/\s+/g, '')
  const binary = atob(cleanBase64)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++)
    bytes[i] = binary.charCodeAt(i)
  const blob = new Blob([bytes], { type: contentType || 'application/octet-stream' })
  return URL.createObjectURL(blob)
}
