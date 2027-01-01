/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mgSpiders } from '~/contracts'
import { useMaguireContextStore } from '../../composables/useMaguireContext'
import { extractSpiderDisplayNames, useSpiderDisplayNames } from '../../composables/useSpiderDisplayNames'

describe('extractSpiderDisplayNames', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.restoreAllMocks()
  })

  it('extracts per-spider chinese names from spiderDisplayNames map for multi-spider packages', () => {
    const map = extractSpiderDisplayNames({
      items: [
        {
          packageId: 'demo.bundle',
          spiderIds: ['schools', 'majors'],
          spiderDisplayNames: {
            schools: '高考院校库',
            majors: '专业目录采集',
          },
        },
        {
          packageId: 'legacy.single',
          spiderIds: ['weather-forecast'],
          displayName: '天气预报采集',
        },
      ],
    })

    expect(map).toEqual({
      'schools': '高考院校库',
      'majors': '专业目录采集',
      'weather-forecast': '天气预报采集',
    })
  })

  it('ignores single fallback displayName when package contains multiple spiders without map', () => {
    const map = extractSpiderDisplayNames({
      items: [
        {
          packageId: 'legacy.multi',
          spiderIds: ['a', 'b'],
          displayName: '混淆名称',
        },
      ],
    })

    expect(map).toEqual({})
  })

  it('isolates in-flight responses across runtime switches and retries after transient failure', async () => {
    const ctx = useMaguireContextStore()
    ctx.setRuntimeCode('rt-iso-a')

    let resolveA!: (value: unknown) => void
    const listSpy = vi.spyOn(mgSpiders, 'list').mockImplementationOnce(
      () => new Promise<unknown>(resolve => (resolveA = resolve)) as ReturnType<typeof mgSpiders.list>,
    )

    const names = useSpiderDisplayNames()
    const pendingA = names.ensureLoaded(true)

    // Switch runtime while rt-iso-a request is still in-flight
    listSpy.mockRejectedValueOnce(new Error('transient'))
    ctx.setRuntimeCode('rt-iso-b')
    await names.ensureLoaded(true)

    // Old rt-iso-a response MUST land in rt-iso-a only, NOT rt-iso-b
    resolveA({
      data: {
        items: [
          {
            packageId: 'pkg-a',
            spiderIds: ['s-a'],
            spiderDisplayNames: { 's-a': '运行域A名称' },
          },
        ],
      },
    })
    await pendingA
    expect(names.displayNameOf('s-a')).toBe('')

    // Failed rt-iso-b MUST NOT cache empty forever; retry succeeds cleanly
    listSpy.mockResolvedValueOnce({
      data: {
        items: [
          {
            packageId: 'pkg-b',
            spiderIds: ['s-a'],
            spiderDisplayNames: { 's-a': '运行域B名称' },
          },
        ],
      },
    } as Awaited<ReturnType<typeof mgSpiders.list>>)
    await names.ensureLoaded()
    expect(names.displayNameOf('s-a')).toBe('运行域B名称')

    ctx.setRuntimeCode('rt-iso-a')
    expect(names.displayNameOf('s-a')).toBe('运行域A名称')
  })

  it('does not cache unreachable null responses and retries cleanly', async () => {
    const ctx = useMaguireContextStore()
    ctx.setRuntimeCode('rt-unreachable')

    const listSpy = vi.spyOn(mgSpiders, 'list')
      .mockResolvedValueOnce({
        runtimeCode: 'rt-unreachable',
        coverage: 'unreachable',
        httpStatus: 503,
        sampledAtUtc: new Date().toISOString(),
        data: null,
      })
      .mockResolvedValueOnce({
        runtimeCode: 'rt-unreachable',
        coverage: 'complete',
        httpStatus: 200,
        sampledAtUtc: new Date().toISOString(),
        data: {
          items: [
            {
              packageId: 'pkg-u',
              spiderIds: ['s-u'],
              spiderDisplayNames: { 's-u': '恢复后中文名' },
            },
          ],
        },
      })

    const names = useSpiderDisplayNames()
    await names.ensureLoaded(true)
    expect(names.displayNameOf('s-u')).toBe('')

    await names.ensureLoaded()
    expect(listSpy).toHaveBeenCalledTimes(2)
    expect(names.displayNameOf('s-u')).toBe('恢复后中文名')

    // registerFromResponse also ignores unreachable responses and isolates targetKey
    names.registerFromResponse({
      coverage: 'unreachable',
      data: {
        items: [
          {
            spiderIds: ['s-u'],
            spiderDisplayNames: { 's-u': '不应覆盖' },
          },
        ],
      },
    }, 'rt-unreachable', true)
    expect(names.displayNameOf('s-u')).toBe('恢复后中文名')
  })
})
