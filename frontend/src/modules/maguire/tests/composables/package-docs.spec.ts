/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { describe, expect, it, vi } from 'vitest'
import {
  base64ToBlobUrl,
  extractMarkdownImagePaths,
  makeDocCacheKey,
  normalizeDocPath,
  resolveDocRelativePath,
  rewriteMarkdownImages,
} from '@/modules/maguire/composables/package-docs'

describe('package-docs helpers', () => {
  it('normalizes doc paths and prevents escaping package root', () => {
    expect(normalizeDocPath('./docs\\images//01.png')).toBe('docs/images/01.png')
    expect(normalizeDocPath('docs/guides/../images/./arch.svg')).toBe('docs/images/arch.svg')
    expect(normalizeDocPath('../../etc/passwd')).toBe('etc/passwd')
    expect(makeDocCacheKey('maguire.gaokao', '1.2.0', './docs/images/01.png')).toBe('maguire.gaokao@1.2.0::docs/images/01.png')
  })

  it('resolves relative references against active markdown directory and skips external URLs', () => {
    expect(resolveDocRelativePath('docs/README.md', './images/01.png')).toBe('docs/images/01.png')
    expect(resolveDocRelativePath('docs/guides/setup.md', '../images/02.png?v=1#top')).toBe('docs/images/02.png')
    expect(resolveDocRelativePath('docs/README.md', '/docs/images/root.png')).toBe('docs/images/root.png')
    expect(resolveDocRelativePath('docs/README.md', 'https://example.com/a.png')).toBeNull()
    expect(resolveDocRelativePath('docs/README.md', 'http://example.com/a.png')).toBeNull()
    expect(resolveDocRelativePath('docs/README.md', 'data:image/png;base64,abc')).toBeNull()
    expect(resolveDocRelativePath('docs/README.md', 'blob:https://app/123')).toBeNull()
    expect(resolveDocRelativePath('docs/README.md', '#section-1')).toBeNull()
  })

  it('extracts deduplicated package image paths and ignores fenced code blocks', () => {
    const md = [
      '# 架构说明',
      '![流程图](./images/flow.png)',
      '![重复引用](images/flow.png)',
      '![外链](https://cdn.example.com/remote.png)',
      '<img src="../assets/arch.svg" alt="arch" />',
      '```markdown',
      '![示例勿解析](./images/ignored.png)',
      '```',
      '![未收录](./images/missing.png)',
    ].join('\n')
    const available = new Set(['docs/images/flow.png', 'assets/arch.svg', 'docs/images/ignored.png'])

    expect(extractMarkdownImagePaths(md, 'docs/README.md', available)).toEqual([
      'docs/images/flow.png',
      'assets/arch.svg',
    ])
  })

  it('rewrites markdown and HTML image URLs to cached blob URLs without corrupting titles or code blocks', () => {
    const md = [
      '![流程图](./images/flow.png "主流程")',
      '<img class="diag" src="images/arch.svg" alt="架构">',
      '![外链](https://cdn.example.com/a.png)',
      '```md',
      '![代码](./images/flow.png)',
      '```',
    ].join('\n')
    const blobs = new Map<string, string>([
      ['docs/images/flow.png', 'blob:mock-flow'],
      ['docs/images/arch.svg', 'blob:mock-arch'],
    ])

    const rewritten = rewriteMarkdownImages(md, 'docs/README.md', blobs)
    expect(rewritten).toContain('![流程图](blob:mock-flow "主流程")')
    expect(rewritten).toContain('<img class="diag" src="blob:mock-arch" alt="架构">')
    expect(rewritten).toContain('![外链](https://cdn.example.com/a.png)')
    expect(rewritten).toContain('![代码](./images/flow.png)')
  })

  it('converts base64 payloads into Blob object URLs', () => {
    const createObjectURL = vi.fn((_blob: Blob) => 'blob:mock-png')
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL }))

    const url = base64ToBlobUrl('data:image/png;base64,iVBORw0KGgo=', 'image/png')
    expect(url).toBe('blob:mock-png')
    expect(createObjectURL).toHaveBeenCalledTimes(1)
    const blobArg = createObjectURL.mock.calls[0]![0] as Blob
    expect(blobArg.type).toBe('image/png')
    expect(blobArg.size).toBe(8)

    vi.unstubAllGlobals()
  })
})
