#!/usr/bin/env python3
"""数据登记库的维护入口（docs/data-registry.sqlite）。

探针产物是**中间态**：跑完把结论/映射收进库，产物本身就该删。这个脚本负责三件事：

    python tools/registry.py verify      # 库自检：文件是否还在、表是否为空、observations 是否有出处
    python tools/registry.py sync-docs   # 从库重新生成 docs/data-registry.md（别手改那份 md）
    python tools/registry.py prune       # 清掉 datasets 里指向已不存在文件的行

新增一种数据 → 在库里建表/加 observations，再在下面的 TABLES 字典补一句说明，
最后跑 sync-docs。不要往 res/probe/data/ 里留产物。
"""
from __future__ import annotations

import argparse
import json
import os
import sqlite3
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DB = os.path.join(ROOT, "docs", "data-registry.sqlite")
MD = os.path.join(ROOT, "docs", "data-registry.md")

# 表 → 一句话说明（sync-docs 用）
TABLES = {
    "datasets": "每个探针产物一条：路径/类型/字节/修改时间/sha256/顶层键/数组长度/被哪些文件提到",
    "body_edit_joints": "体型表逐行：性别、关节、edit、Upper/Lower 的 S/T/R 原值（方向：gender→joint→edit）",
    "body_edit_ids": "滑块 hash ↔ 名字（app.CharacterEditDefine.BodyEditID 枚举）",
    "body_edit_influence": "滑块 × 滑块的影响关系：gender→edit→edit→一对 vec2（**不是**「滑块→骨」）",
    "face_edits": "脸部 55 条 FusionValue：Name/Display/Min/Max/Default/当前值",
    "face_joint_data": "脸部表逐字段：species、关节、edit、字段名、x/y/z/w",
    "scale_groups": "BodyScaleFormula 39 组的成员（含单关节组）",
    "scale_keys": "BodyScaleKey 39 个：key_hash ↔ 名字（General/UpperBody/…）",
    "joint_names": "骨架 60 个关节名（getJointByName 能用的那套）",
    "sliders": "当前滑块目录 + 骨数 + scaleGroups 数量",
    "slider_joints": "滑块逐骨：上下端 S/T/R（= body_edit_joints 的派生视图，由 import-sliders 从 body-sliders.json 生成，舍入 4 位）",
    "probes": "探针脚本、输出文件名、运行时间、state 的 ok、脚本首行注释",
    "observations": "实测结论，每条附可复现的 SQL",
    "body_scan": "F5 单变量扫描：每条滑块 ±max 各推几根骨（先全部归零再单条推）",
    "body_scan_bones": "F5 扫描逐骨明细：位移/旋转/缩放三组差值（只列超过噪声底的骨）",
    "slider_slots": "UI 名 ↔ 内部槽位（血池）：gender、ui_name、slot_hash、slot_key",
    "mesh_gid_cases": "gid 拆组实例读数（pants_9000 / tops_9004 / tops_516 / LOD 差异）",
    "ui_scene_readings": "UI 场景读数（组数/三角面/顶点数，随 UI 现状，重写 UI 时清空重建）",
}

PRINCIPLE = """\
原则：**只登记抓到的东西**。文件元数据、导入的原始数值、脚本自身的注释，以及用 SQL 现算出来的统计。
没有任何「这个好 / 这个废 / 应该是什么」的判断列。

**产物是中间态**：探针跑出来的 json 属于一手证据，放在游戏 `reframework/data/`；
结论和映射收进本库（`observations` / 各数据表），`res/probe/data/` 只留工具的输入
（`body-sliders.json` 提供关节名清单），不留产物副本。
"""


def connect() -> sqlite3.Connection:
    if not os.path.exists(DB):
        sys.exit(f"找不到库：{DB}")
    return sqlite3.connect(DB)


def table_names(cur) -> list[str]:
    rows = cur.execute(
        "select name from sqlite_master where type='table' order by name"
    ).fetchall()
    return [r[0] for r in rows]


def counts(cur) -> dict[str, int]:
    return {t: cur.execute(f'select count(*) from "{t}"').fetchone()[0] for t in table_names(cur)}


def cmd_verify(_args) -> int:
    con = connect()
    cur = con.cursor()
    problems = 0
    allow_missing = bool(getattr(_args, "allow_missing_dataset", False))

    print("== 表行数 ==")
    for t, n in counts(cur).items():
        desc = TABLES.get(t, "（TABLES 字典里没有说明，补一句）")
        if n == 0:
            print(f"  空表! {t}: 0     {desc}")
            problems += 1
        else:
            print(f"  {t}: {n}     {desc}")

    print("\n== datasets 指向的文件 ==")
    missing = []
    for path, name in cur.execute("select path, name from datasets"):
        if not path or not os.path.exists(path):
            missing.append((name, path))
    total = cur.execute("select count(*) from datasets").fetchone()[0]
    if missing:
        print(f"  {len(missing)}/{total} 条指向已不存在的文件（跑 prune 清掉，或把文件放回去）：")
        for name, path in missing[:12]:
            print(f"    - {name}  {path}")
        if len(missing) > 12:
            print(f"    … 还有 {len(missing) - 12} 条")
        if allow_missing:
            print("  （--allow-missing-dataset：跳过这一项）")
        else:
            problems += 1
    else:
        print(f"  {total} 条全部存在")

    print("\n== observations 的出处 ==")
    rows = cur.execute("select topic, source_file, sql from observations").fetchall()
    no_src = [t for t, sc, _ in rows if not sc]
    placeholder = [t for t, sc, _ in rows if (sc or "").strip() in ("同上", "同")]
    no_sql = [t for t, _, sq in rows if not (sq or "").strip()]
    if no_src:
        print(f"  {len(no_src)} 条没有 source_file：{no_src[:5]}")
        problems += 1
    else:
        print(f"  {len(rows)} 条都有 source_file")
    if placeholder:
        print(f"  {len(placeholder)} 条 source_file 是占位符（同上）：{placeholder[:5]}")
        problems += 1
    if no_sql:
        print(f"  {len(no_sql)} 条没有 sql / 复算说明：{no_sql[:5]}")
        problems += 1

    # 映射表的完整性：scale_keys 应 39、joint_names 应 60（游戏常量，变了就是抓漏了）
    # scale_keys 是枚举（固定 39）；joint_names 是各来源的并集，只会涨（骨树 41 / pose 60 / scan 192）
    for t, want in (("scale_keys", 39), ("joint_names", 60)):
        try:
            n = cur.execute(f'select count(*) from "{t}"').fetchone()[0]
        except sqlite3.OperationalError:
            continue
        ok = (n >= want) if t == "joint_names" else (n == want)
        if not ok:
            print(f"  {t} = {n}，预期 {'≥' if t == 'joint_names' else ''}{want}（抓漏了）")
            problems += 1

    print("\n== 行级一致性 ==")
    # datasets 重复行（同 name+path+bytes+sha 的多行）
    dup = cur.execute(
        "select name, path, bytes, count(*) c from datasets group by name, path, bytes having c > 1"
    ).fetchall()
    if dup:
        print(f"  datasets 有 {len(dup)} 组重复登记：{[(d[0], d[3]) for d in dup][:5]}")
        problems += 1
    else:
        print("  datasets 无重复登记")

    # body_scan 空名
    null_names = cur.execute("select count(*) from body_scan where edit_name is null").fetchone()[0]
    if null_names:
        print(f"  body_scan 有 {null_names} 行 edit_name 为空")
        problems += 1
    else:
        print("  body_scan 无空 edit_name")

    # slider_joints.joint_hash 是否与 body_edit_joints 的 joint_name→hash 一致
    exp = {n: h for n, h in cur.execute(
        "select distinct joint_name, joint_hash from body_edit_joints where joint_name is not null"
    )}
    bad = 0
    for key, jn, jh in cur.execute("select key, joint_name, joint_hash from slider_joints"):
        if jn in exp and jh != exp[jn]:
            bad += 1
    if bad:
        print(f"  slider_joints 有 {bad} 行 joint_hash 与 body_edit_joints 对不上")
        problems += 1
    else:
        print("  slider_joints.joint_hash 与 body_edit_joints 一致")

    # sliders 表 vs 最新生成物 body-sliders.json（单源：生成物为准）
    sj = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")
    if os.path.exists(sj):
        try:
            data = json.load(open(sj, encoding="utf-8"))
            want = {x["key"]: (x.get("label"), x.get("min"), x.get("max"), x.get("neutral")) for x in data.get("sliders", [])}
            have = {k: (lab, lo, hi, neu) for k, lab, lo, hi, neu in cur.execute(
                "select key,label,min,max,neutral from sliders"
            )}
            if set(want) != set(have):
                print(f"  sliders 表与 body-sliders.json 的 key 集不一致：缺 {sorted(set(want)-set(have))[:3]} 多 {sorted(set(have)-set(want))[:3]}")
                problems += 1
            else:
                diff = [k for k in want if want[k] != have[k]]
                if diff:
                    print(f"  sliders 表与 body-sliders.json 有 {len(diff)} 条 label/范围不一致：{diff[:5]}")
                    problems += 1
                else:
                    print(f"  sliders 表与 body-sliders.json 一致（{len(have)} 条）")
        except Exception as e:  # noqa: BLE001
            print(f"  读取 body-sliders.json 失败：{e}")
            problems += 1

    print(f"\n{'OK' if problems == 0 else str(problems) + ' 处待处理'}")
    return 0 if problems == 0 else 1


def cmd_prune(_args) -> int:
    con = connect()
    cur = con.cursor()
    gone = [
        (rowid, name)
        for rowid, path, name in cur.execute("select rowid, path, name from datasets")
        if not path or not os.path.exists(path)
    ]
    for rowid, name in gone:
        cur.execute("delete from datasets where rowid = ?", (rowid,))
        print(f"  - {name}")
    con.commit()
    print(f"清掉 {len(gone)} 行")
    return 0


def cmd_sync_docs(_args) -> int:
    con = connect()
    cur = con.cursor()
    cnt = counts(cur)

    lines: list[str] = []
    add = lines.append
    add("# 数据登记库（data-registry.sqlite）\n")
    add("> **本文件是生成物**：`python tools/registry.py sync-docs` 重写它，别手改。")
    add("> 库文件 `docs/data-registry.sqlite` 是唯一真相（git 跟踪）。\n")
    add(PRINCIPLE)

    add("## 表清单\n")
    add("| 表 | 行数 | 内容 |")
    add("|---|---|---|")
    for t in table_names(cur):
        add(f"| {t} | {cnt[t]} | {TABLES.get(t, '—')} |")
    add("")

    add(f"## 实测结论（{cnt.get('observations', 0)} 条，每条附可复算的 SQL）\n")
    add("| 主题 | 结论 | 来源 |")
    add("|---|---|---|")
    for topic, stmt, src in cur.execute(
        "select topic, statement, source_file from observations order by rowid"
    ):
        stmt = (stmt or "").replace("|", "\\|").replace("\n", " ")
        src = (src or "").replace("|", "\\|")
        add(f"| {topic} | {stmt} | {src} |")
    add("")

    add("## 探针执行记录\n")
    add("| 脚本 | 输出 | 运行时间 | ok | 脚本自述 |")
    add("|---|---|---|---|---|")
    for script, out, ran, ok, first in cur.execute(
        "select script, output_name, ran_at, ok, first_comment from probes order by rowid"
    ):
        first = (first or "").replace("|", "\\|")
        add(f"| {script} | {out or ''} | {ran or ''} | {'' if ok is None else ok} | {first} |")
    add("")

    add("## 原始产物（游戏 `reframework/data/`）\n")
    add("一手证据留在游戏目录，**不进仓库**。这里只登记元数据，方便判断哪份比哪份新。\n")
    add("| 文件 | 字节 | 修改时间 | 还在 | sha256 前 12 |")
    add("|---|---|---|---|---|")
    for name, b, mt, sha, path in cur.execute(
        "select name, bytes, mtime, sha256, path from datasets order by bytes desc"
    ):
        alive = "✓" if path and os.path.exists(path) else "✗"
        add(f"| {name} | {b or ''} | {mt or ''} | {alive} | {(sha or '')[:12]} |")
    add("")

    add("## 维护\n")
    add("```bash")
    add("python tools/registry.py verify      # 库自检（文件还在吗、表空了吗、有没有没出处的结论）")
    add("python tools/registry.py sync-docs   # 重新生成本文件")
    add("python tools/registry.py prune       # 清掉指向已删文件的行")
    add("```\n")
    add("新增一种数据：库里建表（或加 `observations` 一条，带 `source_file` + 可复算 `sql`）→ "
        "在 `tools/registry.py` 的 `TABLES` 补一句说明 → `sync-docs`。")

    with open(MD, "w", encoding="utf-8", newline="\n") as f:
        f.write("\n".join(lines) + "\n")
    print(f"已重写 {os.path.relpath(MD, ROOT)}（{len(lines)} 行）")
    return 0


def _flat(node):
    """探针 dump 的 {entries:[{k,v}]} → [(k, v)]。兼容两代产物：新探针写 k/v，
    归档探针（dd2_body_table 那批）写 key/value。"""
    out = []
    for e in ((node or {}).get("entries") or []):
        k = e.get("k", e.get("key"))
        v = e.get("v", e.get("value"))
        out.append((k, v))
    return out


def _v3(d, key):
    v = (d or {}).get(key) or {}
    return (v.get("x"), v.get("y"), v.get("z"))


def _q4(d, key):
    v = (d or {}).get(key) or {}
    return (v.get("x"), v.get("y"), v.get("z"), v.get("w"))


def _merge_joint_names(cur, new_names):
    """joint_names 只增不减：不同来源（骨树遍历 / pose 枚举 / scan 骨表）各能拿到一部分，
    用新数据覆盖旧的会把多的那些弄丢（实测 60 → 41）。"""
    if not new_names:
        return 0
    try:
        existing = [n for (n,) in cur.execute("select name from joint_names order by ord")]
    except sqlite3.OperationalError:
        existing = []
    seen = set(existing)
    merged = existing + [n for n in new_names if n not in seen]
    if len(merged) == len(existing):
        return len(existing)
    cur.execute("DROP TABLE IF EXISTS joint_names")
    cur.execute("CREATE TABLE joint_names(ord INTEGER PRIMARY KEY, name TEXT)")
    cur.executemany("INSERT INTO joint_names VALUES(?,?)", list(enumerate(merged)))
    return len(merged)


def _import_body(cur, d):
    """dd2_body.json（或旧的 dd2_body_table.json）→ body_edit_joints / body_edit_influence /
    body_edit_ids / joint_names。全量替换，解析不出东西就中止。"""
    genders = (d.get("joint_db") or {}).get("genders") or d.get("genders") or []
    edit_name = {e["hash"]: e["name"] for e in (d.get("body_edit_ids") or []) if "hash" in e}
    joint_name = {b["hash"]: b["name"] for b in (d.get("bones") or []) if b.get("hash")}
    # 旧产物没有名字表 → 沿用库里已有的（同一张表，不引入第二份名字来源）
    for h, n in cur.execute("select distinct edit_hash, edit_name from body_edit_joints where edit_name is not null"):
        edit_name.setdefault(h, n)
    for h, n in cur.execute("select distinct joint_hash, joint_name from body_edit_joints where joint_name is not null"):
        joint_name.setdefault(h, n)

    rows = []
    for g in genders:
        # 性别键：旧产物写 key，新探针写 gender
        gh = g.get("key", g.get("gender"))
        # **方向别搞反**：_BodyEditJointDB 是 性别 → 关节 → edit → 数据。
        # 旧产物把两层叫成 edits/joints（名字起反了），新探针改成 joints/edits，
        # 两种都按「外层=关节、内层=edit」读。
        for outer in (g.get("joints") or g.get("edits") or []):
            jh = outer.get("joint_key", outer.get("edit_key"))
            for inner in (outer.get("edits") or outer.get("joints") or []):
                eh = inner.get("edit_key", inner.get("joint_key"))
                data = inner.get("data") or {}
                rows.append((
                    gh, eh, edit_name.get(eh), jh, joint_name.get(jh) or (f"0x{jh:x}" if jh else None),
                    *_v3(data, "_UpperScale"), *_v3(data, "_UpperTranslate"), *_q4(data, "_UpperRotate"),
                    *_v3(data, "_LowerScale"), *_v3(data, "_LowerTranslate"), *_q4(data, "_LowerRotate"),
                ))
    if not rows:
        return "joint_db 解析出 0 行，中止（不动现有表）"

    cur.execute("DELETE FROM body_edit_joints")
    cur.executemany(
        "INSERT INTO body_edit_joints VALUES(" + ",".join(["?"] * 25) + ")", rows)

    infl = []
    for gh, gv in _flat(d.get("influence")):
        for eh, ev in _flat(gv):
            for oh, val in _flat(ev):
                a, b = (val or {}).get("Item1") or {}, (val or {}).get("Item2") or {}
                infl.append((gh, eh, oh, a.get("x"), a.get("y"), b.get("x"), b.get("y")))
    cur.execute("DROP TABLE IF EXISTS body_edit_influence")
    cur.execute("""CREATE TABLE body_edit_influence(gender_hash INTEGER, edit_hash INTEGER,
        other_edit_hash INTEGER, a_x REAL, a_y REAL, b_x REAL, b_y REAL)""")
    cur.executemany("INSERT INTO body_edit_influence VALUES(?,?,?,?,?,?,?)", infl)

    cur.execute("DROP TABLE IF EXISTS body_edit_ids")
    cur.execute("CREATE TABLE body_edit_ids(edit_hash INTEGER PRIMARY KEY, edit_name TEXT)")
    ids = [(e["hash"], e["name"]) for e in (d.get("body_edit_ids") or []) if "hash" in e]
    if not ids:
        # 旧产物没带名字表 → 从刚落库的 joint_db 回填（唯一来源还是这张表，不引第二份）
        ids = [(h, n) for h, n in cur.execute(
            "select distinct edit_hash, edit_name from body_edit_joints where edit_name is not null")]
    cur.executemany("INSERT OR REPLACE INTO body_edit_ids VALUES(?,?)", ids)

    names = []
    seen = set()
    for b in (d.get("bones") or []):
        n = b.get("name")
        if n and n not in seen:
            seen.add(n)
            names.append(n)
    merged = _merge_joint_names(cur, names)
    return f"body_edit_joints {len(rows)} 行 / influence {len(infl)} 行 / joint_names {merged} 个"


def _import_pose(cur, d):
    pose = d.get("pose") or []
    names = []
    seen = set()
    for b in pose:
        n = b.get("name")
        if n and n not in seen:
            seen.add(n)
            names.append(n)
    if not names:
        return "pose 解析出 0 个关节名，中止"
    merged = _merge_joint_names(cur, names)
    return f"joint_names {merged} 个"


def _import_scan(cur, d):
    """dd2_body_scan.json（F5 单变量扫描）→ body_scan / body_scan_bones。
    每条滑块的正负端骨集，只列超过噪声底的骨。"""
    sliders = d.get("sliders") or []
    if not sliders:
        return "scan 解析出 0 条滑块，中止"
    names = {h: n for h, n in cur.execute(
        "select edit_hash, edit_name from body_edit_ids")}

    rows, bones = [], []
    for s in sliders:
        eh = s.get("hash")
        rows.append((eh, names.get(eh), s.get("plus_count", 0), s.get("minus_count", 0),
                     1 if s.get("dead") else 0, s.get("neutral"), s.get("plus_value"), s.get("minus_value")))
        for side, key in (("plus", "plus"), ("minus", "minus")):
            for b in (s.get(key) or []):
                ds = b.get("ds") or [None] * 3
                dp = b.get("dp") or [None] * 3
                dr = b.get("dr") or [None] * 4
                bones.append((eh, side, b.get("name"),
                              ds[0], ds[1], ds[2], dp[0], dp[1], dp[2], dr[0], dr[1], dr[2], dr[3]))
    if not rows:
        return "scan 解析出 0 行，中止"

    cur.execute("DROP TABLE IF EXISTS body_scan")
    cur.execute("""CREATE TABLE body_scan(edit_hash INTEGER PRIMARY KEY, edit_name TEXT,
        plus_count INTEGER, minus_count INTEGER, dead INTEGER,
        neutral REAL, plus_value REAL, minus_value REAL)""")
    cur.executemany("INSERT OR REPLACE INTO body_scan VALUES(" + ",".join(["?"] * 8) + ")", rows)

    cur.execute("DROP TABLE IF EXISTS body_scan_bones")
    cur.execute("""CREATE TABLE body_scan_bones(edit_hash INTEGER, side TEXT, joint_name TEXT,
        ds_x REAL, ds_y REAL, ds_z REAL, dp_x REAL, dp_y REAL, dp_z REAL,
        dr_x REAL, dr_y REAL, dr_z REAL, dr_w REAL)""")
    cur.executemany("INSERT INTO body_scan_bones VALUES(" + ",".join(["?"] * 13) + ")", bones)
    merged = _merge_joint_names(cur, d.get("bone_names") or [])
    return f"body_scan {len(rows)} 条 / body_scan_bones {len(bones)} 行 / joint_names {merged} 个"


def cmd_import(args) -> int:
    path = args.path
    if not os.path.exists(path):
        sys.exit(f"找不到产物：{path}")
    with open(path, encoding="utf-8") as f:
        d = json.load(f)
    kind = d.get("kind") or ("body" if ("joint_db" in d or "genders" in d) else "pose" if "pose" in d else None)
    handlers = {"body": _import_body, "pose": _import_pose, "scan": _import_scan}
    if kind not in handlers:
        sys.exit(f"认不出产物类型：{path}（kind={kind}）。目前支持 body / pose")

    con = connect()
    cur = con.cursor()
    msg = handlers[kind](cur, d)
    if msg and "中止" in msg:
        print(msg)
        return 1
    # 产物登记（谁导进来的、什么时候）
    cur.execute("""INSERT INTO datasets(path,name,json_type,bytes,mtime,sha256,top_keys,array_len,mentioned_in)
                   VALUES(?,?,?,?,?,?,?,?,?)""",
                (os.path.abspath(path), os.path.basename(path), "probe-import",
                 os.path.getsize(path),
                 __import__("datetime").datetime.fromtimestamp(os.path.getmtime(path)).strftime("%Y-%m-%d %H:%M"),
                 "", ",".join(list(d)[:10]), None, "registry.py import"))
    con.commit()
    print(f"导入 {kind}：{msg}")
    print("下一步：python tools/registry.py export-probe-data（把库同步回工具输入）")
    return 0


def _import_sliders(cur, d) -> str:
    """wwwroot/data/body-sliders.json（v2，生成物）→ sliders + slider_joints（单源重建）。
    sliders/slider_joints 的写入只此一处（以前全仓没有写入者，所以会跟生成物漂）。"""
    sliders = d.get("sliders") or []
    if not sliders or "joints" not in (sliders[0] or {}):
        return "不是 v2 body-sliders.json（缺 joints），中止"
    scale_groups = d.get("scaleGroups") or []
    srows, jrows = [], []
    for s in sliders:
        joints = s.get("joints") or {}
        names = set()
        for g in ("F", "M"):
            for j in joints.get(g) or []:
                names.add(j.get("name"))
                up, lo = (j.get("upper") or {}), (j.get("lower") or {})
                jrows.append((
                    s["key"], g, j.get("name"), j.get("hash"),
                    *(up.get("s") or [None] * 3), *(up.get("t") or [None] * 3), *(up.get("r") or [None] * 4),
                    *(lo.get("s") or [None] * 3), *(lo.get("t") or [None] * 3), *(lo.get("r") or [None] * 4),
                ))
        sgc = sum(1 for grp in scale_groups if set(grp) & names) if scale_groups else 0
        srows.append((
            s["key"], s.get("label"), s.get("category"), s.get("section"), s.get("subsection"),
            s.get("order"), s.get("min"), s.get("max"), s.get("neutral"),
            len(joints.get("M") or []), len(joints.get("F") or []), 0, sgc,
        ))
    cur.execute("DROP TABLE IF EXISTS sliders")
    cur.execute("""CREATE TABLE sliders(key TEXT PRIMARY KEY, label TEXT, category TEXT, section TEXT,
        subsection TEXT, ord INTEGER, min REAL, max REAL, neutral REAL,
        bones_m INTEGER, bones_f INTEGER, is_global INTEGER, scale_group_count INTEGER)""")
    cur.executemany("INSERT INTO sliders VALUES(" + ",".join(["?"] * 13) + ")", srows)
    cur.execute("DROP TABLE IF EXISTS slider_joints")
    cur.execute("""CREATE TABLE slider_joints(key TEXT, gender TEXT, joint_name TEXT, joint_hash INTEGER,
        up_sx REAL, up_sy REAL, up_sz REAL, up_tx REAL, up_ty REAL, up_tz REAL,
        up_rx REAL, up_ry REAL, up_rz REAL, up_rw REAL,
        lo_sx REAL, lo_sy REAL, lo_sz REAL, lo_tx REAL, lo_ty REAL, lo_tz REAL,
        lo_rx REAL, lo_ry REAL, lo_rz REAL, lo_rw REAL)""")
    cur.executemany("INSERT INTO slider_joints VALUES(" + ",".join(["?"] * 24) + ")", jrows)
    # body_scan 的空 edit_name 用同一份 hash→key 回填
    h2k = {s["hash"]: s["key"] for s in sliders if s.get("hash")}
    filled = 0
    for h, n in h2k.items():
        c = cur.execute("update body_scan set edit_name=? where edit_hash=? and (edit_name is null or edit_name='')", (n, h))
        filled += c.rowcount
    return f"sliders {len(srows)} 条 / slider_joints {len(jrows)} 行 / body_scan 补名 {filled} 行"


def cmd_import_sliders(args) -> int:
    path = args.path or os.path.join(
        ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")
    if not os.path.exists(path):
        sys.exit(f"找不到：{path}")
    with open(path, encoding="utf-8") as f:
        d = json.load(f)
    con = connect()
    cur = con.cursor()
    msg = _import_sliders(cur, d)
    if "中止" in msg:
        print(msg)
        return 1
    con.commit()
    print(f"import-sliders：{msg}")
    return 0


def cmd_export_probe_data(_args) -> int:
    """库 → res/probe/data/body-sliders.json（manual/ 那四个工具的输入，生成物）。"""
    con = connect()
    cur = con.cursor()
    out = os.path.join(ROOT, "res", "probe", "data", "body-sliders.json")
    os.makedirs(os.path.dirname(out), exist_ok=True)

    joints = {}
    for key, gender, name, h in cur.execute(
        "select key, gender, joint_name, joint_hash from slider_joints order by rowid"
    ):
        joints.setdefault(key, {}).setdefault(gender, []).append({"name": name, "hash": h})

    sliders = []
    for key, label, cat, sec, sub, ord_, lo, hi, neu in cur.execute(
        "select key,label,category,section,subsection,ord,min,max,neutral from sliders order by ord"
    ):
        sliders.append({
            "key": key, "label": label, "category": cat,
            "section": sec, "subsection": sub, "order": ord_,
            "range": [lo, neu, hi], "min": lo, "max": hi, "neutral": neu,
            "joints": joints.get(key, {}),
        })

    payload = {
        "version": 1,
        "generated_by": "tools/registry.py export-probe-data",
        "source": "docs/data-registry.sqlite (sliders + slider_joints)",
        "note": "生成物，别手改。只含手动实测工具需要的东西：每滑块的 key/range/关节名清单。",
        "sliders": sliders,
    }
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        json.dump(payload, f, ensure_ascii=False, indent=1)
    n_j = sum(len(v) for s in sliders for v in s["joints"].values())
    print(f"已导出 {os.path.relpath(out, ROOT)}：{len(sliders)} 条滑块 / {n_j} 条关节引用")
    return 0


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser(description="数据登记库维护")
    ap.add_argument("cmd", choices=["verify", "sync-docs", "prune", "import", "import-sliders", "export-probe-data"])
    ap.add_argument("path", nargs="?", help="import / import-sliders 时传 json 的路径")
    ap.add_argument("--allow-missing-dataset", action="store_true",
                    help="verify：跳过 datasets 指向的文件不在（无游戏目录时用）")
    args = ap.parse_args(argv[1:])
    return {
        "verify": cmd_verify,
        "sync-docs": cmd_sync_docs,
        "prune": cmd_prune,
        "import": cmd_import,
        "import-sliders": cmd_import_sliders,
        "export-probe-data": cmd_export_probe_data,
    }[args.cmd](args)


if __name__ == "__main__":
    sys.exit(main(sys.argv))
