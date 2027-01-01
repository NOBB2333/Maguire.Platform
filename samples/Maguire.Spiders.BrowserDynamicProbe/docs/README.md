# 动态页面渲染探针 (`browser-dynamic-probe`)

使用宿主托管的 Playwright Chromium 传输层（`transportId: "playwright"`，声明能力 `transport.playwright.v1`）验证动态渲染网页的可达性、DOM 关键结构（`<h1>` / `<h2>` / `<main>`、`<script>`）与正文关键字命中情况。

## 环境前置

- 宿主节点（`Maguire.Host`）需安装 Playwright Chromium 二进制（`playwright install chromium`）。
- 未安装时，`Maguire.Host` `/v1/capabilities` 会诚实汇报 `playwright.available = false`，并在派发时拒绝加载或执行依赖 `transport.playwright.v1` 的任务。

## 暴露操作

- `probe.batch`：批量扇出多目标页面探针任务。
- `probe.page`：对单个 URL 执行 Playwright 渲染、正文清洗与关键字校验。
