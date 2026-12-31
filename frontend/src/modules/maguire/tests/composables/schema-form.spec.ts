/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { describe, expect, it } from 'vitest'
import {
  buildDefaultPayloadFromSchema,
  extractSchemaFields,
  formatArrayInputText,
  parseArrayInputText,
  payloadJsonToSchemaValues,
  schemaValuesToPayloadJson,
} from '@/modules/maguire/composables/schema-form'

const sampleSchema = {
  type: 'object',
  required: ['mode'],
  properties: {
    mode: {
      type: 'string',
      title: '采集模式',
      description: '选择全量或增量抓取',
      default: 'full',
      examples: ['incremental'],
    },
    maxPages: {
      type: 'integer',
      title: '最大页数',
      description: '限制翻页上限',
      default: 5,
      minimum: 1,
      maximum: 100,
    },
    delaySeconds: {
      type: ['number', 'null'],
      title: '附加延迟',
      examples: [1.5, 2.0],
    },
    enableDetail: {
      type: 'boolean',
      title: '抓取详情',
      default: false,
    },
    schoolIds: {
      type: 'array',
      title: '指定高校 ID',
      items: { type: 'integer' },
      examples: [
        [10001, 10002],
      ],
    },
    tags: {
      type: 'array',
      title: '标签过滤',
      items: { type: 'string' },
    },
    headers: {
      type: 'object',
      title: '自定义请求头',
    },
  },
}

describe('schema-form helpers', () => {
  it('extracts ordered SchemaFieldSpec entries including bounds and array item types', () => {
    const fields = extractSchemaFields(sampleSchema)
    expect(fields.map(f => f.key)).toEqual([
      'mode',
      'maxPages',
      'delaySeconds',
      'enableDetail',
      'schoolIds',
      'tags',
      'headers',
    ])

    expect(fields[0]).toMatchObject({
      key: 'mode',
      title: '采集模式',
      description: '选择全量或增量抓取',
      type: 'string',
      defaultValue: 'full',
      required: true,
      itemType: null,
    })
    expect(fields[1]).toMatchObject({
      type: 'integer',
      minimum: 1,
      maximum: 100,
      defaultValue: 5,
    })
    expect(fields[2]).toMatchObject({
      type: 'number',
      defaultValue: undefined,
      examples: [1.5, 2.0],
    })
    expect(fields[4]).toMatchObject({
      type: 'array',
      itemType: 'integer',
    })
  })

  it('returns empty list for missing or invalid configurationSchema', () => {
    expect(extractSchemaFields(null)).toEqual([])
    expect(extractSchemaFields(undefined)).toEqual([])
    expect(extractSchemaFields('not-json')).toEqual([])
    expect(extractSchemaFields({ type: 'object' })).toEqual([])
  })

  it('builds default payload preferring default over first example', () => {
    const defaults = buildDefaultPayloadFromSchema(sampleSchema)
    expect(defaults).toEqual({
      mode: 'full',
      maxPages: 5,
      delaySeconds: 1.5,
      enableDetail: false,
      schoolIds: [10001, 10002],
    })
    expect('tags' in defaults).toBe(false)
    expect('headers' in defaults).toBe(false)
  })

  it('parses and formats array text inputs by item type', () => {
    expect(parseArrayInputText('10001, 10002，10003\nabc', 'integer')).toEqual([10001, 10002, 10003])
    expect(parseArrayInputText('0.5, 1.25', 'number')).toEqual([0.5, 1.25])
    expect(parseArrayInputText('true, 0, false, 1', 'boolean')).toEqual([true, false, false, true])
    expect(parseArrayInputText('alpha, beta，gamma', 'string')).toEqual(['alpha', 'beta', 'gamma'])
    expect(formatArrayInputText([10001, 10002])).toBe('10001, 10002')
    expect(formatArrayInputText(null)).toBe('')
  })

  it('round-trips form values and raw JSON while preserving extra unknown keys', () => {
    const fields = extractSchemaFields(sampleSchema)
    const raw = JSON.stringify({
      mode: 'incremental',
      maxPages: 12,
      enableDetail: true,
      schoolIds: [101, 102],
      customExtra: 'keep-me',
    })

    const parsed = payloadJsonToSchemaValues(fields, raw)
    expect(parsed.valid).toBe(true)
    expect(parsed.values).toEqual({
      mode: 'incremental',
      maxPages: 12,
      enableDetail: true,
      schoolIds: [101, 102],
    })
    expect(parsed.extra).toEqual({ customExtra: 'keep-me' })

    const updatedJson = schemaValuesToPayloadJson(
      fields,
      { ...parsed.values, maxPages: 20.9, enableDetail: false },
      parsed.extra,
    )
    expect(JSON.parse(updatedJson)).toEqual({
      customExtra: 'keep-me',
      mode: 'incremental',
      maxPages: 20,
      enableDetail: false,
      schoolIds: [101, 102],
    })
  })

  it('flags invalid JSON or non-object payload safely during reverse sync', () => {
    const fields = extractSchemaFields(sampleSchema)
    expect(payloadJsonToSchemaValues(fields, '{bad').valid).toBe(false)
    expect(payloadJsonToSchemaValues(fields, '[1, 2]').valid).toBe(false)
  })
})
