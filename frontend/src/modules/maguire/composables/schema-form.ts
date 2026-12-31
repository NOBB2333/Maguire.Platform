/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

export type SchemaFieldType = 'string' | 'number' | 'integer' | 'boolean' | 'array' | 'object'
export type SchemaArrayItemType = 'string' | 'number' | 'integer' | 'boolean' | 'unknown'

export interface SchemaFieldSpec {
  key: string
  title: string
  description: string
  type: SchemaFieldType
  defaultValue: unknown
  minimum: number | null
  maximum: number | null
  examples: unknown[]
  itemType: SchemaArrayItemType | null
  required: boolean
}

export interface ParsedSchemaPayload {
  values: Record<string, unknown>
  extra: Record<string, unknown>
  valid: boolean
}

const VALID_FIELD_TYPES = new Set<SchemaFieldType>([
  'string',
  'number',
  'integer',
  'boolean',
  'array',
  'object',
])

/** 判断未知值是否为非数组普通对象 */
function isPlainObject(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

/** 深拷贝 JSON 安全值，避免表单状态与 schema 默认对象共享引用 */
function cloneJsonValue<T>(value: T): T {
  if (value === null || value === undefined || typeof value !== 'object')
    return value
  if (Array.isArray(value))
    return value.map(item => cloneJsonValue(item)) as unknown as T
  const copy: Record<string, unknown> = {}
  for (const [key, entry] of Object.entries(value as Record<string, unknown>)) {
    copy[key] = cloneJsonValue(entry)
  }
  return copy as T
}

/** 将 JSON Schema 的 type 字段（支持数组联合类型如 ['integer', 'null']）归一为控件类型 */
function normalizeSchemaType(rawType: unknown): SchemaFieldType {
  const candidates = Array.isArray(rawType)
    ? rawType
    : [rawType]
  for (const candidate of candidates) {
    if (typeof candidate !== 'string')
      continue
    const normalized = candidate.trim().toLowerCase()
    // 跳过 null 联合分支，优先取真实业务类型
    if (normalized === 'null')
      continue
    if (VALID_FIELD_TYPES.has(normalized as SchemaFieldType))
      return normalized as SchemaFieldType
  }
  return 'string'
}

/** 提取 array 字段的元素基础类型，用于逗号分隔文本的安全转换 */
function normalizeArrayItemType(rawItems: unknown): SchemaArrayItemType {
  if (!isPlainObject(rawItems))
    return 'unknown'
  const t = normalizeSchemaType(rawItems.type)
  if (t === 'string' || t === 'number' || t === 'integer' || t === 'boolean')
    return t
  return 'unknown'
}

/** 将可能是 JSON 字符串或对象的 configurationSchema 解析为普通对象 */
function coerceSchemaObject(schema: unknown): Record<string, unknown> | null {
  if (isPlainObject(schema))
    return schema
  if (typeof schema === 'string' && schema.trim()) {
    try {
      const parsed = JSON.parse(schema) as unknown
      return isPlainObject(parsed)
        ? parsed
        : null
    }
    catch {
      return null
    }
  }
  return null
}

/** 读取可选有限数字边界（minimum / maximum） */
function readFiniteNumber(raw: unknown): number | null {
  return typeof raw === 'number' && Number.isFinite(raw)
    ? raw
    : null
}

/**
 * 从 Spider `configurationSchema` 中按声明顺序提取引导表单字段定义
 */
export function extractSchemaFields(schema: unknown): SchemaFieldSpec[] {
  const root = coerceSchemaObject(schema)
  if (!root || !isPlainObject(root.properties))
    return []

  // 收集 required 声明集合以标记必填字段
  const requiredSet = new Set<string>(
    Array.isArray(root.required)
      ? root.required.filter((item): item is string => typeof item === 'string')
      : [],
  )

  const fields: SchemaFieldSpec[] = []
  for (const [key, rawProp] of Object.entries(root.properties)) {
    if (!isPlainObject(rawProp))
      continue
    const type = normalizeSchemaType(rawProp.type)
    const title = typeof rawProp.title === 'string' && rawProp.title.trim()
      ? rawProp.title.trim()
      : key
    const description = typeof rawProp.description === 'string'
      ? rawProp.description.trim()
      : ''
    const hasDefault = Object.hasOwn(rawProp, 'default') && rawProp.default !== undefined
    const examples = Array.isArray(rawProp.examples)
      ? rawProp.examples.map(item => cloneJsonValue(item))
      : []

    fields.push({
      key,
      title,
      description,
      type,
      defaultValue: hasDefault
        ? cloneJsonValue(rawProp.default)
        : undefined,
      minimum: readFiniteNumber(rawProp.minimum),
      maximum: readFiniteNumber(rawProp.maximum),
      examples,
      itemType: type === 'array'
        ? normalizeArrayItemType(rawProp.items)
        : null,
      required: requiredSet.has(key),
    })
  }
  return fields
}

/**
 * 基于 `configurationSchema` 各属性声明的 `default`（缺省回落首个 `examples`）构造推荐载荷对象
 */
export function buildDefaultPayloadFromSchema(schema: unknown): Record<string, unknown> {
  const payload: Record<string, unknown> = {}
  for (const field of extractSchemaFields(schema)) {
    if (field.defaultValue !== undefined) {
      payload[field.key] = cloneJsonValue(field.defaultValue)
      continue
    }
    // 未声明 default 时使用首个 example 作为引导初值
    if (field.examples.length > 0)
      payload[field.key] = cloneJsonValue(field.examples[0])
  }
  return payload
}

/**
 * 将逗号或换行分隔的文本解析为数组参数值，并按元素类型做转换
 */
export function parseArrayInputText(
  text: string,
  itemType: SchemaArrayItemType | null = 'string',
): Array<string | number | boolean> {
  const parts = text
    .split(/[,，\n]+/)
    .map(part => part.trim())
    .filter(Boolean)
  if (itemType === 'integer') {
    return parts
      .map(part => Number.parseInt(part, 10))
      .filter(num => Number.isFinite(num))
  }
  if (itemType === 'number') {
    return parts
      .map(part => Number(part))
      .filter(num => Number.isFinite(num))
  }
  if (itemType === 'boolean') {
    const result: boolean[] = []
    for (const part of parts) {
      const lower = part.toLowerCase()
      if (lower === 'true' || lower === '1')
        result.push(true)
      else if (lower === 'false' || lower === '0')
        result.push(false)
    }
    return result
  }
  return parts
}

/**
 * 将数组参数值格式化为逗号分隔文本，供文本输入框编辑
 */
export function formatArrayInputText(value: unknown): string {
  if (!Array.isArray(value))
    return ''
  return value
    .filter(item => item !== null && item !== undefined)
    .map(item => String(item))
    .join(', ')
}

/**
 * 将引导表单当前值序列化为格式化 JSON 字符串，并保留未在 schema 声明的附加键
 */
export function schemaValuesToPayloadJson(
  fields: ReadonlyArray<SchemaFieldSpec>,
  values: Readonly<Record<string, unknown>>,
  extraPayload?: Readonly<Record<string, unknown>> | null,
): string {
  const output: Record<string, unknown> = extraPayload
    ? cloneJsonValue(extraPayload)
    : {}

  for (const field of fields) {
    const raw = values[field.key]
    // 未填写的可选字段不写入载荷，交由爬虫自身使用默认值
    if (raw === undefined || raw === null)
      continue
    if (field.type === 'boolean') {
      output[field.key] = Boolean(raw)
      continue
    }
    if (field.type === 'integer') {
      if (typeof raw === 'number' && Number.isFinite(raw))
        output[field.key] = Math.trunc(raw)
      continue
    }
    if (field.type === 'number') {
      if (typeof raw === 'number' && Number.isFinite(raw))
        output[field.key] = raw
      continue
    }
    if (field.type === 'array') {
      if (Array.isArray(raw))
        output[field.key] = cloneJsonValue(raw)
      continue
    }
    if (field.type === 'object') {
      if (isPlainObject(raw))
        output[field.key] = cloneJsonValue(raw)
      continue
    }
    if (typeof raw === 'string') {
      if (raw !== '')
        output[field.key] = raw
      continue
    }
    output[field.key] = String(raw)
  }
  return JSON.stringify(output, null, 2)
}

/**
 * 将原始 JSON 字符串反向解析为引导表单字段值与未知附加字段，保证双模式往返同步
 */
export function payloadJsonToSchemaValues(
  fields: ReadonlyArray<SchemaFieldSpec>,
  payloadJson: string,
): ParsedSchemaPayload {
  let parsed: unknown
  try {
    parsed = JSON.parse(payloadJson) as unknown
  }
  catch {
    return { values: {}, extra: {}, valid: false }
  }
  if (!isPlainObject(parsed))
    return { values: {}, extra: {}, valid: false }

  const fieldKeys = new Set(fields.map(field => field.key))
  const values: Record<string, unknown> = {}
  const extra: Record<string, unknown> = {}

  for (const [key, value] of Object.entries(parsed)) {
    if (fieldKeys.has(key))
      values[key] = cloneJsonValue(value)
    else
      extra[key] = cloneJsonValue(value)
  }
  return { values, extra, valid: true }
}
