// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using XiHan.BasicApp.Contracts.Paging;
using XiHan.BasicApp.Maguire.Operations.MgAlerts;
using XiHan.BasicApp.Maguire.Operations.MgCalls;
using XiHan.BasicApp.Maguire.Operations.MgClients;
using XiHan.BasicApp.Maguire.Operations.MgCluster;
using XiHan.BasicApp.Maguire.Operations.MgDashboard;
using XiHan.BasicApp.Maguire.Operations.MgDatasources;
using XiHan.BasicApp.Maguire.Operations.MgDeliveries;
using XiHan.BasicApp.Maguire.Operations.MgFailures;
using XiHan.BasicApp.Maguire.Operations.MgPackages;
using XiHan.BasicApp.Maguire.Operations.MgPlans;
using XiHan.BasicApp.Maguire.Operations.MgResources;
using XiHan.BasicApp.Maguire.Operations.MgResults;
using XiHan.BasicApp.Maguire.Operations.MgRuns;
using XiHan.BasicApp.Maguire.Operations.MgRuntimes;
using XiHan.BasicApp.Maguire.Operations.MgServices;
using XiHan.BasicApp.Maguire.Operations.MgSpiders;
using XiHan.BasicApp.Maguire.Operations.MgTraces;

namespace XiHan.BasicApp.Maguire;

/// <summary>
/// Maguire 模块的 JSON 源生成上下文
/// </summary>
/// <remarks>
/// 覆盖本包全部 17 个资源的请求与响应契约类型；枚举按字符串序列化
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(PageRequest))]
[JsonSerializable(typeof(JsonElement))]
// mg-runtimes
[JsonSerializable(typeof(PageResult<MgRuntimeResponse>))]
[JsonSerializable(typeof(MgRuntimeResponse))]
[JsonSerializable(typeof(CreateMgRuntimeRequest))]
[JsonSerializable(typeof(UpdateMgRuntimeRequest))]
[JsonSerializable(typeof(MgRuntimeIdRequest))]
[JsonSerializable(typeof(MgRuntimeDeleteResponse))]
[JsonSerializable(typeof(MgRuntimeTestResponse))]
// mg-dashboard
[JsonSerializable(typeof(MgDashboardQueryRequest))]
[JsonSerializable(typeof(MgDashboardOverviewResponse))]
[JsonSerializable(typeof(MgDashboardTrendsRequest))]
[JsonSerializable(typeof(MgDashboardTrendsResponse))]
[JsonSerializable(typeof(MgDashboardOutputStatsRequest))]
[JsonSerializable(typeof(MgDashboardOutputStatsResponse))]
[JsonSerializable(typeof(MgDashboardCoverageResponse))]
// mg-spiders
[JsonSerializable(typeof(MgSpidersListRequest))]
[JsonSerializable(typeof(MgSpidersListResponse))]
[JsonSerializable(typeof(MgSpiderOperationsRequest))]
[JsonSerializable(typeof(MgSpiderOperationsResponse))]
// mg-packages
[JsonSerializable(typeof(PageResult<MgSpiderPackageResponse>))]
[JsonSerializable(typeof(MgSpiderPackageResponse))]
[JsonSerializable(typeof(MgPackageMatrixRequest))]
[JsonSerializable(typeof(MgPackageMatrixResponse))]
[JsonSerializable(typeof(RegisterMgPackageRequest))]
[JsonSerializable(typeof(UploadMgPackageRequest))]
[JsonSerializable(typeof(MgPackageLifecycleRequest))]
[JsonSerializable(typeof(MgPackageActionResponse))]
[JsonSerializable(typeof(MgPackageDocsRequest))]
[JsonSerializable(typeof(MgPackageDocFileItem))]
[JsonSerializable(typeof(MgPackageDocsResponse))]
[JsonSerializable(typeof(MgPackageDocFileRequest))]
[JsonSerializable(typeof(MgPackageDocFileResponse))]
// mg-runs
[JsonSerializable(typeof(MgRunsListRequest))]
[JsonSerializable(typeof(MgRunsListResponse))]
[JsonSerializable(typeof(MgRunIdRequest))]
[JsonSerializable(typeof(MgRunDetailResponse))]
[JsonSerializable(typeof(CreateMgRunRequest))]
[JsonSerializable(typeof(AppendMgRunTasksRequest))]
[JsonSerializable(typeof(MgRunControlRequest))]
[JsonSerializable(typeof(MgRunMutationResponse))]
[JsonSerializable(typeof(MgRunTasksRequest))]
[JsonSerializable(typeof(MgRunTasksResponse))]
[JsonSerializable(typeof(MgRunWaitAgeResponse))]
[JsonSerializable(typeof(UpdateMgRunRoutingRequest))]
// mg-plans
[JsonSerializable(typeof(MgPlansListRequest))]
[JsonSerializable(typeof(MgPlansListResponse))]
[JsonSerializable(typeof(CreateMgPlanRequest))]
[JsonSerializable(typeof(UpdateMgPlanRequest))]
[JsonSerializable(typeof(MgPlanIdRequest))]
[JsonSerializable(typeof(MgPlanExecutionsRequest))]
[JsonSerializable(typeof(MgPlanMutationResponse))]
[JsonSerializable(typeof(MgPlanExecutionsResponse))]
// mg-failures
[JsonSerializable(typeof(MgFailuresListRequest))]
[JsonSerializable(typeof(MgFailuresListResponse))]
[JsonSerializable(typeof(MgTaskAttemptsRequest))]
[JsonSerializable(typeof(MgTaskAttemptsResponse))]
[JsonSerializable(typeof(PreviewMgReplayRequest))]
[JsonSerializable(typeof(PreviewMgReplayResponse))]
[JsonSerializable(typeof(ExecuteMgReplayRequest))]
[JsonSerializable(typeof(ExecuteMgReplayResponse))]
// mg-cluster
[JsonSerializable(typeof(MgClusterWorkersRequest))]
[JsonSerializable(typeof(MgClusterWorkersResponse))]
[JsonSerializable(typeof(MgClusterQueryRequest))]
[JsonSerializable(typeof(MgClusterPartitionsResponse))]
[JsonSerializable(typeof(MgClusterTopologyResponse))]
[JsonSerializable(typeof(MgWorkerDrainRequest))]
[JsonSerializable(typeof(MgWorkerDrainPreviewResponse))]
[JsonSerializable(typeof(MgWorkerDrainResponse))]
[JsonSerializable(typeof(MgClusterRebalanceRequest))]
[JsonSerializable(typeof(MgClusterRebalanceResponse))]
// mg-resources
[JsonSerializable(typeof(MgResourcesSnapshotRequest))]
[JsonSerializable(typeof(MgResourcesSnapshotResponse))]
[JsonSerializable(typeof(MgResourcesBlockingResponse))]
[JsonSerializable(typeof(PatchMgResourcePolicyRequest))]
[JsonSerializable(typeof(PatchMgResourcePolicyResponse))]
// mg-datasources
[JsonSerializable(typeof(PageResult<MgDataSourceResponse>))]
[JsonSerializable(typeof(MgDataSourceResponse))]
[JsonSerializable(typeof(CreateMgDataSourceRequest))]
[JsonSerializable(typeof(UpdateMgDataSourceRequest))]
[JsonSerializable(typeof(MgDataSourceIdRequest))]
[JsonSerializable(typeof(MgDataSourceDeleteResponse))]
// mg-results
[JsonSerializable(typeof(MgResultsListRequest))]
[JsonSerializable(typeof(MgResultsListResponse))]
[JsonSerializable(typeof(MgRunAssetsRequest))]
[JsonSerializable(typeof(MgRunAssetsResponse))]
[JsonSerializable(typeof(MgDatasetsListRequest))]
[JsonSerializable(typeof(MgDatasetDatabaseInfoDto))]
[JsonSerializable(typeof(MgDatasetColumnMeta))]
[JsonSerializable(typeof(MgDatasetSummaryDto))]
[JsonSerializable(typeof(MgDatasetsListResponse))]
[JsonSerializable(typeof(MgDatasetRecordsRequest))]
[JsonSerializable(typeof(MgDatasetRecordItem))]
[JsonSerializable(typeof(MgDatasetRecordsResponse))]
[JsonSerializable(typeof(MgDatasetExportRequest))]
[JsonSerializable(typeof(MgDatasetExportResponse))]
[JsonSerializable(typeof(MgDatasetDictionaryRequest))]
[JsonSerializable(typeof(MgDatasetDictionaryResponse))]
// mg-traces
[JsonSerializable(typeof(MgTracesByRunRequest))]
[JsonSerializable(typeof(MgTracesByTaskRequest))]
[JsonSerializable(typeof(MgTraceGetRequest))]
[JsonSerializable(typeof(MgHttpExchangeSummaryDto))]
[JsonSerializable(typeof(MgHttpExchangeListResponse))]
[JsonSerializable(typeof(MgHttpExchangeDetailResponse))]
// mg-deliveries
[JsonSerializable(typeof(MgSubscriptionsListRequest))]
[JsonSerializable(typeof(MgSubscriptionsListResponse))]
[JsonSerializable(typeof(CreateMgSubscriptionRequest))]
[JsonSerializable(typeof(DeleteMgSubscriptionRequest))]
[JsonSerializable(typeof(MgOutboxListRequest))]
[JsonSerializable(typeof(MgOutboxListResponse))]
[JsonSerializable(typeof(ReplayMgOutboxRequest))]
[JsonSerializable(typeof(MgDeliveryMutationResponse))]
// mg-services
[JsonSerializable(typeof(PageResult<MgServiceBindingResponse>))]
[JsonSerializable(typeof(MgServiceBindingResponse))]
[JsonSerializable(typeof(CreateMgServiceBindingRequest))]
[JsonSerializable(typeof(UpdateMgServiceBindingRequest))]
[JsonSerializable(typeof(MgServiceBindingIdRequest))]
[JsonSerializable(typeof(MgServiceBindingDeleteResponse))]
[JsonSerializable(typeof(SandboxTryMgServiceRequest))]
[JsonSerializable(typeof(SandboxTryMgServiceResponse))]
// mg-clients
[JsonSerializable(typeof(PageResult<MgApiClientResponse>))]
[JsonSerializable(typeof(MgApiClientResponse))]
[JsonSerializable(typeof(CreateMgApiClientRequest))]
[JsonSerializable(typeof(UpdateMgApiClientRequest))]
[JsonSerializable(typeof(MgApiAppsListRequest))]
[JsonSerializable(typeof(MgApiAppsListResponse))]
[JsonSerializable(typeof(MgApiAppResponse))]
[JsonSerializable(typeof(CreateMgApiAppRequest))]
[JsonSerializable(typeof(UpdateMgApiAppRequest))]
[JsonSerializable(typeof(MgApiKeysListRequest))]
[JsonSerializable(typeof(MgApiKeysListResponse))]
[JsonSerializable(typeof(MgApiKeyResponse))]
[JsonSerializable(typeof(CreateMgApiKeyRequest))]
[JsonSerializable(typeof(RotateMgApiKeyRequest))]
[JsonSerializable(typeof(MgApiKeyIdRequest))]
[JsonSerializable(typeof(MgApiKeyIssuedResponse))]
[JsonSerializable(typeof(MgApiGrantsListRequest))]
[JsonSerializable(typeof(MgApiGrantsListResponse))]
[JsonSerializable(typeof(MgApiGrantResponse))]
[JsonSerializable(typeof(UpsertMgApiGrantRequest))]
// mg-calls
[JsonSerializable(typeof(PageResult<MgApiCallLogResponse>))]
[JsonSerializable(typeof(MgApiCallLogResponse))]
[JsonSerializable(typeof(MgCallsSummaryRequest))]
[JsonSerializable(typeof(MgCallsSummaryResponse))]
[JsonSerializable(typeof(MgCallTimelineRequest))]
[JsonSerializable(typeof(MgCallTimelineResponse))]
[JsonSerializable(typeof(MgQuotaReconciliationRequest))]
[JsonSerializable(typeof(MgQuotaReconciliationResponse))]
// mg-alerts
[JsonSerializable(typeof(PageResult<MgAlertRuleResponse>))]
[JsonSerializable(typeof(MgAlertRuleResponse))]
[JsonSerializable(typeof(CreateMgAlertRuleRequest))]
[JsonSerializable(typeof(UpdateMgAlertRuleRequest))]
[JsonSerializable(typeof(MgAlertRuleIdRequest))]
[JsonSerializable(typeof(MgAlertRuleDeleteResponse))]
[JsonSerializable(typeof(PageResult<MgAlertIncidentResponse>))]
[JsonSerializable(typeof(MgAlertIncidentResponse))]
[JsonSerializable(typeof(MgAlertIncidentActionRequest))]
[JsonSerializable(typeof(PageResult<MgNotificationChannelResponse>))]
[JsonSerializable(typeof(MgNotificationChannelResponse))]
[JsonSerializable(typeof(CreateMgNotificationChannelRequest))]
[JsonSerializable(typeof(UpdateMgNotificationChannelRequest))]
[JsonSerializable(typeof(MgNotificationChannelIdRequest))]
[JsonSerializable(typeof(MgNotificationChannelDeleteResponse))]
[JsonSerializable(typeof(TestMgNotificationChannelRequest))]
[JsonSerializable(typeof(MgNotificationChannelTestResponse))]
public sealed partial class MaguireJsonContext : JsonSerializerContext;
