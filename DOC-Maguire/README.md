# Maguire.Platform 中文文档导航（DOC-Maguire）

> **适用版本**：`.NET 11`（`net11.0` / `C# 15.0`）｜**前端可视化引擎**：零依赖原生 `@xihan-ui/viz`｜**模块形态**：Tier-3 可插拔能力包 `XiHan.BasicApp.Maguire`（17 组资源 / **102 个 HTTP 操作** / 29 个权限码 / 15 张 `mg_` 表 / **11 个精简页面**）  
> **目录约定**：所有 Maguire 平台中文实战文档统一放在本目录 `DOC-Maguire/` 下，**绝对不要修改上游 XiHan 底座自带的 `docs/` 目录**。

---

## 一、为什么单独维护 `DOC-Maguire/`

`Maguire.Platform` 基于剥离精简后的 `XiHan.BasicApp` 企业底座构建。上级目录的 `docs/` 属于上游框架通用文档与历史演进记录（保留不删不改）；而本目录 `DOC-Maguire/` 专门服务于 **Maguire 分布式爬虫管控台与 B2B 数据商业交付业务**，确保：

1. **边界清晰**：后续同步上游 `XiHan.BasicApp` 更新时，不会与 Maguire 业务手册发生文件冲突。
2. **口径一致**：所有端口、页面结构（顶层 `运行总览` + 3 分组共 **11 页**）、操作按钮、配置项、权限码、操作数（**102 个 `mg-*` HTTP 操作**，含 `mg-cluster.rebalance` 与 `mg-runs.update-routing`）和示例/业务包边界均直接对照最新源码核验，绝不滞后。

---

## 二、文档清单

| 文档 | 内容摘要 | 推荐对象 |
|---|---|---|
| **[00-START-HERE.md](./00-START-HERE.md)** | **先看这篇（大白话版）**：一张图看懂本地 4 进程与**生产分布式部署拓扑**（远端采集机只需部署 `Maguire.Host --role Worker`）、日常操作 8 步闭环、顶层 `运行总览` + 3 分组共 **11 页**怎么选、通用示例包（`samples/`）与独立高考包（`../Maguire.Spiders.Gaokao/`）的边界与用法 | **所有人（强烈推荐首读）** |
| [01-QUICKSTART.md](./01-QUICKSTART.md) | 本地一键启动脚本（`start-local-stack.sh`）与分终端启动说明（`demo-relay.py` `18089` + `Maguire.Host` `5202`/`5203` + `XiHan.BasicApp.Host` `5200`/`5201` + Vite `4200`）、`superadmin` 登录与端到端采集/服务发布链路 | 首次体验者 / 实施人员 / QA |
| [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md) | 企业级实操手册：完整端到端日常 SOP（上传 `.spider` 包与内嵌文档 → 激活 → 引导式配置表单与批量 JSONL → HTTP 抓包 cURL·Python·C# 代码生成 + URL 解码 → 失败重放 → 调度计划 → 采集数据中文表头与 `valueMap` → 开放服务），以及逐页拆解全部 **11 个精简页面**（含 6 层 `02-quota` 配额图、3 页签集群节点、3 页签告警中心与 6 大预置发送通道） | 运营 / 爬虫工程师 / SRE / 商务交付 |
| [03-OPENAPI-CUSTOMER-INTEGRATION.md](./03-OPENAPI-CUSTOMER-INTEGRATION.md) | 外部客户接入 `/api/open/v1` 开放网关指南（`X-Maguire-Api-Key`、`Idempotency-Key`、三种模式、RFC 7807 错误码、限流配额与退费、cURL / Python / C# 示例） | 外部 B2B 客户 / 集成研发 |
| [04-ARCHITECTURE-AND-MODULES.md](./04-ARCHITECTURE-AND-MODULES.md) | `.NET 11` / `C# 15 Union` 升级现状、`@xihan-ui/viz` 原生图表、Tier-3 `XiHan.BasicApp.Maguire` 插件式架构（**102 个 HTTP 操作** / **29 个权限码** / **15 张 `mg_` 表** / **11 页**）、分布式部署模型（Platform 集中 1 套 + 远端纯 Worker）、空闲 CPU 退避与 `MaguireOptions` | 架构师 / 全栈开发者 |
| **[05-AI-AGENT-PLAYBOOK.md](./05-AI-AGENT-PLAYBOOK.md)** | **AI Agent 与运维操作手册**：11 页面职责速查、Platform API (`5200`) 全流程调用（登录、调度、02-quota 配额、6 大通知通道与 19 个 `{{var}}` 模板变量、测试发送、排空节点、数据字典导出）、分布式部署拓扑问答与前后端门禁命令 | AI Agent / SRE / 二开工程师 |

---

## 三、页面与业务包口径速览

### 菜单结构（共 11 页，精简收敛后的生产版导航）

- **顶层入口（无套壳目录，1 页）**：`运行总览 (/maguire/overview)`
- **数据采集（4 页）**：`爬虫管理 (/maguire/spiders)` · `运行记录 (/maguire/runs)` · `调度计划 (/maguire/plans)` · `采集数据 (/maguire/results)`
- **开放服务（3 页）**：`服务目录 (/maguire/services)` · `客户管理 (/maguire/clients)` · `调用监控 (/maguire/calls)`
- **系统运维（3 页）**：`集群节点 (/maguire/cluster)`（含服务器与分片 / 节点版本一致矩阵 / 多运行域接入） · `并发策略 (/maguire/resources)`（含 6 层 `02-quota` 实时 SVG 全景图 + 阻塞诊断与策略台账） · `告警中心 (/maguire/alerts)`（含异常预警 / 定时通知 / 6 大发送通道）

### 示例包与独立业务包边界

| 位置 | 包含内容 | 打包/导入方式 |
|---|---|---|
| `Maguire.Platform/samples/` | **8 个默认示例包**：3 个基础 HTTP 示例（`weather-forecast@1.1.3`、`gold-quote@1.1.3`、`fx-rates@1.1.3`）+ 1 分钟 24 城实时监控演示包（`global-pulse@1.0.2`）+ 2 个 Node.js 24+ 补环境示例包（`js-pure-sign@1.0.3`、`js-dom-challenge@1.0.3`，详阅 `Maguire.Framework/doc-Maguire/06-JS-SANDBOX-AND-NODE.md`）+ **2 个 Playwright 浏览器示例包**（`browser-snapshot@1.0.0`、`browser-dynamic-probe@1.0.0`，`manifestVersion: 2`、`requiredCapabilities: ["transport.playwright.v1"]`） | **空库启动不会自动导入示例包**。可运行 `bash Maguire.Platform/samples/pack-default.sh`（调官方 `Maguire.Host.dll pack`）与 `bash Maguire.Platform/samples/upload-default-samples.sh` 批量上传激活，或在「爬虫管理 → 上传制品包」拖拽上传 `samples/dist/*.spider` |
| `../Maguire.Spiders.Gaokao/` | 独立维护的掌上高考统一业务包 `maguire.gaokao`（当前 **`v1.1.1`**，含 140 详情字段 + 46 摘要字段全量审计入库，内嵌 `docs/` 与 `schemas/datasets.json`） | 执行 `bash Maguire.Spiders.Gaokao/pack.sh` 生成 `dist/maguire.gaokao-1.1.1.spider`，在「爬虫管理 → 上传制品包」拖拽上传 |

---

## 四、与 `Maguire.Framework/DOC-Maguire/` 的关系

| 维度 | `Maguire.Framework/DOC-Maguire/`（底座运行时） | `Maguire.Platform/DOC-Maguire/`（本目录，管控台与商业交付） |
|---|---|---|
| **关注点** | 如何运行 `Maguire.Host`、写 `.spider` 爬虫包、理解 Frontier/HRW/ALC/配额/CAS/Outbox/退避唤醒内核、多机分布式部署 Worker 与 `/v1` 控制面接口 | 如何使用 **11 页面**管控台、配置多运行域联邦、查库与导出数据字典、调 6 层 `02-quota` 配额、发布开放服务、管理 6 大预置通知通道 |
| **关键入口** | `01-QUICKSTART.md` · `02-ARCHITECTURE-AND-RUNTIME.md` · `03-SPIDER-SDK-GUIDE.md` · `04-HOST-API-AND-OPS.md` · `05-AI-AGENT-PLAYBOOK.md` | `00-START-HERE.md` · `01-QUICKSTART.md` · `02-OPERATION-MANUAL.md` · `03-OPENAPI-CUSTOMER-INTEGRATION.md` · `04-ARCHITECTURE-AND-MODULES.md` · `05-AI-AGENT-PLAYBOOK.md` |
| **示例资产** | 通用演示爬虫与 `.spider` 包构建规范 | 在控制台中接入运行域、上传运行通用示例包或独立业务包并完成服务绑定与授权 |

> **阅读建议**：只想快速上手操作平台，请先看 [00-START-HERE.md](./00-START-HERE.md)；要跑完整本地演示闭环，接着看 [01-QUICKSTART.md](./01-QUICKSTART.md)；要查阅全部 11 个页面与生产运维细节，请看 [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md)；让 AI Agent 接手操作或二次开发，直接读 [05-AI-AGENT-PLAYBOOK.md](./05-AI-AGENT-PLAYBOOK.md)。
