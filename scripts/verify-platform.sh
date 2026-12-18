#!/usr/bin/env bash
set -euo pipefail

if ! command -v dotnet >/dev/null 2>&1 || [[ "$(dotnet --version 2>/dev/null || true)" != 11.* ]]; then
  FALLBACK_DOTNET="$HOME/.local/share/mise/installs/dotnet/11.0.100"
  if [[ -d "$FALLBACK_DOTNET" ]]; then
    export PATH="$FALLBACK_DOTNET:$PATH"
  fi
fi
ACTIVE_DOTNET_BIN="$(command -v dotnet)"
RESOLVED_DOTNET_DIR="$(python3 -c 'import os,sys; print(os.path.dirname(os.path.realpath(sys.argv[1])))' "$ACTIVE_DOTNET_BIN")"
if [[ ! -d "$RESOLVED_DOTNET_DIR/shared" ]]; then
  SDK_ROOT_FROM_LIST="$(dotnet --list-sdks 2>/dev/null | awk '/^11\./ { sub(/^[^[]*\[/, ""); sub(/\/sdk\].*$/, ""); print; exit }')"
  if [[ -n "$SDK_ROOT_FROM_LIST" && -d "$SDK_ROOT_FROM_LIST/shared" ]]; then
    RESOLVED_DOTNET_DIR="$SDK_ROOT_FROM_LIST"
    export PATH="$RESOLVED_DOTNET_DIR:$PATH"
  fi
fi
export DOTNET_ROOT="$RESOLVED_DOTNET_DIR"
export DOTNET_ROOT_ARM64="$RESOLVED_DOTNET_DIR"
unset DOTNET_ROOT_X64 || true

PLAT_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
cd "$PLAT_ROOT"

echo "=== [Platform 1/7] Strict 6-project Maguire.Platform invariant & git ignore check ==="
PLAT_CSPROJ_COUNT="$(find "$PLAT_ROOT" -name '*.csproj' | wc -l | tr -d ' ')"
if [ "$PLAT_CSPROJ_COUNT" != "6" ]; then
  echo "ERROR: Expected strictly 6 Platform .csproj files, found $PLAT_CSPROJ_COUNT"
  exit 1
fi
if git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
  IGNORED_CSPROJ="$(git ls-files --others --ignored --exclude-standard '*.csproj' || true)"
  if [ -n "$IGNORED_CSPROJ" ]; then
    echo "ERROR: Ignored .csproj files detected by git in Maguire.Platform:"
    echo "$IGNORED_CSPROJ"
    exit 1
  fi
  TRACKED_PLAT_CSPROJ_COUNT="$(git ls-files '*.csproj' | wc -l | tr -d ' ')"
  if [ "$TRACKED_PLAT_CSPROJ_COUNT" != "6" ]; then
    echo "ERROR: Expected strictly 6 git-tracked/staged Platform .csproj files, found $TRACKED_PLAT_CSPROJ_COUNT"
    exit 1
  fi
fi
echo "OK: Platform csproj = $PLAT_CSPROJ_COUNT"

echo "=== [Platform 2/7] Zero cross-repository ProjectReference check ==="
if rg -n '<ProjectReference\s+Include="[^"]*(\.\./\.\./\.\./|Maguire\.(Abstractions|Sdk|Runtime|Frontier|Scheduling|Cluster|Transport|Assets|Parsing|Delivery|Hosting|Generators|Persistence|Storage|Coordination|Messaging|Host))' "$PLAT_ROOT" --glob '*.csproj'; then
  echo "ERROR: Cross-repository ProjectReference detected in Maguire.Platform"
  exit 1
fi
echo "OK: zero cross-repository ProjectReferences in Maguire.Platform"

echo "=== [Platform 3/7] Secret & credential scan ==="
if rg -n --glob '!*.md' --glob '!scripts/verify-platform.sh' --glob '!tests/**' --glob '!web/node_modules/**' --glob '!web/dist/**' "(AKIA[0-9A-Z]{16}|BEGIN (RSA|EC|OPENSSH) PRIVATE KEY)" src solutions web/src; then
  echo "ERROR: Potential credential pattern detected in Maguire.Platform!"
  exit 1
fi
echo "OK: zero credential leaks detected"

TMP_PLAT_CACHE="$(mktemp -d)"
trap 'rm -rf "$TMP_PLAT_CACHE"' EXIT
mkdir -p "$TMP_PLAT_CACHE/nuget-packages"
if [ -d "$HOME/.nuget/packages" ]; then
  for pkg_dir in "$HOME/.nuget/packages"/*; do
    [ -e "$pkg_dir" ] || continue
    base_name="$(basename "$pkg_dir")"
    case "$base_name" in
      maguire.*) ;;
      *) ln -s "$pkg_dir" "$TMP_PLAT_CACHE/nuget-packages/$base_name" ;;
    esac
  done
fi
rm -rf "$TMP_PLAT_CACHE/nuget-packages"/maguire.*

echo "=== [Platform 4/7] Cold maguire.* cache --locked-mode restore ==="
NUGET_PACKAGES="$TMP_PLAT_CACHE/nuget-packages" dotnet restore Maguire.Platform.slnx --locked-mode --packages "$TMP_PLAT_CACHE/nuget-packages"
echo "OK: Cold maguire.* cache --locked-mode restore passed"

echo "=== [Platform 5/7] Platform Release build (0 warnings / 0 errors) ==="
NUGET_PACKAGES="$TMP_PLAT_CACHE/nuget-packages" dotnet build Maguire.Platform.slnx -c Release --no-restore -warnaserror

echo "=== [Platform 6/7] Platform Release tests (Architecture + Unit + PG16 Integration + Live Maguire.Host E2E) ==="
NUGET_PACKAGES="$TMP_PLAT_CACHE/nuget-packages" dotnet test --solution Maguire.Platform.slnx -c Release --no-build --minimum-expected-tests 48

echo "=== [Platform 7/7] Platform Vue 3 + TypeScript + vxe-table frontend build & PG cleanup check ==="
if [ ! -d "$PLAT_ROOT/web/node_modules" ] || [ "$PLAT_ROOT/web/package-lock.json" -nt "$PLAT_ROOT/web/node_modules/.package-lock.json" ]; then
  rm -rf "$PLAT_ROOT/web/node_modules"
  if [ -f "$PLAT_ROOT/web/package-lock.json" ]; then
    npm --prefix "$PLAT_ROOT/web" ci
  else
    npm --prefix "$PLAT_ROOT/web" install
  fi
fi
npm --prefix "$PLAT_ROOT/web" run build

if ! command -v psql >/dev/null 2>&1; then
  for pg_bin in /opt/homebrew/opt/postgresql@16/bin /opt/homebrew/bin /usr/local/bin; do
    if [[ -x "$pg_bin/psql" ]]; then
      export PATH="$pg_bin:$PATH"
      break
    fi
  done
fi
if ! command -v psql >/dev/null 2>&1; then
  echo "ERROR: psql client not found on PATH; PostgreSQL database cleanup verification is BLOCKED."
  exit 1
fi

PG_CHECK_HOST="${MAGUIRE_TEST_PG_HOST:-${PGHOST:-127.0.0.1}}"
PG_CHECK_PORT="${MAGUIRE_TEST_PG_PORT:-${PGPORT:-5432}}"
PG_CHECK_USER="${MAGUIRE_TEST_PG_USER:-${PGUSER:-wong}}"
if ! LEFTOVER_DBS="$(psql -h "$PG_CHECK_HOST" -p "$PG_CHECK_PORT" -U "$PG_CHECK_USER" -d postgres -v ON_ERROR_STOP=1 -tAc "SELECT datname FROM pg_database WHERE datname LIKE 'maguire_%';")"; then
  echo "ERROR: Failed to verify leftover PostgreSQL databases on $PG_CHECK_HOST:$PG_CHECK_PORT"
  exit 1
fi
if [ -n "$LEFTOVER_DBS" ]; then
  echo "ERROR: Leftover ephemeral PostgreSQL databases detected on $PG_CHECK_HOST:$PG_CHECK_PORT:"
  echo "$LEFTOVER_DBS"
  exit 1
fi
echo "OK: 0 leftover maguire_* PostgreSQL databases on $PG_CHECK_HOST:$PG_CHECK_PORT"
echo "=== ALL MAGUIRE.PLATFORM CHECKS PASSED ==="
