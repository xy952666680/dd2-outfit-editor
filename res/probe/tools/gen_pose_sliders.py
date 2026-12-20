#!/usr/bin/env python3
"""把 dd2_pose_calib_*.json 标定结果转成编辑器用的 pose-sliders.json。

用法：
  python gen_pose_sliders.py --female <F 的 calib.json> --male <M 的 calib.json> \
      [--out res/pose-sliders.json]

数据约定（来自 dd2_pose_calib.lua）：
- 每个字段每个方向有两组采样：value=±0.5（gate 之外的 sweep），Δ 相对同一路径的零值控制快照；
- dq 定义为 probeQ = baseQ * dq，运行时按 q = baseQ * slerp(identity, dq, |v|/0.5) 叠加
  （实测角度对 |v| 线性：+1/+0.5 比值 2.00，所以 slerp 正好复现端点）；
- p、s 同理线性缩放，s 是相对于 base 的比值。

字段响应**不是奇对称**的（同一根骨 +0.5 与 -0.5 的角度可以不同，甚至一侧为 0），
所以每个字段存 plus / minus 两套 drives，按 v 的符号选一套。
"""

import argparse
import json
import math
import os
import sys

KNOT = 0.5          # 采样点绝对值
KNOTS = [1.0, 0.5, -0.5, -1.0]   # 写进 JSON 的采样点（0 视作单位变换）
MIN_ANGLE = 0.05    # 度；低于此视为噪声
MIN_DP = 1e-5
MIN_DS = 1e-5

LABELS = {
    "_Age": "动作幅度",
    "_SexUpperBody": "手肘朝向",
    "_SexLowerBody": "膝盖朝向",
    "_SpineBend": "姿势倾斜度",
}
ORDER = ["_Age", "_SexUpperBody", "_SexLowerBody", "_SpineBend"]


def load(path):
    with open(path, encoding="utf-8") as fh:
        return json.load(fh)


def drives_at(calib, field, value):
    """取某字段某个采样值的 drives（按骨名索引），已过滤噪声。"""
    src = calib.get("sweeps") or []
    rec = None
    for s in src:
        if s.get("field") == field and abs(s.get("value", 0) - value) < 1e-6:
            rec = s
            break
    if rec is None:
        return {}
    out = {}
    for b in rec.get("bones") or []:
        ang = b.get("ang") or 0.0
        dp, ds, dq = b.get("dp"), b.get("ds"), b.get("dq")
        if ang < MIN_ANGLE and not dp and not ds:
            continue
        entry = {"bone": b["bone"]}
        if dq:
            entry["q"] = [round(x, 6) for x in dq]
        if dp and max(abs(x) for x in dp) > MIN_DP:
            entry["p"] = [round(x, 6) for x in dp]
        if ds and max(abs(x - 1.0) for x in ds) > MIN_DS:
            entry["s"] = [round(x, 6) for x in ds]
        out[b["bone"]] = entry
    return out


def quat_angle(q):
    w = max(-1.0, min(1.0, abs(q[3])))
    return 2 * math.degrees(math.acos(w))


def check_linear(calib, field, name):
    """校验 +1 ≈ 2×+0.5（角度），返回不一致的骨列表。"""
    bad = []
    for sign in (1.0, -1.0):
        a = drives_at(calib, field, sign * KNOT)
        b = drives_at(calib, field, sign * 1.0)
        for bone, e in a.items():
            if "q" not in e:
                continue
            got = quat_angle(b[bone]["q"]) if bone in b and "q" in b[bone] else 0.0
            want = 2 * quat_angle(e["q"])
            if abs(got - want) > max(0.3, want * 0.05):
                bad.append({"bone": bone, "sign": sign, "at_0.5": round(want / 2, 3),
                            "at_1.0": round(got, 3)})
    return bad


def build_gender(calib):
    fields, report = [], []
    for key in ORDER:
        knots_out = []
        for v in KNOTS:
            drives = drives_at(calib, key, v)
            knots_out.append({"value": v, "drives": [drives[b] for b in sorted(drives)]})
        bones = sorted({d["bone"] for k in knots_out for d in k["drives"]})
        plus_only = sorted(set(drives_at(calib, key, KNOT)) - set(drives_at(calib, key, -KNOT)))
        minus_only = sorted(set(drives_at(calib, key, -KNOT)) - set(drives_at(calib, key, KNOT)))
        fields.append({
            "key": key,
            "label": LABELS.get(key, key),
            "min": -1.0, "max": 1.0, "neutral": 0.0,
            "knots": knots_out,
        })
        report.append({
            "key": key,
            "bones": len(bones),
            "plus_only": plus_only,
            "minus_only": minus_only,
            "linearity_issues": check_linear(calib, key, key),
        })
    return fields, report


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--female", required=True)
    ap.add_argument("--male", required=True)
    ap.add_argument("--out", default=os.path.join("res", "pose-sliders.json"))
    ap.add_argument("--also", default=os.path.join("src", "DD2OutfitEditor", "wwwroot", "data",
                                                   "pose-sliders.json"))
    args = ap.parse_args()

    fem, mal = load(args.female), load(args.male)
    for tag, calib in (("female", fem), ("male", mal)):
        if calib.get("ok") is False:
            sys.exit(f"{tag} 标定结果不是成功的：{calib.get('fail_stage')}")
        if not calib.get("discovery", {}).get("motion_frozen"):
            sys.exit(f"{tag} 标定时没有冻结 idle 动画，数据不可用")

    f_fields, f_report = build_gender(fem)
    m_fields, m_report = build_gender(mal)

    out = {
        "version": 1,
        "generated_at": __import__("datetime").datetime.now().strftime("%Y-%m-%d %H:%M:%S"),
        "source": {
            "female": {"file": os.path.basename(args.female), "tag": fem.get("tag"),
                       "at": fem.get("at"), "joints": fem.get("joint_count")},
            "male": {"file": os.path.basename(args.male), "tag": mal.get("tag"),
                     "at": mal.get("at"), "joints": mal.get("joint_count")},
        },
        "note": "dq 是相对同一路径零值控制快照的 local 旋转偏移：probe = base * dq。"
                "运行时按 knots 在 0 与最近采样点之间 slerp 插值（|v|>0.5 时在 0.5 与 1 之间），"
                "p/s 线性插值；按 v 的符号取 plus/minus 侧。响应非奇对称，且 ±1 轻微饱和，"
                "所以四个采样点都保留、不外推。",
        "fields": [
            {
                "key": f["key"], "label": f["label"],
                "min": f["min"], "max": f["max"], "neutral": f["neutral"],
                "gender": {"F": f["knots"], "M": m["knots"]},
            }
            for f, m in zip(f_fields, m_fields)
        ],
        "report": {"F": f_report, "M": m_report},
    }

    for path in (args.out, args.also):
        os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
        with open(path, "w", encoding="utf-8") as fh:
            json.dump(out, fh, ensure_ascii=False, indent=1)
        print(f"wrote {path} ({os.path.getsize(path) / 1024:.1f} KB)")

    print("\n字段汇总：")
    for tag, rep in (("F", f_report), ("M", m_report)):
        for r in rep:
            flag = ""
            if r["linearity_issues"]:
                flag = f"  ! 线性度偏差 {len(r['linearity_issues'])} 根"
            print(f"  {tag} {r['key']:<14} 骨={r['bones']:>3} "
                  f"仅plus={len(r['plus_only'])} 仅minus={len(r['minus_only'])}{flag}")


if __name__ == "__main__":
    main()
