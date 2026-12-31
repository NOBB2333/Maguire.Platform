# 05 — AI Agent 与运维标准化操作手册（Maguire.Platform）

> **面向读者**：AI 编程/运维代理（Claude / Gemini / Codex / Cursor）与平台运维工程师。  
> **覆盖范围**：11 个精简菜单职责分工、Platform API (`9780`) 标准调用模板（登录、调度、配额、6 大通知通道与 19 个模板变量、排空节点、数据字典导出）、**分布式部署拓扑问答**，以及前后端二次开发门禁命令。

---

## 一、11 个精简菜单职责速查表

> 对照 `MaguirePages.cs` 与 `zh-CN.ts`：顶层 `运行总览`（1 项）+ `数据采集`（4 项）+ `开放服务`（3 项）+ `系统运维`（3 项）= **共 11 个页面**。  
> **顶部全局上下文栏（`MaguireContextBar`）**：运行域切换、目标租户筛选、UTC 时间窗（`1h / 6h / 24h / 3d / 7d`），以及**可配置的自动刷新频率（`1 秒 / 5 秒 / 10 秒 / 30 秒 / 1 分钟`）**。

| 分组 | 菜单名 | 路由 | 核心职责与页签 | 容易混淆的分工说明 |
| --- | --- | --- | --- | --- |
| 顶层入口 | **运行总览** | `/maguire/overview` | 跨运行域 KPI、任务发现/完成趋势 + ETA、健康覆盖率、产出汇总 | 只读全局大盘 |
| 数据采集 | **爬虫管理** | `/maguire/spiders` | 逻辑 Spider 目录、`.spider` 制品包上传/激活/排空/卸载、内嵌 `docs/` 文档与附图预览 | 管**包与契约**，不调全局并发 |
| 数据采集 | **运行记录** | `/maguire/runs` | 宽抽屉引导式配置表单 + **分布式节点压力条与 3 模式分配策略（全集群均衡 / 按区域 / 指定节点）** + 详情页**实时热调整分配策略** + 实时进度/任务分页/HTTP 抓包（cURL·Python·C# 代码生成 + URL 解码）+ 失败重放 | 管**单次执行、队列路由与排障** |
| 数据采集 | **调度计划** | `/maguire/plans` | Cronos / 固定间隔计划 CRUD、立即触发、触发历史 | 管**何时自动触发** |
| 数据采集 | **采集数据** | `/maguire/results` | 左侧物理表目录 + 爬虫包筛选 + 数据字典导出 + 列全选/搜索 + 中文表头与 `valueMap` 翻译 + CAS 附件 | 管**结果查询与导出** |
| 开放服务 | **服务目录** | `/maguire/services` | 对外 `/api/open/v1/{code}` 服务绑定与 TryIt 在线沙箱 | 管**开放接口定义** |
| 开放服务 | **客户管理** | `/maguire/clients` | 商户 → 应用 → 一次性明文 API Key → 配额授权 | 管**外部客户权限** |
| 开放服务 | **调用监控** | `/maguire/calls` | 调用日志、6 阶段履约时间轴、异步作业、月度对账 | 管**外部 API 审计** |
| 系统运维 | **集群节点** | `/maguire/cluster` | **3 页签**：「服务器与分片」（4 核心 KPI + **「+ 接入新采集节点」扩容向导** + 区域/状态筛选与 **10+ 节点高密度列表切换** + 一键安全排空 + **有界 HRW 分片占比条与「立即均衡分片」**）、「节点版本一致矩阵」、「多运行域接入」 | 管**多机扩容、分片均衡、包版本矩阵、连哪个 Maguire 集群** |
| 系统运维 | **并发策略** | `/maguire/resources` | 实时执行实况条 + 1:1 复刻 `02-quota` 的 **6 层实时交互式 SVG 全景架构图**（含动态超卖规则验算）+ 可视化策略调整弹窗（无裸 `{}`）+ 阻塞诊断与域名/并发策略台账 | 管**配额、限速、域名白名单、密钥引用**（不是管节点机器） |
| 系统运维 | **告警中心** | `/maguire/alerts` | **3 页签**：「异常预警」（事件 + 规则）、「定时通知」（状态汇报规则）、「发送通道」（6 大预置通道 + 19 个 `{{var}}` 模板编辑器 + 5 套平台卡片预设） | 管**预警、定时汇报与消息发送通道**（不是管爬虫定时计划） |

---

## 二、AI Agent 调用 Platform API (`9780`) 全流程模板

> 以下全部路径均提取自真实契约文件 `Maguire.Platform/frontend/contracts/openapi.json`。  
> 提示：执行写操作前，先通过 `GET /api/mg-runtimes:list`（注意实际方法为 `POST`）确认目标 `runtimeCode`；**`__all__`（全部运行域）仅支持只读聚合**。

### 1. 登录鉴权获取 JWT Token

```bash
PLATFORM="http://127.0.0.1:9780"

# 本地开发默认账号：superadmin / SuperAdmin@123（start-local-stack.sh 已关闭验证码）
TOKEN=$(curl -sS -X POST "$PLATFORM/api/auth:login" \
  -H "Content-Type: application/json" \
  -d '{"userName":"superadmin","password":"SuperAdmin@123"}' | jq -r '.data.accessToken // .accessToken')

AUTH="Authorization: Bearer $TOKEN"
```

### 2. 查运行域、查爬虫 Schema 与内嵌文档、上传 `.spider`

```bash
# 查询已接入运行域
curl -sS -X POST "$PLATFORM/api/mg-runtimes:list" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"pageIndex":1,"pageSize":50}' | jq .

# 查询爬虫列表与 Operation 契约
curl -sS -H "$AUTH" "$PLATFORM/api/mg-spiders?runtimeCode=local-dev" | jq .
curl -sS -H "$AUTH" "$PLATFORM/api/mg-spiders:operations?runtimeCode=local-dev&spiderId=global-pulse" | jq .

# 查询制品包内嵌文档清单
curl -sS -H "$AUTH" "$PLATFORM/api/mg-packages:docs?runtimeCode=local-dev&packageId=maguire.samples.global-pulse&version=1.0.1" | jq .

# 上传并可选激活 .spider 包
curl -sS -X POST "$PLATFORM/api/mg-packages:upload" \
  -H "$AUTH" \
  -F "runtimeCode=local-dev" \
  -F "activate=true" \
  -F "file=@Maguire.Platform/samples/dist/maguire.samples.global-pulse-1.0.1.spider" | jq .
```

### 3. 发起采集运行与查看抓包

```bash
# 发起运行（支持 routingPolicy 分布式路由：AutoBalanced | Zone | PinnedWorkers；一次性任务务必传 sealInput=true）
curl -sS -X POST "$PLATFORM/api/mg-runs" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{
    "runtimeCode": "prod-pg16-local",
    "payloadJson": "{\"spiderId\":\"global-pulse\",\"operationName\":\"pulse.tour\",\"sealInput\":true,\"input\":{\"forecastDays\":3,\"stepDelayMs\":3200,\"apiBaseUrl\":\"http://127.0.0.1:18089/weather\"},\"routingPolicy\":{\"strategy\":\"Zone\",\"targetZones\":[\"cn-east\"]}}"
  }' | jq .

# 运行中热切换分布式分配策略（原子迁移尚未执行的 Ready/RetryWait 任务到新目标分片）
curl -sS -X POST "$PLATFORM/api/mg-runs:update-routing" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"runtimeCode":"prod-pg16-local","runId":"<runId>","strategy":"PinnedWorkers","targetWorkerIds":["worker-local-02"]}' | jq .

# 立即触发全集群有界 HRW 分片重均衡
curl -sS -X POST "$PLATFORM/api/mg-cluster:rebalance" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"runtimeCode":"prod-pg16-local"}' | jq .

# 查询运行详情、任务与 HTTP 抓包轨迹
curl -sS -H "$AUTH" "$PLATFORM/api/mg-runs/<runId>?runtimeCode=local-dev" | jq .
curl -sS -H "$AUTH" "$PLATFORM/api/mg-traces:by-run?runtimeCode=local-dev&runId=<runId>&limit=20" | jq .
```

### 4. 调整 `02-quota` 多层并发配额

`POST /api/mg-resources:patch-policy`（字段核验自 `PatchMgResourcePolicyRequest`）：

```bash
# 示例：将 global-pulse 的 Spider 级配额调为 并发 2、RPS 0.4（平滑约 60 秒可观测演示）
curl -sS -X POST "$PLATFORM/api/mg-resources:patch-policy" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{
    "runtimeCode": "local-dev",
    "scope": "spider",
    "scopeId": "global-pulse",
    "policyPatchJson": "{\"maxConcurrency\":2,\"maxRequestsPerSecond\":0.4}"
  }' | jq .

# 核查实时快照与阻塞诊断
curl -sS -H "$AUTH" "$PLATFORM/api/mg-resources:snapshot?runtimeCode=local-dev" | jq .
curl -sS -H "$AUTH" "$PLATFORM/api/mg-resources:blocking?runtimeCode=local-dev" | jq .
```

### 5. 管理 6 大预置通知通道、19 个 `{{var}}` 模板变量与测试发送

平台「告警中心 → 发送通道」默认覆盖 **6 大通道**：
1. `in_app` — **站内通知（默认）**（始终可用）
2. `webhook` — **飞书机器人（Webhook）**（预设卡片：`feishu_card`）
3. `webhook` — **钉钉机器人（Webhook）**（预设 Markdown：`dingtalk_markdown`）
4. `webhook` — **企业微信群机器人（Webhook）**（预设 Markdown：`wecom_markdown`）
5. `webhook` — **PushPlus 推送加（微信公众号）**（预设 Markdown：`pushplus_markdown`）
6. `email` — **邮件 SMTP**（逗号/分号分隔多个收件人邮箱）

> **内置 5 套一键平台卡片预设**：`plain_text`、`feishu_card`、`dingtalk_markdown`、`wecom_markdown`、`pushplus_markdown`。  
> **内置 19 个标准 `{{变量}}`（与 `MaguireAlertEvaluatorJob` 严格对齐）**：  
> - 基础：`{{runtimeCode}}`、`{{ruleName}}`、`{{ruleKind}}`、`{{severity}}`、`{{generatedAtUtc}}`  
> - 运行态：`{{healthState}}`、`{{activeWorkers}}`、`{{activeRuns}}`、`{{queueWaitMs}}`、`{{succeededTasks}}`、`{{deadTasks}}`  
> - 告警统计：`{{windowCallsTotal}}`、`{{windowCallsFailed}}`、`{{failureRatePercent}}`、`{{windowMinutes}}`、`{{occurrenceCount}}`、`{{summaryText}}`、`{{incidentId}}`、`{{targetKey}}`

```bash
# 查看现有发送通道
curl -sS -X POST "$PLATFORM/api/mg-alerts:channels" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"pageIndex":1,"pageSize":50}' | jq .

# 创建或更新飞书机器人通道（将 YOUR_FEISHU_KEY 替换为真实 Hook Key）
curl -sS -X POST "$PLATFORM/api/mg-alerts:create-channel" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{
    "name": "飞书机器人（生产群）",
    "channelKind": "webhook",
    "target": "https://open.feishu.cn/open-apis/bot/v2/hook/<YOUR_FEISHU_KEY>",
    "defaultTemplate": "{\"msg_type\":\"interactive\",\"card\":{\"header\":{\"template\":\"orange\",\"title\":{\"tag\":\"plain_text\",\"content\":\"[{{severity}}] {{ruleName}}\"}},\"elements\":[{\"tag\":\"markdown\",\"content\":\"运行域：{{runtimeCode}}\\n状态：{{healthState}} | 在线节点：{{activeWorkers}}\\n失败率：{{failureRatePercent}}% ({{windowCallsFailed}}/{{windowCallsTotal}})\\n摘要：{{summaryText}}\"}]}}",
    "isEnabled": true
  }' | jq .

# 测试发送指定通道（会真实渲染模板并推送）
curl -sS -X POST "$PLATFORM/api/mg-alerts/<channelId>:test-channel" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"id":"<channelId>"}' | jq .
```

### 6. 排空节点（两步安全屏障）与导出数据字典

```bash
# 第 1 步：排空影响预览
curl -sS -X POST "$PLATFORM/api/mg-cluster:drain-preview" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"runtimeCode":"local-dev","workerId":"worker-bj-01"}' | jq .

# 第 2 步：确认无风险后执行排空
curl -sS -X POST "$PLATFORM/api/mg-cluster:drain" \
  -H "$AUTH" -H "Content-Type: application/json" \
  -d '{"runtimeCode":"local-dev","workerId":"worker-bj-01","reason":"rolling upgrade"}' | jq .

# 导出物理数据字典（format 支持 markdown / csv / json；可按 packageId 或 schemaId 筛选）
curl -sS -H "$AUTH" \
  "$PLATFORM/api/mg-results:dataset-dictionary?runtimeCode=local-dev&format=markdown"
```

---

## 三、分布式部署拓扑问答（FAQ）

**Q1：多台远端采集服务器，每台都要部署 `Maguire.Platform` 吗？**  
**A：绝对不需要！** 远端采集服务器**只需要部署 `Maguire.Framework`（即单进程 `Maguire.Host --role Worker`）**，通过 `--coordinator-grpc http://<主节点IP>:5081` 接入主节点即可。按需同步或共享只读 `.spider` 包目录即可横向扩容，支持跨机房/不同出口代理 IP。

**Q2：`Maguire.Platform` 后端和前端需要部署几套？**  
**A：全网只需在管理区集中部署 1 套**（`XiHan.BasicApp.Host` + Vue 3 前端）。在「集群节点 → 多运行域接入」里登记 1 个或多个 Maguire 集群的 HTTP 地址与凭证，即可实现多域联邦管控。

**Q3：PostgreSQL 和 Redis/Garnet 怎么选？**  
**A：默认 PostgreSQL 一库搞定**——权威状态库、业务物理数据集表 `datasets.tbl_*`、180 天 HTTP 全量抓包库 `runtime.http_exchange` 与配额锁默认全部由 PostgreSQL 承担；仅在**超高并发分布式抢锁场景**下可选接入 Redis/Garnet 做互斥配额锁替代（单权威原则，不双写脑裂）。

**Q4：空载时几十台 Worker 会不会白吃 CPU？**  
**A：不会。** `Maguire.Framework` 已内置自适应指数退避（Worker 空闲轮询 `15ms → 500ms`，Coordinator 扫库 `50ms → 1000ms`），同时新任务/追加/恢复/提交通过 `RunCompletionNotifier` **0ms 即时唤醒**，兼顾毫秒级吞吐与极低空载 CPU。

---

## 四、前后端二次开发门禁与契约同步命令速查

每次修改 `XiHan.BasicApp.Maguire` 的后端契约或 `frontend/src/modules/maguire/` 前端代码后，按顺序执行：

```bash
# 1. 后端编译（确保 DOTNET_ROOT 指向 .NET 11 SDK）
dotnet build Maguire.Platform/backend/XiHan.BasicApp.slnx -c Release

# 2. 导出 OpenAPI/事件契约 JSON（修改后端 Operation/DTO 后必跑）
dotnet run --project Maguire.Platform/backend/src/XiHan.BasicApp.Host -c Release --no-build -- \
  contracts export --out "$PWD/Maguire.Platform/frontend/contracts"

# 3. 重新生成前端强类型客户端 ~/contracts 并跑完整门禁
cd Maguire.Platform/frontend
pnpm gen:contracts
pnpm test modules/maguire
pnpm check
pnpm build
```

> **开发红线**：绝对不要修改上游自带的 `Maguire.Platform/docs/` 目录；所有 Maguire 专属中文文档只维护在 `Maguire.Platform/DOC-Maguire/` 与 `Maguire.Framework/DOC-Maguire/`。
