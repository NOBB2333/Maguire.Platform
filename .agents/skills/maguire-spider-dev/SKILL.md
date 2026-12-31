---
name: maguire-spider-dev
description: 为 Maguire 开发、重构、打包、调试或补充配置 Schema、数据字典、内嵌文档的新 .spider 爬虫包时使用。覆盖 .NET 11 + Maguire.Sdk 约定、三件套必配清单（schemas/config.json、schemas/datasets.json、docs/ 禁 SVG）、pack/上传/激活/排空/卸载流程、本地回环 SSRF 放行与常见排错检查点。
---

# Maguire 爬虫包（.spider）开发规范

用于开发独立 `.spider` 业务爬虫包。开始前按需参考：
- 框架侧 SDK 指南：`Maguire.Framework/DOC-Maguire/03-SPIDER-SDK-GUIDE.md`
- 完整参考工程（三件套样板）：`Maguire.Spiders.Gaokao/`
- 通用轻量示例：`Maguire.Platform/samples/`（`Weather`、`GoldQuote`、`FxRates`、`GlobalPulse`）

## 1. 工程定位与 `.NET 11` + `Maguire.Sdk` 约定

- **仓库边界原则**：业务爬虫工程（如 `Maguire.Spiders.Gaokao/`）必须放在 `Maguire.Framework/` 与 `Maguire.Platform/` **仓库之外的同级独立目录**，禁止混入框架源码或平台 `samples/`；只通过 NuGet 引用 `Maguire.Sdk`（当前基线 **`1.1.1`**）。
- **单项目结构**：

```text
Maguire.Spiders.<Domain>/
├─ NuGet.Config                       # 指向本地 .nuget-local 或私有源 + nuget.org
├─ Maguire.Spiders.<Domain>.csproj    # 单项目，net11.0 + EnableDynamicLoading
├─ spider.json                        # 包清单（必须随输出目录复制）
├─ <Domain>Common.cs                  # 公共常量、签名/解析辅助、强类型 DTO
├─ <Domain>Spider.cs                  # [Spider] 实现类（可按业务拆多个文件）
├─ schemas/
│  ├─ config.json                     # 必配①：运行参数 JSON Schema 2020-12
│  └─ datasets.json                   # 必配②：数据集字段中文名、说明与 valueMap
├─ docs/                              # 必配③：包内嵌文档（Markdown + PNG/JPG/WebP）
│  ├─ README.md
│  ├─ 01-discovery.md
│  └─ images/
└─ pack.sh                            # 一键 Release 编译 + Maguire.Host pack
```

- **`.csproj` 标准模板**：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <LangVersion>15.0</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <Deterministic>true</Deterministic>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Maguire.Sdk" Version="1.1.1" />
  </ItemGroup>

  <ItemGroup>
    <None Update="spider.json" CopyToOutputDirectory="PreserveNewest" />
    <None Include="schemas\**\*" CopyToOutputDirectory="PreserveNewest" Link="schemas\%(RecursiveDir)%(Filename)%(Extension)" />
    <None Include="docs\**\*" CopyToOutputDirectory="PreserveNewest" Link="docs\%(RecursiveDir)%(Filename)%(Extension)" />
  </ItemGroup>
</Project>
```

> `<EnableDynamicLoading>true</EnableDynamicLoading>` 会生成 `*.deps.json` 与 `*.runtimeconfig.json`，供 `CollectibleAlcPluginLoader` 正确解析程序集依赖与热卸载。

- **编码与注解约定**：
  - 全程使用**中文注释**：类、公共 DTO、方法补充 XML 文档注释；核心流程（签名推导、分页扇出、回退、去重键设计）补简要行内注释。
  - 继承 `Maguire.Sdk.Spider`（通常 `public sealed class`），类标注 `[Spider("逻辑ID")]`。
  - 可调用入口标注 `[SpiderOperation("op.id", IsOpenApi = true, IsRetryable = true, Description = "...")]`；有副作用且非幂等的操作必须设 `IsRetryable = false`（框架会强制 `MaxAttempts = 1`）。
  - 输入/输出 DTO 使用 `public sealed record` 定义强类型契约；**禁止**在任务输入里塞 `HttpClient`、闭包、非序列化句柄或明文密钥。
  - 支持两种模型：命令式 Operation 模型（`ValueTask<TOutput> MethodAsync(TInput input, SpiderContext context, CancellationToken ct)`）与声明式 `SeedAsync` + `[SpiderHandler("handler.id")]` 模型。
  - **无损落库提示**：若上游 JSON 字段众多或经常新增字段，优先用 `EmitSerializedResultAsync` 原样保留全量字段，避免强类型 DTO 静默裁剪；若同时显式调用 `context.EmitResultAsync(...)` 与返回值，框架检查 `context.HasEmittedResults` **不会重复写入返回值**，汇总记录需显式再调用一次 `EmitResultAsync`。
  - **敏感凭据与签名**：签名/解密写成普通 C# 方法，密钥通过 `context.ResolveSecretAsync(secretRef)` 从租户 AES-GCM 密钥库读取，禁止硬编码或使用 `env:`/路径引用。
  - **取消传播**：捕获异常做主备回退时务必加 `when (ex is not OperationCanceledException)`。
  - **响应释放**：始终使用 `using SpiderResponse resp = await context.Http.SendAsync(...)`。

- **`SpiderContext` 常用能力**：

| 成员 | 用途 |
| --- | --- |
| `context.Http` | 受资源配额、SSRF 策略与 Session 隔离管控的客户端（默认 `"http"`，另支持 `"playwright"`、`"downloader"`） |
| `context.EmitOperationAsync<TInput>(opId, input, businessKey, ...)` | 原子派生持久子任务（支持 `priority`、`dueAtUtc`、`dedupPolicy`、`retryPolicy`） |
| `context.EmitRequestAsync(request, businessKey)` | 原子派生声明式 `RequestSpec` 子 Handler 任务 |
| `context.EmitResultAsync<T>(result, businessKey, idempotencyKey)` | 发射结构化 JSON 结果到独立 Result Pipeline |
| `context.EmitAssetAsync(request, logicalName, expectedSha256)` | 流式下载远程大文件并按 SHA-256 去重写入 CAS 对象存储 |
| `context.EmitAssetContentAsync(bytes, contentType, fileName)` | 直接提交内存二进制附件到 CAS |
| `context.EmitEventAsync<TPayload>(eventType, payload)` | 发射同事务 Outbox 领域事件 |
| `context.SaveCheckpointAsync<TState>(cursorName, state, seq)` | 原子保存增量游标检查点 |
| `context.ResolveSecretAsync(secretRef)` | 动态读取租户 AES-GCM 密钥库凭证 |

- **`spider.json` 清单模板**：

```json
{
  "manifestVersion": 1,
  "packageId": "maguire.<domain>",
  "version": "1.0.0",
  "sdkVersion": "1.1.1",
  "runtime": "managed",
  "entryAssembly": "Maguire.Spiders.<Domain>.dll",
  "entryType": "Maguire.Sdk.Generated.GeneratedSpiderPackageRegistration_Maguire_Spiders_<Domain>",
  "spiders": [
    {
      "id": "<domain>-main",
      "operations": ["items.crawl", "items.page"]
    }
  ],
  "capabilities": ["http", "secrets"],
  "configurationSchema": "schemas/config.json",
  "datasetSchema": "schemas/datasets.json",
  "documentation": {
    "root": "docs",
    "entry": "docs/README.md"
  }
}
```

> `entryType` 由 `Maguire.Generators` 自动生成，规则固定为 `Maguire.Sdk.Generated.GeneratedSpiderPackageRegistration_<程序集名非字母数字替换为下划线>`。

## 2. 三件套必配清单

每个生产级 `.spider` 包必须同时交付以下三项，并在 `spider.json` 正确引用：

### ① `schemas/config.json`（运行参数契约）
- 遵循 **JSON Schema Draft 2020-12**（`"$schema": "https://json-schema.org/draft/2020-12/schema"`）。
- 每个属性必须提供清晰的中文 `title`、`description`、`default`（如有安全默认值）与 `examples`，直接驱动平台引导式发起表单与批量 JSONL 示例。
- 安全兜底：分页/年份/地区等范围参数留空时应在运行时回退到小规模安全默认值，防止误发全量请求风暴。
- 支持通过 `apiBaseUrl` 等可选字段在本地开发时切向回环中继，生产留空直连目标站点。

### ② `schemas/datasets.json`（数据集字典与码值映射）
- 顶层结构：`"schemaVersion": 1`、`"packageId": "maguire.<domain>"`、`"datasets": { "<完整SchemaId>": { ... } }`。
- 每个数据集需声明：
  - `displayName`：中文表名与字段概要
  - `description`：上游接口来源、实测样本说明与【待确认】标注
  - `fields.<列名>.label`：字段中文名
  - `fields.<列名>.description`：业务含义与口径
  - `fields.<列名>.valueMap`：枚举/码值字典映射（如 `{ "1": "是", "2": "否" }`、`province_id` 31 省映射）
- 平台会自动将 `schemas/datasets.json` 同步到 **PostgreSQL `COMMENT`**、前端数据浏览器表头翻译以及「导出数据字典」（Markdown / CSV / JSON）。无法由实测证据 100% 证实的字段显式标注 `【待确认】`，禁止编造。

### ③ `docs/`（包内嵌逆向与运维文档）
- `docs/README.md` 作为入口，配合 `01-discovery.md`、`02-...md` 等说明：业务目标、接口发现步骤、请求头/签名推导、限速防封建议、依赖顺序与物理表清单。
- 示意图与抓包截图统一放入 `docs/images/`，**允许扩展名白名单**（来自 `SpiderPackageMetadataProvider.AllowedExtensions`）：
  - 文档：`.md`、`.markdown`、`.txt`
  - 图片：`.png`、`.jpg`、`.jpeg`、`.webp`、`.gif`
- **严格禁止 `.svg` 与 `.html`**，同时禁止路径穿越（`..`）、绝对路径与符号链接（软链），否则包文档解析器直接拒绝。

## 3. 编译打包、上传/注册、激活与验证流程

1. **Release 编译与打包**：

```bash
dotnet build Maguire.Spiders.<Domain>/Maguire.Spiders.<Domain>.csproj -c Release --nologo
dotnet Maguire.Framework/host/Maguire.Host/bin/Release/net11.0/Maguire.Host.dll \
  pack --project Maguire.Spiders.<Domain>/Maguire.Spiders.<Domain>.csproj \
  --configuration Release --output Maguire.Spiders.<Domain>/dist
```

2. **本地无库快速自测（`dev` / `test`）**：

```bash
# 本地开发若开启 Clash/Surge Fake-IP TUN（域名解析至 198.18.0.0/15），先启动中继：
# python3 Maguire.Platform/samples/demo-relay.py   # 监听 127.0.0.1:18089
dotnet Maguire.Framework/host/Maguire.Host/bin/Release/net11.0/Maguire.Host.dll \
  test --package Maguire.Spiders.<Domain>/dist/maguire.<domain>-1.0.0.spider \
  --spider <spiderId> --operation <opId> \
  --allow-loopback 127.0.0.1:18089 \
  --input '{"apiBaseUrl":"http://127.0.0.1:18089/..."}'
```

> **SSRF 安全注意**：`EndpointSecurityPolicy` 默认拦截 `127.0.0.0/8`、RFC1918 内网、云元数据与 `198.18.0.0/15`。本地开发仅通过 `--allow-loopback 127.0.0.1:18089` **精确放行中继端口**；生产服务器严禁使用 Fake-IP TUN 或关闭全局 SSRF 保护。

3. **上传 / 注册 → 激活 → 验证**：
   - **Host 直连**：`POST /v1/spiders`（`{"sourcePath":"<真实物理路径>","activate":false}`）或 `POST /v1/packages/uploads?activate=false`（流式上传）。
   - **Platform 控制台**：`POST /api/mg-packages:upload`（或「爬虫管理 → 上传制品包」拖拽 `.spider`）。
   - **热升级灰度顺序**：先安装新版本（`activate: false`）→ 预检通过后激活 `POST /v1/spiders/{id}/versions/{version}/activate`（Platform：`POST /api/mg-packages/{id}:activate`）→ 发起小样本验证 Run（**一次性任务务必带 `"sealInput": true`**，否则所有子任务完成后 Run 会保持 `Running`）。
   - **下线旧版本**：必须先 `drain`（允许在途派生自然收敛）再 `unload`（ALC 卸载 + 多轮 GC 回收校验）。

## 4. 常见排错检查点

- **JSON 反序列化类型不匹配**：上游接口偶发数字/字符串混用（如 `"1"` vs `1`、`""` vs `null`）或非 UTF-8 编码（如新浪 GB18030，用 `Encoding.Latin1.GetString(bytes.Span)` 避免抛异常）。
- **并发与限速策略配置**：动态 API 建议并发 `2~4`、QPS `3~5 req/s` 并配指数退避重试；静态 CDN 可放宽至 `4~8`。通过 `PATCH /v1/resource-policies/{scope}/{id}`（Platform：`POST /api/mg-resources:patch-policy`）在线调整，遵循最严约束（Min-Cap）。
- **查看原始抓包（`runtime.http_exchange`）**：
  - Host：`GET /v1/runs/{runId}/requests`、`GET /v1/tasks/{taskId}/requests`、`GET /v1/requests/{exchangeId}`
  - Platform：`GET /api/mg-traces:by-run`、`GET /api/mg-traces:by-task`、`GET /api/mg-traces/{exchangeId}`（支持一键复制 cURL / Python / C# 复现）。
- **ALC 卸载失败（`UnloadFailed`）**：禁止把 `Spider` 类型、`Type` 或回调委托缓存到静态集合/单例事件；禁止私起 `new Thread()` 或无托管 `Task.Run`；JSON 序列化统一走 `SpiderJsonDefaults`。
- **安装报 `Symlink Source Path Rejected`**：`POST /v1/spiders` 拒绝软链与不在 `MAGUIRE_ALLOWED_ARTIFACT_ROOTS` 白名单内的路径，改传真实物理路径或使用流式上传接口。
