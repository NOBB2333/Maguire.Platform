export interface PlatformUserSummary {
  userId: string
  username: string
  displayName: string
  role: string
  tenantId: string
  permissions: string[]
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
}

export interface ManagedRunSummary {
  binding: ManagedRunBinding
  liveProgress?: RuntimeRunProgress | null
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
