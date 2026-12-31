/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { describe, expect, it } from 'vitest'
import {
  getTemplatePresetContent,
  insertVariableAtCursor,
  NOTIFICATION_TEMPLATE_PRESETS,
  NOTIFICATION_TEMPLATE_SAMPLE_VALUES,
  NOTIFICATION_TEMPLATE_VARIABLES,
  renderNotificationTemplate,
} from '@/modules/maguire/components/NotificationTemplateEditor.vue'

describe('notification template helpers', () => {
  it('exposes all 19 standard backend variables across 3 groups', () => {
    expect(NOTIFICATION_TEMPLATE_VARIABLES).toHaveLength(19)
    const keys = NOTIFICATION_TEMPLATE_VARIABLES.map(item => item.key)
    expect(new Set(keys).size).toBe(19)
    for (const key of keys) {
      expect(NOTIFICATION_TEMPLATE_SAMPLE_VALUES[key]).toBeDefined()
    }
  })

  it('renders all 5 built-in presets cleanly and keeps JSON card presets valid', () => {
    expect(NOTIFICATION_TEMPLATE_PRESETS).toHaveLength(5)
    for (const preset of NOTIFICATION_TEMPLATE_PRESETS) {
      const result = renderNotificationTemplate(preset.content)
      expect(result.rendered.length).toBeGreaterThan(0)
      if (preset.id === 'plain_text') {
        expect(result.isJsonCandidate).toBe(false)
      }
      else {
        expect(result.isJsonCandidate).toBe(true)
        expect(result.jsonValid).toBe(true)
        expect(result.jsonError).toBe('')
        expect(() => JSON.parse(result.rendered)).not.toThrow()
      }
    }
  })

  it('exposes valid PushPlus preset JSON with token placeholder and rendered variables', () => {
    const template = getTemplatePresetContent('pushplus_markdown')
    expect(template.length).toBeGreaterThan(0)
    const result = renderNotificationTemplate(template)
    expect(result.isJsonCandidate).toBe(true)
    expect(result.jsonValid).toBe(true)
    const parsed = JSON.parse(result.rendered) as {
      token: string
      title: string
      content: string
      template: string
    }
    expect(parsed.token).toBe('YOUR_PUSHPLUS_TOKEN')
    expect(parsed.template).toBe('markdown')
    expect(parsed.title).toContain(NOTIFICATION_TEMPLATE_SAMPLE_VALUES.runtimeCode)
    expect(parsed.title).toContain(NOTIFICATION_TEMPLATE_SAMPLE_VALUES.ruleName)
    expect(parsed.content).toContain(NOTIFICATION_TEMPLATE_SAMPLE_VALUES.healthState)
    expect(parsed.content).toContain(NOTIFICATION_TEMPLATE_SAMPLE_VALUES.failureRatePercent)
    expect(parsed.content).toContain(NOTIFICATION_TEMPLATE_SAMPLE_VALUES.generatedAtUtc)
  })

  it('escapes quotes and newlines safely inside JSON card templates', () => {
    const result = renderNotificationTemplate(
      '{"msg":"{{summaryText}}","rule":"{{ruleName}}"}',
      {
        summaryText: 'line1\n"quoted"\\slash',
        ruleName: 'high error',
      },
    )
    expect(result.isJsonCandidate).toBe(true)
    expect(result.jsonValid).toBe(true)
    const parsed = JSON.parse(result.rendered) as { msg: string, rule: string }
    expect(parsed.msg).toBe('line1\n"quoted"\\slash')
    expect(parsed.rule).toBe('high error')
  })

  it('detects invalid JSON card templates and preserves unknown placeholders', () => {
    const bad = renderNotificationTemplate('{"msg": "{{runtimeCode}",}')
    expect(bad.isJsonCandidate).toBe(true)
    expect(bad.jsonValid).toBe(false)
    expect(bad.jsonError.length).toBeGreaterThan(0)

    const plain = renderNotificationTemplate('{{runtimeCode}} / {{unknownVar}}', { runtimeCode: 'prod' })
    expect(plain.isJsonCandidate).toBe(false)
    expect(plain.rendered).toBe('prod / {{unknownVar}}')

    const empty = renderNotificationTemplate('   ')
    expect(empty.rendered).toBe('')
    expect(empty.isJsonCandidate).toBe(false)
  })

  it('inserts variable token at cursor position or replaces selection', () => {
    const mid = insertVariableAtCursor('hello world', 'runtimeCode', 6, 6)
    expect(mid.nextValue).toBe('hello {{runtimeCode}}world')
    expect(mid.nextCursor).toBe(6 + '{{runtimeCode}}'.length)

    const replaced = insertVariableAtCursor('foo bar baz', 'severity', 4, 7)
    expect(replaced.nextValue).toBe('foo {{severity}} baz')
    expect(replaced.nextCursor).toBe(4 + '{{severity}}'.length)

    const appended = insertVariableAtCursor('prefix ', 'ruleName', null, null)
    expect(appended.nextValue).toBe('prefix {{ruleName}}')
  })
})
