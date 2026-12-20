#!/usr/bin/env python3
"""用实测 dd2_body_trace_{F,M}.json 重建 body-sliders.json 的 joints。

数据来源：docs/data-registry.sqlite 的 body_trace_measured（男女两套，由
registry.py 从一手产物导入）。元数据（section/order/range/hidden…）沿用现有
wwwroot/data/body-sliders.json。

端点怎么算
----------
body.js 的用法（见 applyBody / normalize）：
    u = normalize(s, v)              # 两端各归一化到 ±1
    ep = u >= 0 ? upper : lower
    dPos += ep.t * |u| ; dScale += (ep.s - 1) * |u|

所以 upper/lower 是「从中性到该端」的增量，不是绝对 TRS。实测只有
「最大帧」和「最小帧」，没有中性帧，但有两点保证：
  1. 两帧相邻，之间只有这一条滑块在动 → 差值就是它自己的全跨度
  2. 滑条值 → 骨状态按线性分配（现有 json 也是端点法，同一假设）

    w_up   = (hi - neutral) / (hi - lo)
    w_down = (neutral - lo) / (hi - lo)
    upper.t = (lp_max - lp_min) * w_up        lower.t = -(lp_max - lp_min) * w_down
    upper.s = 1 + (ls_max - ls_min) * w_up    lower.s = 1 - (ls_max - ls_min) * w_down

对 ±100 的滑块 w_up = w_down = 0.5（对称）；对身高 160/180/215 就是 35/55 和 20/55。

父项怎么处理
------------
「手臂粗细」「腿部（整体）粗细」的骨集是两个子项并集、独有骨 0（实测），
编辑器用子项求和更准，所以默认跳过它们（--keep-parents 可保留）。
「上半身幅度」「头部整体尺寸」虽然也驱动子项，但那些子项在 UI 上没有独立
滑条（头部有，但会被父项污染），所以保留。
"""
from __future__ import annotations

import argparse
import json
import sqlite3
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DB = ROOT / "docs" / "data-registry.sqlite"
CATALOG = ROOT / "src" / "DD2OutfitEditor" / "wwwroot" / "data" / "body-sliders.json"

# 骨集 = 子项并集、父项独有骨 = 0 的滑块：默认跳过（用子项求和代替）
SKIP_PARENTS = {"Arms__0__Legs_Arms_Thickness", "Arms__0__Legs_Legs_Thickness"}
# 实测槽位 → 编辑器里的 slider.key。
#   UI 上的「腰高」写的是 General_Height_Torso__Length 槽位，而库里还有一条独立的
#   「躯干长度」同名 key —— 实测数据归给腰高，躯干长度本身在 UI 上不存在（隐藏）。
SLOT_ALIAS = {"General_Height_Torso__Length": "General_Height_Height__Adjust"}
HIDE_KEYS = {"General_Height_Torso__Length"}   # UI 上不存在这条滑条
# 实测里没有可靠骨数据的滑块（肌肉程度/脸部位置只有 1 根 Hip，属噪声级）
DROP_MEASURED = {"肌肉程度", "脸部位置"}
# `_Edit_` 骨（C_Spine_2_Edit_Traps_A、L_Leg_Edit_Thigh_A…）是皮肤/脂肪层辅助骨：
# 游戏只用它们算 mesh 顶点厚度，不参与骨长传导。编辑器把它们当骨骼变换应用，
# 会放大成「肩颈变宽、T-pose 拉伸」—— 实测腰高 22 骨里 4 根就是这类。
EDIT_BONE_MARK = "_Edit_"


def ui_ranges():
    """库里 sliders 表的范围（已按游戏 UI 核对过：身高 160~215、肌肉程度/胸部聚拢 0~100）。"""
    con = sqlite3.connect(DB)
    m = {k: (lo, hi, ne) for k, lo, hi, ne in
         con.execute("select key, min, max, neutral from sliders")}
    con.close()
    return m


def load_measured(gender: str):
    """→ {slot_key: {joint_name: (dp[3], ds[3])}}, {slot_key: ui_name}"""
    con = sqlite3.connect(DB)
    cur = con.cursor()
    rows = cur.execute(
        """select slider_key, ui_name, joint_name, dp_x,dp_y,dp_z, ds_x,ds_y,ds_z
             from body_trace_measured where gender=?""", (gender,)).fetchall()
    con.close()
    data: dict[str, dict[str, tuple]] = {}
    labels: dict[str, str] = {}
    for key, ui, jn, dx, dy, dz, sx, sy, sz in rows:
        if ui in DROP_MEASURED or EDIT_BONE_MARK in jn:
            continue
        key = SLOT_ALIAS.get(key, key)
        data.setdefault(key, {})[jn] = ([dx, dy, dz], [sx, sy, sz])
        labels[key] = ui
    return data, labels


def bone_hashes():
    """骨名→hash。注意 json 里的 hash 是「驱动它的 edit hash」而非骨自身哈希
    （L_Arm_Lower_Twist_0/1/2 三个骨同一个 hash 就是证据），body.js 只按 name 匹配，
    所以这里直接返回空表，由调用方用 slider 的 hash 填。"""
    return {}


def endpoints(dp, ds, lo, hi, neutral):
    span = (hi - lo) or 1.0
    w_up = (hi - neutral) / span
    w_dn = (neutral - lo) / span
    up = {"t": [round(v * w_up, 6) for v in dp],
          "r": [0.0, 0.0, 0.0, 1.0],
          "s": [round(1 + v * w_up, 6) for v in ds]}
    dn = {"t": [round(-v * w_dn, 6) for v in dp],
          "r": [0.0, 0.0, 0.0, 1.0],
          "s": [round(1 - v * w_dn, 6) for v in ds]}
    return {"upper": up, "lower": dn}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--keep-parents", action="store_true",
                    help="保留 手臂粗细/腿部整体 的独立数据（默认跳过，用子项求和）")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    cat = json.loads(CATALOG.read_text(encoding="utf-8"))
    ranges = ui_ranges()
    meas = {g: load_measured(g) for g in ("M", "F")}
    labels = {**meas["M"][1], **meas["F"][1]}

    missing_bone = set()
    changed, added, skipped = [], [], []
    for s in cat["sliders"]:
        key = s["key"]
        ui = labels.get(key)
        if key in HIDE_KEYS:
            s["joints"] = {"M": [], "F": []}
            s["hidden"] = True
            s["measured"] = "alias-of-腰高"
            continue
        if key in SKIP_PARENTS and not args.keep_parents:
            s["joints"] = {"M": [], "F": []}
            s["measured"] = "skipped-parent"
            skipped.append(s.get("label") or key)
            continue
        if ui is None:
            continue
        if key in ranges:                       # 范围以游戏 UI 为准，不用旧 json 里的
            lo, hi, ne = ranges[key]
            s["min"], s["max"], s["neutral"] = lo, hi, ne
            s["range"] = [lo, ne, hi]
        lo, hi, ne = s["min"], s["max"], s["neutral"]
        joints = {}
        for g in ("M", "F"):
            bones = meas[g][0].get(key) or {}
            lst = []
            for jn, (dp, ds) in sorted(bones.items()):
                lst.append({"name": jn, "hash": s.get("hash"), **endpoints(dp, ds, lo, hi, ne)})
            joints[g] = lst
        if joints["M"] or joints["F"]:
            s["joints"] = joints
            s["measured"] = "trace"
            changed.append((s.get("label") or key, len(joints["M"]), len(joints["F"])))
        else:
            added.append(ui)

    cat["generated_at"] = "measured"
    cat["source"] = "dd2_body_trace_{F,M}.json via tools/build-sliders-from-trace.py"

    print(f"{'滑块':18}{'男骨':>6}{'女骨':>6}")
    for lab, m, f in changed:
        print(f"{lab:18}{m:>6}{f:>6}")
    if skipped:
        print(f"\n跳过父项（子项求和代替）：{', '.join(skipped)}")
    if added:
        print(f"无实测骨数据、沿用旧值：{', '.join(added)}")
    if missing_bone:
        print(f"joint_names 里查不到 hash 的骨：{sorted(missing_bone)}")

    if args.dry_run:
        print("\n--dry-run：未写盘")
        return 0
    CATALOG.write_text(json.dumps(cat, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"\n已写 {CATALOG}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
