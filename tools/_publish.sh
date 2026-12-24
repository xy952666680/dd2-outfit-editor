#!/usr/bin/env bash
# 共用构建（被 tools/release.sh 与 tools/package.sh source，不单独执行）。
#
# 两个脚本只在「产物去哪」上不同：
#   release.sh —— 开发自用：覆盖桌面那份（会按进程名杀实例）
#   package.sh —— 对外发版：组装 dist/ + 打 zip + 冒烟（不杀进程、不碰桌面）
# 构建参数只有这一份（四参数少一个 → 1.41 亿字节还散装 dll；含内置字体后单文件 exe 约 83 MB）。
#
# 调用约定：调用方先 cd 到仓库根，然后 `. tools/_publish.sh`。

pub_ensure_dotnet() {
  # 本机 SDK 装在 $HOME/.dotnet；PATH 里可能只有运行时。判据是「这个 dotnet 报得出 SDK」
  if [ -x "$HOME/.dotnet/dotnet" ] && ! dotnet --list-sdks 2>/dev/null | grep -q .; then
    # 原生 exe 不认 MSYS 路径（/c/...）：DOTNET_ROOT 用 C:/... 形式；PATH 仍用 POSIX 让 bash 找得到 dotnet
    _dotnet_root="$HOME/.dotnet"
    if command -v cygpath >/dev/null 2>&1; then _dotnet_root="$(cygpath -m "$HOME/.dotnet")"; fi
    export DOTNET_ROOT="$_dotnet_root"
    export PATH="$HOME/.dotnet:$PATH"
  fi
}

pub_version() {
  # 版本号唯一来源：csproj 的 <Version>（/api/appinfo 读的也是编进去的程序集版本）
  sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/DD2OutfitEditor/DD2OutfitEditor.csproj | head -1
}

pub_build() {
  echo "== publish（Release / win-x64 / 单文件自包含）"
  # 语言包是 Content + PreserveNewest，增量发布会认为「已复制」而不再拷；
  # 曾因此发布出空 Language/（界面所有标签退回键名）。只删 publish/Language 没用，必须整个 publish/ 重来。
  rm -rf publish
  dotnet publish src/DD2OutfitEditor/DD2OutfitEditor.csproj \
    -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
    -o publish --nologo -v q >/dev/null

  # 文件类要「非空」（0 字节 = 解压不全 / 杀软清空）；目录只判存在（MSYS 下目录 -s 恒为假）
  for need in DD2OutfitEditor.exe DirectXTex.dll LICENSE THIRD-PARTY-NOTICES.md; do
    [ -s "publish/$need" ] || { echo "FAIL: publish/ 缺 $need（或 0 字节）"; return 1; }
  done
  for need in Language res; do
    [ -d "publish/$need" ] || { echo "FAIL: publish/ 缺 $need"; return 1; }
  done
  # 目录存在 ≠ 里面有东西：Language/ 空着 → 整个界面显示键名
  local lang_count
  lang_count=$(ls -1 publish/Language/*.json 2>/dev/null | wc -l)
  [ "$lang_count" -gt 0 ] || { echo "FAIL: publish/Language 里没有 json（界面会退回键名）"; return 1; }
  echo "   Version: $(pub_version) · Language: $lang_count 个语言包"
}
