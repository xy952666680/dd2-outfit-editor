#!/usr/bin/env python3
"""文档对不上代码 = 红。

只做一件能机器判的事：`docs/` 现役文档（architecture / README / probe-manual / mesh-gid-split / ui-spec）
里点名的源文件 / 样式表 / 目录必须真的存在（`data-registry.md` 是生成物，不扫）。
（「这个函数还叫不叫这个名字」这类不做——正则认不全，反而会逼着人去写假话。）

三类引用合成一个集合（去重）再判：
  1. 反引号里的文件路径            `Core/Model/MaskView.cs`
  2. 代码块里不带反引号的文件路径   src/DD2OutfitEditor/Web/ApiServer.cs
  3. 目录引用（以 / 结尾）          `wwwroot/js/viewer/`

判据统一是「名字 + **从末尾对齐的目录链**」：
`Core/MaskView.cs` 不能命中 `Core/Model/MaskView.cs`（按子集判的话，目录少写一层也过）。
目录树（`├─ `/`└─ ` 画的那种）里的条目是短语，父目录写在上一行，所以先按缩进还原成完整路径
再判：`wwwroot/` 底下写 `res/pfb-templates/`，判的是 `.../wwwroot/res/pfb-templates`，
不会命中仓库根上那个 `res/pfb-templates`——写错层级就是要红。

用法：python tools/doc_lint.py [--verbose]      # 有缺失即非 0 退出
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
DOCS = [ROOT / "docs" / n for n in (
    "architecture.md", "README.md", "probe-manual.md", "mesh-gid-split.md", "ui-spec.md", "backlog.md")]

EXTS = "cs|razor|css|js|json|sh|md|py"

# 1) 反引号里的文件路径
INLINE_RE = re.compile(r"`([A-Za-z0-9_./-]+\.(?:" + EXTS + r"))`")
# 2) 代码块（``` 围栏）里不带反引号的路径；`(?![A-Za-z0-9_])` 挡住 `X.csproj` 被截成 `X.cs`
FENCE_RE = re.compile(r"^```[^\n]*\n(.*?)^```", re.S | re.M)
FENCE_PATH_RE = re.compile(
    r"(?<![/A-Za-z0-9_.-])([A-Za-z0-9_][A-Za-z0-9_./-]*\.(?:" + EXTS + r"))(?![A-Za-z0-9_])"
)
# 3) 目录引用：以 / 结尾、前面不接着别的路径字符、后面不接着路径字符或通配
DIR_RE = re.compile(r"(?<![A-Za-z0-9_./-])([A-Za-z0-9_][A-Za-z0-9_./-]*/)(?![A-Za-z0-9_*<-])")

# 目录树：`│  ├─ xxx` 这种行，`├`/`└` 的列位置就是层级
TREE_ENTRY = re.compile(r"^[│| ]*[├└]─\s+(\S+)")
TREE_ROOT = re.compile(r"^\s*([A-Za-z0-9_][A-Za-z0-9_./-]*/)\s*$")
WORD = re.compile(r"^([A-Za-z0-9_][A-Za-z0-9_./-]*)")
FILE_EXT = re.compile(r"\.(?:" + EXTS + r")$")

# 反引号里常见「代码片段」而不是路径，靠这些前缀过滤掉
NOISE = ("--", "http", "www.", "…", "T(", "（）")
# 代码块 / 目录树里的片段常带通配、占位符、命令参数（`mods/*.zip`、`folder/<Json>`、`Save(...)`）
FRAGMENT_NOISE = NOISE + ("*", "<", ">", "(", "…")
# 占位示例与运行时数据目录不是仓库文件
SKIP_PREFIX = ("data/", "reframework/", "REE-Lib/")  # 运行数据 / 游戏侧目录 / 外部库源码（不在本仓库）
SKIP_PARTS = ("Xxx", "Foo", "Bar")
# 构建产物 / VCS 目录既不是仓库内容，也会让扫描变慢
SKIP_DIR_PARTS = {"obj", "bin", ".git", "node_modules", ".vs"}
SKIP_PATH_PARTS = (".git/", "/obj/", "/bin/", "node_modules/", "/.vs/")


def repo_tree() -> tuple[list[pathlib.Path], list[pathlib.Path]]:
    files, dirs = [], []
    for path in ROOT.rglob("*"):
        posix = "/" + path.as_posix()
        if any(s in posix for s in SKIP_PATH_PARTS):
            continue
        if path.is_dir():
            dirs.append(path.relative_to(ROOT))
        elif path.is_file():
            files.append(path.relative_to(ROOT))
    return files, dirs


def tree_entries(body: str) -> list[tuple[str, str]]:
    """把目录树按缩进还原成完整路径，返回 [(token, "file"/"dir")]。

    只处理「至少两个 ├─/└─ 条目」的围栏（流程图里也有 ├─，但那些条目不是目录名，
    顶多是 `Program.Main` 这种符号，过不了扩展名/目录链判据）。
    """
    lines = body.splitlines()
    if sum(1 for ln in lines if TREE_ENTRY.match(ln)) < 2:
        return []

    out: list[tuple[str, str]] = []
    stack: list[tuple[int, str]] = []  # (列, 该层目录的完整路径)
    for ln in lines:
        entry = TREE_ENTRY.match(ln)
        if not entry:
            root = TREE_ROOT.match(ln)  # 树根单独占一行：`src/DD2OutfitEditor/`
            if root and not stack:
                stack.append((-1, root.group(1).rstrip("/")))
            continue

        word = entry.group(1)
        if any(n in word for n in FRAGMENT_NOISE):
            continue
        head = WORD.match(word)
        if not head:
            continue
        token = head.group(1)

        col = ln.index("├") if "├" in ln else ln.index("└")
        while stack and stack[-1][0] >= col:
            stack.pop()
        prefix = stack[-1][1] + "/" if stack else ""
        full = prefix + token.rstrip("/")

        if token.endswith("/"):
            out.append((full + "/", "dir"))
            stack.append((col, full))
        elif FILE_EXT.search(token) and "/" in full:
            out.append((full, "file"))
    return out


def collect_refs(text: str) -> dict[str, tuple[str, str]]:
    """返回 {token: (kind, 来源)}，按出现顺序去重。kind ∈ {"file", "dir"}。"""
    refs: dict[str, tuple[str, str]] = {}

    def add_file(token: str, source: str) -> None:
        token = token.lstrip("./")
        # 裸文件名不判：`scene.js` 这种在文档里是简称，重名太多，判了只会逼人写全路径
        if "/" not in token:
            return
        if any(n in token for n in NOISE):
            return
        if token.startswith(SKIP_PREFIX) or any(p in token for p in SKIP_PARTS):
            return
        refs.setdefault(token, ("file", source))

    def add_dir(token: str, source: str) -> None:
        chain = token.strip("/")
        parts = chain.split("/")
        # `px/颜色`、`3/6/12` 这类正文里的斜杠不是目录
        if any(n in token for n in FRAGMENT_NOISE) or any(p.isdigit() for p in parts):
            return
        if token.startswith(SKIP_PREFIX):
            return
        if any(p in SKIP_DIR_PARTS for p in parts):
            return
        if any(p in parts for p in SKIP_PARTS):
            return
        # 单段目录名（`Shell/`、`natives/`、`DD2OE/`）和裸文件名同等对待，不判
        if len(parts) < 2:
            return
        refs.setdefault(chain + "/", ("dir", source))

    for m in INLINE_RE.finditer(text):
        add_file(m.group(1), "inline")

    for fence in FENCE_RE.finditer(text):
        body = fence.group(1)
        for m in FENCE_PATH_RE.finditer(body):
            add_file(m.group(1), "fence")
        for token, kind in tree_entries(body):
            (add_dir if kind == "dir" else add_file)(token, "tree")

    for m in DIR_RE.finditer(text):
        add_dir(m.group(1), "dir")

    return refs


def main(argv: list[str]) -> int:
    refs: dict[str, tuple[str, str]] = {}
    for doc in DOCS:
        if not doc.exists():
            continue
        for token, val in collect_refs(doc.read_text(encoding="utf-8")).items():
            refs.setdefault(token, (val[0], f"{doc.name}:{val[1]}"))
    files, dirs = repo_tree()

    # 文档常写简写：`Batch/State.cs` → 实际 `Web/Batch/BatchSession.State.cs`；
    # `viewer/mesh.js` → 实际 `wwwroot/js/viewer/mesh.js`。所以按「文件名 + 目录链」判存在，
    # 但目录必须是**从末尾对齐的后缀**：`Core/MaskView.cs` 不能命中 `Core/Model/MaskView.cs`
    # （曾经按子集判，「目录名出现过就算」，把写错的路径全放过去了）。
    by_name: dict[str, list[pathlib.Path]] = {}
    for f in files:
        by_name.setdefault(f.name, []).append(f)
        for sep in (".", "-"):
            if sep in f.name:
                by_name.setdefault(f.name.split(sep, 1)[1], []).append(f)

    def file_exists(token: str) -> bool:
        chain = token.split("/")[:-1]
        for f in by_name.get(token.split("/")[-1], []):
            if not chain:
                return True
            parts = list(f.parts)
            if len(parts) >= len(chain) + 1 and parts[-len(chain) - 1:-1] == chain:
                return True
        return False

    def dir_exists(token: str) -> bool:
        chain = token.strip("/").split("/")
        return any(
            len(d.parts) >= len(chain) and list(d.parts[-len(chain):]) == chain for d in dirs
        )

    missing = []
    for token, (kind, _src) in refs.items():
        ok = dir_exists(token) if kind == "dir" else file_exists(token)
        if not ok:
            missing.append(token)

    # 目录树里的短语目录会被 DIR_RE 再抓一遍（`res/rsz/` 与还原后的完整路径是同一处错误），
    # 完整路径已经报过了就不再重复报短语。
    dir_missing = [t for t in missing if t.endswith("/")]
    subsumed = {t for t in dir_missing if any(o != t and o.endswith("/" + t) for o in dir_missing)}
    missing = [t for t in missing if t not in subsumed]

    if "--verbose" in argv or "-v" in argv:
        counts: dict[str, int] = {}
        for _token, (_kind, src) in refs.items():
            counts[src] = counts.get(src, 0) + 1
        detail = " · ".join(f"{k} {counts[k]}" for k in ("inline", "fence", "tree", "dir") if k in counts)
        print(f"doc-lint: 来源 {detail}（去重后 {len(refs)}）")

    print(f"doc-lint: {len(refs)} 个路径引用，缺失 {len(missing)}")
    for token in missing:
        print(f"  ✗ {token}")
    if missing:
        print("FAIL: 文档引用了不存在的文件/目录（代码改了文档没跟上）")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
