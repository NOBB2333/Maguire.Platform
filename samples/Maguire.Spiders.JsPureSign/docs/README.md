# 纯 JS 签名挑战示例（`js-pure-sign`）

演示 **场景 A（零构建纯 JS，无 `npm`、无打包器）** 如何在 Maguire `Node.js 24+` 沙箱中运行。

## 1. 适用场景与特点

- 适合纯算法逆向签名（HMAC / AES / 自定义摘要）以及轻量环境桩（`window` / `navigator` / `screen`），**无需 npm 或构建器**。
- 清单使用 **`manifestVersion: 2`**，强制声明 `"requiredCapabilities": ["js.node.v1"]`。
- 未安装 **Node.js 24+** 或未开启 `--enable-js-sandbox` 的 Worker 节点会自动过滤掉该版本，**不会误领或失败**。

## 2. 目录结构

```text
Maguire.Spiders.JsPureSign/
├── JsPureSignSpider.cs      # C# 调用 context.Js.EvaluateAsync<JsSignPayload>("sign", ...)
├── spider.json              # manifestVersion: 2 + jsBundles[id="sign"]
├── js/sign/
│   ├── env.js               # 用 Object.defineProperty 定义 navigator / window / screen
│   └── sign.js              # CommonJS 导出 module.exports.sign(input)
├── schemas/config.json      # 启动配置 Schema
├── schemas/datasets.json    # 输出表字段字典
└── docs/README.md           # 本文档（控制台「查看文档」可见）
```

## 3. 运行与自检入参示例

### 3.1 批量巡检操作 `sign.tour`（推荐用于全景图与并发压测）

默认扇出 `16` 条 `sign.verify` 子任务，单条子任务通过 `delayMs` 在 Node 进程内延迟 `1200ms`，便于在「并发策略全景图」和「集群节点」页面实时观察 `JsSandbox` 槽位与多 Worker 分发：

```json
{
  "count": 16,
  "stepDelayMs": 1200,
  "path": "/api/v1/items"
}
```

> 说明：每次 `sign.tour` 生成的 `batchKey` 会附加 `context.TaskId`，避免同一秒多次触发出现 `businessKey` 冲突。

### 3.2 单次签名操作 `sign.verify`

```json
{
  "path": "/api/v1/items",
  "timestampMs": 1700000000000,
  "nonce": "demo1",
  "delayMs": 0,
  "params": {
    "page": "1",
    "sort": "price_asc",
    "keyword": "laptop"
  }
}
```

预期返回：`sandboxProfiles: "js.node.v1"`、64 位十六进制 `signature`、`canonicalQuery`、`envDigest` 与 `token`。

### 3.3 并发控制说明（JS 槽位 vs HTTP 并发）

- `sign.tour` / `sign.verify` 属于纯 JS 算力任务（不发起物理 HTTP 请求）。
- 现已纳入 `ResourceStageKind.JsSandbox` 统一资源治理：集群级 `Global / Tenant / Solution / Spider / Run / Worker` 的 `maxConcurrency`（例如为 `Spider:js-pure-sign` 设置 `maxConcurrency: 2`）会直接限制全集群同时执行的 JS 槽位数（不消耗 HTTP 速率令牌），单机 `NodeJsSandbox.MaxProcesses`（默认 `4`）仍作为宿主进程安全上限。

## 4. 安全与实现注意

- Node 24/25 的 `globalThis.navigator` 为只读 getter，`env.js` 必须使用 `Object.defineProperty`。
- 每次调用在独立隔离 Node 子进程中运行，宿主清洗所有敏感环境变量并通过 `--permission --allow-fs-read` 限定只读目录；结束立即回收进程。
- 不向 JS 注入任何真实 HTTP `Cookie` / `HttpOnly` 凭据。
