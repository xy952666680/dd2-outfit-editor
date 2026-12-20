#!/usr/bin/env bash
# 【对外发版】打一份干净的发布包：dist/DD2OutfitEditor-<版本>-win-x64.zip
#
#   - 不杀进程、不碰桌面那份（那是对内开发同步，见 tools/release.sh）
#   - 包内顶层只允许 6 项：DD2OutfitEditor.exe / DirectXTex.dll / Language/ / res/ /
#     LICENSE / THIRD-PARTY-NOTICES.md —— 不含 data/ logs/ settings.json prefs.json wwwroot *.pdb
#   - 打完把 zip 解压到临时空目录起一次 --headless 冒烟：
#       · 日志有 `==== start http://127.0.0.1:N` 且 /api/appinfo 的 version == csproj 的 <Version>，
#         license / thirdParty 为 true
#       · 解压目录里没有禁止项
#       · Release exe 里 `--web-from-disk`（开发期捷径，仅 Debug）命中 0
#
# 用法：bash tools/package.sh
set -euo pipefail

# 任何一步失败都清干净（set -e 下断言失败直接退出，走不到后面的 kill / rm）
# 别把这个变量叫 TMP：bash 里给它赋值会连带改掉导出的环境变量 TMP（系统临时目录），
# 之后 dotnet publish 拿到的 TMP 是空串，MSBuild 的临时目录就落到当前目录（仓库根）里，
# 留下一堆随机名/乱码名的空文件夹（实测 2026-12-21）。
STAGE_TMP=""
PID=""
cleanup() {
  if [ -n "$PID" ]; then kill "$PID" 2>/dev/null || true; fi
  if [ -n "$STAGE_TMP" ]; then rm -rf "$STAGE_TMP" 2>/dev/null || true; fi
}
trap cleanup EXIT

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
. tools/_publish.sh

pub_ensure_dotnet
VER="$(pub_version)"
[ -n "$VER" ] || { echo "FAIL: csproj 里读不到 <Version>"; exit 1; }
NAME="DD2OutfitEditor-$VER-win-x64"
STAGE="dist/$NAME"
ZIP="dist/$NAME.zip"

pub_build

echo "== 组装 $STAGE"
rm -rf "$STAGE" "$ZIP"
mkdir -p "$STAGE"
cp -f publish/DD2OutfitEditor.exe publish/DirectXTex.dll publish/LICENSE publish/THIRD-PARTY-NOTICES.md "$STAGE/"
cp -r publish/Language publish/res "$STAGE/"

TOP_ALLOW=" DD2OutfitEditor.exe DirectXTex.dll LICENSE THIRD-PARTY-NOTICES.md Language res "
for f in "$STAGE"/*; do
  b="$(basename "$f")"
  case "$TOP_ALLOW" in *" $b "*) ;; *) echo "FAIL: 包里出现不允许的顶层项 $b"; exit 1;; esac
done
for bad in data logs settings.json prefs.json wwwroot; do
  [ ! -e "$STAGE/$bad" ] || { echo "FAIL: 包里不该有 $bad"; exit 1; }
done

echo "== 打 zip → $ZIP"
python - "$STAGE" "$ZIP" <<'PY'
import os, sys, zipfile
stage, out = sys.argv[1], sys.argv[2]
root = os.path.basename(stage)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for dp, _, fs in os.walk(stage):
        for f in sorted(fs):
            full = os.path.join(dp, f)
            z.write(full, os.path.join(root, os.path.relpath(full, stage)).replace("\\", "/"))
print("   zip:", out, os.path.getsize(out), "bytes")
PY

echo "== 冒烟（zip 解到临时空目录起一次 --headless）"
STAGE_TMP="$(mktemp -d)"
if command -v cygpath >/dev/null 2>&1; then STAGE_TMP="$(cygpath -m "$STAGE_TMP")"; fi
python - "$ZIP" "$STAGE_TMP" <<'PY'
import sys, zipfile
zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])
PY
APP="$STAGE_TMP/$NAME"

for bad in data logs settings.json prefs.json wwwroot; do
  [ ! -e "$APP/$bad" ] || { echo "FAIL: 解压目录顶层有禁止项：$bad"; rm -rf "$STAGE_TMP"; exit 1; }
done
bad="$(find "$APP" -name '*.pdb' | head -1 || true)"
[ -z "$bad" ] || { echo "FAIL: 解压目录有 .pdb：$bad"; rm -rf "$STAGE_TMP"; exit 1; }

python - "$APP/DD2OutfitEditor.exe" <<'PY'
import sys
b = open(sys.argv[1], "rb").read()
hit = b.find("--web-from-disk".encode("utf-16-le")) >= 0 or b.find(b"--web-from-disk") >= 0
if hit:
    print("FAIL: Release exe 里命中 --web-from-disk（开发期开关不许进正式包）")
    sys.exit(1)
print("   --web-from-disk hits: 0")
PY

# BaseDir = exe 所在目录（不依赖 cwd），所以直接把临时目录里的 exe 挂后台即可
"$APP/DD2OutfitEditor.exe" --headless >/dev/null 2>&1 &
PID=$!
PORT=""
for i in $(seq 1 60); do
  PORT="$(grep -o 'http://127.0.0.1:[0-9]*' "$APP/logs/app.log" 2>/dev/null | tail -1 || true)"
  [ -n "$PORT" ] && break
  sleep 0.5
done
if [ -z "$PORT" ]; then
  echo "FAIL: 冒烟起不来（logs/app.log 里没有 start 行）"; cat "$APP/logs/app.log" 2>/dev/null | tail -20
  exit 1   # trap 负责 kill + 删临时目录
fi
INFO="$(curl -sS -m 10 "$PORT/api/appinfo" || true)"
echo "   port=$PORT appinfo=$INFO"
python - "$VER" "$INFO" <<'PY'
import json, sys
ver, raw = sys.argv[1], sys.argv[2]
try:
    d = json.loads(raw)
except Exception:
    print("FAIL: /api/appinfo 不是 JSON：", raw[:200]); sys.exit(1)
if d.get("version") != ver: print("FAIL: appinfo.version =", d.get("version"), "期望", ver); sys.exit(1)
if not d.get("license"): print("FAIL: appinfo.license 不是 true（LICENSE 没在包里）"); sys.exit(1)
if not d.get("thirdParty"): print("FAIL: appinfo.thirdParty 不是 true（THIRD-PARTY-NOTICES.md 没在包里）"); sys.exit(1)
print("   version/license/thirdParty OK")
PY

kill "$PID" 2>/dev/null || true
for i in $(seq 1 20); do kill -0 "$PID" 2>/dev/null || break; sleep 0.3; done
if kill -0 "$PID" 2>/dev/null; then echo "WARN: 冒烟进程未退出（pid $PID），临时目录留着：$STAGE_TMP"; exit 1; fi
rm -rf "$STAGE_TMP"
echo "OK: $ZIP"
ls -la "$ZIP"
