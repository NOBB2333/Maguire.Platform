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
  http://127.0.0.1:4200  （Vite 前端网页）
            │
            ▼
  平台后端 XiHan.BasicApp.Host（HTTP 5200 / gRPC 5201）  ← 管账号、菜单、定时计划、告警、对外 API Key 网关
            │
            ▼
  爬虫引擎 Maguire.Host（HTTP 5202 / gRPC 5203）         ← 真正干活：派发异步任务、限流重试、写数据集与抓包
            │
            ▼
  本地中继 demo-relay.py（127.0.0.1:18089）              ← 可选：仅本地开发测试用（绕开 Fake-IP 代理）
```

| 进程 | 端口 | 日志位置 |
| --- | --- | --- |
| 本地中继 `demo-relay.py` | `127.0.0.1:18089` | `${TMPDIR:-/tmp}/maguire-local-logs/relay.log` |
| 爬虫运行时 `Maguire.Host` | HTTP `5202` / gRPC `5203` | `${TMPDIR:-/tmp}/maguire-local-logs/host.log` |
| 平台后端 `XiHan.BasicApp.Host` | HTTP `5200` / gRPC `5201` | `${TMPDIR:-/tmp}/maguire-local-logs/platform.log` |
| 前端控制台 Vite | `http://127.0.0.1:4200` | `${TMPDIR:-/tmp}/maguire-local-logs/vite.log` |

> **你只需要记住一个网址**：**`http://127.0.0.1:4200`**  
> 默认开发账号：**`superadmin`**　密码：**`SuperAdmin@123`**  
> 底层引擎健康检查：`http://127.0.0.1:5202/health/live` · 平台后端健康检查：`http://127.0.0.1:5200/health/live`

---

## 二、生产分布式部署怎么装？（非常重要！）

- **远端采集服务器（Worker × N 台）**：**只需要部署 `Maguire.Framework`（单进程 `Maguire.Host --role Worker`）**，通过 `--coordinator-grpc` 连主节点即可横向扩容，**不需要部署 `Maguire.Platform` 的后端或前端**！
- **控制调度主节点（Coordinator，1 台或双活）**：运行 `Maguire.Host --role Coordinator`（或 `--role All` 兼任 Worker），连接 PostgreSQL（默认一库搞定状态/数据集/180 天抓包/配额锁；超高并发可选 Redis/Garnet 互斥替代）。
- **管理平台与开放网关（`Maguire.Platform`）**：全网**只需集中部署 1 套**，在 **系统运维 → 集群节点 → 多运行域接入** 里纳管 1 个或多个 Maguire 集群。

> 空载省 CPU：Worker 空闲轮询 `15ms → 500ms` 指数退避、Coordinator 扫库 `50ms → 1000ms` 退避，有新任务立即 **0ms 唤醒**。

---

## 三、打开网页后，左侧菜单怎么认？（共 11 页）

菜单精简收敛为 **1 个顶层入口 + 3 个清晰分组，共 11 个页面**，顶部全局上下文栏支持运行域切换、目标租户筛选、UTC 时间窗及 **1 秒 / 5 秒 / 10 秒 / 30 秒 / 1 分钟** 自动刷新：

| 分组 | 页面 | 你什么时候点它？ |
| --- | --- | --- |
| **顶层入口** | **运行总览**（`/maguire/overview`） | 双平面等高均衡看板：在线节点、活动运行、近期失败、浏览器会话、未处理告警、自适应 `1m/5m/30m/60m` 趋势曲线、树状层次图、全宽数据集表与真实 0 调用态（`暂无调用`） |
| **数据采集（4 页）** | **爬虫管理**（`/maguire/spiders`） | 拖拽上传 `.spider` 制品包、查看制品包台账与**内嵌说明文档/附图**（Markdown + PNG/JPG/WebP，禁 `.svg`）；点进 Spider 激活/排空/卸载 |
| | **运行记录**（`/maguire/runs`） | 宽抽屉引导式配置表单 + 批量 JSONL 示例；看实时进度/任务分页/**HTTP 抓包（cURL·Python·C# 代码生成 + URL 解码）**；以及失败任务阶梯瀑布图与 Dry-Run 批量重放 |
| | **调度计划**（`/maguire/plans`） | 给爬虫设 Cron / 固定间隔定时任务，支持立即触发、启停与查看触发历史 |
| | **采集数据**（`/maguire/results`） | 左侧物理表目录 + 爬虫包筛选 + 数据字典导出 + 列全选/搜索 + **中文表头与 `valueMap` 字典翻译**；点行开溯源与抓包抽屉；顶栏切 `CAS 附件资产` |
| **开放服务（3 页）** | **服务目录**（`/maguire/services`） | 把采集能力发布成对外 `/api/open/v1/{code}` 接口，并用 TryIt 沙箱实测 |
| | **客户管理**（`/maguire/clients`） | 给外部客户建商户/应用、签发一次性明文 API Key、配日/月配额 |
| | **调用监控**（`/maguire/calls`） | 查外部 API 调用日志、6 阶段履约时间轴、异步作业与月度配额对账 |
| **系统运维（3 页）** | **集群节点**（`/maguire/cluster`） | **3 页签**：「服务器与分片」（4 核心 KPI + 服务器实时运维卡片 + 一键安全排空 + HRW 分片归属）、「节点版本一致矩阵」、「多运行域接入」 |
| | **并发策略**（`/maguire/resources`） | 实时执行实况条 + **6 层 `02-quota` 实时交互式 SVG 全景架构图**（含动态超卖验算）+ 可视化策略调整弹窗（无裸 `{}`）+ 阻塞诊断与策略台账 |
| | **告警中心**（`/maguire/alerts`） | **3 页签**：「异常预警」、「定时通知」、「发送通道」（默认自带 6 大通道：站内/飞书/钉钉/企微/PushPlus/邮件 SMTP，内置 19 个 `{{变量}}` 与 5 套平台卡片预设） |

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

- **通用演示示例（在 `Maguire.Platform/samples/`，共 8 个，空库启动不会自动导入）**：
  - 基础 HTTP 示例：`weather-forecast@1.1.3`（`maguire.samples.weather`）— 天气预报、`gold-quote@1.1.3`（`maguire.samples.gold-quote`）— 黄金报价、`fx-rates@1.1.3`（`maguire.samples.fx-rates`）— 汇率行情
  - 实时监控演示：`global-pulse@1.0.2`（`maguire.samples.global-pulse`）— 24 城平滑约 60 秒可观测执行
  - Node.js 24+ 补环境示例：`js-pure-sign@1.0.3`（零构建纯 JS）、`js-dom-challenge@1.0.3`（DOM 原型链预构建单文件）
  - **Playwright 浏览器示例**：`browser-snapshot@1.0.0`（浏览器渲染快照采集）、`browser-dynamic-probe@1.0.0`（动态页面渲染探针），`requiredCapabilities: ["transport.playwright.v1"]`；在「爬虫管理」运行能力列显示橙色 `Playwright` 徽章
  - 批量打包与导入：`bash Maguire.Platform/samples/pack-default.sh`（调官方 `Maguire.Host.dll pack`）与 `MAGUIRE_HOST_URL=http://127.0.0.1:5202 MAGUIRE_API_KEY=<key> bash Maguire.Platform/samples/upload-default-samples.sh`（不含高考等独立业务包）
- **掌上高考独立业务包（在仓库外侧同级目录 `../Maguire.Spiders.Gaokao/`）**：
  - 统一包 ID：**`maguire.gaokao`**（当前版本 **`1.1.1`**，基于 `Maguire.Sdk 1.1.1`，含 140 详情字段 + 46 摘要字段全量审计入库与内嵌 `docs/`）。
  - 打包方式：
    ```bash
    bash Maguire.Spiders.Gaokao/pack.sh
    # 生成：Maguire.Spiders.Gaokao/dist/maguire.gaokao-1.1.1.spider
    ```
  - 上传方式：打开 **数据采集 → 爬虫管理 → 上传制品包**，将 `dist/maguire.gaokao-1.1.1.spider` 拖拽上传并激活即可，无需把业务代码放进平台 `samples/` 目录。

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
| 网页打不开 `4200` | `${TMPDIR:-/tmp}/maguire-local-logs/vite.log` | 重新跑 `bash Maguire.Platform/samples/start-local-stack.sh` |
| 页面提示连不上运行时 / 节点离线 | 点 **集群运维 → 运行域设置** 探测连通性；或 `curl http://127.0.0.1:5202/health/live` | 检查 `host.log` 与 PostgreSQL `5432` 是否正常 |
| 任务一直处于 `Running` 不收尾 | 看 **运行与失败 → 运行记录** 是否还有新任务，以及是否封口输入流 | 一次性采集发起时勾选「封口输入流」（`"sealInput": true`） |
| 任务失败，报错 `198.18.x.x` / 禁止内网 IP | 本机开了 Fake-IP TUN 代理 | 本地演示加 `*BaseUrl` 走 `18089` 中继，正式采集切直连或放服务器 |
| 想看完整操作手册或外部接入指南 | 继续读 [01-QUICKSTART.md](./01-QUICKSTART.md) / [02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md) / [03-OPENAPI-CUSTOMER-INTEGRATION.md](./03-OPENAPI-CUSTOMER-INTEGRATION.md) | 覆盖全部 13 个页面、字段细节与 OpenAPI 网关规范 |
