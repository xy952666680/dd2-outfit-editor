#!/usr/bin/env python3
"""检查 Lua 探针里「调用了但从没定义」的全局函数。

编译检查（lupa）只能发现语法错，发现不了 `write_state` 这类漏定义 —— 那要等游戏里报
"global 'write_state' is not callable (a nil value)" 才暴露，代价是一次往返。

用法：python tools/lint-lua-globals.py res/probe/autorun/*.lua
"""
from __future__ import annotations

import re
import sys

# Lua 关键字 + 标准库 + REFramework 注入的全局，这些不算未定义
KNOWN = {
    "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if",
    "in", "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
    "assert", "error", "ipairs", "next", "pairs", "pcall", "print", "rawequal", "rawget",
    "rawlen", "rawset", "require", "select", "setmetatable", "getmetatable", "tonumber",
    "tostring", "type", "unpack", "xpcall", "string", "table", "math", "os", "io", "coroutine",
    "json", "sdk", "re", "draw", "imgui", "fs", "log", "reframework", "via", "Vector3f",
    "Vector4f", "Matrix4x4f", "Guid", "sdk", "thread", "managed_object",
}

CALL = re.compile(r"(?<![\w.:])([A-Za-z_]\w*)\s*\(")
DEF_FUNC = re.compile(r"(?:local\s+)?function\s+([A-Za-z_]\w*)")
DEF_LOCAL = re.compile(r"local\s+([A-Za-z_]\w*)\s*(?:=|,|\n)|local\s+function\s+([A-Za-z_]\w*)")
DEF_ASSIGN = re.compile(r"^\s*(?:local\s+)?([A-Za-z_]\w*)\s*=\s*(?:function|\{|\"|')", re.M)


def strip_comments_and_strings(src: str) -> str:
    """去掉注释和字符串，避免把注释里的文字当成调用。"""
    out = []
    i, n = 0, len(src)
    while i < n:
        if src.startswith("--[[", i):
            j = src.find("]]", i)
            i = n if j < 0 else j + 2
            out.append("\n")
        elif src.startswith("--", i):
            j = src.find("\n", i)
            i = n if j < 0 else j + 1
            out.append("\n")
        elif src[i] in "\"'":
            q = src[i]
            j = i + 1
            while j < n and src[j] != q:
                j += 2 if src[j] == "\\" else 1
            i = j + 1
            out.append('""')
        elif src.startswith("[[", i):
            j = src.find("]]", i)
            i = n if j < 0 else j + 2
            out.append('""')
        else:
            out.append(src[i])
            i += 1
    return "".join(out)


def check(path: str) -> list[str]:
    raw = open(path, encoding="utf-8").read()
    src = strip_comments_and_strings(raw)
    defined = set()
    for m in DEF_FUNC.finditer(src):
        defined.add(m.group(1))
    for m in DEF_LOCAL.finditer(src):
        defined.add(m.group(1) or m.group(2))
    for m in DEF_ASSIGN.finditer(src):
        defined.add(m.group(1))
    # 表构造里的函数字段不算，这里只看顶层标识符
    problems = []
    for m in CALL.finditer(src):
        name = m.group(1)
        if name in KNOWN or name in defined:
            continue
        line = src[: m.start()].count("\n") + 1
        problems.append(f"{path}:{line}: 调用了未定义的 '{name}'")
    return problems


def main(argv: list[str]) -> int:
    paths = argv[1:] or ["res/probe/autorun"]
    import glob
    import os

    files: list[str] = []
    for p in paths:
        files.extend(sorted(glob.glob(os.path.join(p, "*.lua"))) if os.path.isdir(p) else [p])
    bad = 0
    for f in files:
        probs = check(f)
        if probs:
            bad += len(probs)
            print("\n".join(probs))
    print(f"\n检查 {len(files)} 个文件，问题 {bad} 处")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
