# 04 — 架构、.NET 11 升级现状与模块化指南

> 本文档按最新源码校准了 `.NET 11` / `C# 15` 升级现状、`@xihan-ui/viz` 原生图表引擎、`XiHan.BasicApp.Maguire` 资产清单（**17 组资源 / 102 个 HTTP 操作 / 29 个权限码 / 15 张 `mg_` 表 / 11 个页面**）、分布式多机部署与任务热路由模型以及 `MaguireOptions` 配置键名。上游 `docs/` 目录保持原样不删不改。

---

## 一、技术基线：全面升级 `.NET 11`（不兼容 `.NET 10`）

1. **与 `Maguire.Framework` 运行时零摩擦统一**：`Maguire.Platform` 与 `Maguire.Framework` 统一运行在 **`net11.0` + `C# 15.0`** 上，直接消费 `Maguire.Abstractions` / `Maguire.Sdk`，无需多目标降级适配。
2. **锁定 C# 15 / .NET 11 原生 Union（判别联合）演进路线**：适合爬虫控制面与开放 API 的严格状态机、互斥响应与可穷举错误分支。

### 上游底座（`XiHan.Framework 5.4.0`）当前缺失 `.NET 11` / Union 特性说明

由于复用的上游 `XiHan.Framework 5.4.0` NuGet 包目前仍以 `net10.0` 编译发布，Tier 0–2 底座与操作契约管道暂时缺失以下 `.NET 11` / C# 15 Union 能力：

| 涉及位置 | 当前 `XiHan.Framework 5.4.0` 写法 | 缺失的 C# 15 Union 能力 | 后续升级统一改造目标 |
|---|---|---|---|
| **操作结果与错误值**（`Result<T>` / `Error`） | 泛型包装类 + `IsSuccess` / `Error!` 判空 | 缺少编译期穷举检查 | 升级为原生判别联合 `Result<TValue, TError>` / `union OperationOutcome<T>` |
| **多态操作响应**（200 vs 202 vs 503） | 可空字段并存的大 DTO 或运行时分发 | 无法从类型系统无损推导 OpenAPI `oneOf` | 使用 C# 15 `union` 声明互斥变体，源生成 JSON/OpenAPI `oneOf` 与 TS 联合类型 |
| **Run / Task / Webhook / API 履约事件** | 字符串 `Kind` + 弱类型 `PayloadJson` | 缺少编译期类型安全的事件信封 | 收敛为强类型 Union 事件模型 |
| **Runtime 能力协商与降级结果** | 标志位枚举 + 可空计数并存 | 易把 `Partial` 的空值误当成 `0` | 用 Union 将“覆盖状态 + 对应合法负载”强绑定 |
| **`XiHan.BasicApp.Maguire` 契约桥接** | 内部已编译于 `net11.0`/`C# 15`，跨过 `IOperation<TReq, TRes>` 边界仍须返回 `Result<T>` | 无法在操作边界直接暴露 Union | 内部领域层按强判别语义设计；待上游升级后一次性切换 |

---

## 二、前端可视化引擎与 `SchemaPage` 工程规范

### 1. 零依赖原生 `@xihan-ui/viz`
- **`"dependencies": {}`** —— 纯零依赖自研引擎，不是 ECharts 二次封装，无第三方图表库商业许可风险。
- 原生支持 SVG + Canvas 混合渲染、LTTB/峰值降采样、OKLab/OKLCH 色彩与 WCAG 无障碍表格，自动适配明/暗色主题令牌。
- 已覆盖控制台核心可视化：
  1. `XhCartesianChart*` → 任务发现/完成趋势 + ETA、**真实 `[startMs, endMs]` 阶梯瀑布图**、多维阻塞排行、调用状态与 P95 延迟趋势；
  2. `XhHeatmap*` → 等待时长热力图、**节点 × 制品版本 2D 矩阵与漂移告警**、HRW 分片归属矩阵；
  3. `XhGraphChart*` → Spider↔Run↔Worker 实时拓扑力导图；
  4. `XhFunnelChart*` & `XhSankeyChart*` → Frontier 任务转化漏斗、API 6 阶段履约流向；
  5. `XhPieChart*` → 运行域健康覆盖率与占比；
  6. `XhFileUploadDropzone` → **爬虫管理**页拖拽上传 `.spider` 制品包。

### 2. XiHan `SchemaPage` 与 `.agents/skills` 工作区规范
- **统一列表与表单规范**：管理端数据页面全面采用 XiHan **`SchemaPage`** 标准组件范式（默认精简核心列、次要策略列收进列设置/行速览、低频操作收进 `更多 ▾` 菜单、抽屉与批量浮条统一交互状态）。
- **`.agents/skills` 规范约束**：工作区内置 `.agents/skills/` 工程技能集（含 `backend-development`、`frontend-development`、`fullstack-contracts`、`xihan-ui-component-design`、`test-review` 等），约束 Tier-3 操作登记、强类型契约生成（`contracts export` → `pnpm gen:contracts`）、统一视觉令牌、10 语言文案及质量门禁，保证 Maguire 模块与 XiHan 底座演进口径一致。

---

## 三、Tier-3 插件式模块化架构（“合可入母舰，分可独立交付”）

```text
Maguire-V7/
├─ Maguire.Platform/
│  ├─ backend/src/
│  │  ├─ XiHan.BasicApp.{Contracts,Runtime}                                    # Tier 0 基础设施
│  │  ├─ XiHan.BasicApp.{Identity,Tenancy,Organization,Access}                 # Tier 1 身份/租户/RBAC
│  │  ├─ XiHan.BasicApp.{Settings,Files,Notification,Auditing,Realtime,Maintenance,OpenPlatform} # Tier 2 平台通用底座
│  │  ├─ XiHan.BasicApp.{Workbench,Workflow,Forms,Printing,Reporting,Chat,AI,Plugins,CodeGeneration} # Tier 3 通用可选模块
│  │  ├─ XiHan.BasicApp.Maguire/                                               # ★ Tier 3 Maguire 控制面与 B2B 交付包
│  │  └─ XiHan.BasicApp.Host/                                                  # 宿主装配（BasicApp:Modules:Maguire:Enabled）
│  ├─ frontend/src/modules/maguire/                                            # ★ 独立前端模块（菜单/权限全由后端下发）
│  └─ samples/                                                                 # 8 个默认示例爬虫（含 HTTP/监控/Node 24+/Playwright）与打包上传脚本
├─ Maguire.Framework/                                                          # 底座运行时引擎（Maguire.Host / Maguire.Sdk）
└─ Maguire.Spiders.Gaokao/                                                     # 独立业务爬虫项目（maguire.gaokao，按需打包上传）
```

### `XiHan.BasicApp.Maguire` 核心资产清单（核验自源码与 `openapi.json`）
- **15 张 `mg_` 前缀专属表**（不污染底座表）：
  `mg_runtime_connection`、`mg_data_source`、`mg_spider_package`、`mg_service_binding`、`mg_api_client`、`mg_api_application`、`mg_api_key`、`mg_api_grant`、`mg_quota_usage`、`mg_quota_ledger`、`mg_api_call_log`、`mg_metric_bucket`、`mg_alert_rule`、`mg_alert_incident`、**`mg_notification_channel`**
- **17 组资源 / 102 个强类型 HTTP 操作（`mg-*`）**（含 `MgCluster.rebalance`、`MgRuns.update-routing`、`MgPackages` 内嵌文档 `docs`/`doc-file` 与上传 `upload`、`MgAlerts` 6 大通知通道 CRUD 与 `test-channel`、`MgTraces` 抓包查询、`MgResults` 数据集与字典导出等）。
- **29 个细粒度权限码**（`maguire.mg-<resource>.read|manage`）。
- **2 个周期后台作业**：`MaguireMetricSamplerJob`（分钟级指标采样）与 `MaguireAlertEvaluatorJob`（周期告警规则评估、19 变量模板渲染与恢复自动关闭）。
- **11 个登记页面**（核验自 `MaguirePages.cs` 与 `MenuDirectories.cs`）：
  - **顶层入口（`directory: null`，1 页）**：`运行总览 (/maguire/overview)`
  - **`MaguireControl`（`custom.maguire-control`，数据采集，4 页）**：`爬虫管理` · `运行记录` · `调度计划` · `采集数据`
  - **`MaguireDataApi`（`custom.maguire-data-api`，开放服务，3 页）**：`服务目录` · `客户管理` · `调用监控`
  - **`MaguireOps`（`custom.maguire-ops`，系统运维，3 页）**：`集群节点`（服务器与分片 / 节点版本一致矩阵 / 多运行域接入） · `并发策略`（6 层 `02-quota` SVG 全景图 `QuotaFlowTree.vue` + 阻塞诊断与策略台账） · `告警中心`（异常预警 / 定时通知 / 发送通道 + `NotificationTemplateEditor.vue`）

### 分布式生产部署拓扑与 NucBox Linux 运维备忘
- **采集执行节点（远端 Worker 服务器 × N 台）**：**仅部署 `Maguire.Framework`（`Maguire.Host --role Worker`）**，通过 `--coordinator-grpc` 连接主节点，**不需要部署 `Maguire.Platform` 后端或前端**。
- **控制调度主节点（Coordinator，1 台或双活）**：运行 `Maguire.Host --role Coordinator`（或 `--role All` 兼任 Worker），连接 PostgreSQL（默认状态库 + `datasets.tbl_*` + 180 天 `runtime.http_exchange` + 配额锁；超高并发可选 Redis/Garnet 互斥替代）。
- **管理平台与开放网关（`Maguire.Platform`）**：全网仅集中部署 1 套，在「集群节点 → 多运行域接入」通过 HTTP/SSE 联邦纳管多个集群。
- **空闲 CPU 自适应退避**：Worker `15ms → 500ms` 退避、Coordinator `50ms → 1000ms` 退避，配合 `RunCompletionNotifier` 0ms 即时唤醒。
- **NucBox（Linux）实机部署备忘**：
  - 宿主服务使用 `--user` 作用域 systemd 单元（`maguire-host.service`、`maguire-platform.service`），`run-host.sh` 显式传入 `--playwright-executable /usr/bin/google-chrome --enable-js-sandbox`。
  - 若跨机迁移 `maguire_runtime` 数据库，须同步将 `runtime.plugin_version.artifact_path` 改写为目标机绝对路径（例如 `/home/wong/Desktop/Application/Maguire/packages/host-packages/...`）并清理旧节点记录。
  - `mg_runtime_connection` 中托管凭证由 `MaguireCredentialProtector` 加密，密文格式为 `aesgcm:v1:` + Base64（**`nonce[12] + tag[16] + ciphertext`**，注意 `tag` 在 `ciphertext` 之前）。
  - 趋势查询 `GetMgDashboardTrends` 支持 `target_tenant_id="all"` 回退、按 `OrderByDescending().Take(20_000)` + `Reverse()` 抓取最新样本，并按时间窗自适应 `1m / 5m / 30m / 60m` 分桶。

---

## 四、属主隔离约定：`IOwnedByTenant`

在 XiHan 平台底座中（`XiHan.BasicApp.Contracts.Entities.IOwnedByTenant` 与 `TenantIds.Platform`）：
- **平台数据不实现 `IMultiTenant`**：需要区分「平台本身」与「具体租户」的实体统一实现 `IOwnedByTenant` 并维护 `OwnerTenantId`；平台侧固定为 `TenantIds.Platform`。
- **租户隔离叠加 Runtime 归属保护**：
  - Platform 侧：通过身份/租户上下文、动态 RBAC（`maguire.mg-<resource>.read|manage`）与 `IOwnedByTenant` 隔离视图；
  - Runtime 侧（`Maguire.Framework`）：通过 `CallerPrincipal` + `runtime.plan_ownership` / `events.subscription_ownership` 永久属主绑定与 fail-closed 校验，防止跨租户越权。

---

## 五、模块配置开关（核验自 `MaguireOptions.cs`）

```json
{
  "BasicApp": {
    "Modules": {
      "Maguire": {
        "Enabled": true
      }
    },
    "Maguire": {
      "CredentialEncryptionKey": "<32-byte-base64-or-env-override>",
      "RuntimeTimeoutSeconds": 15,
      "SamplerCron": "* * * * *",
      "AlertEvaluatorCron": "* * * * *"
    }
  }
}
```

| 配置键 | 默认值 | 校验范围 / 说明 |
|---|---|---|
| `BasicApp:Modules:Maguire:Enabled` | — | 控制是否装配 `MaguireFeature` |
| `BasicApp:Maguire:CredentialEncryptionKey` | `null`（生产通过环境变量传入） | 用于加密托管运行域凭证与密钥引用 |
| `BasicApp:Maguire:RuntimeTimeoutSeconds` | `15` | 必须为 `1–120` 之间的整数 |
| `BasicApp:Maguire:SamplerCron` | `* * * * *` | 合法 Cron 表达式，驱动 `MaguireMetricSamplerJob` |
| `BasicApp:Maguire:AlertEvaluatorCron` | `* * * * *` | 合法 Cron 表达式，驱动 `MaguireAlertEvaluatorJob` |

---

## 六、跨宿主嫁接、独立交付与常用命令

### 嫁接到其他 XiHan 宿主
1. 复制 `backend/src/XiHan.BasicApp.Maguire/` 与 `frontend/src/modules/maguire/` 到目标宿主。
2. 在目标宿主的 `MenuDirectories` / `BuiltInMenus` / 多语言包中登记 `MaguireControl`、`MaguireDataApi`、`MaguireOps` 三个分组目录（`运行总览` 挂载在顶层 `directory: null`）。
3. 在宿主 `HostModules`、`BasicAppHost`（`UseFeature<MaguireFeature>()`）、`BasicAppOpenApi` 与 `.slnx` 中注册。
4. 运行 `contracts export` 与 `pnpm gen:contracts`，即可自动复用目标宿主的登录、JWT、RBAC、多租户、审计、通知、Webhook 与 SignalR。

### 常用构建与契约生成命令

```bash
# 后端 Release 构建（需确保 DOTNET_ROOT 指向 .NET 11 SDK）
dotnet build Maguire.Platform/backend/XiHan.BasicApp.slnx -c Release

# 导出后端契约并生成前端强类型客户端
dotnet run --project Maguire.Platform/backend/src/XiHan.BasicApp.Host -c Release --no-build -- \
  contracts export --out "$PWD/Maguire.Platform/frontend/contracts"

cd Maguire.Platform/frontend
pnpm gen:contracts
pnpm test modules/maguire
pnpm check
pnpm build
```
