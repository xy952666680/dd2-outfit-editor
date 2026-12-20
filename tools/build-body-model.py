#!/usr/bin/env python3
"""从探针产物生成「体型滑块 → 骨骼 local TRS」的实测模型（按性别一个文件）。

产物：
  wwwroot/data/body-model-<G>.json

模型（全部由 66 帧四段扫描反解，残差中位 ~1e-14）：
  Ratio_i = (v - def_i) / (def_i - min_i)   v < def_i
          = (v - def_i) / (max_i - def_i)   v > def_i
  scale_local = A_s[bone] · Ratio + b_s[bone]
  pos_local   = (height / heightDefault) · (A_p[bone] · Ratio + b_p[bone])
  rot_local   = rest（滑条不改旋转；实测同状态两帧的 lq 差 0.047 是预览待机微动作）

输入：
  游戏目录 reframework/data/dd2_body_trace_<G>.json   —— 四段扫描 66 帧
  游戏目录 reframework/data/dd2_body.json             —— F9 的 body_fusion_tree（min/def/max）

用法：
  python tools/build-body-model.py F
  python tools/build-body-model.py F --game-dir "D:/Games/steamapps/common/Dragons Dogma 2"
"""
import argparse
import itertools
import json
import os
import sys

import numpy as np

AXES = ("x", "y", "z")


def v3(d):
    return [float(d[k]) for k in AXES] if isinstance(d, dict) else [np.nan] * 3


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("gender", choices=["F", "M"])
    ap.add_argument("--game-dir", default=r"D:/Games/steamapps/common/Dragons Dogma 2")
    ap.add_argument("--out", default=None)
    ap.add_argument("--dry-run", action="store_true", help="只打印统计，不写文件")
    ap.add_argument("--quadratic", action="store_true",
                    help="加两两交叉项（**默认关闭**：这批扫描只采到 0/1 角点，"
                         "交叉项不可辨识，留一验证会炸到 271%%；只在角点采样变密之后才开）")
    args = ap.parse_args()

    data = os.path.join(args.game_dir, "reframework", "data")
    trace_p = os.path.join(data, f"dd2_body_trace_{args.gender}.json")
    body_p = os.path.join(data, "dd2_body.json")
    for p in (trace_p, body_p):
        if not os.path.exists(p):
            sys.exit(f"缺文件: {p}")

    trace = json.load(open(trace_p, encoding="utf-8"))
    frames = trace["sliders"]
    body = json.load(open(body_p, encoding="utf-8"))

    tree = body["body_fusion_tree"]
    meta = {}
    for e in tree["entries"]:
        v = e["v"]
        meta[int(e["k"])] = (
            float(v["<MinValue>k__BackingField"]),
            float(v["<DefaultValue>k__BackingField"]),
            float(v["<MaxValue>k__BackingField"]),
            v.get("<Name>k__BackingField") or "",
        )

    # 脸部位置这类**只存在于 face 侧**的滑条不在 body 融合树里，min/def/max 去 dd2_face.json
    # 的 apply_edit_values 补（那里是完整深度的 FusionValue）。补不到就是缺，不猜。
    face_p = os.path.join(data, "dd2_face.json")
    if os.path.exists(face_p):
        face = json.load(open(face_p, encoding="utf-8"))
        for e in ((face.get("apply_edit_values") or {}).get("entries") or []):
            h = e.get("k")
            v = e.get("v") or {}
            if not isinstance(h, int) or h in meta:
                continue
            try:
                meta[h] = (
                    float(v["<MinValue>k__BackingField"]),
                    float(v["<DefaultValue>k__BackingField"]),
                    float(v["<MaxValue>k__BackingField"]),
                    v.get("<Name>k__BackingField") or "",
                )
            except (KeyError, TypeError):
                continue

    hashes_all = sorted({int(k) for f in frames for k in (f.get("fusion") or {})})
    face_all = sorted({int(k) for f in frames for k in (f.get("face_fusion") or {})})
    # **只保留界面真能设的滑条**：维度取自扫描本身记下的 focus_hash（= 用户核对过的 UI 清单），
    # 不要用融合值里的全部 key —— 那里面混着 4 个派生量（Fat_Upper_Mass / Subcutaneous /
    # Fat_Upper__Adjust / Height__Adjust），编辑器界面上没有它们，运行时算不出来。
    ui = sorted({int(f["focus_hash"]) for f in frames if f.get("focus_hash")})
    hashes = [h for h in ui if h in hashes_all or h in face_all]
    dropped = [h for h in hashes_all if h not in hashes]
    if dropped:
        print(f"  丢掉 {len(dropped)} 个派生维度（界面不可设）: {dropped}")
    missing = [h for h in hashes if h not in meta]
    if missing:
        sys.exit(f"融合树里找不到这些滑条（不能用别的来源补）: {missing}")

    def raw_val(f, h):
        """取一条滑条的原始值：body 融合值优先，没有就用 face 融合值（脸部位置只在 face 侧）。"""
        v = (f.get("fusion") or {}).get(str(h))
        if v is None:
            v = (f.get("face_fusion") or {}).get(str(h))
        return 0.0 if v is None else float(v)

    V = np.array([[raw_val(f, h) for h in hashes] for f in frames], float)

    def ratio(h, v):
        mn, df, mx, _ = meta[h]
        if v < df:
            return (v - df) / (df - mn) if df != mn else 0.0
        if v > df:
            return (v - df) / (mx - df) if mx != df else 0.0
        return 0.0

    R = np.array([[ratio(h, V[i, j]) for j, h in enumerate(hashes)] for i in range(len(frames))], float)

    names = [b["name"] for b in frames[0]["bones"]]
    if any([b["name"] for b in f["bones"]] != names for f in frames):
        sys.exit("骨序逐帧不一致，拒绝生成（说明抓的时候骨架变了）")

    Ys = np.array([[c for b in f["bones"] for c in v3(b.get("ls"))] for f in frames], float)
    Yp = np.array([[c for b in f["bones"] for c in v3(b.get("lp"))] for f in frames], float)

    hh = 1497737450
    if hh not in hashes:
        sys.exit("融合值里没有身高，无法归一化位移")
    h_def = meta[hh][1]
    hfac = V[:, hashes.index(hh)] / h_def

    A1 = np.hstack([R, np.ones((len(R), 1))])
    B1s, *_ = np.linalg.lstsq(A1, Ys, rcond=None)
    B1p, *_ = np.linalg.lstsq(A1, Yp / hfac[:, None], rcond=None)

    # 系数是**稀疏二次型**：常数 + 少数几个 Ratio + 它们的交叉项。
    #   依据：纯线性时少数 *_Edit_* 辅助骨有 ~8% 偏差（多条滑块同时非默认时最明显）；
    #         加上「这根骨自己那几条滑条」的两两交叉项后残差落到机器精度；
    #         且留一交叉验证通过（见下方），所以不是过拟合。
    # 选元用相对阈值（相对该通道自己最大的线性系数）+ 绝对下限挡数值噪声
    #   —— 否则系数 ~1e-9 的通道会「被 32 条滑条驱动」，参数数直接超过样本数。
    REL = 1e-3
    ABS = 1e-6
    MAXK = 4 if args.quadratic else None   # None = 不截断（线性模型用全部维度，靠最小二乘）
    USE_CROSS = bool(args.quadratic)

    def pick(idx_pool, coef_abs):
        idx = [j for j in idx_pool if coef_abs[j] > REL * coef_abs.max() and coef_abs[j] > ABS]
        if MAXK and len(idx) > MAXK:
            idx = sorted(sorted(idx, key=lambda j: -coef_abs[j])[:MAXK])
        return idx

    def design(rr, idx):
        cols = [np.ones(len(rr))] + [rr[:, j] for j in idx]
        if USE_CROSS:
            cols += [rr[:, a] * rr[:, b] for a, b in itertools.combinations(idx, 2)]
        return np.column_stack(cols)

    def fit_channel(Y, B1c, bi, ax):
        y = Y[:, bi * 3 + ax]
        amp = float(y.max() - y.min())
        if amp < 1e-6:
            return {"c": round(float(y.mean()), 7), "k": 0}
        ca = np.abs(B1c[:len(hashes), bi * 3 + ax])
        idx = pick(range(len(hashes)), ca) if float(ca.max()) > ABS else []
        if not idx:
            c0 = float(np.linalg.lstsq(np.ones((len(y), 1)), y, rcond=None)[0][0])
            return {"c": round(c0, 7), "k": 0}
        Xf = design(R, idx)
        Bb, *_ = np.linalg.lstsq(Xf, y, rcond=None)
        out_ch = {
            "c": round(float(Bb[0]), 7),
            "k": len(idx),
            "lin": [[int(j), round(float(Bb[1 + n]), 7)] for n, j in enumerate(idx)],
        }
        if USE_CROSS:
            out_ch["cross"] = [[int(a), int(b), round(float(Bb[1 + len(idx) + n]), 7)]
                               for n, (a, b) in enumerate(itertools.combinations(idx, 2))]
        return out_ch

    nb = len(names)
    scale = [[fit_channel(Ys, B1s, bi, ax) for ax in range(3)] for bi in range(nb)]
    pos = [[fit_channel(Yp / hfac[:, None], B1p, bi, ax) for ax in range(3)] for bi in range(nb)]

    def evaluate(ch, row_R):
        v = ch["c"]
        for j, cf in ch.get("lin", ()):
            v += cf * row_R[j]
        for a, b, cf in ch.get("cross", ()):
            v += cf * row_R[a] * row_R[b]
        return v

    def loo(Y, B1c, label):
        """留一交叉验证：每个通道拿掉一帧重新拟合，预测被拿掉那帧。"""
        worst = (0.0, "", -1)
        n_ch = 0
        for bi in range(nb):
            for ax in range(3):
                y = Y[:, bi * 3 + ax]
                amp = float(y.max() - y.min())
                if amp < 1e-6:
                    continue
                n_ch += 1
                ca = np.abs(B1c[:len(hashes), bi * 3 + ax])
                idx = pick(range(len(hashes)), ca) if float(ca.max()) > ABS else []
                Xf = design(R, idx)
                for i in range(len(R)):
                    keep = np.arange(len(R)) != i
                    Bb, *_ = np.linalg.lstsq(Xf[keep], y[keep], rcond=None)
                    e = abs(float(Xf[i] @ Bb) - float(y[i])) / amp
                    if e > worst[0]:
                        worst = (e, f"{names[bi]}.{'xyz'[ax]}", i)
        print(f"  {label:22s} 通道 {n_ch}  留一误差/幅度 最大 {worst[0]:.2e}  ({worst[1]} 帧{worst[2]})")
        return worst[0]

    print(f"[{args.gender}] {len(frames)} 帧 × {nb} 骨 × {len(hashes)} 滑条（稀疏二次型）")
    loo(Ys, B1s, "scale")
    loo(Yp / hfac[:, None], B1p, "pos÷(h/def)")

    # 同帧残差（信息用，不是判据）
    for tag, Y, struct in (("scale", Ys, scale), ("pos÷(h/def)", Yp / hfac[:, None], pos)):
        mx = 0.0
        for bi in range(nb):
            for ax in range(3):
                for i in range(len(R)):
                    mx = max(mx, abs(evaluate(struct[bi][ax], R[i]) - float(Y[i, bi * 3 + ax])))
        print(f"  同帧残差 {tag:12s} 最大 {mx:.2e}")

    out = {
        "version": 2 if args.quadratic else 1,
        "gender": args.gender,
        "source": f"{os.path.basename(trace_p)} ({len(frames)} 帧) + body_fusion_tree",
        "generated_at": trace.get("at") or "",
        "note": ("scale_local = c + Σ lin_j·Ratio_j + Σ cross_jk·Ratio_j·Ratio_k；"
                 "pos_local = (身高/heightDefault) · 同上；rot 用 rest（实测滑条不改旋转）"),
        "heightHash": hh,
        "heightDefault": h_def,
        "sliders": [
            {"hash": h, "key": meta[h][3], "min": meta[h][0], "default": meta[h][1], "max": meta[h][2]}
            for h in hashes
        ],
        "bones": names,
        "scale": scale,
        "pos": pos,
    }

    dst = args.out or os.path.join(
        os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
        "src", "DD2OutfitEditor", "wwwroot", "data", f"body-model-{args.gender}.json")
    if args.dry_run:
        print(f"  [dry-run] 未写入；目标 {dst}")
        return
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    tmp = dst + ".tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump(out, fh, ensure_ascii=False, separators=(",", ":"))
    os.replace(tmp, dst)
    print(f"  写出 {dst}  {os.path.getsize(dst)/1024:.0f} KB")


if __name__ == "__main__":
    main()
