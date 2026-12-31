# Maguire.Platform（马奎尔分布式采集管控与开放交付平台）

> **2027-01-01 | .NET 11 / C# 15 · Vue 3 · `@xihan-ui/viz` · Schema V14**
>
> 企业级统一爬虫运行时（[Maguire.Framework](https://github.com/NOBB2333/Maguire)）的集中管控台与 B2B OpenAPI 商业交付平台。以 Tier-3 可插拔能力包 `XiHan.BasicApp.Maguire`（**17 组资源 / 102 个 `mg-*` HTTP 操作 / 29 个权限码 / 15 张 `mg_` 表 / 11 个精简页面**）构建于开源企业底座 [XiHan.BasicApp](https://github.com/XiHanFun/XiHan.BasicApp) 之上。

---

## 核心定位：三层分布式部署模型

| 节点角色 | 需要部署的内容 | 说明 |
| --- | --- | --- |
| **远端采集服务器 × N** | **仅部署 `Maguire.Host --role Worker`** | **零 `Maguire.Platform` 依赖**；指定 `--worker-id`、`--zone`、`--coordinator-grpc` 后自动通过 gRPC `ListPartitions` 发现集群分片并由有界 HRW 自动均衡承接任务 |
| **控制调度主节点** | `Maguire.Host --role Coordinator`（或 `--role All`）+ **PostgreSQL 16** | 维护权威状态库、`datasets.tbl_*` 物理数据集表、180 天 `runtime.http_exchange` 抓包与每 5 秒自动 HRW 分片均衡 |
| **集中管控与交付平台** | **`Maguire.Platform` 前后端（全网只需 1 套）** | 集中联邦纳管 1..N 套 Maguire 运行域集群，提供采集治理与 B2B OpenAPI 对外交付双平面 |

---

## 分布式多机执行实景（并行 vs 定向隔离）

> 以下均为真实双节点（`worker-local-01` `cn-east` 负责分片 `#0, #3` + 纯 gRPC `worker-local-02` `cn-west` 负责分片 `#1, #2`）实跑截图，零模拟数据。

### 1. 两个节点一起跑（`AutoBalanced`） vs 分开跑（`PinnedWorkers`）

<table>
  <tr>
    <th width="50%">两个一起跑 · 全集群自动均衡（Run #1478）</th>
    <th width="50%">分开跑 · 指定节点定向隔离（Run #1479）</th>
  </tr>
  <tr>
    <td align="center"><a href="./DOC-Maguire/assets/cluster-dual-parallel.png"><img src="./DOC-Maguire/assets/cluster-dual-parallel.png" alt="双节点并行执行" /></a><br/><sub>两台 Worker 同时并行执行（<code>8/3</code> 与 <code>8/5</code>），底部实时连线同时指向两台节点</sub></td>
    <td align="center"><a href="./DOC-Maguire/assets/cluster-single-isolated.png"><img src="./DOC-Maguire/assets/cluster-single-isolated.png" alt="单节点定向隔离执行" /></a><br/><sub>仅 <code>worker-local-02</code>（<code>cn-west</code>）执行（<code>8/8</code>），<code>worker-local-01</code>（<code>cn-east</code>）空闲待命（<code>0/0</code>）</sub></td>
  </tr>
  <tr>
    <td align="center"><a href="./DOC-Maguire/assets/quota-dual-parallel.png"><img src="./DOC-Maguire/assets/quota-dual-parallel.png" alt="02-quota 双节点并行全景图" /></a><br/><sub><code>02-quota</code> 6 层实时配额全景图：<code>Run #1478 [全集群均衡]</code> 授权至双节点</sub></td>
    <td align="center"><a href="./DOC-Maguire/assets/quota-single-isolated.png"><img src="./DOC-Maguire/assets/quota-single-isolated.png" alt="02-quota 单节点定向全景图" /></a><br/><sub><code>02-quota</code> 6 层实时配额全景图：<code>Run #1479 [指定 1 台]</code> 仅下发 <code>worker-local-02</code></sub></td>
  </tr>
</table>

### 2. 发起任务分配策略、运行中热切路由与 10+ 节点扩容运维

<table>
  <tr>
    <th width="50%">发起采集运行：节点实时压力 + 3 模式路由</th>
    <th width="50%">运行详情：当前路由策略与 Frontier 漏斗</th>
  </tr>
  <tr>
    <td align="center"><a href="./DOC-Maguire/assets/runs-create-distributed.png"><img src="./DOC-Maguire/assets/runs-create-distributed.png" alt="发起采集运行分布式策略抽屉" /></a><br/><sub>直观查看各节点区域/分片/CPU/在途任务，按「全集群均衡 / 按区域 / 指定节点」发起</sub></td>
    <td align="center"><a href="./DOC-Maguire/assets/runs-detail-pinned.png"><img src="./DOC-Maguire/assets/runs-detail-pinned.png" alt="运行详情工作台" /></a><br/><sub><code>Run #1479</code> 显示 <code>指定采集节点: worker-local-02</code>、<code>执行节点 (1)</code> 与封口漏斗</sub></td>
  </tr>
  <tr>
    <th width="50%">运行中热调整分配策略（实时迁移队列）</th>
    <th width="50%">横向扩容向导（一键复制纯 Worker 启动命令）</th>
  </tr>
  <tr>
    <td align="center"><a href="./DOC-Maguire/assets/runs-hot-routing-modal.png"><img src="./DOC-Maguire/assets/runs-hot-routing-modal.png" alt="实时调整分配策略弹窗" /></a><br/><sub>不中断在途任务，原子迁移尚未执行的 <code>Ready/RetryWait</code> 任务至新目标节点分片</sub></td>
    <td align="center"><a href="./DOC-Maguire/assets/cluster-onboarding-wizard.png"><img src="./DOC-Maguire/assets/cluster-onboarding-wizard.png" alt="接入新采集节点向导" /></a><br/><sub>输入节点名/区域/并发/主控 gRPC 地址，生成 Linux/macOS 与 Docker 命令</sub></td>
  </tr>
</table>

<p align="center">
  <a href="./DOC-Maguire/assets/cluster-dense-table.png"><img src="./DOC-Maguire/assets/cluster-dense-table.png" width="90%" alt="集群高密度列表视图（适合 10-50+ 台节点）" /></a><br/>
  <sub><b>高密度列表视图</b>：支持关键词/区域/状态筛选，超过 8 台节点时自动切为紧凑运维表格，配合「立即均衡分片」与各节点分片占比条</sub>
</p>

---

## 11 个精简页面导航

- **顶层入口（1 页）**：`运行总览 (/maguire/overview)`
- **数据采集（4 页）**：`爬虫管理 (/maguire/spiders)` · `运行记录 (/maguire/runs)` · `调度计划 (/maguire/plans)` · `采集数据 (/maguire/results)`
- **开放服务（3 页）**：`服务目录 (/maguire/services)` · `客户管理 (/maguire/clients)` · `调用监控 (/maguire/calls)`
- **系统运维（3 页）**：`集群节点 (/maguire/cluster)` · `并发策略 (/maguire/resources)` · `告警中心 (/maguire/alerts)`（异常预警 / 定时通知 / 6 大预置发送通道与 19 个 `{{var}}` 模板编辑器）

---

## 快速导航与文档（`DOC-Maguire/`）

> 所有 Maguire 平台文档统一维护在 `DOC-Maguire/`，上游 `XiHan.BasicApp` 通用文档保留在 `docs/` 未做改动。

| 文档 | 说明 |
| --- | --- |
| [DOC-Maguire/00-START-HERE.md](./DOC-Maguire/00-START-HERE.md) | 入门总览、本地 4 进程与生产分布式部署拓扑、日常 8 步闭环 |
| [DOC-Maguire/01-QUICKSTART.md](./DOC-Maguire/01-QUICKSTART.md) | 一键启动脚本与分终端本地联调（`18089` / `5080·5081` / `9780·9781` / `9180`） |
| [DOC-Maguire/02-OPERATION-MANUAL.md](./DOC-Maguire/02-OPERATION-MANUAL.md) | 全部 11 个页面的企业级实操手册 |
| [DOC-Maguire/03-OPENAPI-CUSTOMER-INTEGRATION.md](./DOC-Maguire/03-OPENAPI-CUSTOMER-INTEGRATION.md) | 外部 B2B 客户接入 `/api/open/v1` 开放网关指南 |
| [DOC-Maguire/04-ARCHITECTURE-AND-MODULES.md](./DOC-Maguire/04-ARCHITECTURE-AND-MODULES.md) | `.NET 11` / `@xihan-ui/viz` / Tier-3 `XiHan.BasicApp.Maguire` 资产与配置清单 |
| [DOC-Maguire/05-AI-AGENT-PLAYBOOK.md](./DOC-Maguire/05-AI-AGENT-PLAYBOOK.md) | 面向 AI Agent 的 API 全流程模板（登录、分布式路由、重均衡、配额、6 通道通知） |

内置示例爬虫位于 [`samples/`](./samples/)（`weather-forecast`、`gold-quote`、`fx-rates`、`global-pulse`）；AI Agent 运维/开发技能位于 [`.agents/skills/`](./.agents/skills/)（`maguire-ops-and-deploy`、`maguire-spider-dev`）。

---

## 致谢与底座说明

本项目企业底座（多租户、RBAC/ABAC、工作流、消息通知、AI 中心、契约生成、XiHan.UI 组件库等）基于 [XiHanFun/XiHan.BasicApp](https://github.com/XiHanFun/XiHan.BasicApp)（[MIT License](./LICENSE)）演进并升级至 `.NET 11`，其原始文档见 [`docs/`](./docs/) 与 [XiHan.BasicApp 官方文档](https://basicapp.docs.xihanfun.com)。
