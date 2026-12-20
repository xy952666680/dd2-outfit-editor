"""用 dd2_body_trace.json（手动拖拽实录）重建「腰高」这条滑块的数据。

背景：腰高用 setEditValue 写内存不生效（实测只有 4mm），必须靠人手拖。
所以录一段「从最左拖到最右」的轨迹，取两个端点的骨状态来反推：
    全范围跨度 = 拖动覆盖的滑块单位数（这次是 −100 → +99，共 199 个单位）
    中立 → +100 的变化 = 端点差 × 100 / 跨度
    中立 → −100 的变化 = 端点差 × −100 / 跨度
缩放按几何平均拆（比例不能线性半分）：upper = ratio^(100/跨度)。

用法：
    python tools/build-waist-from-trace.py [trace.json] [--span 199] [--from 1] [--to 1199]
"""
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CUR = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")
DEFAULT = r"D:\Games\steamapps\common\Dragons Dogma 2\reframework\data\dd2_body_trace.json"
KEY = "General_Height_Height__Adjust"
HASH = 2964025353


def snapshots(trace_path, f_from, f_to):
    d = json.load(open(trace_path, encoding="utf-8"))
    state, snaps = {}, {}
    for s in d["samples"]:
        for b in s.get("b") or []:
            state[b["name"]] = (b["p"], b["q"], b["s"])
        if s["f"] in (f_from, f_to):
            snaps[s["f"]] = {k: (v[0][:], v[1][:], v[2][:]) for k, v in state.items()}
    if f_from not in snaps or f_to not in snaps:
        sys.exit(f"轨迹里没有帧 {f_from} 或 {f_to}")
    return snaps[f_from], snaps[f_to]


def build(a, b, span):
    """a = 拖到最小那帧，b = 拖到最大那帧；span = 两点之间的滑块单位数"""
    k = 100.0 / span
    joints = []
    for name in a:
        if name not in b:
            continue
        pa, _, sa = a[name]
        pb, _, sb = b[name]
        t = [round((pb[i] - pa[i]) * k, 6) for i in range(3)]
        ratio = [(sb[i] / sa[i]) if sa[i] else 1.0 for i in range(3)]
        up_s = [round(r ** k, 4) for r in ratio]
        lo_s = [round(1 / u, 4) for u in up_s]
        moved = max(abs(x) for x in t) > 0.0005 or max(abs(u - 1) for u in up_s) > 0.005
        if not moved:
            continue
        joints.append({
            "name": name, "hash": HASH,
            "upper": {"t": t, "r": [0, 0, 0, 1], "s": up_s},
            "lower": {"t": [round(-x, 6) for x in t], "r": [0, 0, 0, 1], "s": lo_s},
        })
    return joints


def main():
    args = [a for a in sys.argv[1:]]
    trace = DEFAULT
    span, f_from, f_to = 199.0, 1, 1199
    i = 0
    while i < len(args):
        if args[i] == "--span":
            span = float(args[i + 1]); i += 2
        elif args[i] == "--from":
            f_from = int(args[i + 1]); i += 2
        elif args[i] == "--to":
            f_to = int(args[i + 1]); i += 2
        else:
            trace = args[i]; i += 1

    a, b = snapshots(trace, f_from, f_to)
    joints = build(a, b, span)
    cur = json.load(open(CUR, encoding="utf-8"))
    for s in cur["sliders"]:
        if s["key"] == KEY:
            s["joints"]["M"] = joints
            s["joints"]["F"] = joints
    json.dump(cur, open(CUR, "w", encoding="utf-8"), ensure_ascii=False, indent=1)

    print(f"跨度 {span:.0f} 个单位，重建 {len(joints)} 根骨（男女同一份）")
    for j in sorted(joints, key=lambda j: -abs(j["upper"]["t"][1]))[:6]:
        print(f"  {j['name'][:24]:24s} t={[round(x, 4) for x in j['upper']['t']]} s={j['upper']['s']}")


if __name__ == "__main__":
    main()
