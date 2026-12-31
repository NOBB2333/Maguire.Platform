# 公共外汇参考价示例爬虫（`maguire.samples.fx-rates` v1.1.2）

本示例爬虫通过 **Frankfurter / 欧洲央行（ECB）** 官方免费汇率接口采集多币种参考汇率，演示标准 REST JSON 解析、货币对批量拆行入库与 ISO-4217 码值字典配置。

![Frankfurter 汇率采集流程图](./images/01-fx-flow.png)

---

## 1. 接口发现与特点

- **目标服务**：`https://frankfurter.dev`（开源公共服务，数据直源自欧洲央行 ECB，免 API Key、无签名、无反爬）。
- **核心接口**：
  ```text
  GET https://api.frankfurter.dev/v1/latest?base=USD&symbols=CNY,EUR,JPY,GBP,HKD,SGD,AUD
  ```
- **响应结构**：
  ```json
  {
    "amount": 1.0,
    "base": "USD",
    "date": "2026-12-30",
    "rates": { "AUD": 1.54, "CNY": 7.21, "EUR": 0.92, "GBP": 0.79, "HKD": 7.78, "JPY": 152.3, "SGD": 1.34 }
  }
  ```
- **更新周期**：ECB 每个工作日约 CET 16:00 发布一次参考价；周末与节假日沿用上一交易日日期 `rate_date`。

---

## 2. 公开操作与数据集

- `rates.latest`：按基准货币与目标货币列表批量获取汇率，逐货币对写入 `datasets.tbl_fx_rate_row`，同时写入批次汇总 `datasets.tbl_fx_batch`。
- `rates.pair`：查询单一货币对（如 `USD/CNY`）。

完整字段与 ISO-4217 币种 `valueMap`（覆盖 `USD`、`CNY`、`EUR`、`JPY`、`GBP`、`HKD`、`SGD`、`AUD`、`CAD`、`CHF`、`NZD`、`KRW`）见 [`schemas/datasets.json`](../schemas/datasets.json)。

---

## 3. 在线配置示例

```json
{
  "baseCurrency": "USD",
  "symbols": "CNY,EUR,JPY,GBP,HKD,SGD,AUD"
}
```

- 建议按**每日定时计划**调度（如每天 00:30 UTC 采集一次），既与 ECB 发布节奏匹配又节约带宽。
- 本地 Fake-IP 代理调试时可指定 `apiBaseUrl: "http://127.0.0.1:18089/fx"`。
