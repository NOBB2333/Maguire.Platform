# 02 — 企业级实操手册（13 页面全流程）

本文档覆盖 **Maguire.Platform** 最终生产版菜单结构（顶层 **`运行总览`** + 3 个业务分组共 **13 个页面**，对齐 Crawlab / Apify 心智），包含完整的日常操作端到端 SOP 以及逐页字段、操作与安全护栏说明。所有口径均核对自 `MaguirePages.cs` 与 `locales/zh-CN.ts`。

> **全局操作前提（顶部上下文栏 `MaguireContextBar`）**：
> - 支持切换「当前运行域」（或选择「全部运行域」做只读聚合）、可选「目标租户」过滤以及「自动刷新」。
> - **安全约束**：处于「全部运行域」时仅允许只读聚合，执行任何写操作前必须先选中具体的运行域。

---

## 一、日常运维标准流程（从启动到交付）

### 1. 一键启动本地栈
```bash
bash Maguire.Platform/samples/start-local-stack.sh
```
- 依次启动 4 个本地进程：`18089` 中继（`demo-relay.py`）、`5080`/`5081` 运行时引擎（`Maguire.Host`，连接 PostgreSQL `maguire_runtime`）、`9780`/`9781` 平台后端（`XiHan.BasicApp.Host`）、`9180` 前端控制台（Vite）。
- 日志目录：`${TMPDIR:-/tmp}/maguire-local-logs/`（`relay.log`、`host.log`、`platform.log`、`vite.log`）。
- 控制台入口：`http://127.0.0.1:9180`（默认开发账号 `superadmin` / `SuperAdmin@123`）。

### 2. 日常 8 步标准操作闭环
1. **上传 `.spider` 包**：在 **数据采集 → 爬虫管理** 工具栏点击 **「上传制品包」**，将 `.spider` 文件拖入 `XhFileUploadDropzone`。
   - 通用示例包位于 `Maguire.Platform/samples/dist/`（`weather-forecast`、`gold-quote`、`fx-rates`，版本 `1.1.1`，均含中文注释）。
   - 独立掌上高考包位于 `../Maguire.Spiders.Gaokao/`（`packageId: maguire.gaokao`），先执行 `bash Maguire.Spiders.Gaokao/pack.sh` 生成 `dist/maguire.gaokao-1.0.0.spider`，再通过「上传制品包」拖入。
2. **激活版本**：打开工具栏 **「制品包台账」** 宽抽屉（自动同步 Runtime 版本）或点击对应 Spider 进入 **「契约与版本」** Tab 原地**激活**；下线旧版本时遵循「先**排空**（Allow In-Flight 收敛），再**卸载**（热卸载 ALC）」顺序。
3. **发起运行（含线上 JSON 入参 & `sealInput`）**：在 **爬虫管理** 契约行或 **运行与失败** 点击 **「发起运行」**，选择 Spider 与 Operation 并填入 JSON 入参。**一次性采集任务务必勾选「封口输入流」或在请求体中带 `"sealInput": true`**，否则任务全部完成后 Run 会保持 `Running` 等待追加输入。
   - 以掌上高考 `gaokao-scores` / `scores.crawl` 线上参数为例：
     ```json
     {
       "years": [2025],
       "schoolIds": [140, 31, 60],
       "provinceCodes": ["33"],
       "maxPages": 1,
       "sealInput": true
     }
     ```
   - 如需 `User-Sign` 或自定义签名密钥，先在 `TenantSecretVault` 存入秘密，再传入 `"userSignSecretRef"` / `"signKeySecretRef"`；不硬编码个人凭据。
4. **实时监控与 HTTP 抓包**：进入 **运行与失败 → 运行记录**，点击目标 `runId` 查看转化漏斗、SSE 实时日志、Tasks/Workers 与 **HTTP 抓包轨迹**；任意抓包条目支持一键复制 **cURL / Python / C#** 复现代码。
5. **失败任务瀑布图排查与 Dry-Run 批量重放**：切到 **运行与失败 → 失败任务与受控重放**，查看失败原因、**真实 `[startMs, endMs]` 阶梯瀑布图** 与关联 HTTP 抓包；批量勾选失败任务后，底部浮条强制经过 **Dry-Run 预演屏障**，确认影响集合并填写审计原因后执行重放。
6. **配置定时计划**：在 **数据采集 → 定时计划** 新建 Cron（支持 6 段 Cronos）或固定间隔计划，配置重叠/错失策略；支持立即触发、启停与查看触发历史。
7. **采集数据集查库、按包筛选与导出数据字典**：进入 **数据采集 → 采集数据集**，在 DBeaver 风格浏览器中通过顶部库概览条掌握库容与表数，左侧**按爬虫/制品包筛选**并搜表名，顶部点击 **`导出数据字典 ▾`**（支持按当前筛选包或单表导出 Markdown `.md` / Excel UTF-8 BOM CSV `.csv` / JSON `.json`）；右侧支持 `导出 CSV / JSONL` 与 `SQL 查库`，点击任意数据行打开 **`数据溯源与抓包`** 抽屉。
8. **开放服务发布与商户授权**：进入 **开放服务 → 发布 API 服务** 绑定 endpoints 并通过 TryIt 沙箱验证（含违禁字段拦截）；在 **商户与密钥授权** 为客户建应用、签发一次性明文 API Key 并配置日/月配额；在 **调用日志与对账** 审计 6 阶段履约时间轴与月度账本。

---

## 二、顶层入口（无套壳目录）

### 1. 运行总览（`/maguire/overview`）
- **定位**：跨运行域统一监控驾驶舱，全部图表基于零依赖原生 `@xihan-ui/viz`。
- **核心模块**：
  - **8 项 KPI**：可达运行域、活动运行、在线节点、近期失败、浏览器会话、未处置告警、24h API 调用、API 成功率。
  - **动态任务发现与完成趋势**：按时间桶展示发现/完成/失败曲线，按净消耗斜率推算预计 **ETA**（区分「采样中」「已完成」「队列仍在扩张」）。
  - **运行域健康覆盖率（环形图）**：按新鲜完整 / 部分过期 / 缺失不可达展示 `runtime-health` 口径占比，支持一键补采。
  - **统一采集产出统计**：汇总有效 JSON 记录数、JSON 载荷体积、CAS 附件引用数、CAS 去重物理存储及节省空间，可一键跳转 **采集数据集**。
  - **联邦运行域状态 / 活动告警事件 / 最近采集运行**速览列表。

---

## 三、数据采集（4 页，`MenuDirectories.MaguireControl`）

### 2. 爬虫管理（`/maguire/spiders`）
- **页面形态**：单视图标准 `SchemaPage`，工具栏直接提供 **「上传制品包」**（`XhFileUploadDropzone` 拖拽上传 `.spider`）与 **「制品包台账」**（宽抽屉，打开时自动同步 Runtime 已安装版本）。
- **制品包台账关键字段**：包编码、版本、默认激活、生命周期状态、`SDK 版本`、入口程序集、SHA-256 内容哈希、制品路径、包含 Spider 列表。
- **Spider 详情工作台（2 个 Tab）**：
  - **`契约与版本`**：展示每个 `[SpiderOperation]` 的输入/输出 Schema、`IsOpenApi`、`IsRetryable`（一键发起运行或创建计划），并直接支持该 Spider 关联制品版本的**原地激活 / 排空 / 卸载**（均为二次确认，卸载须先排空）。
  - **`运行与计划`**：集中查看关联的运行记录与内嵌 Cronos 调度计划，无需反复切页。

### 3. 运行与失败（`/maguire/runs`）
- **页面形态**：双 Tab 标准 `SchemaPage`，将实时运行与失败重放合二为一，减少排查跳转。
- **Tab 1 — 运行记录**：
  - **发起运行**：支持选择 Spider 与 Operation、单条 JSON 或批量 JSONL、幂等键、**`提交后立即封口输入`（`sealInput`）**。
  - **乐观锁控制栏**：携带 `expectedRevision` 执行暂停（优雅排空 `Drain` / 强制硬暂停 `HardPause`）、恢复、取消（终态不可逆），并记录审计原因；暂停排空收敛期间顶部显示 Pending 横幅。
  - **详情视图**：Frontier 转化漏斗（未展开 / 就绪 / 排队 / 执行 / 完成 / 重试等待 / 死信 / 挂起 / 取消）、等待时长热力图、SSE 实时日志、Tasks / Workers 列表、**HTTP 抓包轨迹**（查看真实请求/响应头与载荷，并一键复制 **cURL / Python / C#** 代码）。
  - 支持未封口 Run **追加任务** 与 **脱敏重跑**。
- **Tab 2 — 失败任务与受控重放**：
  - 支持在当前死信（`current`）与全部历史（`history`）间切换，按 Run ID、Spider ID、Business Key、Event Kind、错误分类过滤。
  - **真实 `[startMs, endMs]` 阶梯瀑布图**：直观拆解单任务各阶段真实时间区间与并发重叠关系，严格区分未采集与 `0 ms`；同步内联关联 **HTTP 抓包** 详情。
  - **底部批量浮条 + Dry-Run 预演屏障（强制两步法）**：
    1. 点击 **1. 干跑预览影响**：锁定不可变预览集合与预计影响数（筛选条件或勾选变化时预览自动失效必须重算）。
    2. 填写**审计原因（必填）**后，点击 **2. 执行受控重放**：执行集合严格等于预览集合。

### 4. 定时计划（`/maguire/plans`）
- **页面形态**：独立纯 `SchemaPage`——默认精简核心列（降低横向噪音），重叠/错失策略等次要策略列收进列设置与行速览，低频操作收进 **`更多 ▾`** 菜单。
- **关键字段与能力**：目标 Operation、版本策略（跟随默认激活版本 / 锁定指定版本）、触发时封口输入（`sealInput`）、6 段 Cronos 表达式或固定间隔（ms）、时区、重叠策略（OverlapPolicy）、错失策略（MisfirePolicy）、最大补跑次数、默认 JSON 载荷。
- **快捷操作**：**立即触发**、**启停**、**触发历史**（审计每次 `FireId`、计划/实际时刻、决策状态与关联 `RunId` / `ReplacedRunId`）。

### 5. 采集数据集（`/maguire/results`）
- **页面形态**：DBeaver 风格左右分栏数据浏览器，顶栏可切换 **`CAS 附件资产`** 视图。
- **顶部单行库概览条**：
  - 实时展示：存储引擎与版本（PostgreSQL / SQLite）、库名 `maguire_runtime`、模式 `datasets`、库总大小、数据集表总大小、表数、总行数。
  - 右侧 **`导出数据字典 ▾`**：支持按**当前筛选爬虫包**或**单表**导出 Markdown（`.md`）、Excel UTF-8 BOM CSV（`.csv`）或 JSON（`.json`）。
- **左侧表目录**：
  - **按爬虫/制品包筛选** + **实时搜表名**。
  - 每张表直观展示**行数**与**物理空间大小**。
- **右侧数据区**：
  - 展示物理表名、总大小（表数据 / 索引拆解）。
  - 工具栏：`导出 CSV / JSONL`、**`SQL 查库`** 弹窗、`显示列`、分页。
  - 单元格超长自动截断并支持悬浮提示全文。
  - 点击任意数据行打开单一抽屉 **`数据溯源与抓包`**：
    - **Tab 1**：结构化字段与完整 JSON 载荷；
    - **Tab 2**：内联 **HTTP 抓包** 轨迹 + 一键复制 **cURL / Python / C#**。
- **`CAS 附件资产` 视图**：展示引用 ID、安全文件名、SHA-256 摘要、大小、可用性状态与去重节省空间，**零底层磁盘路径或 Bucket/Key 暴露**。

---

## 四、开放服务（3 页，全员标准 `SchemaPage`，`MenuDirectories.MaguireDataApi`）

### 6. 发布 API 服务（`/maguire/services`）
- **定位**：将内部 Spider/Operation 发布为受控的对外数据服务契约。
- **关键字段**：端点编码、执行模式（`StoredQuery` / `RealtimeInvoke` / `AsyncJob`）、绑定 Spider / Operation、可选锁定版本、超时（ms）、数据范围约束 JSON、字段投影白名单 JSON 数组、默认输入模板 JSON。
- **TryIt 在线沙箱抽屉**：
  - 提供真实 **`/api/open/v1/{code}`** 的 cURL 示例与 Dry-Run 干跑模式，区分干跑校验 / 成功 / HTTP 202 异步排队 / 失败。
  - 内置**违禁字段拦截测试**（一键注入 `targetUrl` 等控制平面保留字段，验证安全护栏拒收）。

### 7. 商户与密钥授权（`/maguire/clients`）
- **定位**：4 层 B2B 商业授权模型管理，采用纯 `SchemaPage` 主列表 + 宽抽屉集中维护子资源。
- **宽抽屉 4 大功能**：
  1. **应用**：维护商户下各接入应用（编码、绑定目标租户、异步回调 Webhook URL）。
  2. **API 密钥**：签发（指定有效天数）、轮换、吊销（零缓存秒级生效不可逆）。**一次性明文展示护栏**：关闭前须勾选「我已安全复制并保存该 API 密钥」，库内仅存不可逆 SHA-256 哈希与前缀。
  3. **配额授权**：为应用绑定具体服务端点，配置日/月配额、RPM 限流、失败计费开关及允许租户列表。
  4. **快速接入**：直接生成带占位符的网关调用示例；完整规范见 [03-OPENAPI-CUSTOMER-INTEGRATION.md](./03-OPENAPI-CUSTOMER-INTEGRATION.md)。

### 8. 调用日志与对账（`/maguire/calls`）
- **页面形态**：顶部紧凑 KPI + 可折叠趋势图（窗口总调用、P95 延迟、拒绝/失败数、异步作业数、状态码分布与 P95 延迟趋势），下方三 Tab 标准 `SchemaPage`。
- **三个 Tab**：
  - **调用日志**：可展开 **6 阶段履约时间轴**（1.受理接单 → 2.鉴权与配额扣减 → 3.Spider 执行 → 4.结果投影生成 → 5.Webhook 投递 → 6.账单结算）并查看关联配额账本流水（`delta`）。
  - **异步作业**：追踪 `AsyncJob` 状态与完成时间。
  - **月度对账**：按授权 ID 对比统计用量、账本净额、累计扣费、累计退还与对账差额（单次对账明细上限为 **1000 条授权**，超出提示缩小周期或筛选 Grant ID）。

---

## 五、集群运维（5 页，`MenuDirectories.MaguireOps`）

### 9. 节点与集群（`/maguire/cluster`）
- **Tab 1 — 节点遥测、HRW 分片拓扑与 Safe Drain**：
  - **Spider - Run - Worker 实时拓扑力导图**（`XhGraphChart*` `force`，支持拖拽缩放）与 **HRW 一致性哈希分区归属矩阵**（`XhHeatmap*`）。
  - **Worker 遥测表**：RSS / 子进程内存、GC Gen2、CPU、磁盘、遥测过期状态。
  - **Safe Drain 安全排空护栏**：先实时拉取排空影响预览（预览失败或节点/运行域不匹配则禁止执行），再要求手动输入完整 Worker ID 与排空原因后方可下发。
- **Tab 2 — 节点 × 制品版本 2D 矩阵与漂移告警**：
  - 基于 `XhHeatmap*` 直观标注各节点已加载 / 排空中 / **版本漂移或卸载失败（`UnloadFailed`）**，并在下方列出异常节点清单（实际版本 vs 期望激活版本、失联/遥测过期标记）。

### 10. 配额与域名策略（`/maguire/resources`）
- **Tab 1 — 五阶段实时负载与九维并发配额治理**：
  - 实时呈现 HTTP 并发、Playwright 浏览器池、文件下载并发、Worker 字节缓冲区、排队任务与等待耗时，以及按 Source / Domain / Spider / Worker / Global 的阻塞排行（标注 `primaryWaitCondition`）。
  - 9 维非叠加配额严格遵循**最严约束生效（Min-Cap）**模型；下调上限不会强杀在途任务而是平滑排空收敛。修改策略建议携带 `expectedRevision` 防并发覆盖，未填字段保留服务端现有值。
- **Tab 2 — 域名与并发策略 `SchemaPage`**：
  - 集中维护目标源站的**授权域名白名单（JSON 字符串数组）**、**单域并发上限**以及 **`TenantSecretVault` 密钥引用（只写）**。
  - **安全规范**：平台永不回显已存密钥明文；留空保持不变，填写新值则覆写轮换。

### 11. 事件投递（`/maguire/deliveries`）
- **页面形态**：双 Tab 标准 `SchemaPage`。
- **事件订阅**：配置 Webhook / MQ 通道、目标地址或 Topic、订阅事件类型、签名密钥引用与高级投递配置 JSON。
- **Outbox 投递记录**：展示事件 ID、处理纪元（`Claim Epoch` / `Processing Epoch`）、可投递时间与状态；支持按**单条 Event ID** 重放死信或重试等待条目。

### 12. 告警中心（`/maguire/alerts`）
- **页面形态**：双 Tab 标准 `SchemaPage`。
- **告警事件**：按严重级别、归并目标键、触发次数、最近触发时间展示，支持 **确认（Ack）** 与 **解决（Resolve）** 弹窗记录根因与缓解措施。
- **告警规则**：规则类型、窗口（分钟）、阈值、通知渠道增删改。
- **自动评估器（`MaguireAlertEvaluatorJob`）**：后台周期任务（默认每分钟执行，配置键 `BasicApp:Maguire:AlertEvaluatorCron`），自动评估 `failure_rate`、`queue_wait`、`worker_offline`、`quota_exhaustion`、`runtime_unreachable`，按 `(RuleId, RuntimeCode)` 去重并在指标恢复后自动关闭 `open` 告警事件。

### 13. 运行域设置（`/maguire/runtimes`）
- **页面形态**：多运行域联邦连接 `SchemaPage`。
- **核心能力**：维护多个 `Maguire.Host` 端点连接（编码、名称、BaseUrl、鉴权方式、只写加密凭证）。
- **安全机制**：凭证加密托管永不回显（清空需打开「清除已存凭证」开关）；若修改 BaseUrl 源站或鉴权方式而未重填凭证，服务端自动清空旧凭证防泄露。
- **连通性探测与能力协商**：探测抽屉展示健康状态、往返耗时（ms）、存储引擎、Schema 版本与协商到的能力集合。
