# 外部客户 OpenAPI 开放网关对接指南

本文档面向 **外部 B2B 客户与集成研发**，说明如何通过 `Maguire.Platform` 的对外开放网关调用已发布的数据服务。所有路由、请求头、错误码与响应结构均与 [`MaguireOpenGatewayEndpoints.cs`](../backend/src/XiHan.BasicApp.Maguire/Infrastructure/MaguireOpenGatewayEndpoints.cs) 源码 100% 一致。

> 开放网关独立于平台管理端 JWT 鉴权管道运行（通过 `PipelineBypassMetadata.BypassXiHanPipeline` 旁路），外部客户只需使用在 **开放服务 → 商户与密钥授权** 页面签发的 `mgk_...` API Key，无需登录后台账号。

---

## 一、核心端点与基址

| 端点 | 方法 | 适用模式 | 说明 |
| --- | --- | --- | --- |
| `/api/open/v1/{endpointCode}` | `POST` | 全部三种模式（`StoredQuery` / `RealtimeInvoke` / `AsyncJob`） | 主调用入口 |
| `/api/open/v1/{endpointCode}` | `GET` | 仅 `StoredQuery` | 存量查询便捷入口（非 `StoredQuery` 模式返回 `405`） |
| `/api/open/v1/jobs/{requestId}` | `GET` | `AsyncJob` | 异步采集作业状态轮询与结果获取（校验归属 `AppId`） |

本地联调示例基址：`http://127.0.0.1:9180`（Vite 代理至 `9780`）或直连 Platform 后端 `http://127.0.0.1:9780`。生产环境请替换为网关 HTTPS 域名。

---

## 二、认证与公共请求头

| 请求头 | 必填 | 说明 |
| --- | --- | --- |
| `X-Maguire-Api-Key` | 二选一 | 推荐方式，填入签发时一次性展示的明文密钥 `mgk_xxxxxxxx_...` |
| `Authorization` | 二选一 | 支持 `Bearer mgk_xxxxxxxx_...` 格式 |
| `Idempotency-Key` | 强烈建议 | 最大 64 字符；按 `appId + endpointCode + idempotencyKey` 作用域去重。重放命中时返回缓存结果并带响应头 **`X-Idempotency-Replayed: true`**，不重复扣费、不重复派发采集任务 |
| `X-Maguire-Service-Version` | 否 | 指定服务绑定版本（如 `v1`）；不传则命中最新启用的绑定 |
| `X-Maguire-Tenant-Id` | 否 | 指定目标采集租户，须位于授权策略 `allowedTenantsJson` 白名单内；不传默认取应用绑定的 `targetTenantId` |
| `Content-Type` | `POST` 必填 | `application/json` |

> **零缓存秒级吊销**：网关每次请求直接计算密钥 SHA-256 哈希查询数据库 `mg_api_key`，后台一旦吊销、过期或停用客户/应用/授权/服务绑定，**下一次请求立即失效**返回 `401` 或 `403`。

---

## 三、请求体安全边界与参数合并优先级

1. **禁止传入控制平面保留字段**：网关递归校验客户 JSON 载荷，传入 `targetUrl`、`callbackUrl`、`tenantId`、`runId`、`secretRef` 等保留字段将立即被拦截，返回 RFC 7807 `400`（`MAGUIRE_VALIDATION_002`）。
2. **输入参数合并优先级（低 → 高）**：
   1. 服务绑定预设的 `inputTemplateJson`（默认值）
   2. 客户传入的 JSON 请求体
   3. 服务绑定锁定的 `dataScopeJson`（强制覆盖客户同名字段，防止越权篡改范围）
3. **响应字段裁剪**：服务绑定配置非空 `fieldProjectionJson` 白名单数组时，响应中的 `output` / `data` / `items` 会自动按白名单裁剪。

---

## 四、三种服务模式调用示例

### 1. `RealtimeInvoke`（实时单次采集，同步 `200 OK`）

```bash
curl -sS -X POST "http://127.0.0.1:9180/api/open/v1/market.gold.quote" \
  -H "X-Maguire-Api-Key: mgk_xxxxxxxx_yyyyyyyy" \
  -H "Idempotency-Key: order-gold-20261227-001" \
  -H "Content-Type: application/json" \
  -d '{"symbols":["XAU"]}'
```

成功响应（`200 OK`）：

```json
{
  "requestId": "idem_...",
  "endpointCode": "market.gold.quote",
  "mode": "RealtimeInvoke",
  "status": "Succeeded",
  "runId": "133",
  "data": {
    "invocationId": "inv-...",
    "runId": "133",
    "state": "Succeeded",
    "output": { "symbol": "XAU", "price": 2650.2 }
  }
}
```

> 若上游返回 `202` 或仍处于执行中，网关透传 `202 Accepted` 且 `"status": "Accepted"`；若上游失败或状态为 `Dead` / `Cancelled` / `Failed`，网关返回 `502` / `503` ProblemDetails，且当授权的 `billOnFailure == false` 时自动执行**幂等退费**。

### 2. `StoredQuery`（存量结果查询，`GET` / `POST` `200 OK`）

```bash
curl -sS -X GET "http://127.0.0.1:9180/api/open/v1/market.fx.rates" \
  -H "X-Maguire-Api-Key: mgk_xxxxxxxx_yyyyyyyy"
```

成功响应（`200 OK`）：

```json
{
  "requestId": "gw_...",
  "endpointCode": "market.fx.rates",
  "mode": "StoredQuery",
  "runId": "131",
  "coverage": "complete",
  "data": {
    "items": [
      { "base": "USD", "target": "CNY", "rate": 7.28 }
    ]
  }
}
```

### 3. `AsyncJob`（异步采集作业，`202 Accepted` + 轮询）

提交作业：

```bash
curl -sS -X POST "http://127.0.0.1:9180/api/open/v1/weather.forecast.cities" \
  -H "X-Maguire-Api-Key: mgk_xxxxxxxx_yyyyyyyy" \
  -H "Idempotency-Key: job-weather-001" \
  -H "Content-Type: application/json" \
  -d '{"cities":["Beijing","Shanghai"]}'
```

受理响应（`202 Accepted`）：

```json
{
  "requestId": "gw_019...",
  "jobId": "gw_019...",
  "runId": "138",
  "status": "Accepted",
  "statusUrl": "/api/open/v1/jobs/gw_019..."
}
```

轮询作业状态（仅允许创建该作业的 `AppId` 查询，他人查询返回 `404`）：

```bash
curl -sS "http://127.0.0.1:9180/api/open/v1/jobs/gw_019..." \
  -H "X-Maguire-Api-Key: mgk_xxxxxxxx_yyyyyyyy"
```

- 执行中：`{ "requestId": "...", "jobId": "...", "runId": "138", "status": "Running" }`
- 已成功：`{ "requestId": "...", "jobId": "...", "runId": "138", "status": "Succeeded", "results": { ... } }`
- 终态失败：`{ "requestId": "...", "jobId": "...", "runId": "138", "status": "Failed", "refunded": true, "error": "..." }`（后续重复轮询时 `refunded` 为 `false`，底层 `(request_id, reason)` 唯一索引保证绝不双倍退费）

---

## 五、限流、配额与计费退费规则

1. **RPM 限流**：按 `grantId + UTC 分钟` 滑窗计数，超限返回 `429 Too Many Requests` 并附带 `Retry-After` 响应头，不扣减日/月配额。
2. **日 / 月原子配额预留**：按授权配置的 `quotaTimeZone` 计算当日/当月周期键，在数据库层以条件更新（`used_count < quota`）原子扣减 `mg_quota_usage`，并发请求不会超卖；同时写入 `mg_quota_ledger`（`reason = "charge"`）。
3. **失败自动幂等退费**：若授权 `billOnFailure == false`，当执行失败（实时失败或异步终态失败）时自动写入 `mg_quota_ledger`（`reason = "refund"`，与 `charge` 同受 `(request_id, reason)` 唯一索引保护）并回退 `mg_quota_usage`。

---

## 六、RFC 7807 错误码表（`application/problem+json`）

| HTTP | 错误码 | 含义 | 处理建议 |
| --- | --- | --- | --- |
| `400` | `MAGUIRE_VALIDATION_002` | 请求体包含禁止的控制平面保留字段 | 检查并移除 `targetUrl`、`tenantId`、`runId`、`secretRef` 等字段 |
| `400` | `MAGUIRE_VALIDATION_003` | 非法 JSON 请求体 | 检查 `Content-Type` 与 JSON 语法 |
| `401` | `MAGUIRE_AUTH_001` | 缺少/无效/已吊销/已过期 API Key，或客户/应用已停用 | 核对密钥或在后台轮换签发新密钥 |
| `403` | `MAGUIRE_DENIED_001` | 目标服务绑定未启用 | 联系平台确认服务上线状态 |
| `403` | `MAGUIRE_DENIED_003` | 应用未获授权或授权已停用 | 在「开放服务 → 商户与密钥授权 → 配额授权」开通 |
| `403` | `MAGUIRE_DENIED_004` | `X-Maguire-Tenant-Id` 不在 `allowedTenantsJson` 白名单内 | 修正请求头或扩大授权白名单 |
| `404` | — | 服务端点或异步作业不存在（或作业不属于当前应用） | 核对 `endpointCode` 与 `requestId` |
| `405` | — | 对非 `StoredQuery` 绑定使用了 `GET` | 改用 `POST` |
| `429` | `MAGUIRE_UNAVAILABLE_005` | 超过 RPM 每分钟速率限制（含 `Retry-After`） | 按 `Retry-After` 退避重试 |
| `429` | `MAGUIRE_UNAVAILABLE_006` | 日配额或月配额已耗尽 | 联系运营调整配额或等待下个周期 |
| `502` / `503` | — | 下游运行时不可达或采集执行失败 | 可携带相同 `Idempotency-Key` 安全重试（`billOnFailure=false` 已自动退费） |

---

## 七、Python 与 C# 快速调用片段

### Python (`urllib.request`)

```python
import json, urllib.request

req = urllib.request.Request(
    "http://127.0.0.1:9180/api/open/v1/market.fx.rates",
    data=json.dumps({}).encode("utf-8"),
    headers={
        "X-Maguire-Api-Key": "mgk_xxxxxxxx_yyyyyyyy",
        "Idempotency-Key": "py-fx-001",
        "Content-Type": "application/json",
    },
    method="POST",
)
with urllib.request.urlopen(req, timeout=20) as resp:
    print(resp.status, resp.headers.get("X-Idempotency-Replayed"), resp.read().decode("utf-8"))
```

### C# (`HttpClient`)

```csharp
using System.Net.Http.Json;

using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:9180") };
http.DefaultRequestHeaders.Add("X-Maguire-Api-Key", "mgk_xxxxxxxx_yyyyyyyy");
http.DefaultRequestHeaders.Add("Idempotency-Key", "cs-fx-001");

using var resp = await http.PostAsJsonAsync("/api/open/v1/market.fx.rates", new { });
Console.WriteLine($"{(int)resp.StatusCode} {await resp.Content.ReadAsStringAsync()}");
```
