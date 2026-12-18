# Maguire.Platform（马奎尔业务管理平台与应用侧仓库）

本仓库为 **Maguire（马奎尔）** 的独立应用侧与业务管理平台仓库（`Maguire.Platform.slnx`，固定 **6** 个 C# 工程 + `web/` Vue 3 前端控制台）。

与框架仓库 `Maguire.Framework` 完全解耦：**零跨仓 `<ProjectReference>`**，仅通过 NuGet 包（`<PackageReference Include="Maguire.Abstractions" />` 与 `<PackageReference Include="Maguire.Sdk" />`，本地默认读取 `.nuget-local/` 包源，生产发布可切换至私有 NuGet 源或 NuGet.org）以及开放 HTTP / Webhook / CLI 协议与 `Maguire.Host` 交互。

## 工程结构（固定 6 个 `.csproj` + `web/`）

1. `src/Maguire.Platform.Domain`：业务与权限领域模型（`PlatformAdmin` / `TenantOperator` / `BusinessAnalyst` RBAC、数据源治理、采集制品、告警规则与电商快照实体）。
2. `src/Maguire.Platform.Application`：应用服务、租户隔离与权限校验、数据源/制品原子预留、签名 Webhook 防重放与单调乱序归并、CSV 公式防注入流式导出。
3. `src/Maguire.Platform.Infrastructure`：`SqlSugarCore`（PostgreSQL `platform.*` / `ecommerce.*` 独立 Schema 与 SQLite WAL 持久化）、`Maguire.Sdk` 远端控制面网关、PBKDF2 / HMAC 令牌与 AES-256-GCM 凭据保护。
4. `src/Maguire.Platform.Api`：ASP.NET Core Minimal API（`/api/platform/v1/**`、OpenAPI `/openapi/platform-v1.json`、16 MiB 严格无重复键 JSON 校验中间件、SSE 实时进度转发与静态前端托管）。
5. `solutions/Maguire.Platform.Solutions.Ecommerce`：纯应用侧示范电商采集 Spider 包（仅依赖 `Maguire.Sdk` NuGet 包，打包为 `.spider` 动态部署至 `Maguire.Host` 隔离 `AssemblyLoadContext` 执行）。
6. `tests/Maguire.Platform.Tests`：架构契约、单元与真实 `Maguire.Host` + PostgreSQL 16 端到端集成测试（可通过同级 `../Maguire.Framework` 或环境变量 `MAGUIRE_EXTERNAL_HOST_DLL` 指定外部 `Maguire.Host.dll`）。
7. `web/`：Vue 3 + TypeScript + Vite + `vxe-table` 前端管理界面。

## 快速构建与验证

```bash
# 全量独立验证（含冷 maguire.* NuGet 缓存锁定还原、Release 零警告构建、全量测试与前端构建）
./scripts/verify-platform.sh
```
