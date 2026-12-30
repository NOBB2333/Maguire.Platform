import { describe, expect, it } from 'vitest'
import {
  buildOpenGatewayCurl,
  buildSqlPreview,
  isJsonPayload,
  shortenUrl,
  statusCodeTone,
} from '@/modules/maguire/composables/maguire-helpers'

describe('maguire overhaul helpers', () => {
  it('maps HTTP status codes to semantic tones', () => {
    expect(statusCodeTone(200)).toBe('success')
    expect(statusCodeTone(302)).toBe('info')
    expect(statusCodeTone(404)).toBe('warning')
    expect(statusCodeTone(503)).toBe('danger')
    expect(statusCodeTone(null)).toBe('danger')
  })

  it('builds safe SQL preview for dataset tables', () => {
    const sql = buildSqlPreview('datasets.tbl_gaokao_school_detail', ['school_id', 'name'])
    expect(sql).toContain('FROM datasets.tbl_gaokao_school_detail')
    expect(sql).toContain('"school_id", "name"')
    expect(sql).toContain('ORDER BY collected_at_utc DESC')
    expect(sql).toContain('LIMIT 100;')
  })

  it('builds open gateway curl snippets by mode', () => {
    const getCurl = buildOpenGatewayCurl('school.search', 'StoredQuery')
    expect(getCurl).toContain('GET "/api/open/v1/school.search"')
    expect(getCurl).toContain('X-Maguire-Api-Key')

    const asyncCurl = buildOpenGatewayCurl('school.crawl', 'AsyncJob', '{"code":"10001"}')
    expect(asyncCurl).toContain('POST "/api/open/v1/school.crawl"')
    expect(asyncCurl).toContain('Idempotency-Key')
    expect(asyncCurl).toContain('/api/open/v1/jobs/<REQUEST_ID>')
  })

  it('detects JSON payload bodies and shortens URLs safely', () => {
    expect(isJsonPayload('{"ok":true}')).toBe(true)
    expect(isJsonPayload('[1,2,3]')).toBe(true)
    expect(isJsonPayload('<html><body>hi</body></html>')).toBe(false)
    expect(isJsonPayload('')).toBe(false)

    expect(shortenUrl('https://api.example.com/v1/schools?page=1')).toBe('api.example.com/v1/schools?page=1')
    expect(shortenUrl('not-a-url')).toBe('not-a-url')
    expect(shortenUrl('')).toBe('-')
  })
})
