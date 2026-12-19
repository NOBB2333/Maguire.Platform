const SECRET_KEY_RE = /(secret|password|token|apikey|api[_-]?key|authorization|signature|signing[_-]?key|credential|private[_-]?key)/i

export function formatUtc(iso?: string | null): string {
  if (!iso) return '-'
  const ms = Date.parse(iso)
  if (!Number.isFinite(ms)) return iso
  return new Date(ms).toISOString().replace('T', ' ').replace(/\.\d{3}Z$/, 'Z')
}

export function formatBytes(bytes?: number | null): string {
  if (bytes === null || bytes === undefined || !Number.isFinite(bytes)) return '-'
  if (bytes < 1024) return `${bytes} B`
  const units = ['KB', 'MB', 'GB', 'TB']
  let val = bytes / 1024
  let idx = 0
  while (val >= 1024 && idx < units.length - 1) {
    val /= 1024
    idx += 1
  }
  return `${val.toFixed(val >= 100 ? 0 : 1)} ${units[idx]}`
}

export function formatNumber(value?: number | null, digits = 0): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '未知'
  return digits > 0 ? value.toFixed(digits) : value.toLocaleString('en-US')
}

export function formatRate(value?: number | null, unit = 'req/s'): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return '未采样'
  return `${value.toFixed(value >= 10 ? 1 : 2)} ${unit}`
}

export function formatCoverageLabel(coverage?: string | null): string {
  switch (coverage) {
    case 'complete':
      return '完整'
    case 'partial':
      return '部分覆盖'
    case 'legacy-id-only':
      return '旧 Host 仅按 ID'
    default:
      return coverage || '未知'
  }
}

export function stateBadgeClass(state?: string | null): string {
  const s = (state ?? '').toLowerCase()
  if (
    s === 'active' ||
    s === 'succeeded' ||
    s === 'loaded' ||
    s === 'online' ||
    s === 'healthy' ||
    s === 'resolved' ||
    s === 'fired' ||
    s === 'completed' ||
    s === 'eligible'
  ) {
    return 'badge-ok'
  }
  if (
    s === 'running' ||
    s === 'loading' ||
    s === 'ready' ||
    s === 'manualtriggered' ||
    s === 'acknowledged' ||
    s === 'accepted'
  ) {
    return 'badge-info'
  }
  if (
    s === 'dead' ||
    s === 'failed' ||
    s === 'loadfailed' ||
    s === 'unloadfailed' ||
    s === 'cancelled' ||
    s === 'revoked' ||
    s === 'offline' ||
    s === 'error' ||
    s === 'blockedcancelledrun' ||
    s === 'critical'
  ) {
    return 'badge-err'
  }
  if (
    s === 'paused' ||
    s === 'draining' ||
    s === 'retrywait' ||
    s === 'skipped' ||
    s === 'conflict' ||
    s === 'open' ||
    s === 'warning' ||
    s === 'warn' ||
    s === 'stale' ||
    s === 'converging' ||
    s === 'coalesced'
  ) {
    return 'badge-warn'
  }
  return 'badge-neutral'
}

export function scrubSecretsDeep(value: unknown): { scrubbed: unknown; removedKeys: string[] } {
  const removed = new Set<string>()
  const walk = (node: unknown, path: string): unknown => {
    if (Array.isArray(node)) {
      return node.map((item, idx) => walk(item, `${path}[${idx}]`))
    }
    if (node && typeof node === 'object') {
      const out: Record<string, unknown> = {}
      for (const [k, v] of Object.entries(node as Record<string, unknown>)) {
        const nextPath = path ? `${path}.${k}` : k
        if (SECRET_KEY_RE.test(k)) {
          removed.add(nextPath)
          out[k] = ''
        } else {
          out[k] = walk(v, nextPath)
        }
      }
      return out
    }
    return node
  }
  return { scrubbed: walk(value, ''), removedKeys: Array.from(removed) }
}

export interface JsonValidationResult {
  ok: boolean
  value?: unknown
  error?: string
}

export function parseStrictJsonObject(raw: string): JsonValidationResult {
  const trimmed = raw.trim()
  if (!trimmed) {
    return { ok: false, error: 'JSON 不能为空' }
  }
  try {
    const parsed: unknown = JSON.parse(trimmed)
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
      return { ok: false, error: '必须是 JSON 对象格式 {}' }
    }
    return { ok: true, value: parsed }
  } catch (err) {
    return { ok: false, error: `JSON 语法错误：${(err as Error).message}` }
  }
}

export function parseBatchJsonRows(raw: string): {
  rows: Array<Record<string, unknown>>
  errors: string[]
} {
  const trimmed = raw.trim()
  if (!trimmed) {
    return { rows: [], errors: ['请输入至少一行 JSON 对象或 JSON 数组'] }
  }

  // Try JSON array first
  if (trimmed.startsWith('[')) {
    try {
      const parsed: unknown = JSON.parse(trimmed)
      if (!Array.isArray(parsed)) {
        return { rows: [], errors: ['输入以 [ 开头但不是有效 JSON 数组'] }
      }
      const rows: Array<Record<string, unknown>> = []
      const errors: string[] = []
      parsed.forEach((item, idx) => {
        if (!item || typeof item !== 'object' || Array.isArray(item)) {
          errors.push(`第 ${idx + 1} 项不是 JSON 对象 {}`)
        } else {
          rows.push(item as Record<string, unknown>)
        }
      })
      return { rows, errors }
    } catch (err) {
      return { rows: [], errors: [`JSON 数组语法错误：${(err as Error).message}`] }
    }
  }

  // Fallback to JSONL (one JSON object per non-empty line)
  const lines = trimmed.split(/\r?\n/)
  const rows: Array<Record<string, unknown>> = []
  const errors: string[] = []
  lines.forEach((line, idx) => {
    const lineTrim = line.trim()
    if (!lineTrim) return
    try {
      const parsed: unknown = JSON.parse(lineTrim)
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
        errors.push(`第 ${idx + 1} 行不是 JSON 对象 {}`)
      } else {
        rows.push(parsed as Record<string, unknown>)
      }
    } catch (err) {
      errors.push(`第 ${idx + 1} 行语法错误：${(err as Error).message}`)
    }
  })
  return { rows, errors }
}

export function safeExternalCustomerDocsPath(appId?: string | null): string {
  if (!appId || !appId.trim()) return '/scalar/customer'
  const q = new URLSearchParams({ appId: appId.trim() })
  return `/scalar/customer?${q.toString()}`
}
