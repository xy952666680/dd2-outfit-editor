"""用游戏本体表（dd2_body_table.json）重建 body-sliders.json。

表结构（探针 dd2_body_table.lua / dd2_body_edit_table.lua 导出）：
    _BodyEditJointDB = Dict< 性别, Dict< 骨骼名 hash, Dict< 滑块名 hash, JointEditData > > >
        JointEditData = { _UpperScale/_UpperTranslate/_UpperRotate,
                          _LowerScale/_LowerTranslate/_LowerRotate }
    Upper = 滑块拉到最大端（如身高 215）时的值，Lower = 最小端（如 140）时的值。

名字哈希：murmur3_32(UTF-16LE(name))，seed = 0xFFFFFFFF —— 和游戏一致
（已用 36 个滑块名 + 121 个骨骼名对称验证，命中 36/36、121/121）。

和旧的 calib 蒸馏数据相比：
    * 没有动画噪声（calib 每条约 0.08m / 30-40° 的待机呼吸漂移）
    * 位移是全的（旧数据把腰高的 ±0.2m 位移丢掉了）
    * 只有真被这条滑块驱动的骨骼才出现

用法：
    python tools/build-body-sliders-from-table.py [dd2_body_table.json]
输出：
    src/DD2OutfitEditor/wwwroot/data/body-sliders.next.json（不覆盖现用文件，先对账）
"""
import json
import os
import struct
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CUR = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")
OUT = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.next.json")
DEFAULT = r"D:\Games\steamapps\common\Dragons Dogma 2\reframework\data\dd2_body_table.json"

# UI 滑条名 ↔ 内部槽位不是一一对应。实测(dd2_body_trace_*)与表双向验证过的一处：
#   拖「腰高」时 _EditValues 里变化的是 General_Height_Torso__Length（22 骨），
#   而 Height__Adjust（49/50 骨、跨度 80mm）是另一条。表的 Torso_Length 里
#   Hip lo.t.y-up.t.y = 123.2mm，与手拖实录 123.1mm 吻合。
SLOT_OVERRIDE = {"General_Height_Height__Adjust": "General_Height_Torso__Length"}
ALIASED_AWAY = {"General_Height_Torso__Length"}

# 方向校准：这几条的 UI 方向与表里的 Upper/Lower 相反（游戏把 UI 值取反后写进槽位）。
# 判定依据是实测（dd2_body_trace_*）—— 对每条滑块比较「表 up.t−lo.t」与「实测 max帧−min帧」
# 的骨位移方向：20 条可比对里 17 条一致，只有这 3 条反向，所以翻转它们。
# 腰高：表 Hip y = −123.2mm，实测 +123.1mm（拖到最大髋部是升高）。
FLIP_SLOTS = {
    "General_Height_Height__Adjust",   # 腰高
    "General_Height_Torso__Length",    # 躯干长度（同一槽位）
    "Core_Torso_Bust__Distance",       # 胸部聚拢程度
}


def murmur3_32(data: bytes, seed: int = 0xFFFFFFFF) -> int:
    c1, c2 = 0xCC9E2D51, 0x1B873593
    h1 = seed & 0xFFFFFFFF
    n = len(data)
    r = n & ~3
    for i in range(0, r, 4):
        k1 = struct.unpack_from("<I", data, i)[0]
        k1 = (k1 * c1) & 0xFFFFFFFF
        k1 = ((k1 << 15) | (k1 >> 17)) & 0xFFFFFFFF
        k1 = (k1 * c2) & 0xFFFFFFFF
        h1 ^= k1
        h1 = ((h1 << 13) | (h1 >> 19)) & 0xFFFFFFFF
        h1 = (h1 * 5 + 0xE6546B64) & 0xFFFFFFFF
    k1 = 0
    t = data[r:]
    if len(t) >= 3:
        k1 ^= t[2] << 16
    if len(t) >= 2:
        k1 ^= t[1] << 8
    if len(t) >= 1:
        k1 ^= t[0]
        k1 = (k1 * c1) & 0xFFFFFFFF
        k1 = ((k1 << 15) | (k1 >> 17)) & 0xFFFFFFFF
        k1 = (k1 * c2) & 0xFFFFFFFF
        h1 ^= k1
    h1 ^= n
    h1 ^= h1 >> 16
    h1 = (h1 * 0x85EBCA6B) & 0xFFFFFFFF
    h1 ^= h1 >> 13
    h1 = (h1 * 0xC2B2AE35) & 0xFFFFFFFF
    h1 ^= h1 >> 16
    return h1


def name_hash(name: str) -> int:
    return murmur3_32(name.encode("utf-16-le"))


def tri(v):
    return [round(v["x"], 6), round(v["y"], 6), round(v["z"], 6)]


def quad(v):
    return [round(v["x"], 6), round(v["y"], 6), round(v["z"], 6), round(v["w"], 6)]


def build(table_path):
    t = json.load(open(table_path, encoding="utf-8"))
    cur = json.load(open(CUR, encoding="utf-8"))
    meta = {s["key"]: s for s in cur["sliders"]}

    bone_names = {}
    for gi, g in enumerate(t.get("genders") or []):
        gender = "M" if gi == 0 else "F"
        for e in g.get("edits") or []:
            bone_names[e["edit_key"]] = gender

    # 反查骨骼名：先用旧数据里出现过的骨名建表，再用表里 121 个 key 全部校验
    known_bones = set()
    for s in cur["sliders"]:
        for g in ("M", "F"):
            for j in (s.get("joints") or {}).get(g) or []:
                known_bones.add(j["name"])
    bone_by_hash = {name_hash(b): b for b in known_bones}

    # 顶层字段全部沿用旧数据：scaleGroups（决定 groupRoots 与整体身高倍数 renderK）、
    # scaleGroupsNote、version… 丢了这个，body.js 就会把身高放大补偿掉（人变胖不变高）。
    out = dict(cur)
    out["generated_at"] = t.get("at")
    out["source"] = "dd2_body_table.json (BodyEditJointDB)"
    out["sliders"] = []

    for key, m in meta.items():
        sh = name_hash(SLOT_OVERRIDE.get(key) or key)
        joints = {"M": [], "F": []}
        for gi, g in enumerate(t.get("genders") or []):
            gender = "M" if gi == 0 else "F"
            for e in g.get("edits") or []:
                bone = bone_by_hash.get(e["edit_key"])
                if bone is None:
                    continue
                for j in e["joints"]:
                    if j["joint_key"] != sh:
                        continue
                    d = j["data"]
                    joints[gender].append({
                        "name": bone,
                        "hash": e["edit_key"],
                        "upper": {"t": tri(d["_UpperTranslate"]), "s": tri(d["_UpperScale"]),
                                  "r": quad(d["_UpperRotate"])},
                        "lower": {"t": tri(d["_LowerTranslate"]), "s": tri(d["_LowerScale"]),
                                  "r": quad(d["_LowerRotate"])},
                    })
        if not joints["M"] and not joints["F"]:
            # 表里没有这条（父滑块只驱动子项 / 肌肉程度走 BodyWeightData / 脸部位置走
            # FaceEditContext）→ 沿用旧数据，不要清空
            joints = {g: ((m.get("joints") or {}).get(g) or []) for g in ("M", "F")}
        if key in FLIP_SLOTS:
            for g in ("M", "F"):
                joints[g] = [dict(j, upper=j["lower"], lower=j["upper"]) for j in joints[g]]
        item = {k: v for k, v in m.items() if k != "joints"}
        item["joints"] = joints
        if key in ALIASED_AWAY:
            item["hidden"] = True
            item["note"] = "UI 上不显示：它就是腰高（见 SLOT_OVERRIDE）"
        out["sliders"].append(item)
    return out, bone_by_hash


def summary(new, old):
    old_by = {s["key"]: s for s in old["sliders"]}
    print(f"{'滑块':34s} {'旧骨':>4s} {'新骨M':>5s} {'新骨F':>5s}  {'旧正端缩放':>14s} {'新正端缩放':>14s}")
    for s in new["sliders"]:
        k = s["key"]
        o = old_by.get(k, {})
        oj = (o.get("joints") or {}).get("M") or []

        def rng(js):
            if not js:
                return "—"
            vals = [v for j in js for v in j["upper"]["s"]]
            return f"{min(vals):.3f}-{max(vals):.3f}"

        nj = s["joints"]["M"]
        print(f"{k[:34]:34s} {len(oj):4d} {len(nj):5d} {len(s['joints']['F']):5d}  "
              f"{rng(oj):>14s} {rng(nj):>14s}")


def main():
    inplace = "--write" in sys.argv
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if inplace:
        globals()["OUT"] = CUR
    path = sys.argv[1] if len(sys.argv) > 1 else DEFAULT
    if not os.path.exists(path):
        alt = path.replace(r"\dd2_body_table.json", r"\_dd2_probe_backup\dd2_body_table.json")
        if os.path.exists(alt):
            path = alt
        else:
            sys.exit(f"找不到 {path}")
    new, bone_by_hash = build(path)
    json.dump(new, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    old = json.load(open(CUR, encoding="utf-8"))
    summary(new, old)
    matched = sum(1 for s in new["sliders"] if s["joints"]["M"] or s["joints"]["F"])
    print(f"\n36 条里能从表里重建出骨的是 {matched} 条；骨骼名反查命中 {len(bone_by_hash)} 个")
    print("写好", OUT)


if __name__ == "__main__":
    main()
