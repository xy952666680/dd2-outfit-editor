#!/usr/bin/env bash
# 「能提交」的全部机器检查，一条命令跑完：build → 纯逻辑断言 → JS 语法 → UI 棘轮 → 架构规则 → UI 清理（死 CSS/孤儿组件/未用导出）→ 文档对账 → 数据库自检 → 语言包一致性（全语言包键对齐/无空键/占位符一致）→ 真窗口 UI 审计（可选步）。
# 用法：bash tools/check.sh      （在任何目录都能跑；失败即非 0 退出）
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

# 本机 SDK 装在用户目录（$HOME/.dotnet）；PATH 里的 dotnet 可能只有运行时、没有 SDK。
# 判据是「这个 dotnet 报得出 SDK」，不是「PATH 里有没有 dotnet」——否则 build 会以
# "No .NET SDKs were found" 失败，看起来像代码坏了。
if [ -x "$HOME/.dotnet/dotnet" ] && ! dotnet --list-sdks 2>/dev/null | grep -q .; then
  # 原生 exe（apphost / dotnet.exe）不认 MSYS 路径：DOTNET_ROOT 必须给 C:/... 形式，否则 Debug exe
  # 会弹「You must install or update .NET」；PATH 仍用 POSIX 形式让 bash 找得到 dotnet。
  _dotnet_root="$HOME/.dotnet"
  if command -v cygpath >/dev/null 2>&1; then _dotnet_root="$(cygpath -m "$HOME/.dotnet")"; fi
  export DOTNET_ROOT="$_dotnet_root"
  export PATH="$HOME/.dotnet:$PATH"
fi

echo "== 1/10 build"
dotnet build src/DD2OutfitEditor/DD2OutfitEditor.csproj -c Debug --nologo -v q

echo "== 2/10 tests（掩码 / 可见性 / 批量计划 / 打包 / 落盘 / UiLint）"
dotnet run --project src/DD2OutfitEditor.Tests --nologo -v q

echo "== 3/10 js-syntax + imports（语法 + 模块图）"
if command -v node >/dev/null 2>&1; then
  # node 是原生 exe：git-bash 的 mktemp 给 `/tmp/...`，它打不开——换成 C:/... 才认
  jstmp="$(mktemp -d)"
  if command -v cygpath >/dev/null 2>&1; then
    jstmp="$(cygpath -m "$jstmp")"
  fi
  jsn=0
  while IFS= read -r f; do
    cp "$f" "$jstmp/check.mjs"
    if ! node --check "$jstmp/check.mjs" 2>"$jstmp/err.txt"; then
      echo "FAIL: $f"
      cat "$jstmp/err.txt"
      rm -rf "$jstmp"
      exit 1
    fi
    jsn=$((jsn + 1))
  done < <(find src/DD2OutfitEditor/wwwroot/js -name '*.js' | sort)
  rm -rf "$jstmp"
  echo "js files checked: $jsn"
  if [ "$jsn" -eq 0 ]; then
    echo "FAIL: wwwroot/js 底下一个 .js 都没扫到（路径改了？这一步正在空转）"
    exit 1
  fi
  # 语法过了不等于模块图对：路径拼错、具名导入写错名字在语法上都合法，
  # 只会在运行期炸。set -e 会让它的非 0 直接终止整个 check.sh。
  node tools/js-imports.mjs
  # 循环依赖（wwwroot/js 模块图双向 / 多跳环）：环不影响语法检查，但会让模块初始化顺序变成玄学
  node scripts/check-cycles.mjs
  # 体型求值器自检（body-eval.js：默认=rest / 身高 215 / 腰高 ±100 / clamp / 旋转）
  node tools/body-eval-selftest.mjs
else
  echo "SKIP: node 不在 PATH（本轮没做 JS 语法检查，也没做模块图检查）"
fi

echo "== 4/10 ui-lint（over baseline 必须 0）"
out="$(dotnet run --project src/DD2OutfitEditor/DD2OutfitEditor.csproj -- --ui-lint 2>&1 || true)"
echo "$out" | grep -E 'violations:' | tail -1
if ! echo "$out" | grep -q 'over baseline: 0'; then
  echo "$out" | tail -40
  echo "FAIL: ui-lint 超过基线（基线只许减，不许加）"
  exit 1
fi

echo "== 5/10 arch-lint（架构硬规则，越界即红）"
arch="$(dotnet run --project src/DD2OutfitEditor/DD2OutfitEditor.csproj -- --arch-lint 2>&1 || true)"
echo "$arch" | grep -E 'arch violations:' | tail -1
if ! echo "$arch" | grep -q 'arch violations: 0'; then
  echo "$arch" | grep -E '^  A[0-9]' | head -20
  echo "FAIL: 架构硬规则越界（见 architecture.md §16 规则表）"
  exit 1
fi

echo "== 6/10 ui-clean（死 CSS / 孤儿组件 / 未用 JS 导出，over baseline 必须 0）"
if command -v node >/dev/null 2>&1; then
  node tools/ui-clean.mjs
else
  echo "SKIP: node 不在 PATH（本轮没做 ui-clean）"
fi

echo "== 7/10 doc-lint（architecture.md 点名的文件/目录必须存在）"
python tools/doc_lint.py

echo "== 8/10 registry-verify（data-registry.sqlite 自检；有游戏目录文件缺失时自动跳过）"
python tools/registry.py verify --allow-missing-dataset

echo "== 9/10 lang-check + lang-audit（Language/*.json 全部语言包键一致：不缺键 / 无空键 / 无空值 / 占位符与 en 一致；Razor 标记 / JS 字面量 / wwwroot/data 无硬编码文案）"
python tools/lang-check.py
python tools/lang-audit.py

echo "== 10/10 ui-audit（文字按钮规格，要真 WebView2 离屏窗口；没 WebView2 / 已有 GUI 实例在跑则跳过）"
# 可选步：--ui-audit 起一个离屏的真窗口跑 tools/ui-audit.js，读渲染后的 getComputedStyle（判据见 docs/ui-spec.md §3）。
#  - 没装 WebView2 Runtime / 没有交互桌面 → SKIP（不判红）
#  - 已有 GUI 实例在跑（非 headless 的单实例互斥）→ 进程立刻退出、没有 AUDIT 行 → SKIP（提示关窗口）
#  - 真跑了就必须 textBad:0；脚本读/执行失败（exit 2/3）算红
ui_exe="src/DD2OutfitEditor/bin/Debug/net10.0-windows/DD2OutfitEditor.exe"
has_wv2=0
if command -v reg >/dev/null 2>&1; then
  for key in 'HKLM\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' \
             'HKLM\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' \
             'HKCU\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'; do
    if reg query "$key" /v pv >/dev/null 2>&1; then has_wv2=1; break; fi
  done
fi
if [ ! -f "$ui_exe" ]; then
  echo "SKIP: ui-audit（找不到 $ui_exe）"
elif [ "$has_wv2" -ne 1 ]; then
  echo "SKIP: ui-audit（本机没装 WebView2 Runtime / 无桌面环境）"
else
  aud_tmp="$(mktemp)"
  aud_out=0
  if command -v timeout >/dev/null 2>&1; then
    timeout 150 "$ui_exe" --ui-audit > "$aud_tmp" 2>&1 || aud_out=$?
  else
    "$ui_exe" --ui-audit > "$aud_tmp" 2>&1 || aud_out=$?
  fi
  aud_line="$(grep -a '^AUDIT ' "$aud_tmp" | tail -1 || true)"
  rm -f "$aud_tmp"
  if [ -n "$aud_line" ] && echo "$aud_line" | grep -q '"textBad":0'; then
    echo "$aud_line" | grep -o '"total":[0-9]*\|"textBad":[0-9]*' | tr '\n' ' '; echo "(textBad:0 通过)"
  elif [ -n "$aud_line" ]; then
    echo "$aud_line" | cut -c1-800
    echo "FAIL: ui-audit 有按钮没跟上规格（按 docs/ui-spec.md §3 控件规格表改）"
    exit 1
  elif [ "$aud_out" -eq 2 ] || [ "$aud_out" -eq 3 ]; then
    echo "FAIL: ui-audit 脚本读取/执行失败（exit $aud_out）"
    exit 1
  elif [ "$aud_out" -eq 124 ] || [ "$aud_out" -eq 143 ]; then
    echo "SKIP: ui-audit 超时（150s）——多半没有交互桌面"
  else
    echo "SKIP: ui-audit 没跑起来（已有 GUI 实例在跑？关掉再跑；或这台没有交互桌面/WebView2）"
  fi
fi

echo "OK: build + tests + js-syntax + ui-lint + arch-lint + ui-clean + doc-lint + registry-verify + lang-check + lang-audit 全绿（ui-audit 跑了就必须 0，跳过会标注）"
