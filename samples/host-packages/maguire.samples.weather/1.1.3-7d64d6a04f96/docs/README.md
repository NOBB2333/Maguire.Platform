# 公共天气预报示例爬虫（`maguire.samples.weather` v1.1.2）

本示例爬虫演示如何基于 **Open-Meteo** 公共免 API Key 气象接口，利用 Maguire 的 Frontier 异步扇出机制批量采集全球多城市实时天气与未来多日气温预报。

![Open-Meteo 天气采集流程图](./images/01-weather-flow.png)

---

## 1. 接口发现与参数说明

- **目标站点**：`https://open-meteo.com`（免费开放、免注册、无 Cookie、无签名）。
- **核心接口**：
  ```text
  GET https://api.open-meteo.com/v1/forecast
      ?latitude=39.9042
      &longitude=116.4074
      &current=temperature_2m,relative_humidity_2m,wind_speed_10m,weather_code
      &daily=temperature_2m_max,temperature_2m_min
      &timezone=Asia%2FShanghai
      &forecast_days=3
  ```
- **两个公开操作**：
  - `forecast.cities`：按入参 `cities`（留空默认北京、上海、深圳、广州、杭州、成都、东京、伦敦 8 城）异步扇出子任务并输出批次汇总。
  - `forecast.city`：采集单城市实时天气与多日最低/最高气温。

---

## 2. 数据集与 WMO 天气代码字典

完整字段定义与 `valueMap` 见 [`schemas/datasets.json`](../schemas/datasets.json)。核心 `weather_code` 遵循世界气象组织 **WMO 4677** 标准：

| 代码 | 中文现象 | 代码 | 中文现象 |
| --- | --- | --- | --- |
| `0` | 晴朗 | `61 / 63 / 65` | 小雨 / 中雨 / 大雨 |
| `1 / 2 / 3` | 大部晴朗 / 多云 / 阴天 | `71 / 73 / 75` | 小雪 / 中雪 / 大雪 |
| `45 / 48` | 雾 / 冻雾 | `80 / 81 / 82` | 小阵雨 / 中阵雨 / 强阵雨 |
| `51 / 53 / 55` | 小/中/大毛毛雨 | `95 / 96 / 99` | 雷暴 / 雷暴伴小冰雹 / 雷暴伴大冰雹 |

---

## 3. 在线配置示例与限速建议

```json
{
  "forecastDays": 5,
  "cities": [
    { "city": "Beijing", "latitude": 39.9042, "longitude": 116.4074, "timeZone": "Asia/Shanghai" },
    { "city": "Hangzhou", "latitude": 30.2741, "longitude": 120.1551, "timeZone": "Asia/Shanghai" }
  ]
}
```

- Open-Meteo 公共层对常规频率十分友好，建议单机并发 `2～4`、定时任务间隔 `≥ 15 分钟` 即可满足业务看板需求。
- 在开发机 Fake-IP 代理环境下，可传入 `apiBaseUrl: "http://127.0.0.1:18089/weather"` 走本地中继。
