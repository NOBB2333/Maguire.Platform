# Maguire.Platform 中文文档导航（DOC-Maguire）

> **适用版本**：`.NET 11`（`net11.0` / `C# 15.0`）｜**前端可视化引擎**：零依赖原生 `@xihan-ui/viz`｜**模块形态**：Tier-3 可插拔能力包 `XiHan.BasicApp.Maguire`  
> **目录约定**：所有 Maguire 平台中文实战文档统一放在本目录 `DOC-Maguire/` 下，**不污染上游 XiHan 底座自带的 `docs/` 目录**。

---

## 一、为什么单独维护 `DOC-Maguire/`

`Maguire.Platform` 基于剥离精简后的 `XiHan.BasicApp` 企业底座构建。上级目录的 `docs/` 属于上游框架通用文档与历史演进记录（包括原有的架构基线文档，已保留不删不改）；而本目录 `DOC-Maguire/` 专门服务于 **Maguire 分布式爬虫管控台与 B2B 数据商业交付业务**，确保：

1. **边界清晰**：后续同步上游 `XiHan.BasicApp` 更新时，不会与 Maguire 业务手册发生文件冲突。
2. **口径一致**：所有端口、页面分组、操作按钮、配置项、权限码和当前已实现边界均直接对照最新源码核验，避免误导。

---

## 二、文档清单

| 文档 | 内容摘要 | 推荐对象 |
|---|---|---|
| [01-QUICKSTART.md](./01-QUICKSTART.md) | 本地一键启动全套栈（`Maguire.Host` `5080`/`5081` + `XiHan.BasicApp.Host` `9780`/`9781` + Vite `9180` + 示例中继 `18089`）、`superadmin` 登录、**4 分组 16 页面**导览、跑通从「采集天气/黄金/汇率」到「服务绑定沙箱与商户 API Key 配额授权」的全链路 | 首次体验者 / 实施人员 / QA |
| [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md) | 企业级实操手册：逐分组拆解全部 16 个页面的用途、核心字段含义、关键操作与安全护栏（接入 Runtime、Spider 目录与内嵌计划、制品包热插拔矩阵、运行中心与乐观锁、Cronos 调度、死信 Dry-Run 重放、数据源密钥库、CAS 资产、服务绑定与 TryIt 沙箱、商户→应用→一次性明文 Key→配额授权、调用对账、Outbox、HRW/Safe Drain、九维配额、告警处置） | 运营 / 爬虫工程师 / SRE / 商务交付 |
| [`03-OPENAPI-CUSTOMER-INTEGRATION.md`](./03-OPENAPI-CUSTOMER-INTEGRATION.md) | 外部客户接入 `/api/open/v1` 开放网关指南（`X-Maguire-Api-Key`、`Idempotency-Key`、三种模式、RFC 7807 错误码、限流配额与退费、curl/Python/C# 示例） | 外部 B2B 客户 / 集成研发 |
| [04-ARCHITECTURE-AND-MODULES.md](./04-ARCHITECTURE-AND-MODULES.md) | 整合现有 `.NET 11` / `C# 15 Union` 迁移规划与模块化指南的核心内容：升级现状与缺失 Union 特性清单、`@xihan-ui/viz` 原生图表选型、Tier-3 `XiHan.BasicApp.Maguire` 插件式架构、`mg_*` 表族、配置开关、`IOwnedByTenant` 属主隔离及跨宿主嫁接/精简方法 | 架构师 / 全栈开发者 |

---

## 三、与 `Maguire.Framework/DOC-Maguire/` 的关系

两个仓库的 `DOC-Maguire/` 互为上下游，分工明确：

| 维度 | `Maguire.Framework/DOC-Maguire/`（底座运行时） | `Maguire.Platform/DOC-Maguire/`（本目录，管控台与商业交付） |
|---|---|---|
| **关注点** | 如何运行 `Maguire.Host`、写 `.spider` 爬虫包、理解 Frontier/HRW/ALC/配额/CAS/Outbox 内核与 `/v1` 控制面接口 | 如何部署与使用 4 分组 16 页面管控台、配置多运行域联邦、管理数据源/服务绑定/商户配额/告警与模块嫁接 |
| **关键入口** | `01-QUICKSTART.md` · `02-ARCHITECTURE-AND-RUNTIME.md` · `03-SPIDER-SDK-GUIDE.md` · `04-HOST-API-AND-OPS.md` | `01-QUICKSTART.md` · `02-OPERATION-MANUAL.md` · `04-ARCHITECTURE-AND-MODULES.md`（`03` 预留） |
| **示例资产** | 直接引用本仓库 `samples/` 中的 `weather-forecast`、`gold-quote`、`fx-rates` 源码与 `.spider` 包 | 在控制台中接入运行域、安装运行这 3 个示例包并完成服务绑定与授权 |

> **阅读建议**：如果您只想用界面操作平台，直接从 [01-QUICKSTART.md](./01-QUICKSTART.md) 开始；如果您还需要开发新的爬虫包或排查运行时底层故障，请同步查阅 `Maguire.Framework/DOC-Maguire/03-SPIDER-SDK-GUIDE.md` 与 `04-HOST-API-AND-OPS.md`。
