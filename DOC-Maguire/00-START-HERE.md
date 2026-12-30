# 先看这一页！Maguire 极简使用与监控指南（大白话版）

> 如果觉得技术手册字太多、名词太绕，**只看这一页就够你每天启动平台、传爬虫包、跑任务、查抓包、看数据、给别人开接口**。

---

## 一、一键启动：4 个进程各干什么？

在仓库根目录直接执行：

```bash
bash Maguire.Platform/samples/start-local-stack.sh
```

按 `Ctrl+C` 会一起关闭全部 4 个进程。前提：本机 PostgreSQL（端口 `5432`）已启动。

```text
  你打开浏览器看的地方
  http://127.0.0.1:9180  （Vite 前端网页）
            │
            ▼
  平台后端 XiHan.BasicApp.Host（HTTP 9780 / gRPC 9781）  ← 管账号、菜单、定时计划、告警、对外 API Key 网关
            │
            ▼
  爬虫引擎 Maguire.Host（HTTP 5080 / gRPC 5081）         ← 真正干活：派发异步任务、限流重试、写数据集与抓包
            │
            ▼
  本地中继 demo-relay.py（127.0.0.1:18089）              ← 可选：仅本地开发测试用（绕开 Fake-IP 代理）
```

| 进程 | 端口 | 日志位置 |
| --- | --- | --- |
| 本地中继 `demo-relay.py` | `127.0.0.1:18089` | `${TMPDIR:-/tmp}/maguire-local-logs/relay.log` |
| 爬虫运行时 `Maguire.Host` | HTTP `5080` / gRPC `5081` | `${TMPDIR:-/tmp}/maguire-local-logs/host.log` |
| 平台后端 `XiHan.BasicApp.Host` | HTTP `9780` / gRPC `9781` | `${TMPDIR:-/tmp}/maguire-local-logs/platform.log` |
| 前端控制台 Vite | `http://127.0.0.1:9180` | `${TMPDIR:-/tmp}/maguire-local-logs/vite.log` |

> **你只需要记住一个网址**：**`http://127.0.0.1:9180`**  
> 默认开发账号：**`superadmin`**　密码：**`SuperAdmin@123`**  
> 底层引擎健康检查：`http://127.0.0.1:5080/health/live` · 平台后端健康检查：`http://127.0.0.1:9780/health/live`

---

## 二、打开网页后，左侧菜单怎么认？（共 13 页）

菜单对齐 Crawlab / Apify 的极简心智：**1 个顶层入口 + 3 个清晰分组，共 13 个页面**，没有多余套壳目录：

| 分组 | 页面 | 你什么时候点它？ |
| --- | --- | --- |
| **顶层入口** | **运行总览**（`/maguire/overview`） | 一眼看整体健不健康：在线节点、活动运行、近期失败、未处理告警、产出汇总、24h API 调用 |
| **数据采集（4 页）** | **爬虫管理**（`/maguire/spiders`） | 直接**拖拽上传 `.spider` 制品包**、查看「制品包台账」（自动同步 Runtime 版本）；点进 Spider 切「契约与版本」原地激活/排空/卸载，切「运行与计划」看历史与计划 |
| | **运行与失败**（`/maguire/runs`） | Tab 1 看运行漏斗、SSE 实时日志、Tasks/Workers、**HTTP 抓包轨迹（一键复制 cURL / Python / C#）**；Tab 2 排查失败任务（真实 `[startMs, endMs]` 阶梯瀑布图 + HTTP 抓包 + Dry-Run 批量重放） |
| | **定时计划**（`/maguire/plans`） | 给爬虫设 Cron / 固定间隔定时任务，支持立即触发、启停与查看触发历史 |
| | **采集数据集**（`/maguire/results`） | **像 DBeaver 一样查库**：顶部看库概览与 **`导出数据字典 ▾`**，左侧按爬虫包筛选表并看行数与物理大小，右侧导出 CSV/JSONL 或开 `SQL 查库` 弹窗；点任意行开 **`数据溯源与抓包`** 抽屉（字段 JSON + 内联 HTTP 抓包与代码复制）；顶栏可切 `CAS 附件资产` |
| **开放服务（3 页）** | **发布 API 服务**（`/maguire/services`） | 把采集能力发布成对外 `/api/open/v1/{code}` 接口，并用 TryIt 沙箱实测（含违禁字段拦截） |
| | **商户与密钥授权**（`/maguire/clients`） | 给外部客户建商户/应用、签发一次性明文 API Key、配日/月配额与快速接入片段 |
| | **调用日志与对账**（`/maguire/calls`） | 查外部 API 调用日志、6 阶段履约时间轴、异步作业与月度配额对账 |
| **集群运维（5 页）** | **节点与集群**（`/maguire/cluster`） | 看节点遥测、HRW 分片拓扑与安全排空（Safe Drain），以及「节点 × 制品版本」2D 矩阵与漂移告警 |
| | **配额与域名策略**（`/maguire/resources`） | 看五阶段实时负载与九维并发配额，维护域名白名单、单域并发上限与 `TenantSecretVault` 密钥引用 |
| | **事件投递**（`/maguire/deliveries`） | 管 Webhook/MQ 事件订阅与 Outbox 投递重放 |
| | **告警中心**（`/maguire/alerts`） | 配告警规则，确认/解决告警事件 |
| | **运行域设置**（`/maguire/runtimes`） | 接入并探测多个联邦 `Maguire.Host` 运行域（连通性探测与能力协商） |

---

## 三、日常操作 8 步标准闭环

1. **上传 `.spider` 包**：点 **数据采集 → 爬虫管理** → 工具栏点 **「上传制品包」**，把 `.spider` 文件拖进 `XhFileUploadDropzone` 区域上传。
2. **激活版本**：点工具栏 **「制品包台账」**（自动同步 Runtime 版本）或点开对应 Spider → **「契约与版本」** Tab，将新版本原地**激活**（需要下线旧版时先**排空**再**卸载**）。
3. **发起运行**：在 **爬虫管理** 操作契约里点运行，或在 **运行与失败** 点 **「发起运行」**，填入 JSON 参数；**一次性跑完务必勾选「封口输入流」**（或在参数中传 `"sealInput": true`），子任务全部完成后运行状态才会自动变为 `Succeeded`。
4. **实时监控与抓包**：在 **运行与失败 → 运行记录** 点开目标 `runId`，看漏斗计数、SSE 实时日志、Tasks/Workers；切到 **HTTP 抓包轨迹** 查看真实请求/响应，并一键复制 **cURL / Python / C#** 复现代码。
5. **失败排查与重放**：切到 **运行与失败 → 失败任务与受控重放**，点开失败条目看 **真实 `[startMs, endMs]` 阶梯瀑布图** 与 HTTP 抓包；批量勾选后通过底部浮条先做 **Dry-Run 预演屏障**，填写原因后再安全重放，不用整批重跑。
6. **配置定时计划**：到 **数据采集 → 定时计划** 新建 Cron 或固定间隔计划，支持随时「立即触发」、启停及核查触发历史。
7. **查库与导出数据字典**：到 **数据采集 → 采集数据集**，左侧可**按爬虫/制品包筛选**并实时搜表名，顶部可点 **`导出数据字典 ▾`**（支持按当前筛选包或单表导出 Markdown `.md` / Excel UTF-8 BOM CSV `.csv` / JSON `.json`）；右侧支持 `导出 CSV / JSONL`、`SQL 查库`，点击任意行可查看 **`数据溯源与抓包`**。
8. **开放 API 与授权**：如果需要把数据开放给外部系统，依次使用 **开放服务 → 发布 API 服务**、**商户与密钥授权**、**调用日志与对账**。

---

## 四、示例爬虫 vs 你的独立高考爬虫（目录边界说明）

为了保持平台仓库干净通用，**演示示例**与**业务爬虫**严格分离：

- **通用演示示例（在 `Maguire.Platform/samples/`）**：仅包含 3 个通用示例爬虫（均含中文注释，包版本 `1.1.1`）：
  - `weather-forecast`（`maguire.samples.weather`）— 天气预报
  - `gold-quote`（`maguire.samples.gold-quote`）— 黄金报价
  - `fx-rates`（`maguire.samples.fx-rates`）— 汇率行情
- **掌上高考独立业务包（在仓库外侧同级目录 `../Maguire.Spiders.Gaokao/`）**：
  - 统一包 ID：**`maguire.gaokao`**（版本 `1.0.0`，基于 `Maguire.Sdk 1.1.1`），包含 3 个全异步扇出爬虫：`gaokao-schools`（`schools.crawl` / `schools.detail`）、`gaokao-scores`（`scores.crawl`）、`gaokao-majors`（`majors.crawl`）。
  - 打包方式：
    ```bash
    bash Maguire.Spiders.Gaokao/pack.sh
    # 生成：Maguire.Spiders.Gaokao/dist/maguire.gaokao-1.0.0.spider
    ```
  - 上传方式：打开 **数据采集 → 爬虫管理 → 上传制品包**，将 `dist/maguire.gaokao-1.0.0.spider` 拖拽上传并激活即可，无需把业务代码放进平台 `samples/` 目录。

### 触发一次高考采集（JSON 入参示例）

- **真正跑线上接口（推荐，`years` / `provinceCodes` / `schoolIds` 均支持在线覆盖）**：
  ```json
  {
    "years": [2025],
    "schoolIds": [140, 31, 60],
    "provinceCodes": ["33"],
    "maxPages": 1,
    "sealInput": true
  }
  ```
- **如需个人 `User-Sign` 或自定义签名密钥**：先在 **集群运维 → 配额与域名策略 → 域名与并发策略**（或 `TenantSecretVault`）托管密钥，然后在参数里传 `"userSignSecretRef": "gaokao/user-sign"`、`"signKeySecretRef": "gaokao/sign-key"`，源码绝不硬编码个人凭据。
- **本机调试走 `18089` 中继（防 Fake-IP 拦截）**：仅在本地演示时附加 `"scoresApiBaseUrl": "http://127.0.0.1:18089/gaokao/scores"`（学校爬虫对应 `"apiBaseUrl": "http://127.0.0.1:18089/gaokao"`、`"staticBaseUrl": "http://127.0.0.1:18089/gaokao/static"`）。

> **提示**：如果电脑开着 Clash/Surge Fake-IP TUN 代理（DNS 解析成 `198.18.x.x`），引擎安全策略会拦截它（防 SSRF）；正式采集请将目标域名切直连或在服务器部署运行。

---

## 五、服务是不是活着？最快排查表

| 现象 | 一眼看哪里 | 怎么办 |
| --- | --- | --- |
| 网页打不开 `9180` | `${TMPDIR:-/tmp}/maguire-local-logs/vite.log` | 重新跑 `bash Maguire.Platform/samples/start-local-stack.sh` |
| 页面提示连不上运行时 / 节点离线 | 点 **集群运维 → 运行域设置** 探测连通性；或 `curl http://127.0.0.1:5080/health/live` | 检查 `host.log` 与 PostgreSQL `5432` 是否正常 |
| 任务一直处于 `Running` 不收尾 | 看 **运行与失败 → 运行记录** 是否还有新任务，以及是否封口输入流 | 一次性采集发起时勾选「封口输入流」（`"sealInput": true`） |
| 任务失败，报错 `198.18.x.x` / 禁止内网 IP | 本机开了 Fake-IP TUN 代理 | 本地演示加 `*BaseUrl` 走 `18089` 中继，正式采集切直连或放服务器 |
| 想看完整操作手册或外部接入指南 | 继续读 [01-QUICKSTART.md](./01-QUICKSTART.md) / [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md) / [03-OPENAPI-CUSTOMER-INTEGRATION.md](./03-OPENAPI-CUSTOMER-INTEGRATION.md) | 覆盖全部 13 个页面、字段细节与 OpenAPI 网关规范 |
