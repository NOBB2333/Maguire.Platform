export interface PlatformUserSummary {
  userId: string
  username: string
  displayName: string
  role: string
  tenantId: string
  permissions: string[]
  isActive?: boolean
}

export interface IssuedTokenResult {
  accessToken: string
  tokenType: string
  expiresAtUtc: string
  user: PlatformUserSummary
}

export interface AuthorizedDataSource {
  dataSourceId: string
  tenantId: string
  name: string
  allowedDomains: string[]
  maxConcurrency: number
  maxRequestsPerSecond: number
  protocolAuthorizationNote: string
  policyRevision: number
  isActive: boolean
  updatedAtUtc: string
  secretRef?: string | null
  hasSigningSecret?: boolean
}

export interface RuntimeSpiderVersion {
  packageId: string
  version: string
  contentHash: string
  sdkVersion: string
  spiderIds: string[]
  state: string
  isDefaultActive: boolean
  revision: number
  updatedAtUtc: string
}

export interface RuntimeSpiderOperation {
  operationId: string
  inputType: string
  outputType: string
  hasTypedInput: boolean
  hasTypedOutput: boolean
  isOpenApi: boolean
  isRetryable: boolean
  description?: string | null
  inputSchema?: Record<string, unknown> | null
  fields?: SpiderOperationFieldConstraint[] | null
}

export interface SpiderOperationFieldConstraint {
  name: string
  label?: string | null
  type: 'string' | 'number' | 'integer' | 'boolean' | 'array' | 'object' | string
  required?: boolean
  defaultValue?: unknown
  enumValues?: string[]
  description?: string | null
  placeholder?: string | null
  secret?: boolean
}

export interface RuntimeSpiderOperationsResponse {
  spiderId: string
  activePackageId: string
  activeVersion: string
  contentHash: string
  operations: RuntimeSpiderOperation[]
  handlerIds: string[]
}

export interface ManagedRunBinding {
  runId: string
  tenantId: string
  solutionId: string
  spiderId: string
  spiderVersion: string
  dataSourceId?: string | null
  state: string
  isInputSealed: boolean
  createdBy: string
  createdAtUtc: string
  updatedAtUtc: string
  startedAtUtc?: string | null
  terminalAtUtc?: string | null
  sourceKind?: string | null
  planId?: string | null
  isExternal?: boolean
  readOnlyReason?: string | null
}

export interface RuntimeRunDto {
  runId: string
  tenantId: string
  solutionId: string
  spiderId: string
  packageId: string
  spiderVersion: string
  contentHash: string
  state: string
  pauseMode?: string | null
  generation: number
  commandRevision: number
  isInputSealed: boolean
  discoveredCount: number
  duplicateCount: number
  createdAtUtc: string
  updatedAtUtc: string
  startedAtUtc?: string | null
  terminalAtUtc?: string | null
  sourceKind?: string | null
  planId?: string | null
}

export interface RuntimeRunProgress {
  runId: string
  state: string
  discovered: number
  admitted: number
  duplicate: number
  ready: number
  leased: number
  running: number
  retryWait: number
  succeeded: number
  dead: number
  cancelled: number
  unexpanded: number
  transferPending: number
  isInputSealed: boolean
  completionPercentage?: number | null
  oldestWaitingMs?: number | null
  throughputPerSecond?: number | null
}

export interface RuntimeRunCatalogTaskCounts {
  succeededCount: number
  deadCount: number
  activeTaskCount: number
  totalMaterializedTaskCount: number
  countsSampledAtUtc: string
}

export interface ManagedRunSummary {
  binding?: ManagedRunBinding | null
  liveRun?: RuntimeRunDto | null
  run?: RuntimeRunDto | null
  liveProgress?: RuntimeRunProgress | null
  taskCounts?: RuntimeRunCatalogTaskCounts | null
  runtimeId?: string | null
  runId?: string | null
  isExternal?: boolean
  createdBy?: string | null
  isReadOnly?: boolean
  readOnly?: boolean
  readOnlyReason?: string | null
  sourceKind?: string | null
  planId?: string | null
  sourceAttribution?: string | null
}

export interface RuntimeTaskItem {
  taskId: string
  runId: string
  state: string
  attemptEpoch: number
  kind: string
  targetName: string
  businessKey?: string | null
  sourceId: string
  createdAtUtc: string
  updatedAtUtc: string
}

export interface RuntimeTaskAttempt {
  taskId: string
  attemptEpoch: number
  runId: string
  workerId: string
  workerIncarnation: number
  outcome?: string | null
  errorCategory?: string | null
  errorMessage?: string | null
  claimedAtUtc: string
  completedAtUtc?: string | null
}

export interface RuntimeWorkerSummary {
  workerId: string
  incarnation: number
  zone?: string | null
  state: string
  lastSeenUtc: string
  telemetrySequence: number
}

export interface RuntimePartitionSummary {
  partitionId: number
  ownerWorkerId: string
  ownerEpoch: number
  leaseExpiresAtUtc: string
  phase: string
}

export interface RuntimeMonitoringOverview {
  capabilities: Record<string, unknown>
  workers: RuntimeWorkerSummary[]
  partitions: RuntimePartitionSummary[]
  metricsPrometheusText: string
}

export interface EcommerceProductSnapshot {
  snapshotId: string
  tenantId: string
  sku: string
  title: string
  category: string
  price: number
  currency: string
  inStock: boolean
  specAssetSha256: string
  lastRunId: string
  lastEventId: string
  revision: number
  collectedAtUtc: string
  updatedAtUtc: string
}

export interface EcommercePriceHistory {
  historyId: string
  tenantId: string
  sku: string
  previousPrice?: number | null
  newPrice: number
  currency: string
  runId: string
  eventId: string
  changedAtUtc: string
}

export interface PagedResult<T> {
  items: T[]
  totalCount: number
  page: number
  pageSize: number
}

export interface AlertRule {
  ruleId: string
  tenantId: string
  name: string
  metricKind: number | string
  thresholdValue: number
  spiderId?: string | null
  isEnabled: boolean
  createdAtUtc: string
  windowSeconds?: number | null
  distinctTargetsOnly?: boolean | null
  denominatorMetric?: string | null
  targetKind?: string | null
  severity?: string | null
  updatedAtUtc?: string | null
}

export interface AlertIncident {
  incidentId: string
  ruleId: string
  tenantId: string
  runId?: string | null
  taskId?: string | null
  severity: string
  message: string
  acknowledged: boolean
  createdAtUtc: string
  status?: 'Open' | 'Acknowledged' | 'Resolved' | string | null
  occurrenceCount?: number | null
  firstSeenAtUtc?: string | null
  lastSeenAtUtc?: string | null
  acknowledgedBy?: string | null
  acknowledgedAtUtc?: string | null
  resolvedAtUtc?: string | null
  targetKind?: string | null
  targetId?: string | null
  eventKind?: string | null
  errorCategory?: string | null
  sanitizedLogExcerpt?: string | null
}

export interface OperationAuditEntry {
  auditId: string
  tenantId: string
  actorUserId: string
  actorUsername: string
  action: string
  resourceType: string
  resourceId: string
  detailJson: string
  succeeded: boolean
  occurredAtUtc: string
}

// --- Wave 1B Shared Incremental Platform Contracts ---

export type CoverageKind = 'complete' | 'partial' | 'legacy-id-only'

export type OperationReceiptState = 'accepted' | 'pending_confirmation' | 'completed'

export interface OperationReceipt<T = unknown> {
  state: OperationReceiptState
  operationId?: string | null
  message?: string | null
  data?: T
  observedAtUtc: string
  timedOut?: boolean
}

export interface CursorPage<T> {
  items: T[]
  nextCursor?: string | null
  hasMore: boolean
  coverage: CoverageKind
  asOfUtc: string
  totalCount?: number | null
}

export type TimeRangePreset = '15m' | '1h' | '6h' | '24h' | '7d' | 'custom'

export interface UtcTimeRange {
  preset: TimeRangePreset
  /** Inclusive lower bound in ISO-8601 UTC format. */
  fromUtc: string
  /** Exclusive upper bound in ISO-8601 UTC format: [fromUtc, toUtc). */
  toUtc: string
}

export interface RuntimeEnvironmentDescriptor {
  runtimeId: string
  name: string
  baseUrl?: string | null
  enabled: boolean
  isDefault?: boolean
  healthState?: string | null
}

export interface RuntimeCapabilityFlags {
  raw: Record<string, unknown>
  product: string
  storageProvider: string
  schemaVersion: number | null
  supportsRunCatalog: boolean
  supportsFailuresCatalog: boolean
  supportsPlanExecutions: boolean
  supportsResourcesSnapshot: boolean
  supportsWorkerRunActivity: boolean
  supportsRunAssets: boolean
  supportsPackageUpload: boolean
  ecommerceEnabled: boolean
  coverage: CoverageKind
  discoveredAtUtc: string | null
}

export interface RequestOptions {
  signal?: AbortSignal
  timeoutMs?: number
  runtimeId?: string
  tenantId?: string
}

export type PlatformRouteName =
  | 'overview'
  | 'spiders'
  | 'spider-detail'
  | 'packages'
  | 'runs'
  | 'run-detail'
  | 'plans'
  | 'plan-detail'
  | 'failures'
  | 'cluster'
  | 'worker-detail'
  | 'datasources'
  | 'activity'
  | 'results'
  | 'open-api'
  | 'open-api-app-detail'
  | 'alerts'
  | 'settings'
  | 'ecommerce'

export interface DrilldownPayload {
  targetRouteName: PlatformRouteName
  params?: Record<string, string>
  query?: Record<string, string>
  /** Exact inclusive UTC start when drilling from historical chart buckets. */
  fromUtc?: string
  /** Exact exclusive UTC end when drilling from historical chart buckets: [fromUtc, toUtc). */
  toUtc?: string
  /** Original observed UTC timestamp when drilling from realtime cards. */
  asOfUtc?: string
  /** Legend series visibility state snapshot to restore on browser Back. */
  legendState?: Record<string, boolean>
  sourceCard?: string
  label?: string
}

export type MetricChartType = 'line' | 'column' | 'bar' | 'networkgraph' | 'heatmap'

export type MetricChartState = 'ready' | 'loading' | 'unauthorized' | 'samplingGap' | 'empty'

export interface MetricChartDrilldownRow {
  id: string
  label: string
  seriesName?: string
  value?: string | number | null
  detail?: string
  drilldown: DrilldownPayload
}

export interface MetricPointCustom {
  drilldown?: DrilldownPayload
  detail?: string
  unit?: string
  coverage?: CoverageKind
}

export interface PlatformViewState {
  legendState?: Record<string, boolean>
  timeRange?: UtcTimeRange
  filters?: Record<string, string>
  cursor?: string | null
  scrollY?: number
  savedAtUtc: string
}

// --- Wave 3A P01–P14 Full Platform Contracts ---

// P01 Dashboard Overview & Trends
export interface DashboardSpiderCounts {
  total?: number | null
  running?: number | null
  notRunning?: number | null
  pausedOnly?: number | null
  isCompleteScope: boolean
  scopeNotice?: string | null
}

export interface DashboardRunCounts {
  active?: number | null
  startedToday?: number | null
  completedToday?: number | null
  coverage?: CoverageKind
  asOfUtc?: string | null
}

export interface DashboardFailureCounts {
  currentDeadTasks?: number | null
  historicalFailureEvents?: number | null
  windowFromUtc?: string | null
  windowToUtc?: string | null
  coverageFromUtc?: string | null
  coverage?: CoverageKind
}

export interface DashboardStageCounts {
  onlineWorkers?: number | null
  totalWorkers?: number | null
  httpInUse?: number | null
  httpRatePerSec?: number | null
  playwrightActiveSessions?: number | null
  playwrightSlotsInUse?: number | null
  playwrightSlotsCapacity?: number | null
  activeDownloads?: number | null
  coverage?: CoverageKind
  asOfUtc?: string | null
}

export interface DashboardGovernanceCounts {
  openAlerts?: number | null
  acknowledgedAlerts?: number | null
  customerApiRequests?: number | null
  customerApiErrors?: number | null
  windowFromUtc?: string | null
  windowToUtc?: string | null
}

export interface DashboardOverviewResponse {
  runtimeId: string
  tenantId?: string | null
  asOfUtc: string
  coverage: CoverageKind
  coverageNotice?: string | null
  spiders: DashboardSpiderCounts
  runs: DashboardRunCounts
  failures: DashboardFailureCounts
  stages: DashboardStageCounts
  governance: DashboardGovernanceCounts
  recentIncidents?: AlertIncident[]
  recentRuns?: ManagedRunSummary[]
}

export interface DashboardTrendBucket {
  bucketUtc: string
  throughput?: number | null
  backlog?: number | null
  failures?: number | null
  httpRatePerSec?: number | null
  browserActiveSessions?: number | null
  sampleCount?: number | null
}

export interface DashboardTrendsResponse {
  runtimeId: string
  tenantId?: string | null
  fromUtc: string
  toUtc: string
  bucketSeconds: number
  asOfUtc: string
  coverage: CoverageKind
  samplingGapNotice?: string | null
  buckets: DashboardTrendBucket[]
}

// P02 Logical Spider Catalog
export interface SpiderCatalogVersionInfo {
  packageId: string
  version: string
  state: string
  isDefaultActive: boolean
  contentHash: string
  sdkVersion?: string | null
  loadedWorkerCount?: number | null
  expectedWorkerCount?: number | null
  updatedAtUtc?: string | null
}

export interface SpiderActivityBucket {
  fromUtc: string
  toUtc: string
  runCount: number
  succeededCount?: number | null
  failedCount?: number | null
}

export interface SpiderCatalogItem {
  spiderId: string
  displayName?: string | null
  packageIds: string[]
  sourceKind?: string | null
  defaultVersion?: string | null
  versions: SpiderCatalogVersionInfo[]
  activeRunCount?: number | null
  pausedRunCount?: number | null
  participatingWorkerCount?: number | null
  participatingWorkerIds?: string[]
  lastStartedAtUtc?: string | null
  lastSucceededAtUtc?: string | null
  nextPlanAtUtc?: string | null
  nextPlanId?: string | null
  hasPendingMapping?: boolean
  activityBuckets?: SpiderActivityBucket[]
  coverage?: CoverageKind
}

export interface SpiderCatalogResponse {
  items: SpiderCatalogItem[]
  coverage: CoverageKind
  asOfUtc: string
  notice?: string | null
}

// P03 Package Upload & Per-Worker Loaded Status
export interface PackagePreviewResult {
  packageId: string
  version: string
  contentHash: string
  sdkVersion?: string | null
  spiderIds: string[]
  fileName?: string | null
  sizeBytes?: number | null
  alreadyInstalled?: boolean
  warnings?: string[]
}

export interface WorkerPackageLoadStatus {
  workerId: string
  incarnation?: number | null
  packageId: string
  version: string
  contentHash?: string | null
  loadState: 'Loaded' | 'Loading' | 'LoadFailed' | 'Draining' | 'UnloadFailed' | 'Unknown' | string
  sanitizedError?: string | null
  referencingRunIds?: string[]
  observedAtUtc?: string | null
}

export interface PackageRegistryItem extends RuntimeSpiderVersion {
  sourcePath?: string | null
  uploadedBy?: string | null
  workerStatuses?: WorkerPackageLoadStatus[]
  referencingRunIds?: string[]
  loadedCount?: number | null
  expectedWorkerCount?: number | null
  failedWorkerCount?: number | null
}

export interface PackageUploadResult {
  packageId: string
  version: string
  contentHash: string
  spiderIds: string[]
  state: string
  isDefaultActive: boolean
  installedAtUtc?: string | null
  message?: string | null
}

// P04 Runs
export interface RunFilterParams {
  tenantId?: string
  spiderId?: string
  spiderVersion?: string
  state?: string
  sourceKind?: string
  planId?: string
  timeField?: string
  fromUtc?: string
  toUtc?: string
  cursor?: string
  limit?: number
}

export interface RunDetailResponse {
  runtimeId?: string | null
  binding?: ManagedRunBinding | null
  liveRun?: RuntimeRunDto | null
  run?: RuntimeRunDto | null
  liveProgress?: RuntimeRunProgress | null
  progress?: RuntimeRunProgress | null
  isExternal?: boolean
  createdBy?: string | null
  isReadOnly?: boolean
  readOnly?: boolean
  readOnlyReason?: string | null
  sourceKind?: string | null
  planId?: string | null
  scrubbedInputPreview?: Record<string, unknown> | null
  asOfUtc?: string | null
  coverage?: CoverageKind
}

export interface LaunchRunTaskPayload {
  kind: string
  targetName: string
  sourceId?: string
  businessKey?: string
  input: Record<string, unknown>
  priority?: number
  maxAttempts?: number
  dedupEnabled?: boolean
}

export interface LaunchRunPayload {
  spiderId: string
  spiderVersion?: string
  solutionId?: string
  dataSourceId?: string
  sealInput: boolean
  idempotencyKey?: string
  tasks: LaunchRunTaskPayload[]
}

// P05 Plans
export interface PlanSummary {
  planId: string
  tenantId: string
  spiderId: string
  spiderVersion?: string | null
  dataSourceId?: string | null
  targetOperation?: string | null
  scheduleKind?: 'Cron' | 'Interval' | 'OneShot' | string
  cronExpression?: string | null
  intervalMs?: number | null
  oneShotAtUtc?: string | null
  timeZoneId: string
  enabled: boolean
  misfirePolicy?: string | null
  overlapPolicy?: string | null
  nextRunAtUtc?: string | null
  lastTriggeredAtUtc?: string | null
  lastRunId?: string | null
  input?: Record<string, unknown> | null
  createdBy?: string | null
  updatedAtUtc?: string | null
}

export interface PlanExecutionDecision {
  executionId: string
  planId: string
  scheduledFireUtc: string
  decidedAtUtc?: string | null
  decision: 'Fired' | 'Skipped' | 'Coalesced' | 'Replaced' | 'Queued' | 'Failed' | 'ManualTriggered' | string
  reason?: string | null
  runId?: string | null
  fireId?: string | null
  sourceKind?: string | null
}

export interface PlanFilterParams {
  tenantId?: string
  spiderId?: string
  enabled?: boolean
  cursor?: string
  limit?: number
}

// P06 Failures & Batch Replay
export type FailureMode = 'current' | 'history'

export interface FailureItem {
  taskId: string
  runId: string
  runState?: string | null
  spiderId?: string | null
  spiderVersion?: string | null
  targetName?: string | null
  businessKey?: string | null
  state: string
  eventKind?: string | null
  attemptEpoch?: number | null
  workerId?: string | null
  workerIncarnation?: number | null
  errorCategory?: string | null
  errorMessage?: string | null
  occurredAtUtc?: string | null
  replayedLater?: boolean
  currentTaskState?: string | null
}

export interface FailureSummary {
  totalMatching: number
  currentDeadCount?: number | null
  historyEventCount?: number | null
  byErrorCategory?: Record<string, number>
  coverageFromUtc?: string | null
}

export interface FailuresResponse {
  items: FailureItem[]
  nextCursor?: string | null
  hasMore: boolean
  coverage: CoverageKind
  asOfUtc: string
  coverageFromUtc?: string | null
  summary?: FailureSummary | null
  totalCount?: number | null
}

export interface BatchReplayRequest {
  taskIds: string[]
  reason: string
  previewOnly: boolean
}

export interface BatchReplayItemResult {
  taskId: string
  runId?: string | null
  runState?: string | null
  taskState?: string | null
  outcome: 'Eligible' | 'Succeeded' | 'Skipped' | 'Conflict' | 'Failed' | 'BlockedCancelledRun' | string
  reason?: string | null
  requiresResume?: boolean
  newEpoch?: number | null
}

export interface BatchReplayResult {
  previewOnly: boolean
  requestedCount: number
  succeededCount: number
  skippedCount: number
  conflictCount: number
  failedCount: number
  blockedCancelledRunCount?: number
  items: BatchReplayItemResult[]
  observedAtUtc: string
}

// P07 Cluster & Topology
export interface WorkerProcessMetrics {
  cpuPercent?: number | null
  processCpuPercent?: number | null
  workingSetBytes?: number | null
  stagingVolumeFreeBytes?: number | null
  stagingVolumeTotalBytes?: number | null
  gcGen0Delta?: number | null
  gcGen2Delta?: number | null
  sampledAtUtc?: string | null
  isStale?: boolean
}

export interface WorkerLocalVolumeSample {
  sampledAtUtc?: string | null
  volumeRoot?: string | null
  availableFreeBytes?: number | null
  totalSizeBytes?: number | null
  isStale?: boolean
  sanitizedError?: string | null
}

export interface WorkerHostMetrics {
  cpuPercent?: number | null
  cpuLoadPercent?: number | null
  memoryUsedBytes?: number | null
  memoryTotalBytes?: number | null
  totalPhysicalMemoryBytes?: number | null
  availablePhysicalMemoryBytes?: number | null
  machineId?: string | null
  sampledAtUtc?: string | null
  isStale?: boolean
  sanitizedError?: string | null
}

export interface WorkerLoadedPackage {
  packageId: string
  version: string
  contentHash?: string | null
  spiderIds?: string[]
  state: string
  sanitizedError?: string | null
  errorMessage?: string | null
  confirmedAtUtc?: string | null
}

export interface EnrichedWorkerSummary extends RuntimeWorkerSummary {
  heartbeatValid?: boolean | null
  activeRunCount?: number | null
  leasedPendingCount?: number | null
  executingCount?: number | null
  httpInUse?: number | null
  browserActiveSessions?: number | null
  activeDownloads?: number | null
  machineId?: string | null
  processMetrics?: WorkerProcessMetrics | null
  hostMetrics?: WorkerHostMetrics | null
  loadedPackages?: WorkerLoadedPackage[]
  telemetryUpdatedAtUtc?: string | null
  isTelemetryStale?: boolean
}

export interface ClusterTopologyNode {
  id: string
  kind: 'spider' | 'run' | 'worker' | 'package' | string
  label: string
  state?: string | null
  spiderId?: string | null
  runId?: string | null
  workerId?: string | null
  packageId?: string | null
  version?: string | null
}

export interface ClusterTopologyEdge {
  from: string
  to: string
  label?: string | null
  weight?: number | null
}

export interface ClusterTopologyResponse {
  workers: EnrichedWorkerSummary[]
  partitions: RuntimePartitionSummary[]
  workerActivities?: WorkerActivityResponse[]
  nodes: ClusterTopologyNode[]
  edges: ClusterTopologyEdge[]
  coverage: CoverageKind
  asOfUtc: string
  hasReliableMachineIds?: boolean
  notice?: string | null
}

export interface WorkerActivityEntry {
  runId: string
  tenantId?: string | null
  spiderId: string
  spiderVersion?: string | null
  stage?: string | null
  leasedPending?: number | null
  leasedPendingCount?: number | null
  executing?: number | null
  executingCount?: number | null
  activeBrowserSessions?: number | null
  activeDownloads?: number | null
  lastActivityAtUtc?: string | null
}

export interface WorkerActivityResponse {
  workerId: string
  incarnation?: number | null
  state: string
  isStale?: boolean
  lastSeenUtc?: string | null
  telemetryUpdatedAtUtc?: string | null
  asOfUtc?: string | null
  coverage: CoverageKind
  totalLeasedPending?: number | null
  totalExecuting?: number | null
  activeBrowserSessions?: number | null
  activeDownloads?: number | null
  processSample?: WorkerProcessMetrics | null
  volumeSample?: WorkerLocalVolumeSample | null
  hardwareSample?: WorkerHostMetrics | null
  processMetrics?: WorkerProcessMetrics | null
  hostMetrics?: WorkerHostMetrics | null
  plugins?: WorkerLoadedPackage[]
  loadedPackages?: WorkerLoadedPackage[]
  activities: WorkerActivityEntry[]
}

export interface RunWorkerParticipation {
  workerId: string
  incarnation?: number | null
  state: string
  leasedPendingCount: number
  executingCount: number
  activeBrowserSessions?: number | null
  activeDownloads?: number | null
  lastSeenUtc?: string | null
}

export interface RunWorkersResponse {
  runId: string
  asOfUtc: string
  coverage: CoverageKind
  workers: RunWorkerParticipation[]
}

export interface WorkerDrainPreview {
  workerId: string
  incarnation?: number | null
  activePartitionIds: number[]
  activeRunIds: string[]
  inFlightTaskCount: number
  leasedPendingCount?: number | null
  warning?: string | null
  canDrain: boolean
}

// P08 & P09 Resources Snapshot & Quota Governance
export type ResourcePolicyScope = 'Global' | 'Tenant' | 'Source' | 'Spider' | string

export interface ResourceQuotaContributor {
  kind: 'Spider' | 'Run' | 'Worker' | string
  id: string
  label?: string | null
  inUse: number
  granted?: number | null
}

export interface ResourceQuotaSnapshot {
  scope: ResourcePolicyScope
  scopeId: string
  policyRevision: number
  maxConcurrency: number
  targetConcurrency?: number | null
  currentGranted: number
  inUse: number
  available: number
  frozen: number
  waitingCount?: number | null
  maxRequestsPerSecond?: number | null
  enforcementState: string
  isConverging?: boolean
  contributorsAvailable?: boolean
  contributorsMissingReason?: string | null
  contributors?: ResourceQuotaContributor[]
}

export interface StageHttpMetrics {
  inUse?: number | null
  capacity?: number | null
  actualRps?: number | null
  rpsLimit?: number | null
  waitingCount?: number | null
  failedCount?: number | null
  sampledAtUtc?: string | null
  rateAvailable?: boolean
  note?: string | null
}

export interface StageBrowserMetrics {
  activeSessions?: number | null
  slotsInUse?: number | null
  slotsCapacity?: number | null
  waitingCount?: number | null
  failedCount?: number | null
  sampledAtUtc?: string | null
  note?: string | null
}

export interface StageDownloadMetrics {
  activeDownloads?: number | null
  capacity?: number | null
  bytesPerSec?: number | null
  waitingCount?: number | null
  failedCount?: number | null
  sampledAtUtc?: string | null
  note?: string | null
}

export interface StageWorkerBreakdown {
  workerId: string
  incarnation?: number | null
  spiderId?: string | null
  runId?: string | null
  stage: 'http' | 'browser' | 'download' | string
  activeSessions?: number | null
  slotsInUse?: number | null
  activeCount?: number | null
  waitingCount?: number | null
}

export interface StageTrendPoint {
  bucketUtc: string
  httpActualRps?: number | null
  httpInUse?: number | null
  browserActiveSessions?: number | null
  browserSlotsInUse?: number | null
  activeDownloads?: number | null
}

export interface ResourcesSnapshotResponse {
  asOfUtc: string
  coverage: CoverageKind
  onlineWorkerCount?: number | null
  expectedWorkerCount?: number | null
  policies: ResourceQuotaSnapshot[]
  http: StageHttpMetrics
  browser: StageBrowserMetrics
  download: StageDownloadMetrics
  breakdowns?: StageWorkerBreakdown[]
  trends?: StageTrendPoint[]
  notice?: string | null
}

export interface PatchResourcePolicyRequest {
  expectedRevision: number
  maxConcurrency: number
  maxRequestsPerSecond?: number | null
  reason?: string
}

// P10 Generic Run Results & Assets (F05)
export interface RunResultItem {
  resultId: string
  taskId: string
  runId: string
  schemaId: string
  businessKey?: string | null
  payload: Record<string, unknown>
  committedAtUtc: string
  sourceAttribution?: string | null
  deliveryStatus?: string | null
}

export interface RunResultsResponse {
  runId: string
  items: RunResultItem[]
  nextCursor?: string | null
  hasMore: boolean
  eventCount?: number | null
  committedRecordCount?: number | null
  businessIngestStatus?: string | null
  asOfUtc: string
  coverage: CoverageKind
}

export interface RunAssetReference {
  referenceId: string
  runId: string
  taskId?: string | null
  contentHash?: string | null
  contentType?: string | null
  fileName?: string | null
  sizeBytes?: number | null
  createdAtUtc: string
  schemaId?: string | null
  deliveryStatus?: string | null
}

export interface RunAssetsResponse {
  runId: string
  items: RunAssetReference[]
  nextCursor?: string | null
  hasMore: boolean
  referenceCount?: number | null
  deduplicatedObjectCount?: number | null
  asOfUtc: string
  coverage: CoverageKind
}

// P11 Customer & Open Data API
export interface OpenApiEndpointDescriptor {
  endpointId: string
  version: string
  httpMethod: string
  routeTemplate: string
  summary: string
  mode: 'StoredQuery' | 'RealtimeInvoke' | 'AsyncRun' | string
  linkedSpiderIds?: string[]
  requiresIdempotencyKey?: boolean
  defaultDailyQuota?: number | null
  defaultMonthlyQuota?: number | null
}

export interface ApiClientRecord {
  clientId: string
  name: string
  contactEmail?: string | null
  tenantId?: string | null
  isActive: boolean
  notes?: string | null
  createdAtUtc: string
}

export interface ApiApplicationRecord {
  appId: string
  clientId: string
  name: string
  description?: string | null
  tenantId: string
  isActive: boolean
  activeKeyCount?: number | null
  grantCount?: number | null
  createdAtUtc: string
}

export interface ApiKeyRecord {
  keyId: string
  appId: string
  label: string
  keyPrefix: string
  status: 'Active' | 'Revoked' | string
  createdAtUtc: string
  expiresAtUtc?: string | null
  revokedAtUtc?: string | null
  lastUsedAtUtc?: string | null
}

export interface CreatedApiKeyResult {
  key: ApiKeyRecord
  plainSecretOnce: string
  warning?: string | null
}

export interface ApiGrantRecord {
  endpointId: string
  version: string
  enabled: boolean
  rateLimitPerMinute?: number | null
  dailyQuota?: number | null
  monthlyQuota?: number | null
  allowedTenants?: string[]
  timeZoneId?: string | null
  billOnFailure?: boolean
}

export interface ApiCallLogEntry {
  requestId: string
  clientId?: string | null
  appId: string
  keyId?: string | null
  endpointId: string
  endpointVersion?: string | null
  httpStatus: number
  businessStatus?: string | null
  durationMs: number
  occurredAtUtc: string
  runId?: string | null
  invocationId?: string | null
  isAcceptedAsync?: boolean
  completedAtUtc?: string | null
}

export interface ApiCallSummaryBucket {
  bucketUtc: string
  totalCalls: number
  status2xx: number
  status202: number
  status4xx: number
  status429: number
  status5xx: number
  avgLatencyMs?: number | null
  p95LatencyMs?: number | null
}

export interface ApiCallSummaryResponse {
  fromUtc: string
  toUtc: string
  totalCalls: number
  accepted202Count: number
  completedCount: number
  error4xxCount: number
  rateLimited429Count: number
  error5xxCount: number
  buckets: ApiCallSummaryBucket[]
  asOfUtc: string
}

// P13 Settings
export interface RuntimeSettingsRecord {
  runtimeId: string
  name: string
  baseUrl: string
  authKind?: string | null
  hasCredential?: boolean
  credentialRef?: string | null
  isEnabled: boolean
  enabled?: boolean
  isDefault: boolean
  lastHealthState?: string | null
  healthState?: string | null
  lastTestedAtUtc?: string | null
  schemaVersion?: number | null
  capabilitiesSummary?: string | null
  updatedAtUtc?: string | null
}

export interface RuntimeConnectionTestResult {
  runtimeId: string
  healthy: boolean
  healthState?: string | null
  schemaVersion?: number | null
  callerScope?: string | null
  capabilities?: Record<string, unknown> | null
  capabilityFlags?: Record<string, boolean>
  latencyMs?: number | null
  message?: string | null
  error?: string | null
  testedAtUtc: string
}

export interface PlatformRoleRecord {
  roleName: string
  description: string
  permissions: string[]
  updatedAtUtc?: string | null
}

export interface MonitoringSettingFlagDto {
  key: string
  name?: string
  value: string
  source: string
  readOnly: boolean
  description?: string | null
}

export interface MonitoringSettingsDto {
  runtimeId?: string
  metricSamplingEnabled?: boolean
  samplingIntervalSeconds: number
  metricRetentionDays: number
  shortCacheTtlSeconds: number
  platformSamplingIntervalSeconds?: number
  platformRetentionDays?: number
  platformCacheTtlSeconds?: number
  hostHardwareSamplingEnabled?: boolean | null
  hostProcessSamplingIntervalSeconds?: number | null
  hostReadOnlyFlags?: MonitoringSettingFlagDto[]
  effectiveSources?: Record<string, string>
  updatedAtUtc?: string | null
}

export interface UpdateUserRequest {
  displayName?: string
  role?: string
  tenantId?: string
  isActive?: boolean
  newPassword?: string
}
