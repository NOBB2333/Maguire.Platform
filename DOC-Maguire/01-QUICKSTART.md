# 01 — 全栈快速开始（Maguire.Platform）

本文档带你用本地开发环境一键或分终端启动完整 **Maguire 全栈**（运行时 + 控制面后端 + 前端控制台 + 示例中继），完成登录与 **13 页面**（顶层 `运行总览` + 3 分组）导览，并跑通从「上传并采集天气 / 黄金 / 汇率示例包」到「采集数据集查库」「服务绑定沙箱验证与商户配额授权」的端到端链路。

---

## 一、本地组件与端口规划

| 组件 | 推荐联调端口 | 默认日志路径（一键脚本） | 职责 |
|---|---|---|---|
| **示例本地中继** `samples/demo-relay.py` | `127.0.0.1:18089` | `${TMPDIR:-/tmp}/maguire-local-logs/relay.log` | 仅本地开发测试用：避免 Fake-IP TUN 代理触发 SSRF 拦截（`198.18.0.0/15`） |
| **运行时底座** `Maguire.Host` | HTTP `5202` / gRPC `5203` | `${TMPDIR:-/tmp}/maguire-local-logs/host.log` | 执行爬虫、调度 Cronos、管理 Frontier/CAS/Outbox、抓包轨迹与 `/v1` 接口 |
| **平台后端** `XiHan.BasicApp.Host` | HTTP `5200` / gRPC `5201` | `${TMPDIR:-/tmp}/maguire-local-logs/platform.log` | 身份认证、RBAC、多运行域代理、服务绑定、商户配额、开放网关与告警/指标作业 |
| **平台前端** Vite (`frontend/`) | `http://127.0.0.1:4200` | `${TMPDIR:-/tmp}/maguire-local-logs/vite.log` | 顶层 `运行总览` + 3 分组共 **13 个页面**的企业级控制台 |

前置依赖：**.NET 11 SDK**、**PostgreSQL 16**（平台库 `maguire_platform`、运行时库 `maguire_runtime`）、**Node.js + pnpm**、**Python 3**。

---

## 二、方式 A：一键启动全部 4 个进程（推荐）

在仓库根目录执行（前提：PostgreSQL `5432` 已启动，且已完成 `Maguire.Host` 与 `XiHan.BasicApp.Host` 的 Release 构建）：

```bash
bash Maguire.Platform/samples/start-local-stack.sh
```

脚本会依次拉起 `18089` 中继、`5202`/`5203` 运行时引擎（PostgreSQL `maguire_runtime`，管理员 Key 为 `mg-dev-admin-key`）、`5200`/`5201` 平台后端和 `4200` Vite 前端。按 **`Ctrl+C`** 即可一键优雅停止全部进程。

浏览器打开：`http://127.0.0.1:4200`。

---

## 三、方式 B：分终端启动（便于调试单个进程）

### 终端 1：示例本地中继（`18089`，本机开启 Fake-IP TUN 时必开）

```bash
cd Maguire.Platform
python3 samples/demo-relay.py
```

### 终端 2：运行时底座 `Maguire.Host`（`5202` / `5203`）

```bash
cd Maguire.Framework
export MAGUIRE_SECRET_MASTER_KEY="$(openssl rand -base64 32)"
export MAGUIRE_API_KEYS="mg-dev-admin-key=default:admin:runs:read,runs:write,tasks:read,tasks:write,spiders:read,spiders:write,plugins:read,plugins:write,plans:read,plans:write,failures:read,failures:write,cluster:read,cluster:write,resources:read,resources:write,results:read,results:write,assets:read,assets:write,events:read,events:write,secrets:read,secrets:write,metrics:read"

mkdir -p /tmp/maguire-dev/packages

# 最简 SQLite 调试模式（正式或使用数据库概览条时推荐 PostgreSQL maguire_runtime）
dotnet run --project host/Maguire.Host/Maguire.Host.csproj -c Release -- \
  --role All --storage Sqlite \
  --connection "Data Source=/tmp/maguire-dev/maguire.db;Mode=ReadWriteCreate;Cache=Shared" \
  --packages-root /tmp/maguire-dev/packages \
  --host 127.0.0.1 --port 5202 --grpc-port 5203 \
  --allow-loopback 127.0.0.1:18089 --allow-loopback-webhooks \
  --enable-js-sandbox \
  --playwright-executable /usr/bin/google-chrome \
  --print-ready-json
```

> 记住这里的 API Key（`mg-dev-admin-key`）和地址（`http://127.0.0.1:5202`），稍后在控制台 **集群运维 → 运行域设置** 填入。

### 终端 3：平台后端 `XiHan.BasicApp.Host`（`5200` / `5201`）

```bash
cd Maguire.Platform
dotnet run --project backend/src/XiHan.BasicApp.Host/XiHan.BasicApp.Host.csproj -c Release -- \
  --Kestrel:Endpoints:Http:Url=http://127.0.0.1:5200 \
  --Kestrel:Endpoints:Grpc:Url=http://127.0.0.1:5201 \
  --BasicApp:Modules:Maguire:Enabled=true
```

### 终端 4：平台前端 Vite（`4200`）

```bash
cd Maguire.Platform/frontend
pnpm install
VITE_PORT=4200 VITE_DEV_PROXY_TARGET=http://127.0.0.1:5200 pnpm dev --port 4200 --host 127.0.0.1
```

---

## 四、登录与 13 页面导览（顶层 `运行总览` + 3 分组）

### 默认开发管理员账号
- **用户名**：`superadmin`
- **初始密码**：`SuperAdmin@123`（来自 `appsettings.Development.json` 的 `BasicApp:Seed:SuperAdminPassword`）
- 首次登录后如系统提示修改密码，按指引完成即可。

### 菜单结构（对照 `MaguirePages.cs` 与 `MenuDirectories.cs`，共 13 页）

| 分组 | 页面名称 | 路由 | 一句话定位 |
|---|---|---|---|
| **顶层入口（无套壳目录）** | 运行总览 | `/maguire/overview` | 跨运行域 KPI、任务发现/完成趋势 + ETA、健康覆盖率、产出汇总 |
| **数据采集（4 页）** | 爬虫管理 | `/maguire/spiders` | 单视图 `SchemaPage`；工具栏直接拖拽上传制品包与打开「制品包台账」，点击 Spider 进 2-Tab 工作台 |
| **数据采集** | 运行与失败 | `/maguire/runs` | 双 Tab `SchemaPage`：运行记录（漏斗/SSE/抓包复制 cURL/Python/C#）+ 失败任务与受控重放（阶梯瀑布图 + Dry-Run 批量重放） |
| **数据采集** | 定时计划 | `/maguire/plans` | 独立纯 `SchemaPage`：Cron / 固定间隔计划、立即触发、启停与触发历史 |
| **数据采集** | 采集数据集 | `/maguire/results` | DBeaver 风格左右分栏库浏览器、按包筛选、库概览条、`导出数据字典 ▾`、`SQL 查库`、`数据溯源与抓包` 抽屉与 `CAS 附件资产` |
| **开放服务（3 页）** | 发布 API 服务 | `/maguire/services` | 纯 `SchemaPage` + TryIt 在线沙箱抽屉（真实 `/api/open/v1/{code}` cURL 与违禁字段拦截测试） |
| **开放服务** | 商户与密钥授权 | `/maguire/clients` | 纯 `SchemaPage` + 宽抽屉：应用 / 一次性明文 Key 签发 / 配额授权 / 快速接入 |
| **开放服务** | 调用日志与对账 | `/maguire/calls` | 紧凑 KPI + 可折叠趋势图 + 三 Tab `SchemaPage`（调用日志 / 异步作业 / 月度对账）+ 6 阶段履约时间轴 |
| **集群运维（5 页）** | 节点与集群 | `/maguire/cluster` | Tab 1 节点遥测、HRW 分片拓扑与 Safe Drain；Tab 2 节点 × 制品版本 2D 矩阵与漂移告警 |
| **集群运维** | 配额与域名策略 | `/maguire/resources` | Tab 1 五阶段实时负载与九维并发配额治理；Tab 2 域名与并发策略 `SchemaPage`（白名单/并发/`TenantSecretVault` 引用） |
| **集群运维** | 事件投递 | `/maguire/deliveries` | 事件订阅 + Outbox 双 Tab `SchemaPage` |
| **集群运维** | 告警中心 | `/maguire/alerts` | 告警事件 + 告警规则双 Tab `SchemaPage` |
| **集群运维** | 运行域设置 | `/maguire/runtimes` | 多运行域联邦连接 `SchemaPage`（连通性探测与能力协商） |

---

## 五、全链路实操：从「采集三件套」到「商户授权与沙箱验证」

### 步骤 1：接入本地 Runtime（`集群运维 → 运行域设置`）
1. 点击 **新增运行域**，填写：编码 `local-dev`、名称 `本地开发运行域`、BaseUrl `http://127.0.0.1:5202`、鉴权方式 `Bearer`、凭证 `mg-dev-admin-key`（若自行启动请填对应 Key）。
2. 保存后点击 **连通探测**，确认健康状态、存储引擎与能力协商结果正常。
3. 在顶部上下文栏选择具体运行域 `local-dev`（提示：「全部运行域」仅支持只读聚合，写操作前必须选中具体运行域）。

### 步骤 2：打包、上传并激活 8 个默认示例 `.spider` 包（`数据采集 → 爬虫管理`）
**空库启动不会自动导入示例包**。可一键使用官方打包与批量上传脚本（不含 `gaokao` 等独立业务包）：
```bash
bash Maguire.Platform/samples/pack-default.sh
MAGUIRE_HOST_URL=http://127.0.0.1:5202 MAGUIRE_API_KEY=mg-dev-admin-key \
  bash Maguire.Platform/samples/upload-default-samples.sh
```
也可以点击工具栏 **「上传制品包」**，通过 `XhFileUploadDropzone` 手动拖拽上传 `Maguire.Platform/samples/dist/` 下的 `.spider` 包：
- 基础 HTTP 示例：`maguire.samples.weather-1.1.3.spider`、`maguire.samples.gold-quote-1.1.3.spider`、`maguire.samples.fx-rates-1.1.3.spider`
- 实时监控演示：`maguire.samples.global-pulse-1.0.2.spider`
- Node.js 24+ 补环境示例（需 `--enable-js-sandbox`）：`maguire.samples.js-pure-sign-1.0.3.spider`、`maguire.samples.js-dom-challenge-1.0.3.spider`
- Playwright 浏览器示例（需本地 Chrome/Chromium 并按需传 `--playwright-executable`）：`maguire.samples.browser-snapshot-1.0.0.spider`、`maguire.samples.browser-dynamic-probe-1.0.0.spider`

> macOS 若未安装 Playwright 默认版本（如 `1259`），可将 `--playwright-executable` 指向已有的 `Google Chrome for Testing` 或系统 Chrome，启动后访问 `GET /v1/capabilities` 确认 `playwright.available: true`。

打开 **「制品包台账」** 宽抽屉确认已自动同步 Runtime 版本；如尚未激活，点击对应 Spider 进入 **「契约与版本」** Tab 原地激活。

> **关于业务爬虫包**：掌上高考统一项目不在 `samples/` 中，而是独立维护于 `../Maguire.Spiders.Gaokao/`（`packageId: maguire.gaokao`、`1.0.0`）。需要体验时执行 `bash Maguire.Spiders.Gaokao/pack.sh`，再用同样方式拖拽上传 `Maguire.Spiders.Gaokao/dist/maguire.gaokao-1.0.0.spider`。

### 步骤 3：触发采集并查看数据集（`运行与失败` → `采集数据集`）
在 **数据采集 → 运行与失败** 点击 **「发起运行」**（一次性运行勾选 **封口输入流** / `"sealInput": true`）。如本机开启 Fake-IP TUN，可在载荷中带入 `apiBaseUrl` 指向 `127.0.0.1:18089`：
- **天气**（`weather-forecast` / `forecast.cities`）：
  `{"forecastDays": 3, "sealInput": true, "apiBaseUrl": "http://127.0.0.1:18089/weather"}`
- **黄金**（`gold-quote` / `gold.snapshot`）：
  `{"includeBackup": true, "sealInput": true, "apiBaseUrl": "http://127.0.0.1:18089"}`
- **汇率**（`fx-rates` / `rates.latest`）：
  `{"baseCurrency": "USD", "symbols": "CNY,EUR,JPY,GBP", "sealInput": true, "apiBaseUrl": "http://127.0.0.1:18089/fx"}`

运行期间可点开 `runId` 查看漏斗、SSE 与 **HTTP 抓包轨迹**（一键复制 cURL / Python / C#）；完成后前往 **数据采集 → 采集数据集**，在 DBeaver 风格浏览器中按爬虫包筛选表、查看物理空间、导出 CSV / JSONL 或 **`导出数据字典 ▾`**，点击任意行查看 **`数据溯源与抓包`**。

### 步骤 4：配置开放服务绑定并在 TryIt 沙箱调试（`开放服务 → 发布 API 服务`）
1. 新建服务绑定，例如端点编码 `weather.city.realtime`：执行模式选 `RealtimeInvoke`（亦可选 `StoredQuery` 或 `AsyncJob`），绑定 `weather-forecast` / `forecast.city`，可选字段投影白名单 `["city","temperatureC","humidityPct","condition","observedAt"]`。
2. 打开该行 **TryIt 在线沙箱抽屉**，查看真实 `/api/open/v1/weather.city.realtime` cURL 示例；执行试跑并点击 **注入禁用字段 `targetUrl`** 验证违禁字段拦截护栏。

### 步骤 5：创建商户 → 应用 → 一次性明文 Key → 配额授权（`开放服务 → 商户与密钥授权`）
1. 新建商户（如 `acme-corp`）→ 打开宽抽屉，在应用页签新建应用（如 `acme-web`，绑定目标租户 `default`）。
2. 在 API 密钥页签签发密钥：弹窗会展示**一次性明文 API Key**（关闭后仅存不可逆哈希，绝无法再看），勾选确认已安全保存后关闭。
3. 在配额授权页签为 `weather.city.realtime` 配置日/月配额与失败计费策略，在快速接入页签复制对接代码。

> 外部 B2B 客户调用 `/api/open/v1/{endpointCode}` 与 `/api/open/v1/jobs/{requestId}` 的完整说明、错误码与退费规则见 [03-OPENAPI-CUSTOMER-INTEGRATION.md](./03-OPENAPI-CUSTOMER-INTEGRATION.md)。

---

## 六、下一步

- 逐页掌握全部 13 个页面与日常操作 SOP：[02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md)
- 了解 `.NET 11`、`SchemaPage`、92 个操作与模块化嫁接：[04-ARCHITECTURE-AND-MODULES.md](./04-ARCHITECTURE-AND-MODULES.md)
