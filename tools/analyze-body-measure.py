"""分析 dd2_body_measure.json：每条滑块在游戏里到底改了什么。

输入（游戏里按 F9 跑 dd2_body_measure.lua 产出，默认去游戏目录找）：
    <游戏目录>/reframework/data/dd2_body_measure.json

对每条滑块，把 +max / -max 两档和 neutral 比，按通道拆开：
    位移  Δp = |p - p_neutral|            （模型单位，米）
    旋转  Δa = 四元数夹角                 （度）
    缩放  Δs = max|s_i / s_neutral_i - 1| （比例）
超过噪声底（noise × 2，另有最小值门槛）才算真变了。

输出：
    docs/body-measure-report.md  每条滑块一行 + 身高/腰高专项
"""
import json
import math
import os
import sys

DEFAULT = r"D:\Games\steamapps\common\Dragons Dogma 2\reframework\data\dd2_body_measure.json"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_MD = os.path.join(ROOT, "docs", "body-measure-report.md")

MIN_P = 0.002      # 2mm
MIN_A = 0.5        # 0.5 度
MIN_S = 0.005      # 0.5%


def angle_between(a, b):
    dot = sum(x * y for x, y in zip(a, b))
    na = math.sqrt(sum(x * x for x in a))
    nb = math.sqrt(sum(x * x for x in b))
    if na == 0 or nb == 0:
        return 0.0
    dot = max(-1.0, min(1.0, abs(dot) / (na * nb)))
    return math.degrees(2 * math.acos(dot))


def diff(bone, base, other, noise):
    dp = math.dist(bone["p"], base["p"]) if len(bone.get("p") or []) == 3 else 0.0
    ra = angle_between(bone.get("q") or [], base.get("q") or []) if len(bone.get("q") or []) == 4 else 0.0
    ds = 0.0
    if len(bone.get("s") or []) == 3:
        ds = max(abs(bone["s"][i] / (base["s"][i] or 1e-9) - 1) for i in range(3))
    thr_p = max(MIN_P, noise * 2)
    thr_a = MIN_A
    thr_s = min(MIN_S, 0.002) if False else MIN_S
    return {
        "dp": dp, "da": ra, "ds": ds,
        "moved": dp > thr_p or ra > thr_a or ds > thr_s,
        "kind": ("p" if dp > thr_p else "") + ("r" if ra > thr_a else "") + ("s" if ds > thr_s else ""),
    }


def analyse(data):
    rows = []
    for s in data.get("sliders") or []:
        neutral = {b["name"]: b for b in s.get("neutral") or []}
        if not neutral:
            continue
        for tag, label in (("plus", "+max"), ("minus", "-max")):
            bones = s.get(tag) or []
            changed, maxdp, maxda, maxds, smin, smax = [], 0.0, 0.0, 0.0, 9e9, -9e9
            for b in bones:
                base = neutral.get(b["name"])
                if not base:
                    continue
                d = diff(b, base, b, b.get("noise") or 0.0)
                if d["moved"]:
                    changed.append((b["name"], d))
                maxdp = max(maxdp, d["dp"]); maxda = max(maxda, d["da"]); maxds = max(maxds, d["ds"])
                if len(b.get("s") or []) == 3:
                    smin = min(smin, min(b["s"])); smax = max(smax, max(b["s"]))
            rows.append({
                "key": s.get("key"), "tag": tag,
                "bones": len(bones), "changed": len(changed),
                "maxdp": maxdp, "maxda": maxda, "maxds": maxds,
                "smin": smin if smin < 9e9 else 1.0, "smax": smax if smax > -9e9 else 1.0,
                "kinds": "".join(sorted({k for _, d in changed for k in d["kind"]})),
                "detail": sorted(changed, key=lambda x: -(x[1]["dp"] + x[1]["da"] / 100 + x[1]["ds"]))[:6],
            })
    return rows


def find_files():
    """优先用命令行参数；否则把游戏目录里 dd2_body_measure_g*.json 全拿来（男女各一份）。"""
    args = [a for a in sys.argv[1:] if a]
    if args:
        return args
    folder = os.path.dirname(DEFAULT)
    if not os.path.isdir(folder):
        return []
    return [os.path.join(folder, f) for f in sorted(os.listdir(folder))
            if f.startswith("dd2_body_measure_g") and f.endswith(".json")]


def main():
    files = find_files()
    if not files:
        sys.exit("找不到 dd2_body_measure_g*.json，先在游戏里跑 dd2_body_measure.lua（F9）")
    path = files[0]
    data = json.load(open(path, encoding="utf-8"))
    rows = analyse(data)
    L = ["# 游戏内实测：每条滑块到底改了什么", "",
         f"数据：`{os.path.basename(path)}`（{data.get('at')}），"
         f"骨骼 {data.get('bones')} 根，每档等 {data.get('settle')} 帧后连拍 {data.get('samples')} 帧取中位数。", "",
         "门槛：位移 >2mm、旋转 >0.5°、缩放 >0.5% 才算真变化（还会跟每根骨的噪声底比）。", "",
         "| 滑块 | 档 | 真变骨/总骨 | 最大位移 | 最大旋转 | 最大缩放变化 | 缩放范围 | 变化通道 |",
         "|---|---|---|---|---|---|---|---|"]
    for r in rows:
        L.append(f"| {r['key']} | {r['tag']} | {r['changed']}/{r['bones']} | {r['maxdp']*1000:.1f} mm "
                 f"| {r['maxda']:.2f}° | {r['maxds']*100:.2f}% | {r['smin']:.3f}–{r['smax']:.3f} | {r['kinds'] or '—'} |")
    L.append("")
    for key in ("General_Height_Height", "General_Height_Height__Adjust"):
        sub = [r for r in rows if r["key"] == key]
        for r in sub:
            L.append(f"## {key} {r['tag']}")
            L.append("")
            L.append(f"真变 {r['changed']} / {r['bones']} 根骨；通道 `{r['kinds'] or '无'}`")
            L.append("")
            L.append("| 骨 | Δp | Δ角度 | Δ缩放 |")
            L.append("|---|---|---|---|")
            for name, d in r["detail"]:
                L.append(f"| {name} | {d['dp']*1000:.1f} mm | {d['da']:.2f}° | {d['ds']*100:.2f}% |")
            L.append("")
    if len(files) > 1:
        L.append("")
        L.append("## 另一份性别的数据（同一脚本跑的）")
        L.append("")
        L.append("、".join(os.path.basename(f) for f in files[1:]))
    open(OUT_MD, "w", encoding="utf-8").write("\n".join(L))
    print(f"写好 {OUT_MD}（{len(rows)} 行，性别 {data.get('gender')}）")
    for r in rows:
        if r["key"].startswith("General_Height"):
            print(f"  {r['key']:32s} {r['tag']:5s} 变 {r['changed']:3d}/{r['bones']:3d} 骨"
                  f"  位移·{r['maxdp']*1000:.0f}mm 旋转·{r['maxda']:.1f}° 缩放·{r['maxds']*100:.1f}%  [{r['kinds'] or '无'}]")


if __name__ == "__main__":
    main()
