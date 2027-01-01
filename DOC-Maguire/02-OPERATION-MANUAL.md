# 02 — 企业级实操手册（11 页面全流程）

本文档覆盖 **Maguire.Platform** 最终生产版菜单结构（顶层 **`运行总览`** + 3 个业务分组共 **11 个精简页面**），包含完整的日常操作端到端 SOP 以及逐页字段、操作与安全护栏说明。所有口径均核对自 `MaguirePages.cs` 与 `locales/zh-CN.ts`。

> **全局操作前提（顶部上下文栏 `MaguireContextBar`）**：
> - 支持切换「当前运行域」（或选择「全部运行域」做只读聚合）、目标租户筛选、UTC 时间窗（`1h / 6h / 24h / 3d / 7d`），以及**可配置的自动刷新频率（`1 秒 / 5 秒 / 10 秒 / 30 秒 / 1 分钟`）**。
> - **安全约束**：处于「全部运行域」时仅允许只读聚合，执行任何写操作前必须先选中具体的运行域。

---

## 一、日常运维标准流程（从启动到交付）

### 1. 一键启动本地栈
```bash
bash Maguire.Platform/samples/start-local-stack.sh
```
- 依次启动 4 个本地进程：`18089` 中继（`demo-relay.py`）、`5202`/`5203` 运行时引擎（`Maguire.Host`，连接 PostgreSQL `maguire_runtime`）、`5200`/`5201` 平台后端（`XiHan.BasicApp.Host`）、`4200` 前端控制台（Vite）。
- 日志目录：`${TMPDIR:-/tmp}/maguire-local-logs/`（`relay.log`、`host.log`、`platform.log`、`vite.log`）。
- 控制台入口：`http://127.0.0.1:4200`（默认开发账号 `superadmin` / `SuperAdmin@123`）。

### 2. 日常 8 步标准操作闭环
1. **上传 `.spider` 包**：在 **数据采集 → 爬虫管理** 工具栏点击 **「上传制品包」**，将 `.spider` 文件拖入 `XhFileUploadDropzone`。
   - **8 个默认示例包**位于 `Maguire.Platform/samples/dist/`（`weather-forecast@1.1.3`、`gold-quote@1.1.3`、`fx-rates@1.1.3`、`global-pulse@1.0.2`、`js-pure-sign@1.0.3`、`js-dom-challenge@1.0.3`、`browser-snapshot@1.0.0`、`browser-dynamic-probe@1.0.0`）。**空库启动不会自动导入示例包**，可运行 `bash Maguire.Platform/samples/pack-default.sh` 与 `upload-default-samples.sh` 一键打包并激活。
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
- **定位**：重构后的跨运行域双平面等高均衡监控驾驶舱，全部图表基于零依赖原生 `@xihan-ui/viz`。
- **核心模块与口径校准**：
  - **KPI 概览与真实采样指标**：直连 `active_runs`、`browser_active_sessions`、`failures`、`queue_wait_ms` 等真实 `mg_metric_bucket` 指标；未处置告警汇总 `open + acked`（排除 `resolved`）；无外部 API 调用时诚实显示 **`暂无调用`**（不再显示虚假 `100.0%`）。
  - **自适应趋势分桶（`GetMgDashboardTrends`）**：按查询时间窗自适应聚合 `1m / 5m / 30m / 60m` 桶，后端按 `OrderByDescending().Take(20_000)` 再 `Reverse()` 避免长窗口丢失最新数据。
  - **等高均衡双平面布局**：左右分栏严格等高对齐，含任务发现/完成趋势、运行域健康覆盖率、去重后的 Spider 层次树图（`color-by="value"`，超过 8 个分支依然正常着色）、节点与运行速览，以及底部全宽物理数据集表（自动去掉冗余 `datasets.` 前缀）。
  - **统一采集产出统计**：汇总有效 JSON 记录数、JSON 载荷体积、CAS 附件引用数、CAS 去重物理存储及节省空间，可一键跳转 **采集数据集**。

---

## 三、数据采集（4 页，`MenuDirectories.MaguireControl`）

### 2. 爬虫管理（`/maguire/spiders`）
- **页面形态**：单视图标准 `SchemaPage`，工具栏提供 **「上传制品包」**（`XhFileUploadDropzone` 拖拽上传 `.spider`）与 **「制品包台账」**（宽抽屉，打开时自动同步 Runtime 已安装版本）；「运行能力」列按 `requiredCapabilities` 显式渲染能力徽章（如 `transport.playwright.v1` 显示橙色 **`Playwright`** 徽章，`js.node.v1` 显示 Node 徽章）。
- **包内文档阅读器（`PackageDocsViewer`）**：自动读取并安全渲染 `.spider` 包内 `docs/` 目录（Markdown + PNG/JPG/WebP/GIF 附图预览，禁止 `.svg`）。
- **制品包台账关键字段**：包编码、版本、默认激活、生命周期状态、`SDK 版本`、入口程序集、SHA-256 内容哈希、制品路径、包含 Spider 列表。
- **Spider 详情工作台（2 个 Tab）**：
  - **`契约与版本`**：展示每个 `[SpiderOperation]` 的输入/输出 Schema、`IsOpenApi`、`IsRetryable`（一键发起运行或创建计划），并直接支持该 Spider 关联制品版本的**原地激活 / 排空 / 卸载**（均为二次确认，卸载须先排空）。
  - **`运行与计划`**：集中查看关联的运行记录与内嵌 Cronos 调度计划，无需反复切页。

### 3. 运行记录（`/maguire/runs`）
- **页面形态**：双 Tab 标准 `SchemaPage`，将实时运行与失败重放合二为一。
- **Tab 1 — 运行记录**：
  - **发起运行（宽抽屉引导式配置表单）**：按 `schemas/config.json` 自动渲染引导式表单，支持批量 JSONL 示例导入、幂等键、**`提交后立即封口输入`（`sealInput`）**。
  - **乐观锁控制栏**：携带 `expectedRevision` 执行暂停（优雅排空 `Drain` / 强制硬暂停 `HardPause`）、恢复、取消（终态不可逆），并记录审计原因。
  - **详情视图**：实时进度/漏斗、等待时长热力图、SSE 实时日志、Tasks/Workers 分页列表、**HTTP 抓包轨迹**（**cURL · Python · C# 代码生成 + URL 解码**）。
  - 支持未封口 Run **追加任务** 与 **脱敏重跑**。
- **Tab 2 — 失败任务与受控重放**：
  - 支持在当前死信（`current`）与全部历史（`history`）间切换，按 Run ID、Spider ID、Business Key、Event Kind、错误分类过滤。
  - **真实 `[startMs, endMs]` 阶梯瀑布图**：直观拆解单任务各阶段真实时间区间与并发重叠关系；同步内联关联 **HTTP 抓包** 详情。
  - **底部批量浮条 + Dry-Run 预演屏障（强制两步法）**：先 **1. 干跑预览影响** 锁定集合，填写审计原因后再 **2. 执行受控重放**。

### 4. 调度计划（`/maguire/plans`）
- **页面形态**：独立纯 `SchemaPage`——默认精简核心列（降低横向噪音），重叠/错失策略等次要策略列收进列设置与行速览，低频操作收进 **`更多 ▾`** 菜单。
- **关键字段与能力**：目标 Operation、版本策略（跟随默认激活版本 / 锁定指定版本）、触发时封口输入（`sealInput`）、6 段 Cronos 表达式或固定间隔（ms）、时区、重叠策略（OverlapPolicy）、错失策略（MisfirePolicy）、最大补跑次数、默认 JSON 载荷。
- **快捷操作**：**立即触发**、**启停**、**触发历史**（审计每次 `FireId`、计划/实际时刻、决策状态与关联 `RunId` / `ReplacedRunId`）。

### 5. 采集数据（`/maguire/results`）
- **页面形态**：DBeaver 风格左右分栏数据浏览器，顶栏可切换 **`CAS 附件资产`** 视图。
- **顶部单行库概览条**：实时展示存储引擎与版本（PostgreSQL / SQLite）、库名 `maguire_runtime`、模式 `datasets`、库总大小、数据集表总大小、表数、总行数及 **`导出数据字典 ▾`**（Markdown `.md` / Excel UTF-8 BOM CSV `.csv` / JSON `.json`）。
- **左侧表目录**：物理表目录 + **按爬虫/制品包筛选** + 实时搜表名，直观展示行数与物理大小。
- **右侧数据区**：**列全选/搜索**、依据 `schemas/datasets.json` 自动展示**中文表头与 `valueMap` 字典翻译**、`导出 CSV / JSONL`、**`SQL 查库`** 弹窗；点击任意行打开 **`数据溯源与抓包`** 抽屉（字段 JSON + 内联 HTTP 抓包与代码复制）。
- **`CAS 附件资产` 视图**：零底层磁盘路径或 Bucket/Key 暴露。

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

## 五、系统运维（3 页，`MenuDirectories.MaguireOps`）

### 9. 集群节点（`/maguire/cluster`）
- **3 大清晰页签**：
  1. **「服务器与分片」**：**4 核心 KPI** + **服务器实时运维卡片** + **一键安全排空（Safe Drain）**（先预览影响，再输入完整 Worker ID 与原因下发）+ **HRW 分片归属卡片** + **活跃时条件展示连线图**。
  2. **「节点版本一致矩阵」**：基于 `XhHeatmap*` 直观标注各节点已加载 / 排空中 / 版本漂移或 `UnloadFailed`。
  3. **「多运行域接入」**（原运行环境设置并入）：联邦纳管 1 个或多个 `Maguire.Host` 集群端点（BaseUrl、鉴权方式、只写加密凭证、连通性探测与能力协商）。

### 10. 并发策略（`/maguire/resources`）
- **实时执行实况条**：即时展示活跃运行、HTTP 并发、浏览器池、下载槽位与排队等待数。
- **1:1 复刻 `02-quota` 的 6 层实时交互式 SVG 全景架构图（`QuotaFlowTree.vue`）**：
  - **`Global` → 商户/租户 → `Spider` → 活跃 `Run` → `[外部目标与主机硬限制 ──同时满足──▶ DRR 公平调度 + ResourceGovernor]` → 各服务器 `Worker` 节点实时运行态**。
  - 底部内置**动态超卖规则实时验算条**（当租户名义配额合计 > 全局硬上限时，直观提示处于动态超卖共享模式且峰值仍严格 ≤ 全局上限）。
- **可视化策略调整弹窗（无裸 `{}`）**：点击节点或操作按钮即可用表单调整并发上限、RPS 与缓冲字节（不再要求手写原始 JSON）。
- **阻塞诊断与域名/并发策略台账**：集中查看 `primaryWaitCondition` 阻塞排行，以及目标源站白名单、单域并发上限与 `TenantSecretVault` 密钥引用。

### 11. 告警中心（`/maguire/alerts`）
- **3 大清晰页签**：
  1. **「异常预警」**：异常告警事件（确认 Ack / 解决 Resolve）与 5 类异常规则（`runtime_unreachable`、`failure_rate`、`queue_wait`、`worker_offline`、`quota_exhaustion`）。
  2. **「定时通知」**：`periodic_status_report` 定时状态汇报规则（按周期汇总并推送至选定通道）。
  3. **「发送通道」**：
     - **默认自带 6 大通道**：**站内通知（默认）**、**飞书机器人（Webhook）**、**钉钉机器人（Webhook）**、**企业微信群机器人（Webhook）**、**PushPlus 推送加（微信公众号）**、**邮件 SMTP**。
     - **内置模板编辑器（`NotificationTemplateEditor.vue`）**：提供 **19 个标准 `{{变量}}` 胶囊一键插入**、**5 套平台卡片预设**（`plain_text`、`feishu_card`、`dingtalk_markdown`、`wecom_markdown`、`pushplus_markdown`）与实时渲染 JSON 校验预览，并支持一键测试发送。
     - 同时内置事件投递 Outbox 管理入口，方便单条死信重放。
