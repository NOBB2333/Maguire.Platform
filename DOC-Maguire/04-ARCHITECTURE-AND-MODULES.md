# 04 — 架构、.NET 11 升级现状与模块化指南

> 本文档汇总并更新了 `docs/NET11-UNION-AND-MAGUIRE-ARCHITECTURE.md` 与 `docs/MAGUIRE-MODULE-GUIDE.md` 的核心架构内容（**保留原上游文件不删不改**），并按当前代码真实状态校准了菜单 4 分组与 `MaguireOptions` 配置键名。

---

## 一、技术基线：全面升级 `.NET 11`（不兼容 `.NET 10`）

1. **与 `Maguire.Framework` 运行时零摩擦统一**：整个 `Maguire.Platform` 与 `Maguire.Framework` 统一运行在 **`net11.0` + `C# 15.0`** 上，可直接消费 `Maguire.Abstractions` / `Maguire.Sdk`（如示例爬虫工程 `samples/`），无需多目标降级适配。
2. **锁定 C# 15 / .NET 11 原生 Union（判别联合）演进路线**：判别联合非常契合爬虫控制面与开放 API 的严格状态机、互斥响应与可穷举错误分支。

### 上游底座（`XiHan.Framework 5.4.0`）当前缺失 `.NET 11` / Union 特性说明

由于复用的上游 `XiHan.Framework 5.4.0` NuGet 包目前仍以 `net10.0` 编译发布，Tier 0–2 底座与操作契约管道暂时缺失以下 `.NET 11` / C# 15 Union 能力：

| 涉及位置 | 当前 `XiHan.Framework 5.4.0` 写法 | 缺失的 C# 15 Union 能力 | 后续升级统一改造目标 |
|---|---|---|---|
| **操作结果与错误值**（`Result<T>` / `Error`） | 泛型包装类 + `IsSuccess` / `Error!` 判空 | 缺少编译期穷举检查（Exhaustiveness Checking） | 升级为原生判别联合 `Result<TValue, TError>` / `union OperationOutcome<T>` |
| **多态操作响应**（200 vs 202 vs 503） | 可空字段并存的大 DTO 或运行时分发 | 无法从类型系统无损推导 OpenAPI `oneOf` | 使用 C# 15 `union` 声明互斥变体，源生成 JSON/OpenAPI `oneOf` 与 TS 联合类型 |
| **Run / Task / Webhook / API 履约事件** | 字符串 `Kind` + 弱类型 `PayloadJson` | 缺少编译期类型安全的事件信封 | 收敛为强类型 Union 事件模型 |
| **Runtime 能力协商与降级结果** | 标志位枚举 + 可空计数并存 | 易把 `Partial` 的空值误当成 `0` | 用 Union 将“覆盖状态 + 对应合法负载”强绑定 |
| **`XiHan.BasicApp.Maguire` 契约桥接** | 内部已编译于 `net11.0`/`C# 15`，跨过 `IOperation<TReq, TRes>` 边界仍须返回 `Result<T>` | 无法在操作边界直接暴露 Union | 内部领域层优先按强判别语义设计；待上游升级后一次性切换，不留双轨代码 |

---

## 二、前端可视化引擎：全站零依赖原生 `@xihan-ui/viz`

经核查 `frontend/node_modules/.pnpm/@xihan-ui+viz@6.3.2`：
- **`"dependencies": {}`** —— 纯零依赖自研引擎，**不是 ECharts 二次封装**，无第三方图表库商业许可风险，也严守单一组件库规范。
- 原生支持 **SVG + Canvas 混合渲染**、LTTB/峰值降采样、OKLab/OKLCH 色彩与 WCAG 无障碍表格，自动适配明/暗色主题令牌。
- 已覆盖控制台全部 8 大核心可视化：
  1. `XhCartesianChart*`（折线 / 柱状 / 面积 / 堆叠 / **原生 `waterfall` 瀑布图** / 区间 / 散点 / `ZoomSlider`）→ 任务增长与消化趋势 + ETA、单任务 7 阶段耗时瀑布图、多维阻塞排行、产出与延迟趋势；
  2. `XhHeatmap*`（`matrix` / `calendar` / `month`、`onDatumPress` 下钻）→ 等待时长热力图、节点 × 制品版本 2D 矩阵、HRW 分片归属矩阵；
  3. `XhGraphChart*`（交互式力导向 `force` / 树 / 环形、平移缩放）→ Spider↔Run↔Worker 集群拓扑；
  4. `XhFunnelChart*` & `XhSankeyChart*` → Frontier 任务转化漏斗、API 6 阶段履约流向；
  5. `XhPieChart*`（环形 / 中心插槽）→ 运行域健康覆盖率与占比；
  6. `XhHierarchyChart*`、`XhRadarChart*`、`XhSparkline` → 存储分布与行内微趋势。

---

## 三、Tier-3 插件式模块化架构（“合可入母舰，分可独立交付”）

`Maguire.Platform` 彻底剥离了个人业务模块，形成干净的独立企业级仓库：

```text
Maguire.Platform/
├─ backend/src/
│  ├─ XiHan.BasicApp.{Contracts,Runtime}                                    # Tier 0 基础设施
│  ├─ XiHan.BasicApp.{Identity,Tenancy,Organization,Access}                 # Tier 1 身份/租户/RBAC
│  ├─ XiHan.BasicApp.{Settings,Files,Notification,Auditing,Realtime,Maintenance,OpenPlatform} # Tier 2 平台通用底座
│  ├─ XiHan.BasicApp.{Workbench,Workflow,Forms,Printing,Reporting,Chat,AI,Plugins,CodeGeneration} # Tier 3 通用可选模块
│  ├─ XiHan.BasicApp.Maguire/                                               # ★ Tier 3 Maguire 控制面与 B2B 交付包
│  └─ XiHan.BasicApp.Host/                                                  # 宿主装配（BasicApp:Modules:Maguire:Enabled）
└─ frontend/src/modules/
   └─ maguire/                                                              # ★ 独立前端模块（菜单/权限全由后端下发）
```

### `XiHan.BasicApp.Maguire` 核心资产清单（核验自源码）
- **14 张 `mg_` 前缀专属表**（不污染底座表）：
  `mg_runtime_connection`、`mg_data_source`、`mg_spider_package`、`mg_service_binding`、`mg_api_client`、`mg_api_application`、`mg_api_key`、`mg_api_grant`、`mg_quota_usage`、`mg_quota_ledger`、`mg_api_call_log`、`mg_metric_bucket`、`mg_alert_rule`、`mg_alert_incident`
- **16 组资源 / 84 个强类型操作（`mg-*`）**、**28 个细粒度权限码（`maguire.<resource>.read|manage`）**、**10 语言本地化文件**、**分钟级指标采样作业（`MaguireMetricSamplerJob`）**。
- **4 个菜单分组、16 个登记页面**（见 `MaguirePages.cs` 与 `MenuDirectories.cs`，较早期指南的 2 分组已细化为 4 分组）：
  - `MaguireWorkspace`（`custom.maguire-workspace`）：工作台（1 页）
  - `MaguireControl`（`custom.maguire-control`）：数据采集（7 页）
  - `MaguireDataApi`（`custom.maguire-data-api`）：开放服务（4 页）
  - `MaguireOps`（`custom.maguire-ops`）：系统运维（4 页）

---

## 四、属主隔离约定：`IOwnedByTenant`

在 XiHan 平台底座中（核验自 `XiHan.BasicApp.Contracts.Entities.IOwnedByTenant` 与 `TenantIds.Platform`）：
- **平台数据不实现 `IMultiTenant`**：当某类数据需要严格区分「属于平台本身」还是「属于某个具体租户」时，统一实现 `IOwnedByTenant` 接口并维护 `OwnerTenantId` 字段；**平台侧记录的 `OwnerTenantId` 固定为 `TenantIds.Platform`**。
- **租户隔离叠加 Runtime 归属保护**：
  - Platform 侧：通过 XiHan 身份/租户上下文、动态 RBAC（`maguire.<resource>.read|manage`）和 `IOwnedByTenant` 属主模型隔离平台与租户视图；
  - Runtime 侧（`Maguire.Framework` Schema V12）：通过 `CallerPrincipal` + `runtime.plan_ownership` / `events.subscription_ownership` 永久属主绑定与 fail-closed 校验，防止跨租户复用或窥探历史记录。

---

## 五、模块配置开关（核验自 `MaguireOptions.cs`）

> 早期 `docs/MAGUIRE-MODULE-GUIDE.md` 中提到的 `DefaultRequestTimeoutSeconds` 与 `MetricSamplingCron` 并非真实字段名；请以以下 `MaguireOptions.cs` 真实配置键为准：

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
      "SamplerCron": "* * * * *"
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

---

## 六、跨宿主嫁接与独立交付精简

### 嫁接到其他 XiHan 宿主
1. 复制 `backend/src/XiHan.BasicApp.Maguire/` 与 `frontend/src/modules/maguire/` 到目标宿主。
2. 在目标宿主的 `MenuDirectories` / `BuiltInMenus` / 多语言包中登记 `MaguireWorkspace`、`MaguireControl`、`MaguireDataApi`、`MaguireOps` 四个目录节点。
3. 在宿主 `HostModules`、`BasicAppHost`（`UseFeature<MaguireFeature>()`）、`BasicAppOpenApi` 与 `.slnx` 中注册。
4. 运行 `contracts export` 与 `pnpm gen:contracts`，即可自动复用目标宿主的登录、JWT、RBAC、多租户、审计、通知、Webhook 与 SignalR。

### 独立精简交付
在 `Maguire.Platform` 中关闭不需要的其他 Tier-3 开关（如 `Printing`、`Forms`、`Chat`、`CodeGeneration`）或从 `.slnx` 移除对应工程即可交付纯爬虫管控台。

### 常用构建与契约生成命令

```bash
# 后端 Release 构建（需确保 DOTNET_ROOT 指向 .NET 11 SDK）
dotnet build backend/XiHan.BasicApp.slnx -c Release

# 导出后端契约并生成前端强类型客户端
dotnet run --project backend/src/XiHan.BasicApp.Host -c Release --no-build -- \
  contracts export --out "$PWD/frontend/contracts"

cd frontend
pnpm gen:contracts
pnpm test modules/maguire
pnpm check
pnpm build
```
