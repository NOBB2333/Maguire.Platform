#!/usr/bin/env bash
set -euo pipefail

# 使用官方 Maguire.Host pack 一键编译并打包 Maguire.Platform 8 个内置默认示例爬虫包（不含高考等独立业务包）
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/../.." && pwd)"
DIST_DIR="$SCRIPT_DIR/dist"
HOST_DLL="${MAGUIRE_HOST_DLL:-$ROOT_DIR/Maguire.Framework/host/Maguire.Host/bin/Release/net11.0/Maguire.Host.dll}"

if [[ -d "/Users/wong/.local/share/mise/installs/dotnet/11.0.100" ]]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-/Users/wong/.local/share/mise/installs/dotnet/11.0.100}"
  export DOTNET_ROOT_ARM64="${DOTNET_ROOT_ARM64:-$DOTNET_ROOT}"
  export PATH="$DOTNET_ROOT:$PATH"
fi
export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-Major}"

if [[ ! -f "$HOST_DLL" ]]; then
  echo "错误：未找到 Maguire.Host.dll：$HOST_DLL" >&2
  echo "请先构建 Maguire.Framework/host/Maguire.Host，或通过环境变量 MAGUIRE_HOST_DLL 指定路径。" >&2
  exit 1
fi

mkdir -p "$DIST_DIR"

PROJECTS=(
  "Maguire.Spiders.Weather"
  "Maguire.Spiders.FxRates"
  "Maguire.Spiders.GoldQuote"
  "Maguire.Spiders.GlobalPulse"
  "Maguire.Spiders.JsPureSign"
  "Maguire.Spiders.JsDomChallenge"
  "Maguire.Spiders.BrowserSnapshot"
  "Maguire.Spiders.BrowserDynamicProbe"
)

for proj in "${PROJECTS[@]}"; do
  csproj="$SCRIPT_DIR/$proj/$proj.csproj"
  if [[ ! -f "$csproj" ]]; then
    echo "[skip] $proj (csproj missing)"
    continue
  fi
  echo "[build] $proj"
  dotnet build "$csproj" -c Release --nologo
  echo "[pack] $proj -> $DIST_DIR"
  dotnet "$HOST_DLL" pack --project "$csproj" --configuration Release --output "$DIST_DIR"
done

echo "Done: all 8 default sample packages packed into $DIST_DIR"
