#!/usr/bin/env python3
"""Language/*.json 一致性检查：en 为基准，zh-CN / ja 不许缺键；任何语言不许有空键名（""）或空值。

用法：python tools/lang-check.py       失败退 1
"""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LANGS = ROOT / "Language"
REQUIRED = ["en", "zh-CN", "ja"]


def flatten(node, prefix=""):
    out = {}
    if isinstance(node, dict):
        for k, v in node.items():
            key = f"{prefix}.{k}" if prefix else k
            if k == "":
                raise ValueError(f"空键名（在 {prefix or '<root>'} 下）")
            if isinstance(v, dict):
                out.update(flatten(v, key))
            else:
                out[key] = v
    return out


def load(code):
    path = LANGS / f"{code}.json"
    if not path.exists():
        raise ValueError(f"缺少 {path.relative_to(ROOT)}")
    with path.open(encoding="utf-8") as fh:
        return flatten(json.load(fh))


def main():
    errors = []
    texts = {}
    for code in REQUIRED:
        try:
            texts[code] = load(code)
        except Exception as exc:  # noqa: BLE001 — 报告所有可读性问题
            errors.append(f"{code}.json: {exc}")
    if errors:
        print("\n".join(errors))
        return 1

    base = texts["en"]
    for code in REQUIRED[1:]:
        missing = sorted(k for k in base if k not in texts[code])
        extra = sorted(k for k in texts[code] if k not in base)
        if missing:
            errors.append(f"{code}.json 缺 {len(missing)} 键: {', '.join(missing[:10])}" + (" …" if len(missing) > 10 else ""))
        if extra:
            errors.append(f"{code}.json 多出 {len(extra)} 键: {', '.join(extra[:10])}" + (" …" if len(extra) > 10 else ""))

    for code, table in texts.items():
        empty = sorted(k for k, v in table.items() if not isinstance(v, str) or not v.strip())
        if empty:
            errors.append(f"{code}.json 有 {len(empty)} 个空值: {', '.join(empty[:10])}")

    if errors:
        print("lang-check FAIL:")
        for e in errors:
            print("  " + e)
        return 1
    print(f"lang-check: {len(base)} 键 × {len(REQUIRED)} 语言一致（无空键 / 无缺键）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
