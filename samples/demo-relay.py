#!/usr/bin/env python3
"""Local dev loopback relay for Maguire sample spiders (Open-Meteo, Sina Gold, Frankfurter FX).

Serves real upstream API responses on http://127.0.0.1:18089 so local machines using
Clash/Surge Fake-IP TUN (198.18.0.0/15, legitimately blocked by EndpointSecurityPolicy)
can execute the three sample .spider packages end-to-end via --allow-loopback 127.0.0.1:18089.
"""
from http.server import BaseHTTPRequestHandler, HTTPServer
import urllib.parse
import urllib.request

TIMEOUT = 8
CACHE = {}


def fetch_upstream(url: str, headers=None) -> tuple[int, str, bytes]:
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
    server = HTTPServer(("127.0.0.1", 18089), RelayHandler)
    print("Maguire demo relay listening on http://127.0.0.1:18089", flush=True)
    server.serve_forever()
