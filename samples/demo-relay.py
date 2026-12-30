#!/usr/bin/env python3
"""Maguire 本地开发回环中继服务（支持天气 Open-Meteo、新浪/东财黄金、Frankfurter 汇率及高考接口转发）。

在 http://127.0.0.1:18089 上转发真实上游接口响应，解决本机开启 Clash/Surge Fake-IP TUN
（198.18.0.0/15 会被 Maguire EndpointSecurityPolicy 安全策略拦截）时的本地端到端联调问题；
启动 Maguire.Host 时配合 --allow-loopback 127.0.0.1:18089 使用。
"""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import urllib.parse
import urllib.request

TIMEOUT = 8
CACHE = {}


def fetch_upstream(url: str, headers=None) -> tuple[int, str, bytes]:
    """拉取上游 HTTP 响应并在进程内做简单缓存，减少本地联调重复请求。"""
    if url in CACHE:
        return CACHE[url]
    req = urllib.request.Request(url, headers=headers or {"User-Agent": "Maguire-Sample-Relay/1.0"})
    try:
        with urllib.request.urlopen(req, timeout=TIMEOUT) as resp:
            ctype = resp.headers.get("Content-Type", "application/json; charset=utf-8")
            body = resp.read()
            CACHE[url] = (resp.status, ctype, body)
            return CACHE[url]
    except Exception as exc:
        return 502, "application/json", ('{"error":"' + str(exc).replace('"', "'") + '"}').encode()


class RelayHandler(BaseHTTPRequestHandler):
    """多线程 HTTP 转发处理器：GET 负责天气/黄金/汇率/静态详情，POST 负责高考接口与本地固定桩。"""
    def do_GET(self):
        parsed = urllib.parse.urlparse(self.path)
        if parsed.path.startswith("/weather"):
            upstream = f"https://api.open-meteo.com/v1/forecast?{parsed.query}"
            status, ctype, body = fetch_upstream(upstream)
        elif parsed.path == "/gold/sina":
            upstream = "https://hq.sinajs.cn/list=gds_AUTD,hf_GC,hf_XAU"
            status, ctype, body = fetch_upstream(upstream, {
                "Referer": "https://finance.sina.com.cn/",
                "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36",
            })
        elif parsed.path == "/gold/eastmoney":
            upstream = "https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&fields=f2,f3,f4,f12,f13,f14,f18&secids=118.AUTD,101.GC00Y,122.XAU"
            status, ctype, body = fetch_upstream(upstream, {
                "Referer": "https://quote.eastmoney.com/",
                "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36",
            })
        elif parsed.path.startswith("/fx"):
            upstream = f"https://api.frankfurter.dev/v1/latest?{parsed.query}"
            status, ctype, body = fetch_upstream(upstream)
        elif parsed.path == "/health":
            status, ctype, body = 200, "application/json", b'{"status":"ok"}'
        elif parsed.path.startswith("/gaokao-live/static/"):
            rel = parsed.path[len("/gaokao-live/static"):]
            upstream = f"https://static-data.gaokao.cn{rel}" + (f"?{parsed.query}" if parsed.query else "")
            status, ctype, body = fetch_upstream(upstream, {
                "Accept": "application/json, text/plain, */*",
                "Origin": "https://www.gaokao.cn",
                "Referer": "https://www.gaokao.cn/",
                "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/135.0.0.0 Safari/537.36",
            })
        elif parsed.path.startswith("/gaokao/static/www/2.0/school/") and parsed.path.endswith("/info.json"):
            import json
            parts = parsed.path.split("/")
            sid = int(parts[5]) if len(parts) > 5 and parts[5].isdigit() else 60
            sample_schools = {
                60: {"school_id": 60, "data_code": "122000100", "name": "天津大学", "short": "天大", "province_id": "12", "province_name": "天津", "city_name": "天津市", "town_name": "南开区", "belong": "教育部", "level_name": "本科", "type_name": "理工类", "school_nature_name": "公办", "dual_class_name": "双一流", "f985": "1", "f211": "1", "create_date": "1895", "motto": "实事求是", "school_site": "https://www.tju.edu.cn", "address": "天津市南开区卫津路92号"},
                140: {"school_id": 140, "data_code": "112000200", "name": "清华大学", "short": "清华", "province_id": "11", "province_name": "北京", "city_name": "北京市", "town_name": "海淀区", "belong": "教育部", "level_name": "本科", "type_name": "综合类", "school_nature_name": "公办", "dual_class_name": "双一流", "f985": "1", "f211": "1", "create_date": "1911", "motto": "自强不息，厚德载物", "school_site": "https://www.tsinghua.edu.cn", "address": "北京市海淀区"},
                31: {"school_id": 31, "data_code": "112000100", "name": "北京大学", "short": "北大", "province_id": "11", "province_name": "北京", "city_name": "北京市", "town_name": "海淀区", "belong": "教育部", "level_name": "本科", "type_name": "综合类", "school_nature_name": "公办", "dual_class_name": "双一流", "f985": "1", "f211": "1", "create_date": "1898", "motto": "思想自由，兼容并包", "school_site": "https://www.pku.edu.cn", "address": "北京市海淀区颐和园路5号"},
            }
            payload = {"code": "0000", "message": "fixture-ok", "data": sample_schools.get(sid, {"school_id": sid, "name": f"示例高校#{sid}", "province_name": "浙江"})}
            status, ctype, body = 200, "application/json; charset=utf-8", json.dumps(payload, ensure_ascii=False).encode("utf-8")
        else:
            status, ctype, body = 404, "application/json", b'{"error":"not_found"}'

        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_POST(self):
        import json
        parsed = urllib.parse.urlparse(self.path)
        length = int(self.headers.get("Content-Length", "0"))
        raw = self.rfile.read(length) if length > 0 else b"{}"
        try:
            req_body = json.loads(raw.decode("utf-8"))
        except Exception:
            req_body = {}
        uri = req_body.get("uri", "")
        if parsed.path == "/gaokao-live/web/api":
            import hashlib, hmac, base64
            target_url = "https://api.zjzw.cn/web/api"
            sign_fields = [(k, str(req_body.get(k, ""))) for k in sorted(req_body.keys()) if k != "signsafe"]
            msg = target_url + "?" + "&".join(f"{k}={v}" for k, v in sign_fields)
            b64 = base64.b64encode(hmac.new(b"D23ABC@#56", msg.encode("utf-8"), hashlib.sha1).digest()).decode("utf-8")
            req_body["signsafe"] = hashlib.md5(b64.encode("utf-8")).hexdigest()
            cache_key = target_url + "|" + json.dumps(req_body, sort_keys=True, ensure_ascii=False)
            if cache_key in CACHE:
                status, ctype, body = CACHE[cache_key]
            else:
                fwd = urllib.request.Request(
                    target_url,
                    data=json.dumps(req_body).encode("utf-8"),
                    headers={
                        "Accept": "application/json, text/plain, */*",
                        "Content-Type": "application/json",
                        "Origin": "https://www.gaokao.cn",
                        "Referer": "https://www.gaokao.cn/",
                        "User-Agent": "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 Chrome/135.0.0.0 Safari/537.36",
                    },
                    method="POST",
                )
                try:
                    with urllib.request.urlopen(fwd, timeout=TIMEOUT) as resp:
                        ctype = resp.headers.get("Content-Type", "application/json; charset=utf-8")
                        body = resp.read()
                        status = resp.status
                        CACHE[cache_key] = (status, ctype, body)
                except Exception as exc:
                    status, ctype, body = 502, "application/json", json.dumps({"error": str(exc)}).encode("utf-8")
        elif parsed.path == "/gaokao/web/api" and uri == "apidata/api/gkv3/school/lists":
            prov = str(req_body.get("province_id", "33"))
            page = int(req_body.get("page", 1))
            if page == 1:
                items = [
                    {"school_id": 60, "name": "天津大学", "province_id": "12", "province_name": "天津", "city_name": "天津市", "county_name": "南开区", "level_name": "本科", "type_name": "理工类", "nature_name": "公办", "dual_class_name": "双一流", "f985": 1, "f211": 1, "belong": "教育部", "code_enroll": "1005600", "rank": "13"},
                    {"school_id": 140, "name": "清华大学", "province_id": "11", "province_name": "北京", "city_name": "北京市", "county_name": "海淀区", "level_name": "本科", "type_name": "综合类", "nature_name": "公办", "dual_class_name": "双一流", "f985": 1, "f211": 1, "belong": "教育部", "code_enroll": "1000300", "rank": "1"},
                    {"school_id": 31, "name": "北京大学", "province_id": "11", "province_name": "北京", "city_name": "北京市", "county_name": "海淀区", "level_name": "本科", "type_name": "综合类", "nature_name": "公办", "dual_class_name": "双一流", "f985": 1, "f211": 1, "belong": "教育部", "code_enroll": "1000100", "rank": "2"},
                ]
            else:
                items = []
            payload = {"code": "0000", "message": f"fixture-schools-p{prov}", "data": {"item": items, "numFound": len(items)}}
            status, ctype, body = 200, "application/json; charset=utf-8", json.dumps(payload, ensure_ascii=False).encode("utf-8")
        elif parsed.path == "/gaokao/scores/apidata/web" and uri == "v1/school/province_score":
            sid = int(req_body.get("school_id", 60))
            year = int(req_body.get("year", 2024))
            items = [
                {"school_id": sid, "name": "天津大学" if sid == 60 else ("清华大学" if sid == 140 else "北京大学"), "year": year, "local_batch_id": 16, "local_batch_name": "平行录取一段", "local_province_name": "浙江", "local_type_name": "综合", "min": 661 if sid == 60 else 700, "min_section": 7896 if sid == 60 else 80, "num": "-", "proscore": 492, "sg_info": "", "sg_name": "", "special_group": "0", "xclevel_name": "", "zslx_name": "普通类", "diff": 169 if sid == 60 else 208}
            ]
            payload = {"code": 0, "message": "fixture-scores", "data": {"item": items, "numFound": len(items)}}
            status, ctype, body = 200, "application/json; charset=utf-8", json.dumps(payload, ensure_ascii=False).encode("utf-8")
        elif parsed.path == "/gaokao/scores/apidata/web" and uri == "v1/school/special_score":
            items = [
                {"sp_name": "应用统计学", "remark": "（中外合作办学）", "min": "613", "min_section": "40636", "average": "616.4", "is_score_range": 2, "min_range": "-", "min_rank_range": "-", "zslx_name": "中外合作办学", "sg_info": "物理、化学(2科必选)"},
                {"sp_name": "数字媒体技术", "remark": "（中外合作办学）", "min": "610", "min_section": "43538", "average": "615.64", "is_score_range": 2, "min_range": "-", "min_rank_range": "-", "zslx_name": "中外合作办学", "sg_info": "物理、化学(2科必选)"},
                {"sp_name": "应用物理学", "remark": "（中外合作办学）", "min": "605", "min_section": "48700", "average": "608.7", "is_score_range": 2, "min_range": "-", "min_rank_range": "-", "zslx_name": "中外合作办学", "sg_info": "物理、化学(2科必选)"},
            ]
            payload = {"code": 0, "message": "fixture-majors", "data": {"item": items, "numFound": len(items)}}
            status, ctype, body = 200, "application/json; charset=utf-8", json.dumps(payload, ensure_ascii=False).encode("utf-8")
        else:
            status, ctype, body = 404, "application/json", b'{"error":"not_found"}'

        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, fmt, *args):
        pass


if __name__ == "__main__":
    server = ThreadingHTTPServer(("127.0.0.1", 18089), RelayHandler)
    print("Maguire demo relay listening on http://127.0.0.1:18089", flush=True)
    server.serve_forever()
