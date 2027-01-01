---
name: maguire-ops-and-deploy
description: 协助用户部署分布式 Maguire 集群、通过 API/控制台执行或监控爬虫任务、调整 02-quota 多层配额、排查失败与抓包、查询 datasets 物理表或配置告警/定时通知通道（飞书、钉钉、企微、PushPlus、邮件、站内）时使用。
---

# Maguire 分布式部署与平台运维 SOP

覆盖从零部署分布式采集集群到日常 AI 自动化运维、告警通知与空闲调优的完整操作规范。按需配合：
- 运行时参数与 REST/gRPC 契约：`Maguire.Framework/DOC-Maguire/04-HOST-API-AND-OPS.md`
- 平台 11 页操作手册：`Maguire.Platform/doc-Maguire/02-OPERATION-MANUAL.md`
- AI Agent API 调用手册：`Maguire.Platform/doc-Maguire/05-AI-AGENT-PLAYBOOK.md`

## 1. 分布式部署黄金法则

严格遵循三层分离，避免把重型平台依赖铺到每台采集机：

| 节点角色 | 部署内容 | 关键约束与连接 |
| --- | --- | --- |
| **远端采集服务器** | **仅部署 `Maguire.Host --role Worker`** | **零 Platform 依赖**；配置 `--worker-id` + `--zone <区域>` + `--coordinator-grpc` + `--coordinator-token` 连入主节点，启动后通过 gRPC `ListPartitions` **自动发现集群分片数**并由有界 HRW 自动分摊分片（无需手填 `--partitions`） |
| **控制主节点** | `Maguire.Host --role Coordinator`（或单机合并 `--role All`）+ **PostgreSQL 16** | PG 模式必填 `MAGUIRE_SECRET_MASTER_KEY`（32 字节 Base64）与 `MAGUIRE_API_KEYS`（fail-closed）；默认监听 HTTP `5080` / gRPC `5081` |
| **平台管控中心** | **`Maguire.Platform` 前后端（全网仅需 1 套）** | 集中联邦纳管多套运行域集群（`mg-runtimes`）；本地默认后端 `9780`/`9781`、前端 `9180` |

**核心启动参数与环境变量速查**：
- `MAGUIRE_API_KEYS`（`--api-keys`）：`token=tenant[:admin][:scope1,scope2];...`，未配置时所有 `/v1/*` 与 `/metrics` 返回 `401`。
- `MAGUIRE_SECRET_MASTER_KEY`（`--secret-master-key`）：`openssl rand -base64 32` 生成；PG 模式默认 `RequirePersistentMasterKey=true`，缺省启动即失败（仅临时开发可传 `--allow-ephemeral-secret-key`）。
- `MAGUIRE_ALLOWED_ARTIFACT_ROOTS`（`--allowed-artifact-root`）：限制 `POST /v1/spiders` 本地安装根目录白名单。
- `--allow-loopback 127.0.0.1:18089`：仅开发联调放行本地回环中继，生产禁用 Fake-IP TUN。
- `--http-trace-level`（`Full` / `MetadataOnly` / `ErrorsOnly` / `Off`）、`--http-trace-max-body-bytes`（默认 2 MiB）、`--http-trace-retention-days`（默认 180 天）。
- 可选分布式适配器：`--redis`（全局配额权威）、`--object-store s3`（CAS 资产）、`--rabbitmq-*` / `--kafka-*`（Outbox 投递）。
- **OpenAPI 网关 Redis + PG 双轨限流（Platform 侧）**：`MaguireOpenGatewayEndpoints` 在宿主启用 `XiHan:Caching:Redis:Configuration`（或 `cache` 绑定）时自动注册 `RedisMaguireRpmLimiter`（`IMaguireRpmLimiter`，Lua 严格 UTC 固定分钟桶）；未启用 Redis 时自动回落 PostgreSQL `mg_quota_usage`（`period_kind = "rpm"`）原子条件更新，两者语义完全一致；日/月计费配额与调用明细始终落库为权威账本。
- **Spider 中文名 & 台账同步**：`[Spider("id", DisplayName = "中文名")]` 与 `spider.json` `spiders[].displayName` 经 `/v1/spiders` `spiderDisplayNames` 透传至平台全视图（`useSpiderDisplayNames`）。`ListMgPackages` 仅读本地台账（不再读时同步远端），远端同步由后台 `MaguireMetricSamplerJob` 统一负责。
- **本机轻量容器（Kiri）**：无需 Docker Desktop，macOS 可用 `/Users/wong/.kiri/bin/kiri daemon`（~15MB 内存、空闲休眠）+ `DOCKER_CONFIG=/tmp/kiri-nocreds /Users/wong/.kiri/bin/docker` 拉起测试 PostgreSQL / Redis。
- **Fake-IP 代理排错**：遇到 `RFC 6890 special-purpose IPv4 address '198.18.x.x' is blocked`，系本机 Clash/Mihomo/Surge TUN Fake-IP 模式将公网域名解析至 `198.18.0.0/15`；将域名加入 `fake-ip-filter` 直连白名单或改用显式 HTTP 代理端口，严禁全局关闭 `EndpointSecurityPolicy`。
- **Playwright 浏览器基线**：已显式开启 `ChromiumSandbox = true`；只需维护 Chromium（无需 Firefox/WebKit），生产环境固定安装与 `Microsoft.Playwright` 匹配的 revision（当前 `1259`）。
- 部署前验证：`maguire doctor --storage postgres --connection "<cs>"`；独立迁移：`maguire migrate`（幂等至 Schema `V14`，含 `routing_policy_json` 分布式路由字段）。
- **横向扩容与队列均衡**：控制台「集群节点」右上角提供「+ 接入新采集节点」向导（一键生成 Linux/macOS 与 Docker 纯 Worker 启动命令）；Coordinator 每 5 秒自动运行有界 HRW 分片均衡，也可通过 Host `POST /v1/cluster/rebalance` 或 Platform `POST /api/mg-cluster:rebalance` 立即重均衡。

> **多运行域写操作护栏**：平台顶部「全部运行域」视图仅允许只读聚合，执行任何写操作前必须显式指定具体的 `runtimeCode`。

## 2. AI 自动执行任务 SOP（5 步闭环）

### 第 1 步：鉴权
- **Platform（`9780`）**：`POST /api/auth:login` 获取会话 JWT（开发默认 `superadmin` / `SuperAdmin@123`），后续写操作前先用 `POST /api/mg-runtimes:list` 确认目标 `runtimeCode`。
- **直连 Host（`5080`）**：请求头携带 `X-Maguire-Api-Key: <token>` 或 `Authorization: Bearer <token>`（`worker:<workerId>` Scope 可绑定特定节点身份）。

### 第 2 步：查爬虫目录并读取 Schema（绝不瞎猜字段）
- Host：`GET /v1/spiders` → `GET /v1/spiders/{id}/operations`
- Platform：`GET /api/mg-spiders?runtimeCode=...` → `GET /api/mg-spiders:operations?runtimeCode=...&spiderId=...`（包内嵌文档：`GET /api/mg-packages:docs`）
- **铁律**：必须先读取对应 Operation 的 `configurationSchema`（来自 `schemas/config.json`）与输入/输出契约再构造 JSON 入参，禁止凭名称猜测字段名或类型。

### 第 3 步：发起 Run / 触发计划 & 按需调配额
- 单次直调（快速验证）：`POST /v1/spiders/{id}/operations/{operation}/invoke`
- 持久 Run（单次或批量 JSONL）：`POST /v1/runs` → `POST /v1/runs/{id}/tasks`（Platform：`POST /api/mg-runs`、`/api/mg-runs:append`）。**一次性任务务必带 `"sealInput": true`**，否则所有子任务完成后 Run 会停留在 `Running`。
  - **分布式节点路由（Schema V14）**：发起时可附带 `routingPolicy`：`{"strategy":"AutoBalanced"}`（全集群自动均衡，默认）、`{"strategy":"Zone","targetZones":["cn-east"]}`（按区域/机房定向）或 `{"strategy":"PinnedWorkers","targetWorkerIds":["worker-local-02"]}`（指定采集节点）。
  - **运行中热切换分配策略**：Host `PATCH /v1/runs/{id}/routing` / Platform `POST /api/mg-runs:update-routing`，原子将尚未执行的 `Ready` / `RetryWait` 队列任务迁移至新目标节点持有的分片并返回 `reassignedTaskCount`，不中断在途任务。
- 触发调度计划：Platform `POST /api/mg-plans:trigger`（Host：`POST /v1/plans/{id}/trigger`）。
- 按需调整 `Spider` / `Run` 并发与限速策略：Host `PATCH /v1/resource-policies/{scope}/{id}` / Platform `POST /api/mg-resources:patch-policy`（载荷含 `runtimeCode`、`scope`、`scopeId`、`policyPatchJson`，建议携带 `expectedRevision` 防并发覆盖；遵循 **Min-Cap 最严约束生效**，下调上限平滑排空不强杀在途任务）。

### 第 4 步：监控进度、配额、遥测、抓包与物理数据表
- **运行进度与事件流**：`GET /v1/runs/{id}/progress`、SSE `GET /v1/runs/{id}/events`（支持 `Last-Event-ID` 断线续传；Platform：`/api/mg-runs/{runId}`、`/api/mg-runs:tasks`、`/api/mg-runs:wait-age`）。
- **`02-quota` 6 层配额与实时遥测**：
  - 架构层级：**全局上限 → 商户/租户配额 → 爬虫配额 → 运行批次 → DRR 公平调度与外部/主机约束 → 各服务器 Worker 实时运行态**。
  - 底层 9 维 `ResourceScopeKind`：`Global`、`Tenant`、`Solution`、`Spider`、`Run`、`Source`、`Domain`、`Ip`、`Worker`；5 阶段独立许可 `ResourceStageKind`：`Http`、`CpuParse`、`Storage`、`FileTransfer`、`Browser`。
  - 查询入口：Host `GET /v1/resources/snapshot`、`GET /v1/workers`；Platform `GET /api/mg-resources:snapshot`、`GET /api/mg-resources:blocking`、`GET /api/mg-cluster:workers`。重点关注 RSS/子进程内存、GC Gen2、CPU、磁盘与遥测是否过期。
- **`runtime.http_exchange` 原始抓包**：Host `GET /v1/runs/{runId}/requests`、`GET /v1/tasks/{taskId}/requests`、`GET /v1/requests/{exchangeId}`；Platform `GET /api/mg-traces:by-run`、`GET /api/mg-traces:by-task`、`GET /api/mg-traces/{exchangeId}`。
- **`datasets.tbl_*` 物理数据表与字典**：Host `GET /v1/datasets`、`GET /v1/datasets/{schemaId}/records`（默认 `latestOnly=true`）、`GET /v1/datasets/{schemaId}/export?format=csv|jsonl`、`GET /v1/datasets/dictionary?format=markdown|csv|json`；Platform 对应 `/api/mg-results:datasets`、`:dataset-records`、`:dataset-export`、`:dataset-dictionary`。

### 第 5 步：失败处理与节点维护（强制双步屏障）
- **失败任务重放（先 Dry-Run 预演，再带原因重放）**：
  1. 查询失败：`GET /api/mg-failures`（或 `:attempts` 看真实 `[startMs, endMs]` 阶段耗时）
  2. 干跑预演：`POST /api/mg-failures:preview-replay`（锁定不可变影响集合）
  3. 填写审计原因后执行：`POST /api/mg-failures:execute-replay`（直连 Host 单任务重放：`POST /v1/tasks/{id}/replay`）
- **节点维护 Safe Drain 安全排空（先预览，再排空）**：
  1. 影响预览：`POST /api/mg-cluster:drain-preview`
  2. 确认无误并填写原因后执行：`POST /api/mg-cluster:drain`（直连 Host：`POST /v1/workers/{id}/drain`）

## 3. 通知与告警配置 SOP

### 三支柱结构
由后台 `MaguireAlertEvaluatorJob`（默认每分钟，配置键 `BasicApp:Maguire:AlertEvaluatorCron`）按 `(RuleId, RuntimeCode)` 去重评估，指标恢复后自动关闭 `open` 事件：
1. **异常预警**（5 类 `ruleKind`）：`runtime_unreachable`、`failure_rate`、`queue_wait`、`worker_offline`、`quota_exhaustion`。
2. **定时通知**：`periodic_status_report`（定期汇总运行域健康与任务统计）。
3. **发送通道**（`channelKind`：`in_app` / `webhook` / `email`）：通过 `POST /api/mg-alerts:channels`、`:create-channel`、`/{id}:update-channel`、`/{id}:delete-channel` 管理。

### 6 大默认内置通道与凭据替换方式

> 除「站内通知」外，预设外部通道**默认停用**（避免占位 Key/Token 触发假报错）；替换真实凭据后再启用。

| # | 通道名称 | `channelKind` | Key / Token 替换位置 | 默认模板预设 |
| --- | --- | --- | --- | --- |
| 1 | 站内通知（默认） | `in_app` | 无需配置（始终可用） | 系统默认摘要 |
| 2 | 飞书机器人（Webhook） | `webhook` | `target`：`https://open.feishu.cn/open-apis/bot/v2/hook/YOUR_FEISHU_KEY` | `feishu_card` |
| 3 | 钉钉机器人（Webhook） | `webhook` | `target`：`https://oapi.dingtalk.com/robot/send?access_token=YOUR_DINGTALK_TOKEN` | `dingtalk_markdown` |
| 4 | 企业微信群机器人（Webhook） | `webhook` | `target`：`https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=YOUR_WECOM_KEY` | `wecom_markdown` |
| 5 | PushPlus 推送加（微信公众号） | `webhook` | `target` 保持 `https://www.pushplus.plus/send` **不变**；替换 JSON 模板中的 `"token": "YOUR_PUSHPLUS_TOKEN"` | `pushplus_markdown` |
| 6 | 邮件 SMTP | `email` | `target` 填逗号/分号分隔收件人邮箱；依赖平台通知模块 SMTP 发信配置入队 | 纯文本 / 自定义 |

### 19 个标准 `{{var}}` 模板变量清单
（与 `NotificationTemplateEditor.vue` 及 `MaguireAlertEvaluatorJob.BuildSampleVariables` 严格对齐；JSON 卡片模板渲染时自动做 JSON 字符串转义，避免引号/换行破坏结构。）

- **基础信息（5）**：`{{runtimeCode}}`、`{{ruleName}}`、`{{ruleKind}}`、`{{severity}}`、`{{generatedAtUtc}}`
- **运行态指标（6）**：`{{healthState}}`、`{{activeWorkers}}`、`{{activeRuns}}`、`{{queueWaitMs}}`、`{{succeededTasks}}`、`{{deadTasks}}`
- **告警统计与上下文（8）**：`{{windowCallsTotal}}`、`{{windowCallsFailed}}`、`{{failureRatePercent}}`、`{{windowMinutes}}`、`{{occurrenceCount}}`、`{{summaryText}}`、`{{incidentId}}`、`{{targetKey}}`

### `test-channel` 验证流程
1. 调用 **`POST /api/mg-alerts/{id}:test-channel`**（支持可选 `templateOverride` 字段验证草稿模板）。
2. 检查响应中的 `success` / `status`（`email` 为 `queued`/`partial`；`webhook` 检查上游 HTTP 响应；`in_app` 返回渲染预览）。
3. 在对应群/微信/邮箱确认消息格式无误后，再将通道绑定到异常预警或定时通知规则并启用。

## 4. 空载 CPU 与自动刷新参数说明

### 运行时引擎空闲指数退避（`MaguireServerOptions`）

| 参数名 | 默认值 | 说明 |
| --- | --- | --- |
| `IdlePollInterval` | `15 ms` | Worker 空闲时最小轮询间隔 |
| `MaxIdlePollInterval` | `500 ms` | Worker 指数退避最大轮询间隔 |
| `CoordinatorSweepInterval` | `50 ms` | Coordinator 常规扫描间隔 |
| `MaxCoordinatorIdleSweepInterval` | `1000 ms` | Coordinator 空闲退避最大扫描间隔 |
| `LeaseDuration` | `60 s` | Worker 任务租约时长 |

> 当无就绪任务时，Worker 与 Coordinator 自动按指数退避收敛至 `500 ms` / `1000 ms`，大幅降低空载 CPU 与数据库查询压力；新任务入队时通过 notifier 立即唤醒。

### 控制台全局自动刷新配置位置
- **UI 位置**：页面顶部上下文栏 `MaguireContextBar`（组件：`frontend/src/modules/maguire/components/MaguireContextBar.vue`）。
- **状态与持久化**：`frontend/src/modules/maguire/composables/useMaguireContext.ts`（`localStorage` key：`xihan.maguire.context`）。
- **支持档位**：**`1s / 5s / 10s / 30s / 1m`**（`1 | 5 | 10 | 30 | 60` 秒；异常持久化值回落默认 `10s`；默认关闭自动刷新以避免空载轮询开销）。
