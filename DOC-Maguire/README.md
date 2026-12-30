# Maguire.Platform 中文文档导航（DOC-Maguire）

> **适用版本**：`.NET 11`（`net11.0` / `C# 15.0`）｜**前端可视化引擎**：零依赖原生 `@xihan-ui/viz`｜**模块形态**：Tier-3 可插拔能力包 `XiHan.BasicApp.Maguire`（17 组资源 / 92 个操作 / 29 个权限码 / 13 个页面）  
> **目录约定**：所有 Maguire 平台中文实战文档统一放在本目录 `DOC-Maguire/` 下，**不污染上游 XiHan 底座自带的 `docs/` 目录**。

---

## 一、为什么单独维护 `DOC-Maguire/`

`Maguire.Platform` 基于剥离精简后的 `XiHan.BasicApp` 企业底座构建。上级目录的 `docs/` 属于上游框架通用文档与历史演进记录（保留不删不改）；而本目录 `DOC-Maguire/` 专门服务于 **Maguire 分布式爬虫管控台与 B2B 数据商业交付业务**，确保：

1. **边界清晰**：后续同步上游 `XiHan.BasicApp` 更新时，不会与 Maguire 业务手册发生文件冲突。
2. **口径一致**：所有端口、页面结构（顶层 `运行总览` + 3 分组共 **13 页**）、操作按钮、配置项、权限码、操作数（**92 个 `mg-*` 操作**）和示例/业务包边界均直接对照最新源码核验，绝不滞后。

---

## 二、文档清单

| 文档 | 内容摘要 | 推荐对象 |
|---|---|---|
| **[00-START-HERE.md](./00-START-HERE.md)** | **先看这篇（大白话版）**：一张图看懂一键启动后 4 个进程各干嘛、日常操作 8 步闭环、顶层 `运行总览` + 3 分组共 **13 页**怎么选、通用示例包（`samples/`）与独立高考包（`../Maguire.Spiders.Gaokao/`）的边界与用法、最简排查表 | **所有人（强烈推荐首读）** |
| [01-QUICKSTART.md](./01-QUICKSTART.md) | 本地一键启动脚本（`start-local-stack.sh`）与分终端启动说明（`demo-relay.py` `18089` + `Maguire.Host` `5080`/`5081` + `XiHan.BasicApp.Host` `9780`/`9781` + Vite `9180`）、`superadmin` 登录、**13 页面**导览、跑通「通用示例包采集 → 数据集查库 → 服务绑定沙箱 → 商户 API Key 配额授权」全链路 | 首次体验者 / 实施人员 / QA |
| [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md) | 企业级实操手册：完整端到端日常 SOP（上传 `.spider` 包 → 激活 → 发起运行与 `sealInput` → 抓包复制 cURL/Python/C# → 失败瀑布图与 Dry-Run 批量重放 → 定时计划 → 采集数据集与数据字典导出 → 开放服务发布与授权），以及逐页拆解全部 **13 个页面** | 运营 / 爬虫工程师 / SRE / 商务交付 |
| [03-OPENAPI-CUSTOMER-INTEGRATION.md](./03-OPENAPI-CUSTOMER-INTEGRATION.md) | 外部客户接入 `/api/open/v1` 开放网关指南（`X-Maguire-Api-Key`、`Idempotency-Key`、三种模式、RFC 7807 错误码、限流配额与退费、cURL / Python / C# 示例） | 外部 B2B 客户 / 集成研发 |
| [04-ARCHITECTURE-AND-MODULES.md](./04-ARCHITECTURE-AND-MODULES.md) | `.NET 11` / `C# 15 Union` 升级现状、`@xihan-ui/viz` 原生图表、Tier-3 `XiHan.BasicApp.Maguire` 插件式架构（**92 个操作** / **29 个权限码** / **14 张 `mg_` 表** / **13 页**）、`SchemaPage` 与 `.agents/skills` 工作区规范、`MaguireOptions`、`IOwnedByTenant` 属主隔离及跨宿主嫁接/精简方法 | 架构师 / 全栈开发者 |

---

## 三、页面与业务包口径速览

### 菜单结构（共 13 页，对齐 Crawlab / Apify 心智）

- **顶层入口（无套壳目录）**：`运行总览 (/maguire/overview)`
- **数据采集（4 页）**：`爬虫管理 (/maguire/spiders)` · `运行与失败 (/maguire/runs)` · `定时计划 (/maguire/plans)` · `采集数据集 (/maguire/results)`
- **开放服务（3 页）**：`发布 API 服务 (/maguire/services)` · `商户与密钥授权 (/maguire/clients)` · `调用日志与对账 (/maguire/calls)`
- **集群运维（5 页）**：`节点与集群 (/maguire/cluster)` · `配额与域名策略 (/maguire/resources)` · `事件投递 (/maguire/deliveries)` · `告警中心 (/maguire/alerts)` · `运行域设置 (/maguire/runtimes)`

### 示例包与独立业务包边界

| 位置 | 包含内容 | 打包/导入方式 |
|---|---|---|
| `Maguire.Platform/samples/` | 3 个通用演示爬虫（`weather-forecast`、`gold-quote`、`fx-rates`，包版本 `1.1.1`，均含中文注释） | 位于 `samples/dist/*.spider`（或通过「爬虫管理 → 上传制品包」上传） |
| `../Maguire.Spiders.Gaokao/` | 独立维护的掌上高考统一业务包 `maguire.gaokao`（版本 `1.0.0`，含 `gaokao-schools`、`gaokao-scores`、`gaokao-majors` 3 个爬虫） | 执行 `bash Maguire.Spiders.Gaokao/pack.sh` 生成 `dist/maguire.gaokao-1.0.0.spider`，在「爬虫管理 → 上传制品包」拖拽上传 |

---

## 四、与 `Maguire.Framework/DOC-Maguire/` 的关系

| 维度 | `Maguire.Framework/DOC-Maguire/`（底座运行时） | `Maguire.Platform/DOC-Maguire/`（本目录，管控台与商业交付） |
|---|---|---|
| **关注点** | 如何运行 `Maguire.Host`、写 `.spider` 爬虫包、理解 Frontier/HRW/ALC/配额/CAS/Outbox 内核与 `/v1` 控制面接口 | 如何使用 **13 页面**（顶层 `运行总览` + 3 分组）管控台、配置多运行域联邦、查库与导出数据字典、发布开放服务、管理商户配额与告警 |
| **关键入口** | `01-QUICKSTART.md` · `02-ARCHITECTURE-AND-RUNTIME.md` · `03-SPIDER-SDK-GUIDE.md` · `04-HOST-API-AND-OPS.md` | `00-START-HERE.md` · `01-QUICKSTART.md` · `02-OPERATION-MANUAL.md` · `03-OPENAPI-CUSTOMER-INTEGRATION.md` · `04-ARCHITECTURE-AND-MODULES.md` |
| **示例资产** | 通用演示爬虫与 `.spider` 包构建规范 | 在控制台中接入运行域、上传运行通用示例包或独立业务包并完成服务绑定与授权 |

> **阅读建议**：只想快速上手操作平台，请先看 [00-START-HERE.md](./00-START-HERE.md)；要跑完整本地演示闭环，接着看 [01-QUICKSTART.md](./01-QUICKSTART.md)；要查阅全部 13 个页面与生产运维细节，请看 [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md)。
