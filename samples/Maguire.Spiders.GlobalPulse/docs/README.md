# 全球 24 城气象巡检演示爬虫（`maguire.samples.global-pulse` v1.0.1）

本示例爬虫专为 **中长耗时实时监控体验（默认全程约 60–80 秒）** 设计。通过内置 24 个全球主要城市的异步扇出与可控节奏延时（`stepDelayMs`），你可以在任务执行期间从容切换查看 **总览、运行列表、双 Worker 集群拓扑、并发限流槽位与结果明细** 五大监控视图。

![全球 24 城气象巡检流程图](./images/01-global-pulse-flow.png)

---

## 1. 设计目标与监控观察指南

常规单请求示例通常在 1 秒内结束，很难在界面上完整观察运行态指标变化。`global-pulse` 通过「24 城扇出 + 前后两段节奏延时」创造出一个清晰、平稳、真实拉取上游数据的 1 分钟+ 演示窗口：

| 页面 / 视图 | 推荐观察点 |
| --- | --- |
| **总览（Overview）** | 观察吞吐曲线、活跃任务数与实时成功计数随 24 城逐批落库而递增 |
| **运行列表与详情（Runs）** | 查看父任务 `pulse.tour` 快速完成并扇出 24 个 `pulse.city` 子任务，实时追踪队列与耗时 |
| **集群拓扑（Cluster）** | 在双 Worker 模式下观察 `pulse.city` 子任务被均衡分发到两个执行节点 |
| **并发策略（Concurrency）** | 将 Run 并发设为 `1` 或 `2`、RPS 设为 `0.4` 时，可在 **并发策略** 中清晰观察实时排队与配额树背压（backpressure）；设为更高并发可体验吞吐加速 |
| **结果明细（Results）** | 查看逐城新增的 `GlobalPulseCityDto` 记录，大区代码与 29 个 WMO 天气码自动翻译为中文 |

> **小提示**：启动运行时若想在 **并发策略** 页面持续观察实时排队、令牌桶与配额树背压效果，建议将 Run 并发设为 `1` 或 `2`，并将 RPS 设为 `0.4`。

---

## 2. 内置 24 城覆盖范围

| 大区代码 | 中文大区 | 包含城市（编码 / 中文名） |
| --- | --- | --- |
| `CN` | 中国内地（12 城） | `Beijing` 北京、`Shanghai` 上海、`Guangzhou` 广州、`Shenzhen` 深圳、`Hangzhou` 杭州、`Chengdu` 成都、`Wuhan` 武汉、`Xian` 西安、`Nanjing` 南京、`Chongqing` 重庆、`Tianjin` 天津、`Suzhou` 苏州 |
| `APAC` | 亚太地区（6 城） | `HongKong` 香港、`Tokyo` 东京、`Seoul` 首尔、`Singapore` 新加坡、`Bangkok` 曼谷、`Sydney` 悉尼 |
| `EU` | 欧洲（3 城） | `London` 伦敦、`Paris` 巴黎、`Frankfurt` 法兰克福 |
| `NA` | 北美（3 城） | `NewYork` 纽约、`SanFrancisco` 旧金山、`Toronto` 多伦多 |

---

## 3. 参数说明与推荐默认值

两个公开操作为 `pulse.tour`（批量巡检入口）与 `pulse.city`（单城采集子任务）。参数表单支持一键填入推荐默认值：

| 参数 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `cities` | `string[]` | 全部 24 城 | 支持英文编码或中文名筛选子集；留空时默认巡检全部 24 城 |
| `forecastDays` | `integer` | `3` | 未来预报天数，自动限制在 `1–7` 天 |
| `stepDelayMs` | `integer` | `3200` | 单城总停留延时（`0–10000` ms），拆分为请求前后两段以错峰出站并保持槽位可见（24 城 × 3.2s 含网络往返约 1 分钟+） |
| `apiBaseUrl` | `string` | `http://127.0.0.1:18089/weather` | 默认走本机回环中继，兼容 Clash/Surge Fake-IP TUN 代理环境；直连公网时可改为 `https://api.open-meteo.com/v1/forecast` |

---

## 4. 启动示例配置

- **标准 60–80 秒实时演示（推荐直接点击「填入推荐默认值」）**：
  ```json
  {
    "forecastDays": 3,
    "stepDelayMs": 3200,
    "apiBaseUrl": "http://127.0.0.1:18089/weather"
  }
  ```
- **快速冒烟验证（3 城、无延时）**：
  ```json
  {
    "cities": ["Beijing", "Tokyo", "London"],
    "forecastDays": 1,
    "stepDelayMs": 0,
    "apiBaseUrl": "http://127.0.0.1:18089/weather"
  }
  ```
