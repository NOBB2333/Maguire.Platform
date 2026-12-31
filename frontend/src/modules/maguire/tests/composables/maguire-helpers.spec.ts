import { describe, expect, it } from 'vitest'
import {
  computeRunControlState,
  coverageTone,
  createRequestGuard,
  estimateEtaMs,
  extractRecordList,
  formatDurationMs,
  formatOptionalDurationMs,
  healthTone,
  isActionableId,
  normalizeAttemptItem,
  normalizeBlockingEntries,
  normalizeFailureItem,
  normalizeResourceScopes,
  normalizeRunItem,
  normalizeRunProgress,
  parsePlanTriggerOutcome,
  parseRunTasksPage,
  pickBoolean,
  pickNumber,
  pickString,
  safeParseJson,
  severityTone,
  statusTone,
} from '@/modules/maguire/composables/maguire-helpers'

describe('maguire-helpers', () => {
  it('extracts record lists from array or keyed envelope safely', () => {
    expect(extractRecordList([
      { id: '1' },
      'skip',
    ])).toEqual([
      { id: '1' },
    ])
    expect(extractRecordList({
      runs: [
        { runId: 'r1' },
      ],
    }, ['runs', 'items'])).toEqual([
      { runId: 'r1' },
    ])
    expect(extractRecordList(null)).toEqual([])
  })

  it('picks typed primitives with fallback keys', () => {
    const obj = { count: '42', enabled: 'true', name: 'spider-a' }
    expect(pickString(obj, ['title', 'name'])).toBe('spider-a')
    expect(pickNumber(obj, ['total', 'count'])).toBe(42)
    expect(pickBoolean(obj, ['isEnabled', 'enabled'])).toBe(true)
    expect(safeParseJson<string[]>('["a.com"]', [])).toEqual(['a.com'])
    expect(safeParseJson<string[]>('{invalid', [])).toEqual([])
  })

  it('formats durations and computes dynamic ETA slope', () => {
    expect(formatDurationMs(450)).toBe('450 ms')
    expect(formatDurationMs(3500)).toBe('3.50 s')
    expect(formatDurationMs(125_000)).toBe('2m 5s')
    expect(formatOptionalDurationMs(null, 'Not collected')).toBe('Not collected')
    expect(formatOptionalDurationMs(0, 'Not collected')).toBe('0 ms')
    expect(estimateEtaMs(0, 10)).toBe(0)
    expect(estimateEtaMs(100, 0)).toBeNull()
    expect(estimateEtaMs(100, 50)).toBe(120_000)
  })

  it('guards async requests monotonically and rejects placeholder IDs', () => {
    const guard = createRequestGuard()
    const first = guard.next()
    const second = guard.next()
    expect(guard.isLatest(first)).toBe(false)
    expect(guard.isLatest(second)).toBe(true)
    guard.invalidate()
    expect(guard.isLatest(second)).toBe(false)

    expect(isActionableId('run-101')).toBe(true)
    expect(isActionableId('-')).toBe(false)
    expect(isActionableId('   ')).toBe(false)
    expect(isActionableId(null)).toBe(false)
  })

  it('normalizes nested Host run entries and progress cleanly', () => {
    const nested = normalizeRunItem({
      run: {
        runId: 'run-42',
        spiderId: 'news.spider',
        spiderVersion: '1.2.0',
        state: 'Running',
        commandRevision: 7,
        discoveredCount: 150,
        isInputSealed: true,
        sourceKind: 'Manual',
        planId: 'plan-1',
        startedAtUtc: '2026-12-27T01:00:00Z',
        createdAtUtc: '2026-12-27T00:59:00Z',
      },
      taskCounts: {
        succeededCount: 120,
        deadCount: 2,
        activeTaskCount: 10,
        totalMaterializedTaskCount: 132,
      },
    })
    expect(nested).not.toBeNull()
    expect(nested?.runId).toBe('run-42')
    expect(nested?.commandRevision).toBe(7)
    expect(nested?.succeededCount).toBe(120)
    expect(nested?.deadCount).toBe(2)
    expect(nested?.activeTaskCount).toBe(10)
    expect(nested?.totalMaterializedTaskCount).toBe(132)
    expect(nested?.isInputSealed).toBe(true)

    expect(normalizeRunItem({
      run: { runId: '-' },
    })).toBeNull()
    expect(normalizeRunItem({})).toBeNull()

    const progress = normalizeRunProgress({
      discovered: 100,
      ready: 12,
      leased: 3,
      running: 5,
      retryWait: 4,
      unexpanded: 6,
      transferPending: 2,
      succeeded: 65,
      dead: 2,
      cancelled: 1,
      oldestWaitingMs: 0,
      isInputSealed: false,
      completionPercentage: 70,
    })
    expect(progress.ready).toBe(12)
    expect(progress.retryWait).toBe(4)
    expect(progress.oldestWaitingMs).toBe(0)
    // 未封口时不伪造完成百分比
    expect(progress.completionPercentage).toBeNull()
  })

  it('normalizes failure items and keeps null attempt phase timings distinct from zero', () => {
    const failure = normalizeFailureItem({
      failureEventId: 88,
      eventKind: 'EnteredDead',
      taskId: 'task-1',
      runId: 'run-42',
      spiderId: 'news.spider',
      spiderVersion: '1.2.0',
      businessKey: 'bk-9',
      currentTaskState: 'Dead',
      attemptEpoch: 3,
      errorCategory: 'Timeout',
      errorMessage: 'HTTP timeout',
      occurredAtUtc: '2026-12-27T01:02:00Z',
      workerId: 'worker-a',
    })
    expect(failure.currentTaskState).toBe('Dead')
    expect(failure.attemptEpoch).toBe(3)
    expect(failure.businessKey).toBe('bk-9')

    const attempt = normalizeAttemptItem({
      attemptEpoch: 2,
      workerId: 'worker-a',
      queueWaitMs: 0,
      quotaWaitMs: null,
      httpMs: 123,
      playwrightMs: null,
      downloadMs: 0,
      parseMs: 15,
      commitMs: null,
      httpStatusCode: 503,
      responseBytes: 2048,
      errorMessage: 'Service unavailable',
    })
    expect(attempt.queueWaitMs).toBe(0)
    expect(attempt.quotaWaitMs).toBeNull()
    expect(attempt.httpMs).toBe(123)
    expect(attempt.playwrightMs).toBeNull()
    expect(attempt.downloadMs).toBe(0)
    expect(attempt.commitMs).toBeNull()
    expect(attempt.httpStatusCode).toBe(503)
    expect(attempt.responseBytes).toBe(2048)
  })

  it('normalizes Host resource snapshot scopes and structured blocking entries', () => {
    const snap = normalizeResourceScopes({
      totalHttpInUse: 9,
      totalHttpWaiters: 3,
      totalBrowserProcessCount: 2,
      browserSessions: { activeSessionCount: 4 },
      totalDownloadsInUse: 1,
      currentWorkerBufferedBytes: 1024,
      maxBufferedBytesPerWorker: 4096,
      scopes: [
        {
          scope: 'Domain',
          scopeId: 'example.com',
          maxConcurrency: 8,
          inUseConcurrency: 8,
          availableConcurrency: 0,
          policyRevision: 5,
          enforcementState: 'Enforced',
          primaryWaitCondition: 'ConcurrencyCap',
          waiters: { currentWaiting: 3, totalWaitCount: 12, cumulativeWaitMs: 5400 },
        },
      ],
    })
    expect(snap.totalHttpInUse).toBe(9)
    expect(snap.totalBrowserProcessCount).toBe(2)
    expect(snap.activeBrowserSessionCount).toBe(4)
    expect(snap.totalDownloadsInUse).toBe(1)
    expect(snap.scopes).toHaveLength(1)
    expect(snap.scopes[0]?.policyRevision).toBe(5)
    expect(snap.scopes[0]?.currentWaiting).toBe(3)

    const blockers = normalizeBlockingEntries([
      {
        scope: 'Spider',
        scopeId: 'news.spider',
        enforcementState: 'Enforced',
        primaryWaitCondition: 'RateLimit',
        currentWaiting: 7,
        totalWaitCount: 20,
        cumulativeWaitMs: 9000,
      },
    ])
    expect(blockers[0]?.target).toBe('Spider: news.spider')
    expect(blockers[0]?.currentWaiting).toBe(7)
    expect(blockers[0]?.primaryWaitCondition).toBe('RateLimit')
  })

  it('maps health, coverage, status and severity to XiHan tones', () => {
    expect(healthTone('Healthy')).toBe('success')
    expect(healthTone('Degraded')).toBe('warning')
    expect(healthTone('Unhealthy')).toBe('danger')
    expect(coverageTone('complete')).toBe('success')
    expect(coverageTone('partial')).toBe('warning')
    expect(coverageTone('unavailable')).toBe('danger')
    expect(statusTone('UnloadFailed')).toBe('danger')
    expect(statusTone('DeadLetter')).toBe('danger')
    expect(statusTone('Fired')).toBe('success')
    expect(severityTone('critical')).toBe('danger')
  })

  it('parses cursor-paginated run tasks payloads safely', () => {
    const page1 = parseRunTasksPage({
      items: [
        { taskId: 't-1', state: 'Succeeded' },
        { taskId: 't-2', state: 'Running' },
      ],
      nextCursor: 'cursor-50',
      hasMore: true,
    })
    expect(page1.items).toHaveLength(2)
    expect(page1.items[0]?._rowKey).toBe('t-1')
    expect(page1.nextCursor).toBe('cursor-50')
    expect(page1.hasMore).toBe(true)

    const lastPage = parseRunTasksPage({
      items: [
        { taskId: 't-3', state: 'Dead' },
      ],
      nextCursor: null,
      hasMore: false,
    })
    expect(lastPage.nextCursor).toBeNull()
    expect(lastPage.hasMore).toBe(false)

    // hasMore 为 true 但缺少游标时不允许继续翻页
    const missingCursor = parseRunTasksPage({
      items: [
        { taskId: 't-4', state: 'Ready' },
      ],
      nextCursor: '   ',
      hasMore: true,
    })
    expect(missingCursor.nextCursor).toBeNull()
    expect(missingCursor.hasMore).toBe(false)

    const fallbackArray = parseRunTasksPage([
      { id: 't-5' },
    ])
    expect(fallbackArray.items[0]?._rowKey).toBe('t-5')
    expect(fallbackArray.hasMore).toBe(false)
  })

  it('computes mutually exclusive run control flags from run state and seal status', () => {
    const runningOpen = computeRunControlState('Running', false, true)
    expect(runningOpen.isTerminalRun).toBe(false)
    expect(runningOpen.canPauseRun).toBe(true)
    expect(runningOpen.canResumeRun).toBe(false)
    expect(runningOpen.canCancelRun).toBe(true)
    expect(runningOpen.canAppendTask).toBe(true)
    expect(runningOpen.canRerun).toBe(true)
    expect(runningOpen.canShowAdvanced).toBe(true)

    const pausedSealed = computeRunControlState('Paused', true, true)
    expect(pausedSealed.canPauseRun).toBe(false)
    expect(pausedSealed.canResumeRun).toBe(true)
    expect(pausedSealed.canCancelRun).toBe(true)
    expect(pausedSealed.canAppendTask).toBe(false)
    expect(pausedSealed.canShowAdvanced).toBe(true)

    const draining = computeRunControlState('Draining', false, true)
    expect(draining.canResumeRun).toBe(true)
    expect(draining.canPauseRun).toBe(false)

    const terminal = computeRunControlState('CompletedWithErrors', false, true)
    expect(terminal.isTerminalRun).toBe(true)
    expect(terminal.canPauseRun).toBe(false)
    expect(terminal.canResumeRun).toBe(false)
    expect(terminal.canCancelRun).toBe(false)
    expect(terminal.canAppendTask).toBe(false)
    expect(terminal.canRerun).toBe(true)
    expect(terminal.canShowAdvanced).toBe(false)

    const noRuntime = computeRunControlState('Running', false, false)
    expect(noRuntime.canPauseRun).toBe(false)
    expect(noRuntime.canCancelRun).toBe(false)
    expect(noRuntime.canAppendTask).toBe(false)
    expect(noRuntime.canRerun).toBe(false)
    expect(noRuntime.canShowAdvanced).toBe(true)
  })

  it('parses plan trigger outcomes for fired runs and skipped decisions', () => {
    expect(parsePlanTriggerOutcome({
      status: 'Fired',
      runId: 1090,
      reason: '',
    })).toEqual({
      kind: 'fired',
      status: 'Fired',
      reason: '',
      runId: '1090',
    })

    expect(parsePlanTriggerOutcome({
      status: 'SkippedPluginNotActive',
      runId: null,
      reason: 'PluginVersionNotActive',
    })).toEqual({
      kind: 'skipped',
      status: 'SkippedPluginNotActive',
      reason: 'PluginVersionNotActive',
      runId: '',
    })

    expect(parsePlanTriggerOutcome({
      status: 'OverlapActiveRun',
      runId: '',
      reason: 'ActiveRunInProgress',
    })).toEqual({
      kind: 'skipped',
      status: 'OverlapActiveRun',
      reason: 'ActiveRunInProgress',
      runId: '',
    })

    expect(parsePlanTriggerOutcome(null)).toEqual({
      kind: 'unknown',
      status: '',
      reason: '',
      runId: '',
    })
  })
})
