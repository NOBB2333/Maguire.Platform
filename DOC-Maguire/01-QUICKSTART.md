# 01 — 全栈快速开始（Maguire.Platform）

本文档带你用本地开发环境启动完整 **Maguire 全栈**（运行时 + 控制面后端 + 前端控制台 + 示例中继），完成登录与 4 分组 16 页面导览，并跑通从「采集天气 / 黄金 / 汇率」到「服务绑定沙箱验证与商户配额授权」的端到端链路。

---

## 一、本地组件与端口规划

下表列出了**推荐的本地联调端口**（避免与其他项目默认端口冲突）及代码内置默认值：

| 组件 | 推荐联调端口 | 代码默认值 | 职责 |
|---|---|---|---|
| **示例本地中继** `samples/demo-relay.py` | `127.0.0.1:18089` | `127.0.0.1:18089` | 解决 Clash/Surge Fake-IP TUN 代理触发 SSRF 拦截（`198.18.0.0/15`） |
| **运行时底座** `Maguire.Host` | HTTP `5080` / gRPC `5081` | HTTP `8080` / gRPC 不启用 | 执行爬虫、调度 Cronos、管理 Frontier/CAS/Outbox 与 `/v1` 接口 |
| **平台后端** `XiHan.BasicApp.Host` | HTTP `9780` / gRPC `9781` | HTTP `9710` / gRPC `9711` | 身份认证、RBAC、多运行域代理、服务绑定、商户配额与指标采样 |
| **平台前端** Vite (`frontend/`) | `http://localhost:9180` | `9100`（代理至 `9710`） | 4 分组 16 页面企业级可视化控制台 |

前置依赖：**.NET 11 SDK**、**PostgreSQL 16**（开发数据库 `maguire_platform`，可选另建 `maguire_runtime`）、**Node.js + pnpm**、**Python 3**。

---

## 二、分终端启动全套栈

### 终端 1：启动示例本地中继（`18089`，如本机开启 Fake-IP TUN 必开）

```bash
cd Maguire.Platform
python3 samples/demo-relay.py
# 输出：Maguire demo relay listening on http://127.0.0.1:18089
```

### 终端 2：启动 `Maguire.Host`（`5080` / `5081`）

```bash
cd Maguire.Framework
export MAGUIRE_SECRET_MASTER_KEY="$(openssl rand -base64 32)"
export MAGUIRE_API_KEYS="dev-admin-key=default:admin:spiders:write,spiders:read,spiders:invoke,runs:write,runs:read,plans:write,plans:read,policies:write,policies:read,resources:read,cluster:write,cluster:read,subscriptions:write,subscriptions:read,assets:read,secrets:write,metrics:read,dev:write"

mkdir -p /tmp/maguire-dev/packages

# 开发最简：SQLite；如需 PG16 请参考 Maguire.Framework/DOC-Maguire/01-QUICKSTART.md
dotnet run --project host/Maguire.Host/Maguire.Host.csproj -c Release -- \
  serve \
  --role all \
  --storage sqlite \
  --connection "Data Source=/tmp/maguire-dev/maguire.db;Mode=ReadWriteCreate;Cache=Shared" \
  --packages-root /tmp/maguire-dev/packages \
  --host 127.0.0.1 \
  --port 5080 \
  --grpc-port 5081 \
  --allow-loopback 127.0.0.1:18089 \
  --print-ready-json
```

> 记住这里设置的 API Key（`dev-admin-key`）和地址（`http://127.0.0.1:5080`），稍后在控制台「运行时连接」页填入。

### 终端 3：启动平台后端 `XiHan.BasicApp.Host`（`9780` / `9781`）

`appsettings.Development.json` 已默认配置本地 PostgreSQL 库 `maguire_platform`（`InitTables: true`、`CreateDatabase: true`、`RunOnStartup: true`、`SuperAdminPassword: "SuperAdmin@123"`）：

```bash
cd Maguire.Platform
dotnet run --project backend/src/XiHan.BasicApp.Host/XiHan.BasicApp.Host.csproj -c Release -- \
  --Kestrel:Endpoints:Http:Url=http://127.0.0.1:9780 \
  --Kestrel:Endpoints:Grpc:Url=http://127.0.0.1:9781 \
  --BasicApp:Modules:Maguire:Enabled=true
```

> 若使用独立环境变量覆盖数据库或密钥：  
> `XiHan__Bindings__db__value="Host=127.0.0.1;Port=5432;Database=maguire_platform;Username=postgres;Password=postgres"`  
> `BasicApp__Maguire__CredentialEncryptionKey="<32字节Base64密钥>"`

### 终端 4：启动前端 Vite 开发服务（`9180`）

```bash
cd Maguire.Platform/frontend
pnpm install
VITE_PORT=9180 VITE_DEV_PROXY_TARGET=http://127.0.0.1:9780 pnpm dev
```

浏览器打开：`http://localhost:9180`。

---

## 三、登录与 4 分组 16 页面导览

### 默认开发管理员账号
- **用户名**：`superadmin`
- **初始密码**：`SuperAdmin@123`（来自 `appsettings.Development.json` 的 `BasicApp:Seed:SuperAdminPassword`）
- **注意**：播种逻辑会设置 `mustChange: true`，首次登录后如系统提示修改密码，请按指引设置新密码后再进入控制台。

### 左侧菜单 4 分组 16 页面（对照 `MaguirePages.cs` 与 `MenuDirectories.cs`）

| 分组（`MenuDirectories`） | 页面名称 | 路由 | 一句话定位 |
|---|---|---|---|
| **工作台**（`MaguireWorkspace`） | 运行总览 | `/maguire/overview` | 跨运行域 KPI、任务发现/完成趋势 + ETA、健康覆盖率、产出汇总 |
| **数据采集**（`MaguireControl`） | Spider 目录 | `/maguire/spiders` | 逻辑 Spider 目录、Operation 契约、版本与内嵌调度计划 |
| **数据采集** | 制品包与矩阵 | `/maguire/packages` | `.spider` 台账、激活/排空/卸载、节点 × 版本 2D 矩阵与漂移告警 |
| **数据采集** | 调度计划 | `/maguire/plans` | Cronos / 固定间隔计划、重叠与错失策略、触发审计历史 |
| **数据采集** | 运行监控 | `/maguire/runs` | 发起/暂停/恢复/取消运行、漏斗图、等待时长热力图、追加任务 |
| **数据采集** | 故障与重放 | `/maguire/failures` | 当前死信与历史失败、7 阶段耗时瀑布图、Dry-Run 预览护栏重放 |
| **数据采集** | 数据源策略 | `/maguire/datasources` | 允许域名白名单、数据源级并发上限、只写 AES-GCM 密钥引用 |
| **数据采集** | 采集结果 | `/maguire/results` | 结构化 JSON 结果浏览与脱敏 CAS 附件引用（零底层路径暴露） |
| **开放服务**（`MaguireDataApi`） | 开放数据服务 | `/maguire/services` | 服务绑定（`StoredQuery`/`RealtimeInvoke`/`AsyncJob`）与 TryIt 安全沙箱 |
| **开放服务** | 客户与密钥 | `/maguire/clients` | B2B 商户 → 接入应用 → 一次性明文 API Key → 服务配额授权 |
| **开放服务** | 调用审计与对账 | `/maguire/calls` | 调用日志、6 阶段履约时间线、异步作业追踪、月度账本对账 |
| **开放服务** | 交付与订阅 | `/maguire/deliveries` | 事件订阅（Webhook/MQ）与 Outbox 投递记录/单条死信重放 |
| **系统运维**（`MaguireOps`） | 运行时连接 | `/maguire/runtimes` | 多运行域联邦连接、只写凭证加密托管与连通性/Schema 探测 |
| **系统运维** | 集群拓扑 | `/maguire/cluster` | Spider-Run-Worker 力导拓扑、HRW 分片矩阵、节点遥测与安全排空 |
| **系统运维** | 资源治理 | `/maguire/resources` | 五阶段并发负载、浏览器池状态、阻塞排行与九维非叠加配额 |
| **系统运维** | 告警中心 | `/maguire/alerts` | 告警规则配置、告警事件 Ack/Resolve 处置流转 |

---

## 四、全链路实操：从「采集三件套」到「商户授权与沙箱验证」

### 步骤 1：接入本地 Runtime（`系统运维 → 运行时连接`）
1. 点击 **新增运行域**。
2. 填写：运行域编码 `local-dev`、名称 `本地开发运行域`、BaseUrl `http://127.0.0.1:5080`、鉴权方式选 `Bearer`、凭证填 `dev-admin-key`。
3. 保存后点击该行 **连通探测**，确认健康状态为正常、存储引擎为 `sqlite`（或 `postgres`）、Schema 版本为 `12`。
4. 在顶部上下文栏选择具体运行域 `local-dev`（提示：「全部运行域」仅支持只读聚合，写操作前必须选中具体运行域）。

### 步骤 2：安装并激活 3 个示例 `.spider` 包（`数据采集 → 制品包与矩阵`）
依次点击 **注册制品包**，勾选 **注册后立即推送到运行域**，填入 `Maguire.Platform/samples/dist/` 下的真实绝对路径：
- `<仓库绝对路径>/Maguire.Platform/samples/dist/maguire.samples.weather-1.1.0.spider`（`packageId`: `maguire.samples.weather`，`version`: `1.1.0`，`spiderIds`: `["weather-forecast"]`）
- `<仓库绝对路径>/Maguire.Platform/samples/dist/maguire.samples.gold-quote-1.1.0.spider`（`packageId`: `maguire.samples.gold-quote`，`version`: `1.1.0`，`spiderIds`: `["gold-quote"]`）
- `<仓库绝对路径>/Maguire.Platform/samples/dist/maguire.samples.fx-rates-1.1.0.spider`（`packageId`: `maguire.samples.fx-rates`，`version`: `1.1.0`，`spiderIds`: `["fx-rates"]`）

确认三个包状态均为 `Active` 且为默认激活版本（也可以先用 `Maguire.Framework/DOC-Maguire/01-QUICKSTART.md` 的 `curl` 推送后再刷新台账）。

### 步骤 3：触发采集运行（`数据采集 → 运行监控` / `Spider 目录`）
点击 **发起运行**，分别执行三组真实采集（若开启 Fake-IP TUN，在 JSON 载荷中带入 `apiBaseUrl` 指向 `127.0.0.1:18089`）：
- **天气**（`weather-forecast` / `forecast.cities`）：
  `{"forecastDays": 3, "apiBaseUrl": "http://127.0.0.1:18089/weather"}`
- **黄金**（`gold-quote` / `gold.snapshot`）：
  `{"includeBackup": true, "apiBaseUrl": "http://127.0.0.1:18089"}`
- **汇率**（`fx-rates` / `rates.latest`）：
  `{"baseCurrency": "USD", "symbols": "CNY,EUR,JPY,GBP", "apiBaseUrl": "http://127.0.0.1:18089/fx"}`

运行完成后，前往 **数据采集 → 采集结果** 查看结构化 JSON 产出（天气温度与多日预报、AUTD/GC/XAU 黄金报价、USD 汇率行）。

### 步骤 4：配置开放服务绑定并在 TryIt 沙箱调试（`开放服务 → 开放数据服务`）
1. 点击 **新建服务绑定**，创建例如端点编码 `weather.city.realtime`：
   - 执行模式：`RealtimeInvoke`（也可选 `StoredQuery` 查询历史结果，或 `AsyncJob` 异步作业）
   - 绑定 Spider / Operation：`weather-forecast` / `forecast.city`
   - 字段投影白名单（JSON 数组，可选）：`["city","temperatureC","humidityPct","condition","observedAt"]`
2. 保存后点击该行 **TryIt 沙箱**：
   - 填入载荷 `{"city":"Beijing","latitude":39.9042,"longitude":116.4074,"apiBaseUrl":"http://127.0.0.1:18089/weather"}`，点击 **执行试跑** 观察返回结果。
   - 点击 **注入禁用字段 targetUrl** 再试跑，验证后端安全护栏会立即拒收客户端篡改目标地址的请求。

### 步骤 5：创建商户 → 应用 → 一次性明文 API Key → 配额授权（`开放服务 → 客户与密钥`）
1. 左侧 **新建商户**：编码 `acme-corp`、名称 `Acme 数据客户`、联系邮箱 `ops@acme.example`、计费套餐 `pro`。
2. 选中该商户后在中部 **新建应用**：编码 `acme-web`、绑定目标租户 `default`（可选异步回调 Webhook URL）。
3. 选中该应用后切换 **API 密钥** → **签发新密钥**（如有效天数 `90`）：
   - 弹窗会展示**一次性明文 API Key**（关闭后仅存不可逆哈希，绝无法再看），勾选「我已安全复制并保存该 API 密钥」后关闭。
4. 切换 **配额授权矩阵** → **配置服务授权**：选择端点 `weather.city.realtime`，设置日配额（如 `1000`）与月配额（如 `20000`）、是否失败计费与允许访问租户列表。

> **对外网关已就绪**：服务绑定、TryIt 沙箱（`mg-services:sandbox-try`）、商户/应用/Key/配额授权与审计对账模型，以及面向外部 B2B 客户的 `/api/open/v1/{endpointCode}` / `/api/open/v1/jobs/{requestId}` 开放网关均已实现。完整调用方式、错误码与退费规则见 [`03-OPENAPI-CUSTOMER-INTEGRATION.md`](./03-OPENAPI-CUSTOMER-INTEGRATION.md)。

---

## 五、下一步

- 逐页掌握全部操作与字段含义：[02-OPERATION-MANUAL.md](./02-OPERATION-MANUAL.md)
- 了解 `.NET 11`、可视化引擎与模块化嫁接：[04-ARCHITECTURE-AND-MODULES.md](./04-ARCHITECTURE-AND-MODULES.md)
