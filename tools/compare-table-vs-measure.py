"""对账：游戏 DB 表 vs 游戏内实测，同一个滑块到底哪里不一样。

目的：不是二选一，而是把两份都留着比 —— 差异就是「我们理解错 / 实现错」的定位点。

输入：
    A = src/DD2OutfitEditor/wwwroot/data/body-sliders.next.json   （DB 表推出，tools/build-body-sliders-from-table.py 生成）
    B = src/DD2OutfitEditor/wwwroot/data/body-sliders.json        （实测，tools/build-body-sliders-from-measure.py 生成）
输出：
    docs/slider-source-diff.md

比三层：
    1. 骨集合：交集 / 只在表 / 只在实测
    2. 缩放：同一根骨的倍数差（表给的是绝对值，实测给的是相对 neutral 的比）
    3. 位移/旋转：同一个骨，表里有没有、实测里有多少
"""
import json
import math
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
A_PATH = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.next.json")
B_PATH = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")
OUT = os.path.join(ROOT, "docs", "slider-source-diff.md")

SKIP = {"General_Height_Height", "General_Height_Height__Adjust"}
TOL_S = 0.02      # 缩放差 2% 以上算不一致
TOL_T = 0.005     # 位移差 5mm


def load(path):
    d = json.load(open(path, encoding="utf-8"))
    return {s["key"]: s for s in d["sliders"]}


def joints_of(slider, gender="M"):
    out = {}
    for j in (slider.get("joints") or {}).get(gender) or []:
        out[j["name"]] = j
    return out


def scale_of(entry, tag):
    s = (entry.get(tag) or {}).get("s") or [1, 1, 1]
    return s


def trans_len(entry, tag):
    t = (entry.get(tag) or {}).get("t") or [0, 0, 0]
    return math.sqrt(sum(v * v for v in t))


def angle_of(entry, tag):
    q = (entry.get(tag) or {}).get("r") or [0, 0, 0, 1]
    w = max(-1.0, min(1.0, abs(q[3])))
    return math.degrees(2 * math.acos(w))


def main():
    A, B = load(A_PATH), load(B_PATH)
    rows = []
    for key, sa in A.items():
        sb = B.get(key) or {}
        ja, jb = joints_of(sa), joints_of(sb)
        if not ja and not jb:
            continue
        common = set(ja) & set(jb)
        only_a = set(ja) - set(jb)
        only_b = set(jb) - set(ja)

        # 数值差（只看共同骨）
        worst = None
        for name in common:
            for tag in ("upper", "lower"):
                a_s, b_s = scale_of(ja[name], tag), scale_of(jb[name], tag)
                ds = max(abs(a_s[i] - b_s[i]) for i in range(3))
                dt = abs(trans_len(ja[name], tag) - trans_len(jb[name], tag))
                if worst is None or ds > worst[1]:
                    worst = (name, ds, dt, tag)
        rows.append({
            "key": key, "label": sa.get("label") or key,
            "na": len(ja), "nb": len(jb), "common": len(common),
            "only_a": sorted(only_a), "only_b": sorted(only_b),
            "worst": worst,
            "skip": key in SKIP,
        })

    rows.sort(key=lambda r: (r["skip"], -(r["worst"][1] if r["worst"] else 0)))

    L = ["# 两份数据对账：游戏 DB 表 vs 游戏内实测", "",
         "- **表** = `dd2_body_table.json`（游戏 `_BodyEditJointDB`，累计快照）→ `body-sliders.next.json`",
         "- **实测** = `dd2_body_measure_g*.json`（把滑块推到 ±max 读骨）→ `body-sliders.json`", "",
         "两张表都留着：差异就是「我们理解错 / 实现错」的定位点。"
         "身高、腰高不参与（身高是整体等比、腰高用拖拽实录）。", "",
         "| 滑块 | 表骨数 | 实测骨数 | 共同骨 | 只在表 | 只在实测 | 最大缩放差 | 该骨位移差 |",
         "|---|---|---|---|---|---|---|---|"]
    for r in rows:
        if r["skip"]:
            continue
        w = r["worst"]
        ws = f"{w[1]*100:.1f}%" if w else "—"
        wt = f"{w[2]*1000:.0f}mm" if w else "—"
        L.append(f"| {r['label']} | {r['na']} | {r['nb']} | {r['common']} | {len(r['only_a'])} | "
                 f"{len(r['only_b'])} | {ws} | {wt} |")
    L.append("")
    L.append("## 只在表里有的骨（表说有影响、实测推不动）")
    L.append("")
    for r in rows:
        if r["skip"] or not r["only_a"]:
            continue
        L.append(f"- **{r['label']}**（{len(r['only_a'])} 根）：" + "、".join(r["only_a"][:10]))
    L.append("")
    L.append("## 只在实测里有的骨（表漏了）")
    L.append("")
    for r in rows:
        if r["skip"] or not r["only_b"]:
            continue
        L.append(f"- **{r['label']}**（{len(r['only_b'])} 根）：" + "、".join(r["only_b"][:10]))
    L.append("")
    open(OUT, "w", encoding="utf-8").write("\n".join(L))

    print(f"写好 {OUT}")
    print(f"{'滑块':30s} {'表':>4s} {'实测':>4s} {'共同':>4s} {'只表':>4s} {'只实测':>5s} {'最大缩放差':>9s}")
    for r in rows:
        if r["skip"]:
            continue
        w = r["worst"]
        print(f"{r['label'][:30]:30s} {r['na']:4d} {r['nb']:4d} {r['common']:4d} "
              f"{len(r['only_a']):4d} {len(r['only_b']):5d} {(w[1]*100 if w else 0):8.1f}%")


if __name__ == "__main__":
    main()
