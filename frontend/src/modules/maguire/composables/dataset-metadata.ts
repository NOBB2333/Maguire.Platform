/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { components } from '~/contracts'

export type DatasetColumnMeta = components['schemas']['MgDatasetColumnMeta']

/** 按物理列名构建列元数据索引，同时保留小写别名以兼容大小写差异 */
export function buildColumnMetaMap(metadata: ReadonlyArray<DatasetColumnMeta> | null | undefined): Map<string, DatasetColumnMeta> {
  const map = new Map<string, DatasetColumnMeta>()
  if (!metadata || metadata.length === 0)
    return map
  for (const item of metadata) {
    if (!item?.name)
      continue
    map.set(item.name, item)
    const lower = item.name.toLowerCase()
    if (!map.has(lower))
      map.set(lower, item)
  }
  return map
}

/** 从元数据索引中查找指定列定义，优先精确匹配 */
export function lookupColumnMeta(
  metaMap: ReadonlyMap<string, DatasetColumnMeta>,
  columnName: string,
): DatasetColumnMeta | undefined {
  return metaMap.get(columnName) ?? metaMap.get(columnName.toLowerCase())
}

/** 格式化列头展示文本：开启中文语义标签且存在 label 时展示中文名 */
export function formatColumnLabel(
  columnName: string,
  meta: DatasetColumnMeta | undefined,
  showSemanticLabels: boolean,
): string {
  if (!showSemanticLabels)
    return columnName
  const label = meta?.label?.trim()
  return label || columnName
}

/** 构造列头原生悬停提示文本（包含中文名、物理列名、字段说明及枚举映射摘要） */
export function formatColumnTooltip(
  columnName: string,
  meta: DatasetColumnMeta | undefined,
  enumHeading = '枚举',
): string {
  const lines: string[] = []
  const label = meta?.label?.trim()
  lines.push(label
    ? `${label} (${columnName})`
    : columnName)

  const desc = meta?.description?.trim()
  if (desc)
    lines.push(desc)

  const entries = meta?.valueMap
    ? Object.entries(meta.valueMap)
    : []
  if (entries.length > 0) {
    const preview = entries.slice(0, 12).map(([k, v]) => `${k}=${v}`).join(', ')
    const suffix = entries.length > 12
      ? ` (+${entries.length - 12})`
      : ''
    lines.push(`${enumHeading}: ${preview}${suffix}`)
  }
  return lines.join('\n')
}

/** 在列元数据 valueMap 中查找码值对应的业务含义 */
export function resolveValueMapLabel(
  rawValue: string | number | boolean | null | undefined,
  meta: DatasetColumnMeta | undefined,
): string | null {
  if (rawValue === null || rawValue === undefined || !meta?.valueMap)
    return null
  const key = String(rawValue).trim()
  if (!key)
    return null
  const mapped = meta.valueMap[key]
  return typeof mapped === 'string' && mapped.trim() !== ''
    ? mapped.trim()
    : null
}

/** 格式化表格单元格文本：开启语义映射且命中 valueMap 时显示 `原始值 · 业务含义` */
export function formatDatasetCellValue(
  rawValue: string | number | boolean | null | undefined,
  meta: DatasetColumnMeta | undefined,
  showSemanticLabels: boolean,
): string {
  if (rawValue === null || rawValue === undefined)
    return '-'
  const text = String(rawValue)
  if (text === '')
    return '-'
  if (!showSemanticLabels)
    return text
  const mapped = resolveValueMapLabel(text, meta)
  return mapped
    ? `${text} · ${mapped}`
    : text
}

/** 按物理列名、中文标签、来源字段名或说明文本过滤数据集列清单 */
export function filterDatasetColumns(
  columns: ReadonlyArray<string>,
  metaMap: ReadonlyMap<string, DatasetColumnMeta>,
  keyword: string,
): string[] {
  const kw = keyword.trim().toLowerCase()
  if (!kw)
    return [...columns]
  return columns.filter((col) => {
    if (col.toLowerCase().includes(kw))
      return true
    const meta = lookupColumnMeta(metaMap, col)
    if (!meta)
      return false
    return (meta.label ?? '').toLowerCase().includes(kw)
      || (meta.sourceName ?? '').toLowerCase().includes(kw)
      || (meta.description ?? '').toLowerCase().includes(kw)
  })
}
