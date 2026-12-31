# 黄金基准实时行情示例爬虫（`maguire.samples.gold-quote` v1.1.2）

本示例爬虫采集三大黄金基准品种：**上海金 Au(T+D)**（`AUTD`）、**COMEX 黄金期货**（`GC`）、**伦敦现货黄金**（`XAU`），并内置**主备双源自动降级**与**Latin1 编码规避**实践。

![黄金行情主备采集流程图](./images/01-gold-flow.png)

---

## 1. 上游接口发现与主备降级设计

| 优先级 | 数据源 | 接口地址 | 编码与关键请求头 |
| --- | --- | --- | --- |
| 主源 | 新浪财经 | `GET https://hq.sinajs.cn/list=gds_AUTD,hf_GC,hf_XAU` | 响应使用 GB18030，爬虫以 `Encoding.Latin1` 解码数值字段以防乱码异常；必须携带 `Referer: https://finance.sina.com.cn/` |
| 备用源 | 东方财富 push2 | `GET https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&fields=f2,f3,f4,f12,f13,f14,f18&secids=118.AUTD,101.GC00Y,122.XAU` | 标准 UTF-8 JSON；仅在主源异常或品种不全时按缺口补齐；携带 `Referer: https://quote.eastmoney.com/` |

`v1.1.2` 已通过 `EmitSerializedResultAsync` 无损保留新浪的开盘/最高/最低/买一/卖一/报价时间/原始行串（`raw_line`），以及东方财富的 `f3/f4/f12/f13/f14` 等原始字段。

---

## 2. 公开操作与码值字典

- `gold.snapshot`：一次性拉取全部 3 个基准品种并输出批次快照（`GoldSnapshotDto`）。
- `gold.symbol`：查询单个品种报价（入参 `symbol` 支持 `AUTD`、`GC`、`XAU`）。

关键枚举映射（详见 [`schemas/datasets.json`](../schemas/datasets.json)）：

| 字段 | 码值映射 |
| --- | --- |
| `symbol` | `AUTD` = 上海金 Au(T+D) · `GC` = COMEX 黄金期货 · `XAU` = 伦敦现货黄金 |
| `unit` | `CNY/g` = 人民币/克 · `USD/oz` = 美元/金衡盎司 |
| `source` | `sina` = 新浪财经（主源） · `eastmoney` = 东方财富 push2（备用源） |
| `market_code` | `118` = 上海黄金交易所 · `101` = COMEX 期货市场 · `122` = 国际贵金属现货 |

---

## 3. 在线调试与限速建议

```json
{
  "symbol": "AUTD",
  "apiBaseUrl": "http://127.0.0.1:18089"
}
```

- 建议轮询频率控制在 `30s～5min`，避免短时间高频打扰行情网关；若 `sina` 临时限流，系统会自动平滑降级到 `eastmoney`。
