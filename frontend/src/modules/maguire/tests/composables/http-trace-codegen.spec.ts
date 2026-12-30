/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { describe, expect, it } from 'vitest'
import {
  buildCSharpHttpClientSnippet,
  buildCurlCommand,
  buildPythonRequestsSnippet,
} from '@/modules/maguire/composables/http-trace-codegen'

describe('http-trace-codegen', () => {
  it('builds a simple GET cURL command and skips auto-managed headers', () => {
    const curl = buildCurlCommand({
      method: 'get',
      url: 'https://example.com/api/items?page=1&size=20',
      requestHeaders: {
        'Host': 'example.com',
        'Content-Length': '0',
        ':authority': 'example.com',
        ':method': 'GET',
        ':path': '/api/items?page=1&size=20',
        ':scheme': 'https',
        'Accept': 'application/json',
        'User-Agent': 'Maguire/7.0',
      },
      requestBody: null,
    })

    expect(curl).toBe([
      `curl -X GET 'https://example.com/api/items?page=1&size=20'`,
      `  -H 'Accept: application/json'`,
      `  -H 'User-Agent: Maguire/7.0'`,
    ].join(' \\\n'))
    expect(curl).not.toContain('Host:')
    expect(curl).not.toContain('Content-Length:')
    expect(curl).not.toContain(':authority')
    expect(curl).not.toContain('--data-raw')
  })

  it('generates POST JSON snippets for cURL, Python requests, and C# HttpClient', () => {
    const input = {
      method: 'POST',
      url: 'https://api.example.com/v1/schools',
      requestHeaders: {
        'Content-Type': 'application/json; charset=utf-8',
        'X-Trace-Id': 'trace-123',
        'host': 'api.example.com',
      },
      requestBody: '{"keyword":"清华","limit":10,"active":true,"note":null}',
    }

    const curl = buildCurlCommand(input)
    expect(curl).toContain(`curl -X POST 'https://api.example.com/v1/schools'`)
    expect(curl).toContain(`-H 'Content-Type: application/json; charset=utf-8'`)
    expect(curl).toContain(`-H 'X-Trace-Id: trace-123'`)
    expect(curl).toContain(`--data-raw '{"keyword":"清华","limit":10,"active":true,"note":null}'`)

    const py = buildPythonRequestsSnippet(input)
    expect(py).toContain('import requests')
    expect(py).toContain('"X-Trace-Id": "trace-123"')
    expect(py).not.toContain('"host":')
    expect(py).toContain('"active": True')
    expect(py).toContain('"note": None')
    expect(py).toContain('requests.post(url, headers=headers, json=payload)')

    const cs = buildCSharpHttpClientSnippet(input)
    expect(cs).toContain('using System.Net.Http;')
    expect(cs).toContain('using System.Text;')
    expect(cs).toContain('new HttpRequestMessage(HttpMethod.Post, "https://api.example.com/v1/schools")')
    expect(cs).toContain('request.Headers.TryAddWithoutValidation("X-Trace-Id", "trace-123");')
    expect(cs).not.toContain('TryAddWithoutValidation("Content-Type"')
    expect(cs).toContain('new StringContent("{\\"keyword\\":\\"清华\\",\\"limit\\":10,\\"active\\":true,\\"note\\":null}", Encoding.UTF8, "application/json");')
  })

  it('escapes single quotes and special characters for raw bodies safely', () => {
    const input = {
      method: 'POST',
      url: 'https://example.com/submit?name=O\'Reilly',
      requestHeaders: {
        'X-Custom': 'it\'s "quoted"',
        'content-type': 'application/x-www-form-urlencoded',
      },
      requestBody: 'msg=it\'s a "test"\nline2',
    }

    const curl = buildCurlCommand(input)
    expect(curl).toContain(`'https://example.com/submit?name=O'\\''Reilly'`)
    expect(curl).toContain(`-H 'X-Custom: it'\\''s "quoted"'`)
    expect(curl).toContain(`--data-raw 'msg=it'\\''s a "test"\nline2'`)

    const py = buildPythonRequestsSnippet(input)
    expect(py).toContain('data = "msg=it\'s a \\"test\\"\\nline2"')
    expect(py).toContain('requests.post(url, headers=headers, data=data)')

    const cs = buildCSharpHttpClientSnippet(input)
    expect(cs).toContain('Encoding.UTF8, "application/x-www-form-urlencoded"')
    expect(cs).toContain('\\"test\\"\\nline2')
  })
})
