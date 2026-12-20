"""把游戏里导出的 BodyEditJointDB 表（dd2_body_table.json）全量摊开。

数据来源（REFramework 探针 `res/probe/archive/dd2_body_table.lua` 产出）：
    <游戏目录>/reframework/data/dd2_body_table.json
结构：
    genders[0]=男 / genders[1]=女
      edits[] = { edit_key, joints[] = { joint_key, data{
          _UpperScale, _LowerScale, _UpperTranslate, _LowerTranslate,
          _UpperRotate, _LowerRotate } } }
    groups    = outerKey → Section[]（本次 dump 里 SubSections 是空的，没有名字）
    clamps    = outerKey → jointKey → via.Range{r, s}（滑块上下限）
    influence = outerKey → editKey → jointKey → (vec2, vec2)
    weight    = _BaseMuscleWeight / _MuscleWeightDatas
    formula   = BodyScaleFormula（JointInfos / Formula[]）

为什么用它而不是 calib 快照：
    表是游戏本体数据，一次算好，没有动画噪声；
    calib 是在游戏里逐项置值后读骨骼，每条约有 0.08m / 30-40° 的待机呼吸噪声，
    弱信号（比如腰高只有位移）会被噪声盖掉 —— 这就是 body-sliders.json 里
    腰高 54 根骨全是 1.0、位移只有 7mm 的原因。

用法：
    python tools/probe-body-table.py [dd2_body_table.json]
    默认去 D:\\Games\\steamapps\\common\\Dragons Dogma 2\\reframework\\data 找。
输出：
    docs/body-table-audit.md   人读的表
    docs/body-table-audit.json 机读
"""
import json
import os
import sys

DEFAULT = r"D:\Games\steamapps\common\Dragons Dogma 2\reframework\data\dd2_body_table.json"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_MD = os.path.join(ROOT, "docs", "body-table-audit.md")
OUT_JSON = os.path.join(ROOT, "docs", "body-table-audit.json")


def axis(d):
    return (d["x"], d["y"], d["z"])


def analyse(path):
    t = json.load(open(path, encoding="utf-8"))
    out = {"at": t.get("at"), "genders": []}
    for gi, g in enumerate(t.get("genders") or []):
        name = "M" if gi == 0 else "F"
        edits = []
        for e in g.get("edits") or []:
            joints = []
            for j in e.get("joints") or []:
                d = j.get("data") or {}
                us, ls = axis(d["_UpperScale"]), axis(d["_LowerScale"])
                ut, lt = axis(d["_UpperTranslate"]), axis(d["_LowerTranslate"])
                ur, lr = d["_UpperRotate"], d["_LowerRotate"]
                joints.append({
                    "joint": j.get("joint_key"),
                    "upper": {"s": us, "t": ut, "r": [ur["x"], ur["y"], ur["z"], ur["w"]]},
                    "lower": {"s": ls, "t": lt, "r": [lr["x"], lr["y"], lr["z"], lr["w"]]},
                    "moved": any(abs(v) > 1e-4 for v in ut + lt),
                })
            edits.append({"edit_key": e.get("edit_key"), "joints": joints})
        out["genders"].append({"gender": name, "edits": edits})
    return out, t


def md(report, table):
    L = ["# 游戏 BodyEditJointDB 表 — 全量审计", "",
         f"由 `tools/probe-body-table.py` 从 `dd2_body_table.json`（dump 时间 {report['at']}）生成。", "",
         "每条 edit 的每个关节都有 **零点(Upper) / 满值(Lower) 两套 Scale / Translate / Rotate**；",
         "Scale=1、Translate=0、Rotate=单位四元数 表示这一层不动这个关节。", ""]
    for gr in report["genders"]:
        edits = gr["edits"]
        moved_edits = [e for e in edits if any(j["moved"] for j in e["joints"])]
        joints = sorted({j["joint"] for e in edits for j in e["joints"]})
        L += [f"## {gr['gender']}：{len(edits)} 条 edit / {len(joints)} 个关节", "",
              f"其中带位移（translation）的 edit 只有 **{len(moved_edits)} 条**。", ""]
        if gr["gender"] == "M":
            L += ["### 带位移的 edit（腰高、胸距这类“挪位置”的滑块）", "",
                  "| edit_key | 关节 | Upper t (x,y,z) | Upper s | Lower t | Lower s |",
                  "|---|---|---|---|---|---|"]
            for e in moved_edits:
                for j in e["joints"]:
                    if not j["moved"]:
                        continue
                    u, lo = j["upper"], j["lower"]
                    f = lambda v: "(" + ", ".join(f"{x:+.3f}" for x in v) + ")"
                    L.append(f"| {e['edit_key']} | {j['joint']} | {f(u['t'])} | {f(u['s'])} "
                             f"| {f(lo['t'])} | {f(lo['s'])} |")
            L.append("")
        L += ["### 关节清单（谁被哪些 edit 碰过）", "", "| 关节 | 被几条 edit 引用 |", "|---|---|"]
        cnt = {}
        for e in edits:
            for j in e["joints"]:
                cnt[j["joint"]] = cnt.get(j["joint"], 0) + 1
        for k, v in sorted(cnt.items(), key=lambda x: -x[1]):
            L.append(f"| {k} | {v} |")
        L.append("")
    L += ["## 已知缺口", "",
          "1. 这次 dump 的 `groups[]._SubSections` 是空对象、`_SubSectionName` 全为 None，",
          "   `joint_key` 只有哈希没有名字 —— **表里的 edit / 关节和 UI 上的滑块名对不上**。",
          "   要补名字必须改 `dd2_body_table.lua` 再进游戏跑一次。",
          "2. `clamps` 给了每个关节的上下限（如 joint 1673052757 是 110 / −80），",
          "   但同样只有哈希键，需要名字才能接到滑块上。", ""]
    return "\n".join(L)


def main():
    path = sys.argv[1] if len(sys.argv) > 1 else DEFAULT
    if not os.path.exists(path):
        sys.exit(f"找不到 {path}")
    report, table = analyse(path)
    os.makedirs(os.path.dirname(OUT_MD), exist_ok=True)
    json.dump(report, open(OUT_JSON, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    open(OUT_MD, "w", encoding="utf-8").write(md(report, table))
    for gr in report["genders"]:
        moved = sum(1 for e in gr["edits"] if any(j["moved"] for j in e["joints"]))
        joints = {j["joint"] for e in gr["edits"] for j in e["joints"]}
        print(f"{gr['gender']}: {len(gr['edits'])} 条 edit / {len(joints)} 个关节 / 带位移 {moved} 条")
    print("写好", OUT_MD)
    print("写好", OUT_JSON)


if __name__ == "__main__":
    main()
