#!/usr/bin/env python3
"""界面文案本地化检查（防「英文界面蹦中文 / 裸文案」回归）。

查四类硬编码，任一命中即失败（exit 1）：
  1. Razor 标记里写死的文字（正文节点、placeholder / data-tip / title / aria-label 字面量）——
     文案必须走 L.T(键)；白名单只有专有名词（MOD / NPC / GitHub / 产品名）。
  2. wwwroot/js 字符串字面量里的中文——JS 不该自带文案（全部由 C# 经 L.T 传下去）。
  3. wwwroot/data/*.json 里的中文字符串——数据文件只存数据，显示名住语言包
     （体型滑块 = mq.slider.<key>，14 语言齐全）。
  4. 体型滑块目录（body-sliders.json 非 hidden 项）的每个 key 必须能在 en / zh-CN 语言包的
     mq.slider 里找到。

用法：python tools/lang-audit.py        失败退 1
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "src" / "DD2OutfitEditor"
LANG = ROOT / "Language"
CJK = re.compile(r"[\u4e00-\u9fff]")
PROPER_NOUNS = {"MOD", "NPC", "GitHub", "DD2 Outfit Editor"}


def strip_razor(text: str) -> str:
    text = re.sub(r"@\*.*?\*@", "", text, flags=re.S)
    text = re.sub(r"<!--.*?-->", "", text, flags=re.S)
    text = re.sub(r"<style\b.*?</style>", "", text, flags=re.S)
    text = re.sub(r"<script\b.*?</script>", "", text, flags=re.S)
    return text


def audit_razor(path: Path) -> list[str]:
    raw = path.read_text(encoding="utf-8", errors="ignore")
    top = re.split(r"@code\s*\{", raw)[0]
    top = strip_razor(top)
    rel = path.relative_to(ROOT).as_posix()
    out: list[str] = []

    def bad(text: str) -> bool:
        t = " ".join(text.split())
        if not t or t.startswith("@"):
            return False
        if t in PROPER_NOUNS:
            return False
        # 标记里的 C# 片段（@if / @foreach 的残余）与 HTML 实体不是文案
        if any(ch in t for ch in "{};=<>"):
            return False
        if re.fullmatch(r"&#x?[0-9A-Fa-f]+;", t):
            return False
        return bool(re.search(r"[A-Za-z\u4e00-\u9fff]", t))

    # 正文节点：>文字<（表达式 @ 开头不算；含 @ 的整段是插值混合，跳过）
    for m in re.finditer(r">([^<>]+)<", top):
        t = " ".join(m.group(1).split())
        if not t or "@" in t:
            continue
        if bad(t):
            ln = raw[:m.start()].count("\n") + 1
            out.append(f"{rel}:{ln}  标记正文写死文字：{t[:80]}")
    # 可见属性字面量
    for m in re.finditer(r'(placeholder|data-tip|title|aria-label)\s*=\s*"([^"@][^"]*)"', top):
        v = m.group(2)
        if bad(v):
            ln = raw[:m.start()].count("\n") + 1
            out.append(f"{rel}:{ln}  {m.group(1)} 写死文字：{v[:80]}")
    return out


def strip_js_comments(src: str) -> str:
    src = re.sub(r"/\*.*?\*/", "", src, flags=re.S)
    return "\n".join(re.sub(r"(^|[^:\"'/])//.*$", r"\1", ln) for ln in src.splitlines())


def audit_js(path: Path) -> list[str]:
    raw = path.read_text(encoding="utf-8", errors="ignore")
    src = strip_js_comments(raw)
    rel = path.relative_to(ROOT).as_posix()
    out = []
    for m in re.finditer(r'"((?:[^"\\]|\\.)*)"|\'((?:[^\'\\]|\\.)*)\'|`((?:[^`\\]|\\.)*)`', src):
        v = m.group(1) or m.group(2) or m.group(3) or ""
        if CJK.search(v):
            ln = src[:m.start()].count("\n") + 1
            out.append(f"{rel}:{ln}  JS 字面量含中文：{v[:80]}")
    return out


UI_TEXT_KEYS = {"label", "title", "desc", "caption", "tip", "placeholder", "display"}


def audit_data_json() -> list[str]:
    out = []
    data_dir = SRC / "wwwroot" / "data"
    for path in sorted(data_dir.glob("*.json")):
        if path.name.endswith(".next.json"):
            continue   # 对账用生成物（不随 exe 读，见 docs/probe-manual.md）
        rel = path.relative_to(ROOT).as_posix()

        def walk(node, where, key):
            if isinstance(node, dict):
                for k, v in node.items():
                    walk(v, f"{where}.{k}" if where else k, k)
            elif isinstance(node, list):
                for i, v in enumerate(node):
                    walk(v, f"{where}[{i}]", key)
            elif isinstance(node, str) and key in UI_TEXT_KEYS and CJK.search(node):
                out.append(f"{rel}  {where}  数据里存了界面文案：{node[:60]}")

        walk(json.loads(path.read_text(encoding="utf-8")), "", "")
    return out


def audit_slider_keys() -> list[str]:
    sliders_path = SRC / "wwwroot" / "data" / "body-sliders.json"
    data = json.loads(sliders_path.read_text(encoding="utf-8"))
    visible = [s["key"] for s in data.get("sliders", []) if not s.get("hidden")]
    out = []
    for code in ("en", "zh-CN"):
        p = LANG / f"{code}.json"
        keys = (json.loads(p.read_text(encoding="utf-8")).get("mq") or {}).get("slider") or {}
        missing = [k for k in visible if not keys.get(k)]
        if missing:
            out.append(f"Language/{code}.json  mq.slider 缺 {len(missing)} 个可见滑块名：{missing[:5]}")
    return out


def main() -> int:
    problems: list[str] = []
    for path in sorted(SRC.rglob("*.razor")):
        if "/bin/" in path.as_posix() or "/obj/" in path.as_posix():
            continue
        problems += audit_razor(path)
    for path in sorted((SRC / "wwwroot" / "js").rglob("*.js")):
        problems += audit_js(path)
    problems += audit_data_json()
    problems += audit_slider_keys()

    if problems:
        for p in problems:
            print("  " + p)
        print(f"lang-audit: {len(problems)} 处硬编码文案（改成语言包键 / L.T）")
        return 1
    print("lang-audit: Razor 标记 / JS 字面量 / wwwroot/data 无硬编码中文，体型滑块 key 全有语言包条目")
    return 0


if __name__ == "__main__":
    sys.exit(main())
