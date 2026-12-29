#!/usr/bin/env bash
# 【开发自用】发布一版到指定目录（默认桌面 DD2OutfitEditor）：编译 → 覆盖桌面那份。
#
# 只覆盖 exe + DirectXTex.dll + Language/ + res/ + LICENSE + THIRD-PARTY-NOTICES.md；
# `data/`、`logs/`、`settings.json`、`prefs.json` 原地保留——那是用户的游戏目录、偏好和改动。
# 会按进程名杀掉正在运行的实例（含你自己开的窗口）。
# **对外发版（干净 zip、不杀进程、不碰桌面）用 `tools/package.sh`。**
#
# 用法：
#   bash tools/release.sh                 # → ~/Desktop/DD2OutfitEditor
#   bash tools/release.sh "D:/some/dir"   # → 指定目录
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEST="${1:-$HOME/Desktop/DD2OutfitEditor}"

cd "$ROOT"
. tools/_publish.sh

pub_ensure_dotnet

# exe 被占用 → publish 会失败（MSB3021），先尽力停掉
powershell.exe -NoProfile -Command "Stop-Process -Name DD2OutfitEditor -Force -ErrorAction SilentlyContinue" >/dev/null 2>&1 || true
sleep 1

pub_build

echo "== 同步到 $DEST"
mkdir -p "$DEST"
DEST_ABS="$(cd "$DEST" && pwd)"
# 目标目录不能是仓库根、仓库内、或仓库的上级：下面会 rm -rf "$DEST/Language" "$DEST/res"，
# `bash tools/release.sh .` 曾会删掉仓库自己的 Language/ 与 res/。
case "$DEST_ABS" in
  ""|"/"|"$ROOT")
    echo "FAIL: 发布目录不能是仓库根、仓库内或仓库上级: $DEST_ABS" >&2; exit 1 ;;
esac
case "$DEST_ABS/" in
  "$ROOT"/*)
    echo "FAIL: 发布目录不能是仓库根、仓库内或仓库上级: $DEST_ABS" >&2; exit 1 ;;
esac
case "$ROOT/" in
  "$DEST_ABS"/*)
    echo "FAIL: 发布目录不能是仓库根、仓库内或仓库上级: $DEST_ABS" >&2; exit 1 ;;
esac
cp -f "publish/DD2OutfitEditor.exe" "publish/DirectXTex.dll" publish/LICENSE publish/THIRD-PARTY-NOTICES.md "$DEST/"
rm -rf "${DEST:?}/Language" "${DEST:?}/res"
cp -r "publish/Language" "publish/res" "$DEST/"

size=$(du -sh "$DEST" | cut -f1)
echo "OK: $DEST  ($size)"
ls -1 "$DEST"
