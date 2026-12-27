来源：https://basicapp.docs.xihanfun.com/NET11-UNION-AND-MAGUIRE-ARCHITECTURE

# Maguire.Platform — .NET 11、C# 15 Union 特性迁移与模块化架构文档

> **文档状态**：生效基线（随独立 `Maguire.Platform` 仓库建立）  
> **目标运行时**：`.NET 11`（`net11.0` / `C# 15.0`），**不做 `.NET 10` 向下兼容**。

---

## 一、为什么直接上 `.NET 11`（不兼容 `.NET 10`）

1. **与 `Maguire.Framework` 运行时底座统一**：`Maguire.Framework`、`Maguire.Abstractions`、`Maguire.Sdk` 全部以 `net11.0` + `LangVersion 15.0` 构建。`Maguire.Platform` 直接跑在 `net11.0` 上，可零摩擦消费 `Maguire.Abstractions` / `Maguire.Sdk`，无需任何多目标妥协或降级适配层。
2. **明确锁定 C# 15 / .NET 11 Union 特性路线**：C# 15 原生 **Union（判别联合类型）** 非常适合表达爬虫控制面和开放 API 的严格状态机、可穷举结果集与错误分支。宁可现在就站在 `net11.0` 入口上，也绝不为旧的 `.NET 10` 生态牺牲后续统一演进空间。

---

## 二、当前上游底座（`XiHan.Framework 5.4.0`）缺失 `.NET 11` / Union 特性的盘点

目前 `Maguire.Platform` 复用了干净剥离后的 `XiHan.BasicApp` 通用企业底座（身份认证、JWT、多租户、动态 RBAC、字段级安全、审计、多渠道通知、Redis/RabbitMQ、SignalR、Outbox、入站/出站 Webhook、开放平台、AI、前端 `@xihan-ui/*` 与契约生成器）。

**重要现状说明**：上游 `XiHan.Framework` 当前发布的 NuGet 包版本（`5.4.0`）仍以 `net10.0` 编译发布，因此在 `XiHan.BasicApp` 的 Tier 0–2 底座代码以及操作契约管道中，**目前缺失 `.NET 11` / C# 15 Union（判别联合）特性**：

| 涉及位置 | 当前 `XiHan.Framework 5.4.0` (`net10.0`) 写法 | 缺失的 `.NET 11` / C# 15 Union 能力 | 后续升级到 `.NET 11` 后的统一改造目标 |
|---|---|---|---|
| **操作结果与错误值** (`XiHan.Framework.Primitives.Result<T>` / `Error`) | 传统泛型包装类 + `IsSuccess` / `TryGetValue` / `Error!` 判空分支 | 缺乏编译器级穷举检查（Exhaustiveness Checking）的原生 Union 返回值，容易漏判分支或出现 `Error!` 叹号压制 | 统一升级为 C# 15 Union 判别联合（如 `Result<TValue, TError>` 或 `union OperationOutcome<T>`），通过 `switch` 表达式做编译期穷举校验 |
| **多态操作响应**（如同步 200 结果 vs 异步 202 Accepted 作业 vs 降级 503） | 依靠可空字段并存的大 DTO（多个字段互斥为 `null`）或运行时 `object` 分发 | 缺少原生 Union DTO，OpenAPI `oneOf` 无法直接从 C# 类型系统无损推导 | 使用 C# 15 `union` 声明互斥响应变体，配合源生成 `System.Text.Json` 与 OpenAPI `oneOf` 生成精确前后端 TypeScript 联合类型 |
| **爬虫 Run / Task / Webhook / API 履约事件信封** | 字符串 `Kind` 鉴别符 + 弱类型 `PayloadJson`（前后端需手工约定结构） | 缺少编译期类型安全的判别联合事件模型 | 统一收敛为强类型 Union 事件模型（`RunStateEvent` / `DeliveryEvent` / `FulfillmentStageEvent`），消除运行时 JSON 猜字段 |
| **Runtime 能力协商与降级结果**（`Complete` vs `Partial` vs `LegacyIdOnly` vs `Unsupported`） | 标志位枚举 + 可空计数并存，调用方容易把 `Partial` 的空值误当成 `0` | 缺少把“覆盖状态 + 对应合法负载”绑定在一起的 Union 类型 | 以 Union 类型强制区分 `CompleteSnapshot` / `PartialSnapshot(MissingWorkers)` / `UnsupportedCapability`，从类型层面杜绝虚假统计 |
| **Maguire 内部契约与 `XiHan.BasicApp.Contracts` 桥接** | 当前 `XiHan.BasicApp.Maguire` 新增代码已在 `net11.0` + `C# 15.0` 下编译，但跨过 `IOperation<TReq, TRes>` 边界时仍须遵循 `XiHan.Framework.Primitives.Result<T>` | 无法在操作边界直接暴露 C# 15 Union | **过渡约定**：在 `XiHan.BasicApp.Maguire` 内部领域层与服务层**优先按 Union / 强判别语义设计边界**；待上游 `XiHan.Framework` 升级至 `.NET 11` 后，统一收口替换操作边界与底座 `Result<T>` |

> **升级跟踪触发条件**：一旦 `XiHan.Framework` 发布原生 `net11.0` 版本（支持 C# 15 Union 管道与源生成 JSON/OpenAPI `oneOf`），按上表 5 项一次性执行全局统一迁移，不保留双轨兼容代码。

---

## 三、前端图表与可视化选型结论（已实测确认：全站原生 `@xihan-ui/viz`）

已直接核查 `frontend/node_modules/.pnpm/@xihan-ui+viz@6.3.2` 的包清单与 `.d.ts` 声明，结论完全打消顾虑：
- **`@xihan-ui/viz@6.3.2` 的 `"dependencies": {}`（纯零依赖原生自研引擎，完全不是基于 ECharts 二次封装）**，原生支持 **SVG + Canvas 自动混合渲染**、LTTB/峰值降采样、OKLab/OKLCH 色彩与 WCAG 无障碍表格。
- **`@xihan-ui/vue` 原生内置 9 大完整图表家族**，已经 100% 覆盖爬虫控制台全部 **8 大生产级核心可视化**，无需再引入任何有商业许可风险的第三方图表库（也不引入 Highcharts 或 ECharts，同时严格遵守 `AGENTS.md` 单一组件库规范）：
  1. `XhCartesianChart*`（折线 / 柱状 / 面积 / 堆叠 / **原生 `waterfall` 瀑布图** / 区间柱 / 直方图 / 散点气泡 / 箱线小提琴 / `ZoomSlider` 缩放滑块 / `brush` 框选 / 流式 `follow`）→ 用于**动态任务增长与消化趋势+ETA**、**单任务执行耗时分解瀑布图**、**多维资源阻塞分析**、**统一采集产出趋势**；
  2. `XhHeatmap*`（`matrix` / `calendar` / `month`、`sequential`/`diverging`、点击下钻 `onDatumPress`）→ 用于**任务等待年龄热力图**、**Worker×制品版本 2D 矩阵**、**HRW 分片归属矩阵**；
  3. `XhGraphChart*`（**交互式力导向 `force`** / `tree` / `radial-tree` / `circular` / `preset`、有向箭头、平移缩放）→ 用于 **Spider↔Run↔Worker 集群协同拓扑**；
  4. `XhFunnelChart*` & `XhSankeyChart*` → 用于 **Frontier 任务转化漏斗**、**API 6 阶段履约与数据流向**；
  5. `XhPieChart*`（环形 / 半圆、中心插槽）→ 用于**业务采集覆盖率**与状态占比；
  6. `XhHierarchyChart*`（Treemap / Sunburst / Icicle / Pack）、`XhRadarChart*`、`XhSparkline` → 用于存储占用分布与行内微趋势。

---

## 四、可插拔 Tier-3 模块化架构（“合可入母舰，分可独立交付”）

`Maguire.Platform` 已彻底剥离 `HeMaCup`、`Stocks`、`Personal`、`JudgeChat` 及一切个人数据与凭据，形成干净的企业级独立仓库。所有 Maguire 爬虫平台能力均以标准 **XiHan Tier-3 可选能力包**形式挂载：

```text
Maguire.Platform/
├─ backend/
│  ├─ src/
│  │  ├─ XiHan.BasicApp.{Contracts,Runtime}                # Tier 0 基础设施
│  │  ├─ XiHan.BasicApp.{Identity,Tenancy,Organization,Access} # Tier 1 身份/租户/RBAC
│  │  ├─ XiHan.BasicApp.{Settings,Files,Notification,Auditing,Realtime,Maintenance,OpenPlatform} # Tier 2 平台通用底座
│  │  ├─ XiHan.BasicApp.{Workbench,Workflow,Forms,Printing,Reporting,Chat,AI,Plugins,CodeGeneration} # Tier 3 通用可选模块
│  │  ├─ XiHan.BasicApp.Maguire/                           # ★ Tier 3 Maguire 爬虫统一控制面 & B2B 数据商业交付能力包
│  │  └─ XiHan.BasicApp.Host/                              # 宿主装配（BasicApp:Modules:Maguire:Enabled）
└─ frontend/
   └─ src/modules/
      └─ maguire/                                          # ★ 独立前端模块（菜单/权限全由后端下发，随开关热启停）
```

### 模块边界与数据隔离原则
- **公共能力零重复造轮子**：用户登录/JWT/Passkey、动态 RBAC、多租户、操作审计与 DiffLog、多渠道告警外发（`Notification`）、SignalR 跨实例实时推送（`Realtime`）、Redis 分布式缓存/锁、入站/出站 Webhook 队列与重放（`OpenPlatform`）、AI 助手与知识库、契约自动生成（`contracts export` + `pnpm gen:contracts`）全部直接复用 XiHan Tier 0–2 底座。
- **Maguire 能力包自包含**：
  - 所有数据库表采用独立前缀 `mg_`（并遵循 XiHan `[SugarTable]` / `[SugarColumn]` / 显式索引规范），不污染底座表结构。
  - 所有操作 ID 采用 `mg-<resource>.<action>`、权限码采用 `maguire.mg-<resource>.<action>`、错误码采用 `MAGUIRE_<KIND>_<NNN>`、页面统一归入 `MenuDirectories.MaguireControl` 与 `MenuDirectories.MaguireDataApi` 两大专属业务平面。
  - **随时可移植**：未来需要将爬虫平台塞进任何其他 XiHan 宿主，只需复制 `backend/src/XiHan.BasicApp.Maguire` + `frontend/src/modules/maguire` 并在宿主中打开 `BasicApp:Modules:Maguire:Enabled = true`；需要独立交付时，关闭或移除其他 Tier-3 包即可。
