来源：https://basicapp.docs.xihanfun.com/MAGUIRE-MODULE-GUIDE

# Maguire.Platform — 企业级爬虫控制面与 B2B 数据商业交付模块指南

> 本文档说明独立 `Maguire.Platform`（`.NET 11` / `C# 15.0` + `XiHan.BasicApp` 干净底座 + 可插拔 `XiHan.BasicApp.Maguire` Tier-3 能力包）的目录结构、模块启停、快速验证与跨宿主嫁接方式。  
> `.NET 11` 与 `C# 15 Union` 特性后续统一迁移清单见 [NET11-UNION-AND-MAGUIRE-ARCHITECTURE.md](./NET11-UNION-AND-MAGUIRE-ARCHITECTURE.md)。

---

## 一、目录与双平面结构

- **后端能力包**：`backend/src/XiHan.BasicApp.Maguire/`（`AppPackageRanks.Module`，Tier-3 可选模块）
  - **14 张专属表（`mg_` 前缀）**：`mg_runtime_connection`、`mg_data_source`、`mg_spider_package`、`mg_service_binding`、`mg_api_client`、`mg_api_application`、`mg_api_key`、`mg_api_grant`、`mg_quota_usage`、`mg_quota_ledger`、`mg_api_call_log`、`mg_metric_bucket`、`mg_alert_rule`、`mg_alert_incident`。
  - **16 组资源 / 84 个强类型操作（`mg-*`）**、**28 个细粒度权限码（`maguire.<resource>.read|manage`）**、**10 语言本地化文件**、**1 分钟指标采样作业（`MaguireMetricSamplerJob`）**。
  - **16 个后端登记页面**，分属两大业务平面菜单目录：
    - **爬虫运行控制面（`MenuDirectories.MaguireControl`）**：运行总览（`/maguire/overview`）、Spider 逻辑目录（`/maguire/spiders`）、制品包与热插拔矩阵（`/maguire/packages`）、运行中心（`/maguire/runs`）、计划调度（`/maguire/plans`）、失败排查与受控重放（`/maguire/failures`）、集群拓扑与排空（`/maguire/cluster`）、并发与阻塞治理（`/maguire/resources`）、数据源与密钥库（`/maguire/datasources`）。
    - **数据与 API 商业交付面（`MenuDirectories.MaguireDataApi`）**：通用结果与 CAS 资产（`/maguire/results`）、事件订阅与 Outbox（`/maguire/deliveries`）、API 服务绑定与沙箱（`/maguire/services`）、商户应用与密钥授权（`/maguire/clients`）、调用履约与账单对账（`/maguire/calls`）、采集告警（`/maguire/alerts`）、多运行域联邦连接（`/maguire/runtimes`）。
- **前端能力模块**：`frontend/src/modules/maguire/`
  - 全部操作客户端、类型与权限码由 `contracts export` + `pnpm gen:contracts` 自动生成至 `frontend/packages/contracts/*`。
  - 全部 8 大生产级可视化基于零依赖原生 `@xihan-ui/vue` / `@xihan-ui/viz`（`XhCartesianChart*`、`XhHeatmap*`、`XhGraphChart*`、`XhFunnelChart*`、`XhPieChart*`）实现，自动跟随全站暗/亮色语义令牌。

---

## 二、模块开关与跨宿主嫁接/拆离

### 1. 配置开关
在 `backend/src/XiHan.BasicApp.Host/appsettings.json`（或环境变量）中控制：

```json
{
  "BasicApp": {
    "Modules": {
      "Maguire": {
        "Enabled": true
      }
    },
    "Maguire": {
      "CredentialEncryptionKey": "<32-byte-base64-or-dev-fallback>",
      "DefaultRequestTimeoutSeconds": 30,
      "MetricSamplingCron": "* * * * *"
    }
  }
}
```

### 2. 嫁接到其他 XiHan 宿主（母舰合体）
1. 复制 `backend/src/XiHan.BasicApp.Maguire/` 与 `frontend/src/modules/maguire/` 到目标 XiHan 宿主。
2. 在目标宿主的 `MenuDirectories` / `BuiltInMenus` / 10 语言包里注册 `MaguireControl` 与 `MaguireDataApi` 两个目录节点。
3. 在宿主 `HostModules`、`BasicAppHost`（`UseFeature<MaguireFeature>()`）、`BasicAppOpenApi`（`Group("maguire", 200)`）和 `.slnx` 中登记。
4. 执行 `contracts export` 与 `pnpm gen:contracts` 即可无缝融合（自动共享目标宿主的登录/JWT/RBAC/多租户/通知/AI/审计/Webhook/SignalR 底座）。

### 3. 独立交付精简
在当前 `Maguire.Platform` 仓库内，如需为客户交付纯爬虫控制台，直接在 `appsettings.json` 中关闭其他不需要的 Tier-3 开关（如 `Printing`、`Forms`、`Chat`、`CodeGeneration`）或从 `.slnx` 移除对应可选工程即可。

---

## 三、本机 `.NET 11` 与前端常用验证命令

```bash
# 1. 后端 Release 构建（需确保 DOTNET_ROOT 指向 .NET 11 SDK）
DOTNET_ROOT=/Users/wong/.local/share/mise/installs/dotnet/11.0.100 \
DOTNET_ROOT_ARM64=/Users/wong/.local/share/mise/installs/dotnet/11.0.100 \
dotnet build backend/XiHan.BasicApp.slnx -c Release

# 2. 后端架构测试（单项目运行，遵守 AGENTS.md 规范）
DOTNET_ROOT=/Users/wong/.local/share/mise/installs/dotnet/11.0.100 \
DOTNET_ROOT_ARM64=/Users/wong/.local/share/mise/installs/dotnet/11.0.100 \
DOTNET_ROLL_FORWARD=Major \
pwsh -File backend/scripts/Test-Project.ps1 Architecture -NoBuild

# 3. 导出契约并生成前端强类型客户端
DOTNET_ROOT=/Users/wong/.local/share/mise/installs/dotnet/11.0.100 \
DOTNET_ROOT_ARM64=/Users/wong/.local/share/mise/installs/dotnet/11.0.100 \
dotnet run --project backend/src/XiHan.BasicApp.Host -c Release --no-build -- contracts export --out "$PWD/frontend/contracts"

cd frontend
pnpm gen:contracts
pnpm test modules/maguire
pnpm check
pnpm build
```
