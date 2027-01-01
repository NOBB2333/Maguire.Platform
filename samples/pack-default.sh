#!/usr/bin/env bash
set -euo pipefail

# 一键编译并打包 Maguire.Platform 内置默认示例爬虫包（不含高考等独立业务包）
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
DIST_DIR="$SCRIPT_DIR/dist"
mkdir -p "$DIST_DIR"

DOTNET_BIN="${DOTNET_BIN:-dotnet}"
if ! command -v "$DOTNET_BIN" >/dev/null 2>&1 && [[ -x "$HOME/.local/share/mise/installs/dotnet/11.0.100/dotnet" ]]; then
  DOTNET_BIN="$HOME/.local/share/mise/installs/dotnet/11.0.100/dotnet"
fi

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
  proj_dir="$SCRIPT_DIR/$proj"
  csproj="$proj_dir/$proj.csproj"
  if [[ ! -f "$csproj" ]]; then
    echo "[skip] $proj (csproj missing)"
    continue
  fi
  echo "[build] $proj"
  "$DOTNET_BIN" build "$csproj" -c Release
  pkg_id="$(python3 -c "import json; d=json.load(open('$proj_dir/spider.json')); print(d['packageId'])")"
  ver="$(python3 -c "import json; d=json.load(open('$proj_dir/spider.json')); print(d['version'])")"
  out_file="$DIST_DIR/${pkg_id}-${ver}.spider"
  rm -f "$out_file"
  (
    cd "$proj_dir/bin/Release/net11.0"
    zip -qr "$out_file" . -x "*.DS_Store"
  )
  echo "[pack] $out_file"
done

echo "Done: all 8 default sample packages packed into $DIST_DIR"
