# DOM 原型链补环境挑战示例（`js-dom-challenge`）

演示 **场景 B（开发机 `js-src/` + `npm run build` 预构建为无 `node_modules` 单文件 `js/challenge/bundle.cjs`）** 如何在 Maguire `Node.js 24+` 沙箱中运行。

## 1. 适用场景与特点

- 适合包含多文件依赖或完整 DOM 原型链模拟的 JS 脚本：开发机在 `js-src/` 里用 `npm run build` 产出 `js/challenge/bundle.cjs`，**服务器只运行打包后的单文件，严禁携带 `node_modules/`、也不在服务器上执行 `npm install`**。
- 清单使用 **`manifestVersion: 2`**，强制声明 `"requiredCapabilities": ["js.node.v1"]`。
- 打包时 `Maguire.Host pack` 自动计算并写入 `jsBundles[].sha256`，安装与加载阶段强校验完整性与 symlink 逃逸。

## 2. 12 项内置补环境自检清单

`js-src/src/dom-shim.js` 在隔离 Node 进程内存中构建并验证以下 12 项指标：

- `EventTarget -> Node -> Element -> HTMLElement -> HTMLCanvasElement` 原型链继承关系
- `Object.prototype.toString.call(document)` / `canvas` 的 `Symbol.toStringTag`
- `WeakMap` 驱动的 `Function.prototype.toString` 返回 `[native code]`（覆盖 `createElement`、`btoa` 等桩方法）
- `navigator.webdriver === false`、`screen` 尺寸一致性
- 内存测试 `document.cookie` 读写与 Canvas `toDataURL` 指纹哈希

## 3. 运行与自检入参示例

### 3.1 批量自检操作 `challenge.tour`（推荐用于全景图与并发压测）

默认扇出 `16` 条 `challenge.verify` 子任务，单条子任务通过 `delayMs` 在 Node 进程内延迟 `1200ms`，便于在「并发策略全景图」和「集群节点」页面实时观察 `JsSandbox` 槽位与多 Worker 分发：

```json
{
  "count": 16,
  "stepDelayMs": 1200
}
```

> 说明：每次 `challenge.tour` 生成的 `batchKey` 会附加 `context.TaskId`，避免同一秒多次触发出现 `businessKey` 冲突。

### 3.2 单次挑战操作 `challenge.verify`

```json
{
  "nonce": "dom1",
  "timestampMs": 1700000000000,
  "delayMs": 0
}
```

预期返回：`allPassed: true`、`passedCount: 12`、`totalChecks: 12`、`failedChecks: ""`、确定性 `fingerprintHash` 与 `challengeToken`。

### 3.3 并发控制说明（JS 槽位 vs HTTP 并发）

- `challenge.tour` / `challenge.verify` 属于纯 JS 补环境自检任务（不发起物理 HTTP 请求）。
- 现已纳入 `ResourceStageKind.JsSandbox` 统一资源治理：集群级 `Global / Tenant / Solution / Spider / Run / Worker` 的 `maxConcurrency` 会直接限制全集群同时执行的 JS 槽位数（不消耗 HTTP 速率令牌），单机 `NodeJsSandbox.MaxProcesses`（默认 `4`）仍作为宿主进程安全上限。

## 4. 安全红线与升级建议

- 示例里的 `document.cookie` 仅是 Node 内存对象的模拟字段，Maguire 不会将真实 HTTP `Cookie` / `HttpOnly` 凭据注入 JS。
- 本包仅做本地合成自检，不含针对任何第三方商业站点的绕过脚本。
- 若目标确实依赖真实浏览器渲染、WebGL 像素管线或行为轨迹采集，请直接使用 `Maguire.Transport.Playwright`。
