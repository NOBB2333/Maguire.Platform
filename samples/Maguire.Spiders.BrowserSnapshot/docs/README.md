# 浏览器渲染快照采集 (`browser-snapshot`)

使用宿主托管的 Playwright Chromium 传输层（`transportId: "playwright"`，声明能力 `transport.playwright.v1`）抓取目标网页的完整渲染后 HTML，提取标题、描述、H1、链接数量、脚本数量与渲染耗时。

## 环境前置

- 宿主节点（`Maguire.Host`）需具备可用的 Playwright Chromium 二进制（可执行 `playwright install chromium`）。
- 可通过控制台「运行域能力探测」查看 `/v1/capabilities` 中的 `playwright.available` 状态。

## 暴露操作

- `snapshot.tour`：按 URL 列表异步扇出批量浏览器渲染任务。
- `snapshot.capture`：单页 Playwright 渲染并提取结构化 DOM 快照。

## 安全边界

- 所有浏览器导航与子资源请求均经过宿主 `PlaywrightEgressProxy` 与 `ResourceGovernor` 的浏览器槽位限流及 SSRF 校验，爬虫包本身不直接启动浏览器进程或绕过代理。
