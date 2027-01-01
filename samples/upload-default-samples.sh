#!/usr/bin/env bash
set -euo pipefail

# 将 samples/dist/ 下 8 个默认示例爬虫包（不含高考等独立业务包）批量上传并激活到指定 Maguire.Host
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
DIST_DIR="$SCRIPT_DIR/dist"
HOST_URL="${MAGUIRE_HOST_URL:-http://127.0.0.1:5202}"
API_KEY="${MAGUIRE_API_KEY:-}"

if [[ -z "$API_KEY" ]]; then
  echo "用法: MAGUIRE_HOST_URL=http://127.0.0.1:5202 MAGUIRE_API_KEY=<key> bash $0" >&2
  exit 1
fi

DEFAULT_PACKAGES=(
  "maguire.samples.weather"
  "maguire.samples.fx-rates"
  "maguire.samples.gold-quote"
  "maguire.samples.global-pulse"
  "maguire.samples.js-pure-sign"
  "maguire.samples.js-dom-challenge"
  "maguire.samples.browser-snapshot"
  "maguire.samples.browser-dynamic-probe"
)

for pkg_id in "${DEFAULT_PACKAGES[@]}"; do
  spider_file="$DIST_DIR/${pkg_id}-$(python3 -c "
import glob, os, re
files = glob.glob(os.path.join('$DIST_DIR', '${pkg_id}-*.spider'))
def ver_key(p):
    m = re.search(r'-([0-9]+)\.([0-9]+)\.([0-9]+)\.spider$', p)
    return tuple(int(x) for x in m.groups()) if m else (0,0,0)
best = max(files, key=ver_key) if files else ''
print(re.search(r'-([0-9]+\.[0-9]+\.[0-9]+)\.spider$', best).group(1) if best else '')
").spider"
  if [[ ! -f "$spider_file" ]]; then
    echo "[skip] $pkg_id (未找到打包文件)"
    continue
  fi
  echo "[upload] $(basename "$spider_file") -> $HOST_URL"
  curl -fsS -X POST \
    -H "X-Maguire-Api-Key: $API_KEY" \
    -F "file=@$spider_file" \
    "$HOST_URL/v1/packages/uploads?activate=true"
  echo ""
done

echo "Done: default sample packages uploaded and activated."
