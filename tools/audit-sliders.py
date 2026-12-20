"""把体型 / 姿势两份标定数据全量摊开：影响哪些骨、幅度多大、是增是减、彼此关联。

用法：
    python tools/audit-sliders.py            # 生成 docs/slider-audit.md + .json

数据来源（都是运行时 wwwroot/data 下的同一份，哈希一致）：
    body-sliders.json  36 条，每条 joints.M / joints.F，关节上是 upper(+极值) / lower(-极值)
                       的 LocalPosition / LocalRotation / LocalScale
    pose-sliders.json  4 条（_Age / _SexUpperBody / _SexLowerBody / _SpineBend），
                       每个性别在 ±0.5 / ±1 采样，drives 里是相对零值控制快照的 local 偏移

判定口径：
    位移 = 所有关节位移向量长度的最大值（模型单位，约等于米）
    旋转 = 所有关节四元数转角的度数最大值
    缩放 = 所有关节 scale 分量的最小 / 最大值（1.0 = 不变）
    方向 = 正端缩放全部 ≥1 → 放大；全部 ≤1 → 缩小；两边都有 → 局部
    空数据 = 关节数 0 且没有 drives
"""
import json
import math
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DATA = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data")
OUT_MD = os.path.join(ROOT, "docs", "slider-audit.md")
OUT_JSON = os.path.join(ROOT, "docs", "slider-audit.json")


def angle_deg(q):
    w = max(-1.0, min(1.0, abs(q[3])))
    return math.degrees(2 * math.acos(w))


def endpoint_stats(joints, key):
    tmax = rmax = 0.0
    smin, smax = 9e9, -9e9
    for j in joints:
        ep = j.get(key) or {}
        t = ep.get("t") or [0, 0, 0]
        r = ep.get("r") or [0, 0, 0, 1]
        s = ep.get("s") or [1, 1, 1]
        tmax = max(tmax, math.sqrt(sum(v * v for v in t)))
        rmax = max(rmax, angle_deg(r))
        smin = min(smin, min(s))
        smax = max(smax, max(s))
    if smin > smax:
        smin = smax = 1.0
    return {"t": round(tmax, 4), "r": round(rmax, 2), "smin": round(smin, 3), "smax": round(smax, 3)}


def direction(up, low):
    if up["smin"] >= 0.999 and up["smax"] <= 1.001 and low["smin"] >= 0.999 and low["smax"] <= 1.001:
        return "不缩放"
    if up["smin"] >= 0.999 and low["smax"] <= 1.001:
        return "正端放大 / 负端缩小"
    if up["smax"] <= 1.001 and low["smin"] >= 0.999:
        return "正端缩小 / 负端放大"
    return "局部（各骨方向不一）"


def body_audit():
    src = json.load(open(os.path.join(DATA, "body-sliders.json"), encoding="utf-8"))
    rows = []
    for s in src["sliders"]:
        jm = ((s.get("joints") or {}).get("M")) or []
        jf = ((s.get("joints") or {}).get("F")) or []
        mu, ml = endpoint_stats(jm, "upper"), endpoint_stats(jm, "lower")
        fu, fl = endpoint_stats(jf, "upper"), endpoint_stats(jf, "lower")
        drives = s.get("drives") or []
        empty = not jm and not jf and not drives
        rows.append({
            "kind": "body",
            "key": s["key"],
            "label": s.get("label"),
            "category": s.get("category") or "",
            "section": s.get("section") or "",
            "subsection": s.get("subsection") or "",
            "range": [s.get("min"), s.get("max")],
            "neutral": s.get("neutral"),
            "hidden": bool(s.get("hidden")),
            "bonesM": len(jm),
            "bonesF": len(jf),
            "M_plus": mu, "M_minus": ml, "F_plus": fu, "F_minus": fl,
            "direction": direction(mu, ml),
            "drives": drives,
            "empty": empty,
        })
    return rows


def pose_audit():
    src = json.load(open(os.path.join(DATA, "pose-sliders.json"), encoding="utf-8"))
    rows = []
    for f in src["fields"]:
        per_gender = {}
        for g, knots in (f.get("gender") or {}).items():
            samples = []
            for k in knots:
                ds = k.get("drives") or []
                rmax = max((angle_deg(d["q"]) for d in ds if d.get("q")), default=0)
                tmax = max((math.sqrt(sum(v * v for v in d.get("p", [0, 0, 0]))) for d in ds), default=0)
                smax = max((max(abs(v - 1) for v in d.get("s", [1, 1, 1])) for d in ds), default=0)
                samples.append({"value": k.get("value"), "bones": len(ds),
                                "r": round(rmax, 2), "t": round(tmax, 4), "ds": round(smax, 3)})
            samples.sort(key=lambda x: x["value"])
            per_gender[g] = samples
        rows.append({
            "kind": "pose",
            "key": f["key"],
            "label": f.get("label"),
            "range": [f.get("min"), f.get("max")],
            "neutral": f.get("neutral"),
            "samples": per_gender,
            "direction": "只旋转（不缩放）",
            "drives": [],
            "empty": not per_gender,
        })
    return rows


def md_table(rows):
    out = []
    out.append("| 滑块 | 分类 | 骨数 M/F | 正端 位移 / 旋转° / 缩放 | 负端 位移 / 旋转° / 缩放 | 方向 | 关联 |")
    out.append("|---|---|---|---|---|---|---|")
    for r in rows:
        if r["kind"] == "body":
            plus = f"{r['M_plus']['t']} / {r['M_plus']['r']}° / {r['M_plus']['smin']}–{r['M_plus']['smax']}"
            minus = f"{r['M_minus']['t']} / {r['M_minus']['r']}° / {r['M_minus']['smin']}–{r['M_minus']['smax']}"
            flag = "**空**（无数据）" if r["empty"] else ""
            out.append(f"| {r['label'] or r['key']} `{r['key']}` | {r['category']}/{r['section']} | "
                       f"{r['bonesM']}/{r['bonesF']} {flag} | {plus} | {minus} | {r['direction']} | "
                       f"{', '.join(r['drives']) or '—'} |")
    return "\n".join(out)


def pose_md(rows):
    out = []
    out.append("| 姿势 | 骨数 M/F | +1.0 旋转° | −1.0 旋转° | +1.0 位移 | 方向 |")
    out.append("|---|---|---|---|---|---|")
    for r in rows:
        m = {s["value"]: s for s in r["samples"].get("M", [])}
        f = {s["value"]: s for s in r["samples"].get("F", [])}
        out.append(f"| {r['label'] or r['key']} `{r['key']}` | "
                   f"{m.get(1.0, {}).get('bones', 0)}/{f.get(1.0, {}).get('bones', 0)} | "
                   f"{m.get(1.0, {}).get('r', 0)} | {m.get(-1.0, {}).get('r', 0)} | "
                   f"{m.get(1.0, {}).get('t', 0)} | {r['direction']} |")
    return "\n".join(out)


def findings(rows):
    """从数据本身推出：主滑块关联图、几乎无效果的滑块、女性专属、幅度最大的一批。"""
    out = []
    masters = [r for r in rows if r["drives"]]
    out.append("## 关联关系（主滑块 → 子滑块）")
    out.append("")
    out.append("| 主滑块 | 带动的子滑块 | 命中的骨 |")
    out.append("|---|---|---|")
    for r in masters:
        subs = []
        for k in r["drives"]:
            s = next((x for x in rows if x["key"] == k), None)
            subs.append(f"{s['label']}（{s['bonesM']} 骨）" if s else k)
        out.append(f"| {r['label']} `{r['key']}` | {'、'.join(subs)} | {r['bonesM']} |")
    out.append("")

    dead = []
    for r in rows:
        if r["bonesM"] == 0 or r["drives"]:
            continue
        scale_flat = max(r["M_plus"]["smax"] - 1, 1 - r["M_plus"]["smin"],
                         r["M_minus"]["smax"] - 1, 1 - r["M_minus"]["smin"])
        if scale_flat < 0.02 and max(r["M_plus"]["t"], r["M_minus"]["t"]) < 0.01:
            dead.append(r)
    out.append("## 几乎没效果的滑块（缩放 <2% 且位移 <1cm）")
    out.append("")
    out.append("| 滑块 | 正端 | 负端 |")
    out.append("|---|---|---|")
    for r in dead:
        out.append(f"| {r['label']} `{r['key']}` | 位移 {r['M_plus']['t']} / 旋转 {r['M_plus']['r']}° / 缩放 {r['M_plus']['smin']}–{r['M_plus']['smax']} "
                   f"| 位移 {r['M_minus']['t']} / 旋转 {r['M_minus']['r']}° / 缩放 {r['M_minus']['smin']}–{r['M_minus']['smax']} |")
    out.append("")

    female_only = [r for r in rows if r["bonesM"] == 0 and not r["drives"] and r["bonesF"] > 0]
    if female_only:
        out.append("## 只有女性有数据（M 侧 0 骨，属正常）")
        out.append("")
        out.append("、".join(f"{r['label']}（F {r['bonesF']} 骨）" for r in female_only))
        out.append("")

    top = sorted((r for r in rows if r["bonesM"]), key=lambda r: -(r["M_plus"]["smax"] - 1))[:5]
    out.append("## 正端放大最猛的 5 条")
    out.append("")
    out.append("| 滑块 | 最大缩放 | 骨数 |")
    out.append("|---|---|---|")
    for r in top:
        out.append(f"| {r['label']} `{r['key']}` | {r['M_plus']['smax']}× | {r['bonesM']} |")
    out.append("")
    return out


def main():
    body = body_audit()
    pose = pose_audit()
    os.makedirs(os.path.dirname(OUT_JSON), exist_ok=True)
    json.dump({"body": body, "pose": pose}, open(OUT_JSON, "w", encoding="utf-8"),
              ensure_ascii=False, indent=2)

    empty = [r for r in body if r["empty"]]
    lines = ["# 体型 / 姿势滑块全量审计", "",
             "由 `tools/audit-sliders.py` 从 `wwwroot/data/*.json` 直接生成，改数据后重跑即可。", "",
             "口径：位移 = 关节位移向量长度最大值（模型单位）；旋转 = 四元数转角最大值；",
             "缩放 = scale 分量最小–最大值（1.0 表示不变）；方向只对缩放给判断。", "",
             "## 体型（36 条，M 侧视角）", "", md_table(body), "",
             f"**空数据 {len(empty)} 条**（关节 0 且没有关联子滑块）：" + ("、".join(f"`{r['key']}`" for r in empty) or "无"), "",
             *findings(body),
             "## 姿势（4 条）", "", pose_md(pose), "",
             "姿势只改 local 旋转（个别带一点位移），没有缩放；knots 在 ±0.5 / ±1 各采一点，",
             "运行时在 0 与最近采样点之间 slerp。", ""]
    open(OUT_MD, "w", encoding="utf-8").write("\n".join(lines))
    print(f"写好 {OUT_MD}（体型 {len(body)} 条 / 姿势 {len(pose)} 条 / 空数据 {len(empty)} 条）")
    print(f"写好 {OUT_JSON}")


if __name__ == "__main__":
    main()
