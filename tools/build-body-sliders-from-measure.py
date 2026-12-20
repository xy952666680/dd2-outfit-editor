"""用「游戏内实测」(dd2_body_measure_g*.json) 重建 body-sliders.json。

为什么不用游戏 DB 表：那张表是累计快照，语义不清（腰高就是被它带偏的）。
实测是「把滑块推到 ±max，读每根骨的 TRS」，直接就是要的数据。

每个滑块、每根骨取：
    upper = 最大端相对 neutral 的 位移差 / 旋转差 / 缩放比
    lower = 最小端同理
只保留真动了的骨（位移 >1mm 或 旋转 >0.5° 或 缩放 >0.5%）。

例外：
    * 身高（General_Height_Height）：保持"整体等比"，由 body.js 按 global 处理，
      这里只是原样保留旧数据，不参与重建。
    * 腰高（General_Height_Height__Adjust）：setEditValue 推不动，数据由
      tools/build-waist-from-trace.py 从拖拽实录里生成，这里也不碰。
    * 4 条主滑块（有 drives）：本来就没有关节，跳过。

用法：
    python tools/build-body-sliders-from-measure.py M
    python tools/build-body-sliders-from-measure.py F
    （M/F 分别对应 dd2_body_measure_g2776536455 / _g1910070090）
"""
import json
import math
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CUR = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")
DATA = r"D:\Games\steamapps\common\Dragons Dogma 2\reframework\data"
HASH = {"M": 2776536455, "F": 1910070090}

KEEP = {"General_Height_Height", "General_Height_Height__Adjust"}
MIN_P, MIN_A, MIN_S = 0.001, 0.5, 0.005


def q_conj(q):
    return [-q[0], -q[1], -q[2], q[3]]


def q_mul(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return [aw*bx + ax*bw + ay*bz - az*by,
            aw*by - ax*bz + ay*bw + az*bx,
            aw*bz + ax*by - ay*bx + az*bw,
            aw*bw - ax*bx - ay*by - az*bz]



def _q_angle(a, b):
    dot = sum(x * y for x, y in zip(a, b))
    na = math.sqrt(sum(x * x for x in a))
    nb = math.sqrt(sum(x * x for x in b))
    if na == 0 or nb == 0:
        return 0.0
    return math.degrees(2 * math.acos(max(-1.0, min(1.0, abs(dot) / (na * nb)))))


def _median(vals):
    vals = sorted(vals)
    n = len(vals)
    if n == 0:
        return 0.0
    return vals[n // 2] if n % 2 else (vals[n // 2 - 1] + vals[n // 2]) / 2.0


def baseline_and_noise(slider):
    """兼容两种测法：
       老：neutral / plus / minus（3 档）
       新：n1 / plus / n2 / minus / n3（A-B-A 三明治，5 档）
    返回 (baseline[name]={p,q,s}, noise[name])；noise = 该骨 neutral 之间的最大漂移。
    """
    if slider.get("n1"):
        slots = [slider[k] for k in ("n1", "n2", "n3") if slider.get(k)]
        base = {}
        noise = {}
        names = {b["name"] for s in slots for b in s}
        for name in names:
            recs = [{b["name"]: b for b in s}.get(name) for s in slots]
            recs = [r for r in recs if r]
            if not recs:
                continue
            base[name] = {
                "p": [_median([r["p"][i] for r in recs]) for i in range(3)],
                "q": recs[0]["q"][:],          # 四元数不做中位数，取第一个
                "s": [_median([r["s"][i] for r in recs]) for i in range(3)],
            }
            dp = max(math.dist(r["p"], base[name]["p"]) for r in recs)
            ds = max(max(abs(r["s"][i] / base[name]["s"][i] - 1) if base[name]["s"][i] else 0
                         for i in range(3)) for r in recs)
            dq = max(_q_angle(r["q"], base[name]["q"]) for r in recs)
            noise[name] = {"p": dp, "s": ds, "q": dq}
        return base, noise

    base = {}
    noise = {}
    for b in slider.get("neutral") or []:
        base[b["name"]] = {"p": b["p"], "q": b["q"], "s": b["s"]}
        noise[b["name"]] = {"p": b.get("noise") or 0.0, "s": 0.0, "q": 0.0}
    return base, noise


def build(gender):
    d = json.load(open(os.path.join(DATA, f"dd2_body_measure_g{HASH[gender]}.json"), encoding="utf-8"))
    cur = json.load(open(CUR, encoding="utf-8"))
    hash_of = {sl["key"]: sl["hash"] for sl in cur["sliders"]}
    out = {}
    for s in d["sliders"]:
        key = s["key"]
        if key in KEEP:
            continue
        neu, nz = baseline_and_noise(s)
        if not neu:
            continue
        joints = []
        by_name = {}
        for tag in ("plus", "minus"):
            for b in s[tag] or []:
                o = neu.get(b["name"])
                if not o:
                    continue
                dp = math.dist(b["p"], o["p"])
                q = q_mul(b["q"], q_conj(o["q"]))
                da = math.degrees(2 * math.acos(max(-1.0, min(1.0, abs(q[3])))))
                # dp/da/ds 都参与过滤
                ratio = [(b["s"][i] / o["s"][i]) if o["s"][i] else 1.0 for i in range(3)]
                ds = max(abs(r - 1) for r in ratio)
                nn = nz.get(b["name"]) or {"p": 0.0, "s": 0.0, "q": 0.0}
                # 只认「超过该骨自身漂移」的变化：宁可少几根边缘骨，也不要把漂移当效果
                if not (dp > max(MIN_P, 2 * nn["p"]) or ds > max(MIN_S, 2 * nn["s"])
                        or da > max(MIN_A, 2 * nn["q"])):
                    continue
                by_name.setdefault(b["name"], {})[tag] = {
                    "t": [round(b["p"][i] - o["p"][i], 6) for i in range(3)],
                    "r": [round(v, 6) for v in q],
                    "s": [round(r, 5) for r in ratio],
                    "dp": dp, "da": da, "ds": ds,
                }
        for name, v in by_name.items():
            if "plus" not in v or "minus" not in v:
                continue
            if v["plus"]["dp"] < MIN_P and v["plus"]["ds"] < MIN_S and v["plus"]["da"] < MIN_A \
               and v["minus"]["dp"] < MIN_P and v["minus"]["ds"] < MIN_S and v["minus"]["da"] < MIN_A:
                continue
            joints.append({
                "name": name,
                "hash": hash_of.get(key, 0),
                "upper": {"t": v["plus"]["t"], "r": v["plus"]["r"], "s": v["plus"]["s"]},
                "lower": {"t": v["minus"]["t"], "r": v["minus"]["r"], "s": v["minus"]["s"]},
            })
        out[key] = joints
    return out


def main():
    gender = (sys.argv[1] if len(sys.argv) > 1 else "M").upper()
    built = build(gender)
    cur = json.load(open(CUR, encoding="utf-8"))
    total = 0
    for s in cur["sliders"]:
        if s["key"] in built:
            s["joints"][gender] = built[s["key"]]
            total += len(built[s["key"]])
    json.dump(cur, open(CUR, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print(f"{gender}：重建 {len(built)} 条滑块，共 {total} 个骨条目")
    rows = sorted(built.items(), key=lambda kv: -len(kv[1]))
    for k, v in rows[:8]:
        print(f"  {k[:40]:40s} {len(v):3d} 骨")
    empty = [k for k, v in built.items() if not v]
    if empty:
        print("  没有骨的:", empty)


if __name__ == "__main__":
    main()
