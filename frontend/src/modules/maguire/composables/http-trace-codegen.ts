/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

export interface HttpTraceCodegenInput {
  method?: string | null
  url?: string | null
  requestHeaders?: Record<string, string> | null
  requestBody?: string | null
}

/** 生成代码时跳过的托管与伪请求头（由 HTTP 客户端或网关自动计算） */
const SKIPPED_HEADERS = new Set([
  'host',
  'content-length',
  ':authority',
  ':method',
  ':path',
  ':scheme',
])

const PYTHON_METHOD_FUNCS = new Set([
  'get',
  'post',
  'put',
  'patch',
  'delete',
  'head',
  'options',
])

const CSHARP_STANDARD_METHODS: Record<string, string> = {
  GET: 'HttpMethod.Get',
  POST: 'HttpMethod.Post',
  PUT: 'HttpMethod.Put',
  PATCH: 'HttpMethod.Patch',
  DELETE: 'HttpMethod.Delete',
  HEAD: 'HttpMethod.Head',
  OPTIONS: 'HttpMethod.Options',
  TRACE: 'HttpMethod.Trace',
}

/** 归一化 HTTP 方法（默认 GET） */
function normalizeMethod(method: string | null | undefined): string {
  const trimmed = (method ?? '').trim().toUpperCase()
  return trimmed || 'GET'
}

/** 过滤自动托管头并按名称排序，确保生成结果可复现 */
function collectHeaders(raw: Record<string, string> | null | undefined): Array<[string, string]> {
  if (!raw)
    return []
  return Object.entries(raw)
    .filter(([name]) => {
      const normalized = name.trim().toLowerCase()
      return normalized.length > 0 && !SKIPPED_HEADERS.has(normalized)
    })
    .sort(([a], [b]) => a.localeCompare(b))
}

/** 判断请求体是否为非空字符串 */
function hasBody(body: string | null | undefined): body is string {
  return typeof body === 'string' && body.length > 0
}

/** 尝试解析 JSON 请求体；失败时返回未解析标记 */
function tryParseJson(body: string): { ok: true, value: unknown } | { ok: false } {
  const trimmed = body.trim()
  if (!trimmed)
    return { ok: false }
  try {
    return {
      ok: true,
      value: JSON.parse(trimmed) as unknown,
    }
  }
  catch {
    return { ok: false }
  }
}

/** POSIX shell 单引号安全转义 */
function shellQuote(value: string): string {
  return `'${value.replace(/'/g, `'\\''`)}'`
}

/** 生成 Python 双引号字符串字面量（转义反斜杠、引号与常见控制字符） */
function pythonString(value: string): string {
  return JSON.stringify(value)
}

/** 将 JSON 值格式化为可读的 Python 字面量 */
function toPythonLiteral(value: unknown, indent = 0): string {
  const pad = ' '.repeat(indent)
  const childPad = ' '.repeat(indent + 4)
  if (value === null || value === undefined)
    return 'None'
  if (typeof value === 'boolean') {
    return value
      ? 'True'
      : 'False'
  }
  if (typeof value === 'number')
    return String(value)
  if (typeof value === 'string')
    return pythonString(value)
  if (Array.isArray(value)) {
    if (value.length === 0)
      return '[]'
    const items = value.map(item => `${childPad}${toPythonLiteral(item, indent + 4)}`)
    return `[\n${items.join(',\n')},\n${pad}]`
  }
  const entries = Object.entries(value as Record<string, unknown>)
  if (entries.length === 0)
    return '{}'
  const lines = entries.map(([key, val]) => `${childPad}${pythonString(key)}: ${toPythonLiteral(val, indent + 4)}`)
  return `{\n${lines.join(',\n')},\n${pad}}`
}

/** 生成 C# 双引号字符串字面量 */
function csharpString(value: string): string {
  return JSON.stringify(value)
}

/** 从 Content-Type 头中提取纯媒体类型（去除 charset 等参数） */
function extractMediaType(headers: Array<[string, string]>): { mediaType: string, contentTypeHeader: string | null } {
  const hit = headers.find(([name]) => name.trim().toLowerCase() === 'content-type')
  if (!hit)
    return { mediaType: 'text/plain', contentTypeHeader: null }
  const mediaType = hit[1].split(';')[0]?.trim() || 'text/plain'
  return { mediaType, contentTypeHeader: hit[0] }
}

/** 构建可直接在终端执行的 POSIX shell 安全 cURL 命令 */
export function buildCurlCommand(detail: HttpTraceCodegenInput): string {
  const method = normalizeMethod(detail.method)
  const url = (detail.url ?? '').trim()
  const headers = collectHeaders(detail.requestHeaders)
  const lines = [`curl -X ${method} ${shellQuote(url)}`]

  for (const [name, value] of headers) {
    lines.push(`  -H ${shellQuote(`${name}: ${value}`)}`)
  }
  if (hasBody(detail.requestBody)) {
    lines.push(`  --data-raw ${shellQuote(detail.requestBody)}`)
  }
  return lines.join(' \\\n')
}

/** 构建可直接运行的 Python `requests` 调用代码片段 */
export function buildPythonRequestsSnippet(detail: HttpTraceCodegenInput): string {
  const method = normalizeMethod(detail.method)
  const lowerMethod = method.toLowerCase()
  const url = (detail.url ?? '').trim()
  const headers = collectHeaders(detail.requestHeaders)
  const lines: string[] = [
    'import requests',
    '',
    `url = ${pythonString(url)}`,
  ]

  const callArgs: string[] = ['url']

  if (headers.length > 0) {
    const headerLines = headers.map(([name, value]) => `    ${pythonString(name)}: ${pythonString(value)},`)
    lines.push('headers = {', ...headerLines, '}')
    callArgs.push('headers=headers')
  }

  if (hasBody(detail.requestBody)) {
    const parsed = tryParseJson(detail.requestBody)
    if (parsed.ok) {
      lines.push(`payload = ${toPythonLiteral(parsed.value)}`)
      callArgs.push('json=payload')
    }
    else {
      lines.push(`data = ${pythonString(detail.requestBody)}`)
      callArgs.push('data=data')
    }
  }

  lines.push('')
  if (PYTHON_METHOD_FUNCS.has(lowerMethod)) {
    lines.push(`response = requests.${lowerMethod}(${callArgs.join(', ')})`)
  }
  else {
    lines.push(`response = requests.request(${pythonString(method)}, ${callArgs.join(', ')})`)
  }
  lines.push('print(response.status_code)')
  lines.push('print(response.text)')
  return lines.join('\n')
}

/** 构建现代 C# `HttpClient` + `HttpRequestMessage` 调用代码片段 */
export function buildCSharpHttpClientSnippet(detail: HttpTraceCodegenInput): string {
  const method = normalizeMethod(detail.method)
  const url = (detail.url ?? '').trim()
  const headers = collectHeaders(detail.requestHeaders)
  const bodyPresent = hasBody(detail.requestBody)
  const methodExpr = CSHARP_STANDARD_METHODS[method] ?? `new HttpMethod(${csharpString(method)})`
  const { mediaType, contentTypeHeader } = extractMediaType(headers)

  const lines: string[] = ['using System.Net.Http;']
  if (bodyPresent)
    lines.push('using System.Text;')

  lines.push(
    '',
    'using var client = new HttpClient();',
    `using var request = new HttpRequestMessage(${methodExpr}, ${csharpString(url)});`,
  )

  for (const [name, value] of headers) {
    // Content-Type 随 StringContent 构造传入，避免 HttpRequestHeaders 抛出异常
    if (bodyPresent && contentTypeHeader && name === contentTypeHeader)
      continue
    if (!bodyPresent && name.trim().toLowerCase() === 'content-type')
      continue
    lines.push(`request.Headers.TryAddWithoutValidation(${csharpString(name)}, ${csharpString(value)});`)
  }

  if (hasBody(detail.requestBody)) {
    const resolvedMediaType = contentTypeHeader
      ? mediaType
      : (tryParseJson(detail.requestBody).ok
          ? 'application/json'
          : 'text/plain')
    lines.push(`request.Content = new StringContent(${csharpString(detail.requestBody)}, Encoding.UTF8, ${csharpString(resolvedMediaType)});`)
  }

  lines.push(
    '',
    'using var response = await client.SendAsync(request);',
    'var responseBody = await response.Content.ReadAsStringAsync();',
    'Console.WriteLine($"{(int)response.StatusCode} {responseBody}");',
  )
  return lines.join('\n')
}
