#!/usr/bin/env bash
# Maguire 本地一键启动脚本（开发/演示用）
# 依次启动 4 个本地进程（Scheme A: 5200–5204 连续端口段，避开 1Panel 8080）：
#   1) 18089 - demo-relay.py（本机 Fake-IP 环境下用于测试示例爬虫与高考 fixture）
#   2) 5202/5203 - Maguire.Host（爬虫运行时引擎：真正干活、跑任务、存结果）
#   3) 5200/5201 - XiHan.BasicApp.Host（平台后端：管理菜单、账号、服务绑定、API Key、对外网关）
#   4) 4200 - Vite 前端（线上 5200 - 1000：http://127.0.0.1:4200）
#
# 用法：
#   bash Maguire.Platform/samples/start-local-stack.sh
# 停止：按 Ctrl+C（会一起停掉这 4 个进程）

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
PLATFORM_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
ROOT_DIR="$(cd "$PLATFORM_DIR/.." && pwd)"
FRAMEWORK_DIR="$ROOT_DIR/Maguire.Framework"
LOG_DIR="${TMPDIR:-/tmp}/maguire-local-logs"
mkdir -p "$LOG_DIR"

export DOTNET_ROOT="${DOTNET_ROOT:-/Users/wong/.local/share/mise/installs/dotnet/11.0.100}"
export DOTNET_ROOT_ARM64="${DOTNET_ROOT_ARM64:-$DOTNET_ROOT}"
export DOTNET_ROLL_FORWARD=Major

PIDS=()
cleanup() {
  echo ""
  echo "正在停止 Maguire 本地进程..."
  for pid in "${PIDS[@]:-}"; do
    kill "$pid" 2>/dev/null || true
  done
  wait 2>/dev/null || true
  echo "已全部停止。"
}
trap cleanup EXIT INT TERM

echo "1/4 启动示例与高考本地中继 (127.0.0.1:18089) ..."
python3 "$SCRIPT_DIR/demo-relay.py" >"$LOG_DIR/relay.log" 2>&1 &
PIDS+=($!)

echo "2/4 启动爬虫运行时引擎 Maguire.Host (HTTP 5202 / gRPC 5203) ..."
(
  cd "$FRAMEWORK_DIR"
  MAGUIRE_API_KEYS="mg-dev-admin-key=default:admin:runs:read,runs:write,tasks:read,tasks:write,spiders:read,spiders:write,plugins:read,plugins:write,plans:read,plans:write,failures:read,failures:write,cluster:read,cluster:write,resources:read,resources:write,results:read,results:write,assets:read,assets:write,events:read,events:write,secrets:read,secrets:write,metrics:read" \
  MAGUIRE_SECRET_MASTER_KEY="MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=" \
  exec dotnet host/Maguire.Host/bin/Release/net11.0/Maguire.Host.dll \
    --role All --storage Postgres \
    --connection "Host=127.0.0.1;Port=5432;Database=maguire_runtime;Username=postgres;Password=postgres" \
    --host 127.0.0.1 --port 5202 --grpc-port 5203 \
    --partitions 4 --worker-id worker-local-01 --concurrency 8 \
    --packages-root "$SCRIPT_DIR/host-packages" \
    --allowed-artifact-root "$SCRIPT_DIR/dist" \
    --allow-loopback 127.0.0.1:18089 --allow-loopback-webhooks --print-ready-json
) >"$LOG_DIR/host.log" 2>&1 &
PIDS+=($!)

echo "3/4 启动平台后端 XiHan.BasicApp.Host (HTTP 5200 / gRPC 5201) ..."
(
  cd "$PLATFORM_DIR/backend/src/XiHan.BasicApp.Host"
  ASPNETCORE_ENVIRONMENT=Development \
  BasicApp__Auth__CaptchaEnabled=false \
  Kestrel__Endpoints__Http__Url=http://127.0.0.1:5200 \
  Kestrel__Endpoints__Grpc__Url=http://127.0.0.1:5201 \
  exec dotnet bin/Release/net11.0/XiHan.BasicApp.Host.dll
) >"$LOG_DIR/platform.log" 2>&1 &
PIDS+=($!)

echo "4/4 启动前端控制台 Vite (http://127.0.0.1:4200) ..."
(
  cd "$PLATFORM_DIR/frontend"
  VITE_PORT=4200 VITE_DEV_PROXY_TARGET=http://localhost:5200 \
  exec pnpm dev --port 4200 --host 127.0.0.1
) >"$LOG_DIR/vite.log" 2>&1 &
PIDS+=($!)

echo ""
echo "全部已拉起！日志目录：$LOG_DIR"
echo "  - 你打开浏览器监控的地方： http://127.0.0.1:4200"
echo "  - 登录账号： superadmin / SuperAdmin@123"
echo "  - 引擎底层健康检查：       http://127.0.0.1:5202/health/live"
echo "  - 平台后端健康检查：       http://127.0.0.1:5200/health/live"
echo "按 Ctrl+C 一键停止所有进程。"
wait
