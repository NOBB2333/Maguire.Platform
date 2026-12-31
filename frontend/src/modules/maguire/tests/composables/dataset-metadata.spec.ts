/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import type { DatasetColumnMeta } from '@/modules/maguire/composables/dataset-metadata'
import { describe, expect, it } from 'vitest'
import {
  buildColumnMetaMap,
  filterDatasetColumns,
  formatColumnLabel,
  formatColumnTooltip,
  formatDatasetCellValue,
  lookupColumnMeta,
  resolveValueMapLabel,
} from '@/modules/maguire/composables/dataset-metadata'

const sampleMeta: DatasetColumnMeta[] = [
  {
    name: 'f985',
    sourceName: 'f985',
    dataType: 'integer',
    label: '是否985',
    description: '是否为 985 工程高校',
    valueMap: {
      1: '是',
      2: '否',
    },
  },
  {
    name: 'nature',
    sourceName: 'nature',
    dataType: 'text',
    label: '办学性质',
    description: '高校办学性质代码',
    valueMap: {
      36000: '公办',
      36001: '民办',
    },
  },
]

describe('dataset-metadata helpers', () => {
  it('indexes and looks up column metadata case-insensitively', () => {
    const map = buildColumnMetaMap(sampleMeta)
    expect(lookupColumnMeta(map, 'f985')?.label).toBe('是否985')
    expect(lookupColumnMeta(map, 'F985')?.label).toBe('是否985')
    expect(lookupColumnMeta(map, 'unknown')).toBeUndefined()
  })

  it('formats column labels and tooltips according to semantic toggle', () => {
    const meta = sampleMeta[0]!
    expect(formatColumnLabel('f985', meta, true)).toBe('是否985')
    expect(formatColumnLabel('f985', meta, false)).toBe('f985')
    expect(formatColumnLabel('raw_col', undefined, true)).toBe('raw_col')

    const tooltip = formatColumnTooltip('f985', meta, '枚举')
    expect(tooltip).toContain('是否985 (f985)')
    expect(tooltip).toContain('是否为 985 工程高校')
    expect(tooltip).toContain('枚举: 1=是, 2=否')
  })

  it('translates coded cell values via valueMap when enabled', () => {
    const meta = sampleMeta[1]!
    expect(resolveValueMapLabel(' 36000 ', meta)).toBe('公办')
    expect(resolveValueMapLabel('99999', meta)).toBeNull()

    expect(formatDatasetCellValue('36000', meta, true)).toBe('36000 · 公办')
    expect(formatDatasetCellValue('36000', meta, false)).toBe('36000')
    expect(formatDatasetCellValue('99999', meta, true)).toBe('99999')
    expect(formatDatasetCellValue(null, meta, true)).toBe('-')
    expect(formatDatasetCellValue('', meta, true)).toBe('-')
  })

  it('filters columns by physical name, Chinese label, or description', () => {
    const map = buildColumnMetaMap(sampleMeta)
    const cols = ['school_id', 'f985', 'nature']

    expect(filterDatasetColumns(cols, map, '985')).toEqual(['f985'])
    expect(filterDatasetColumns(cols, map, '办学')).toEqual(['nature'])
    expect(filterDatasetColumns(cols, map, '工程高校')).toEqual(['f985'])
    expect(filterDatasetColumns(cols, map, 'school')).toEqual(['school_id'])
    expect(filterDatasetColumns(cols, map, '')).toEqual(cols)
  })
})
