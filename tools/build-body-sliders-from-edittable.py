#!/usr/bin/env python3
"""从 pak 源表（EditTable/…）重建 `wwwroot/data/body-sliders.json`（v2）。

输入目录 `res/probe/data/body-edittable/`（从 pak 的 `.user.3` 导出的 JSON）：
  BodyEditTable_F.json / BodyEditTable_M.json   app.BodyEditTable —— `_EditDatas[]`：`_EditKey` / `_EditKeyHash` /
                                               `_Range`[min,default,max] / `_Joints[]`（`_JointNameHash` + `_Upper/_Lower` 的 T/R/S）/ `_Children[]`
  BodyEditValueClamp_f.json / _m.json           `BodyEditValueClampTable` —— `_EditID` + `_Value` 的 `Range(a, b)`
  BodyScaleFormula.json                         `app.BodyScaleFormula` —— 39 个 BodyScaleKey → 关节组
  Influence_f.json / _m.json                    `BodyEditInfluenceMapTable` —— edit → edit 的 `_Min`/`_Max` 调制

和 `tools/build-body-sliders-from-table.py` 的区别：那份吃的是运行时 dump（`_BodyEditJointDB`），两者逐值相同；
这份只认源表，并带上 `_Children` / influence / scale_formula / `ui2f`。旧 json 的 FLIP（腰高、胸部聚拢）不进数据——
方向换算只在 `body-eval.js` 的 `UI2F` 一处（这里写 `ui2f`）。

量程 ↔ UI 的换算（用户定的口径：滑条极限按量程，数值按 UI 等比换算）：
  `min/max/neutral` = 游戏 UI 能拖的范围（绿段；身高 160..215、胸部聚拢 0..100、其余 ±100）；
  `gain{F,M}` = 这条滑块「UI ±100 实际走完量程的几成」= 实测Δs/表Δs，取自 docs/data-registry.sqlite 的
    `body_trace_measured`（用户手拖每条滑块最大最小那次录制，按骨/轴取中位数；身高固定 1——身高 UI=内部已由
    FusionValue 探针坐实，录制里身高的骨测量本身不均匀，见 data-registry）；没测到的滑块默认 1。
  内部值 v = gain·(ui2f(ui))；`ratio` 仍按 `source_range` 分段归一（值/100 或身高 140/180/215）。
  `range{F,M}` = 工具滑块范围 = 内部量程（source_range[0..2]，缺省 ±100）按 gain/ui2f 折回 UI，向外取整到整数
    （女胸围 gain 0.21 → ±477，其中 ±100 是绿段，超出是白段＝对应内部超过 UI 量程的部分）。
  源表 `BodyEditValueClampTable` 不进生成物：它的数值（120/170/165/110）超过内部硬顶 ±100，不是内部值的界。
  `step` = 滑块步长（胸部聚拢 0.5，缺省 1）。

用法：python tools/build-body-sliders-from-edittable.py [--check]
"""
import argparse
import datetime
import json
import math
import os
import re
import sqlite3
import statistics
import struct
from collections import defaultdict

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
IN_DIR = os.path.join(ROOT, "res", "probe", "data", "body-edittable")
OUT_FILE = os.path.join(ROOT, "src", "DD2OutfitEditor", "wwwroot", "data", "body-sliders.json")

HEIGHT_KEY = "General_Height_Height"
# UI 值 → 内部值（v_int = a·ui + b）；只有这三条不是恒等（UI 拖到最大 → 内部 −100）。
# 注：早期量到胸部聚拢是 (−0.995, −0.5)，那个 −0.5 零漂会让「全默认」不再是 rest（多出 3 根骨），按源表 default=0 取纯取反。
UI2F = {"General_Height_Torso__Length": [-1, 0], "Core_Torso_Bust__Distance": [-1, 0], "Face_General_Face__Up__1__Down": [-1, 0]}

# UI 侧元数据（四页签 / 中文名 / 顺序 / 隐藏 / 显示范围）——不是游戏数据，是界面摆法
UI = {
    "General_Height_Height": {
        "label": "身高",
        "category": "body",
        "order": 0,
        "hidden": False,
        "min": 160.0,
        "max": 215.0,
        "neutral": 180.0
    },
    "General_Height_Height__Adjust": {
        "label": "Height Adjust",
        "category": None,
        "order": 999,
        "hidden": True,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Height_Torso__Length": {
        "label": "腰高",
        "category": "body",
        "order": 1,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Arms_Length": {
        "label": "手臂长度",
        "category": "upper",
        "order": 208,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Fat_Upper_Mass": {
        "label": "上半身脂肪量",
        "category": None,
        "order": 999,
        "hidden": True,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Arms_Thickness_Lower": {
        "label": "小臂粗细",
        "category": "upper",
        "order": 211,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Muscle_Upper": {
        "label": "上半身肌肉量",
        "category": "body",
        "order": 4,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Arms_Thickness_Upper": {
        "label": "上臂粗细",
        "category": "upper",
        "order": 210,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Pelvis_Depth": {
        "label": "腰部厚度",
        "category": "lower",
        "order": 301,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Pelvis_Width": {
        "label": "腰部宽度",
        "category": "lower",
        "order": 300,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Torso_Chest__Depth": {
        "label": "胸部厚度",
        "category": "upper",
        "order": 202,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Torso_Chest__Width": {
        "label": "肩宽",
        "category": "upper",
        "order": 200,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Torso_Waist__Width": {
        "label": "腰宽",
        "category": "upper",
        "order": 206,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Torso_Waist__Depth": {
        "label": "身体厚度",
        "category": "upper",
        "order": 207,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Neck__Length": {
        "label": "脖子长度",
        "category": "head",
        "order": 104,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Neck__Thickness": {
        "label": "脖子粗细",
        "category": "head",
        "order": 105,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Muscle_Lower": {
        "label": "下半身肌肉量",
        "category": "body",
        "order": 5,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Fat_Lower": {
        "label": "下半身幅度",
        "category": "body",
        "order": 7,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Legs_Thickness_Upper": {
        "label": "大腿粗细",
        "category": "lower",
        "order": 304,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Head__Size": {
        "label": "头部整体尺寸",
        "category": "head",
        "order": 100,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Head__Depth": {
        "label": "头部厚度",
        "category": "head",
        "order": 103,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Head__Length": {
        "label": "头部长度",
        "category": "head",
        "order": 101,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Head__Width": {
        "label": "头部宽度",
        "category": "head",
        "order": 102,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Legs_Thickness_Lower": {
        "label": "小腿粗细",
        "category": "lower",
        "order": 305,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Neck__0__Head_Traps__Size": {
        "label": "肩颈处肌肉量",
        "category": "body",
        "order": 3,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Pelvis_Buttock__Size": {
        "label": "臀部尺寸",
        "category": "lower",
        "order": 302,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Fat_Upper_Subcutaneous": {
        "label": "上半身皮下脂肪",
        "category": None,
        "order": 999,
        "hidden": True,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Arms_Shoulder__Size": {
        "label": "肩部尺寸",
        "category": "upper",
        "order": 201,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Torso_Bust__Size": {
        "label": "胸部尺寸",
        "category": "upper",
        "order": 203,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Fat_Upper__Adjust": {
        "label": "上半身脂肪调整",
        "category": None,
        "order": 999,
        "hidden": True,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Core_Torso_Bust__Distance": {
        "label": "胸部聚拢程度",
        "category": "upper",
        "order": 204,
        "hidden": False,
        "min": 0.0,
        "max": 100.0,
        "neutral": 0.0,
        "step": 0.5
    },
    "Core_Torso_Bust__Vertical": {
        "label": "胸部位置",
        "category": "upper",
        "order": 205,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "General_Fat_Upper": {
        "label": "上半身幅度",
        "category": "body",
        "order": 6,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    },
    "Arms__0__Legs_Arms_Thickness": {
        "label": "手臂粗细",
        "category": "upper",
        "order": 209,
        "hidden": False,
        "min": -100,
        "max": 100,
        "neutral": 0
    },
    "Arms__0__Legs_Legs_Thickness": {
        "label": "腿部（整体）粗细",
        "category": "lower",
        "order": 303,
        "hidden": False,
        "min": -100,
        "max": 100,
        "neutral": 0
    },
    "Face_General_Face__Up__1__Down": {
        "label": "脸部位置",
        "category": "head",
        "order": 106,
        "hidden": False,
        "min": -100.0,
        "max": 100.0,
        "neutral": 0.0
    }
}

# 源表里没有的一条：脸部位置（FaceEditTable）。肌肉程度（General_Muscle_Both，走 Ch000BodyWeightData 权重、
# 表里无骨端点、预览没通路）已删掉不生成。
EXTRA = {
    "Face_General_Face__Up__1__Down": dict(hash=3546631858, section="Core", subsection="Neck & Head",
                                           display="Face Up / Down", joints={
    "M": [
        {
            "name": "FacialJnt_Face",
            "hash": 477866786,
            "upper": {
                "t": [
                    0.0,
                    -0.004481,
                    0.0
                ],
                "r": [
                    0.0,
                    0.0,
                    0.0,
                    1.0
                ],
                "s": [
                    1.0,
                    1.0,
                    1.0
                ]
            },
            "lower": {
                "t": [
                    0.0,
                    0.007484,
                    0.0
                ],
                "r": [
                    0.0,
                    0.0,
                    0.0,
                    1.0
                ],
                "s": [
                    1.0,
                    1.0,
                    1.0
                ]
            },
            "alt": [
                "face_position"
            ],
            "note": "head_000_m 骨表里是 FacialJnt_Face；face_position 只在 head_000_m_blendtarget"
        }
    ],
    "F": [
        {
            "name": "FacialJnt_Face",
            "hash": 477866786,
            "upper": {
                "t": [
                    0.0,
                    -0.004481,
                    0.0
                ],
                "r": [
                    0.0,
                    0.0,
                    0.0,
                    1.0
                ],
                "s": [
                    1.0,
                    1.0,
                    1.0
                ]
            },
            "lower": {
                "t": [
                    0.0,
                    0.007484,
                    0.0
                ],
                "r": [
                    0.0,
                    0.0,
                    0.0,
                    1.0
                ],
                "s": [
                    1.0,
                    1.0,
                    1.0
                ]
            },
            "alt": [
                "face_position"
            ],
            "note": "head_000_m 骨表里是 FacialJnt_Face；face_position 只在 head_000_m_blendtarget"
        }
    ]
}),
}

# 「随父」头网格专属骨（head_000_f 骨表里有、body_000_f 骨表里没有、又不在体型表里的 202 个：
#  FacialJnt_* / 眼 / 唇 / 舌 / 眉 / 鼻 / 颊 …）。它们跟着头骨缩放（身高拖大头不爆牙）；
#  身体侧的表外骨（*Offset 助手 / 胸 / 挂件点）不算「随父」——世界缩放固定 1.0，所以腰高不动胸。
INHERIT_BONES = ["C_Brow_Lower", "C_Brow_Mid", "C_Brow_Upper", "C_Chin_Mid_01", "C_Chin_Mid_02", "C_Chin_Mid_03", "C_ForeHead", "C_Jaw", "C_LowerLip_Mid_Bag", "C_LowerLip_Mid_Edge", "C_LowerLip_Mid_Volume", "C_MouthBag_Mid", "C_Neck_01", "C_Neck_02", "C_Neck_03", "C_NoseBulge_Bridge", "C_Nose_Bridge", "C_Nose_Spine", "C_Nose_Tip", "C_Tongue_0", "C_Tongue_1", "C_Tongue_2", "C_Tongue_3", "C_Tongue_4", "C_Tongue_5", "C_UpperLip", "C_UpperLip_Mid_Bag", "C_UpperLip_Mid_Edge", "C_UpperLip_Mid_Volume", "FacialJnt_Face", "FacialJnt_Neck_0", "FacialJnt_Neck_1", "L_Brow_Lower_01", "L_Brow_Lower_02", "L_Brow_Lower_03", "L_Brow_Lower_04", "L_Brow_Mid_01", "L_Brow_Mid_02", "L_Brow_Mid_03", "L_Brow_Mid_04", "L_Brow_Upper_01", "L_Brow_Upper_02", "L_Brow_Upper_03", "L_Brow_Upper_04", "L_CheekBone", "L_CheekFat_01", "L_CheekFat_02", "L_CheekFat_03", "L_CheekFat_04", "L_CheekFat_05", "L_CheekFat_06", "L_CheekFat_07", "L_CheekFat_08", "L_CheekFat_09", "L_Chin_01", "L_Chin_02", "L_Chin_03", "L_Ear", "L_Ear_Helix", "L_Eye", "L_EyeFat_Lower_01", "L_EyeFat_Lower_02", "L_EyeFat_Lower_03", "L_EyeFat_Upper_01", "L_EyeFat_Upper_02", "L_EyeFat_Upper_03", "L_EyeFold_01", "L_EyeFold_02", "L_EyeFold_03", "L_EyeInner_Corner", "L_EyeOuter_Corner", "L_JawClench", "L_JawOpen_Depress", "L_LowerLid_01", "L_LowerLid_02", "L_LowerLid_03", "L_LowerLid_04", "L_LowerLip_01_Bag", "L_LowerLip_01_Edge", "L_LowerLip_01_Volume", "L_LowerLip_02_Bag", "L_LowerLip_02_Edge", "L_LowerLip_02_Volume", "L_LowerLip_03_Bag", "L_LowerLip_03_Edge", "L_LowerLip_03_Volume", "L_Neck_01", "L_Neck_02", "L_Neck_03", "L_NosalabialFold_01", "L_NosalabialFold_02", "L_NosalabialFold_03", "L_NoseBulge_Bridge", "L_Nose_Bridge", "L_Nose_Corner", "L_Nose_Side", "L_Nostril", "L_NostrilThickness", "L_Nostril_Corner", "L_Stretch_01", "L_Stretch_02", "L_Stretch_03", "L_UpperLid_01", "L_UpperLid_02", "L_UpperLid_03", "L_UpperLid_04", "L_UpperLid_05", "L_UpperLip", "L_UpperLip_01_Bag", "L_UpperLip_01_Edge", "L_UpperLip_01_Volume", "L_UpperLip_02_Bag", "L_UpperLip_02_Edge", "L_UpperLip_02_Volume", "L_UpperLip_03_Bag", "L_UpperLip_03_Edge", "L_UpperLip_03_Volume", "R_Brow_Lower_01", "R_Brow_Lower_02", "R_Brow_Lower_03", "R_Brow_Lower_04", "R_Brow_Mid_01", "R_Brow_Mid_02", "R_Brow_Mid_03", "R_Brow_Mid_04", "R_Brow_Upper_01", "R_Brow_Upper_02", "R_Brow_Upper_03", "R_Brow_Upper_04", "R_CheekBone", "R_CheekFat_01", "R_CheekFat_02", "R_CheekFat_03", "R_CheekFat_04", "R_CheekFat_05", "R_CheekFat_06", "R_CheekFat_07", "R_CheekFat_08", "R_CheekFat_09", "R_Chin_01", "R_Chin_02", "R_Chin_03", "R_Ear", "R_Ear_Helix", "R_Eye", "R_EyeFat_Lower_01", "R_EyeFat_Lower_02", "R_EyeFat_Lower_03", "R_EyeFat_Upper_01", "R_EyeFat_Upper_02", "R_EyeFat_Upper_03", "R_EyeFold_01", "R_EyeFold_02", "R_EyeFold_03", "R_EyeInner_Corner", "R_EyeOuter_Corner", "R_JawClench", "R_JawOpen_Depress", "R_LowerLid_01", "R_LowerLid_02", "R_LowerLid_03", "R_LowerLid_04", "R_LowerLip_01_Bag", "R_LowerLip_01_Edge", "R_LowerLip_01_Volume", "R_LowerLip_02_Bag", "R_LowerLip_02_Edge", "R_LowerLip_02_Volume", "R_LowerLip_03_Bag", "R_LowerLip_03_Edge", "R_LowerLip_03_Volume", "R_Neck_01", "R_Neck_02", "R_Neck_03", "R_NosalabialFold_01", "R_NosalabialFold_02", "R_NosalabialFold_03", "R_NoseBulge_Bridge", "R_Nose_Bridge", "R_Nose_Corner", "R_Nose_Side", "R_Nostril", "R_NostrilThickness", "R_Nostril_Corner", "R_Stretch_01", "R_Stretch_02", "R_Stretch_03", "R_UpperLid_01", "R_UpperLid_02", "R_UpperLid_03", "R_UpperLid_04", "R_UpperLid_05", "R_UpperLip", "R_UpperLip_01_Bag", "R_UpperLip_01_Edge", "R_UpperLip_01_Volume", "R_UpperLip_02_Bag", "R_UpperLip_02_Edge", "R_UpperLip_02_Volume", "R_UpperLip_03_Bag", "R_UpperLip_03_Edge", "R_UpperLip_03_Volume"]

# 关节名表：源表只给 murmur3(名字, seed=0xFFFFFFFF, UTF-16LE) 哈希，名字从这里反查
JOINT_NAMES = ["C_Hip_Edit_Fat_A", "C_Prop_BackA", "C_Spine_0_Edit_BackFill", "C_Spine_0_Edit_BellyRounding", "C_Spine_1_Edit_BackFill", "C_Spine_1_Edit_BellyRounding", "C_Spine_2_Edit_ChestPositon_A", "C_Spine_2_Edit_Fat_A", "C_Spine_2_Edit_Muscle_A", "C_Spine_2_Edit_Subcutaneous", "C_Spine_2_Edit_Traps_A", "C_Spine_2_Edit_Traps_B", "FacialJnt_Face", "Head_0", "Hip", "L_Arm_Clavicle", "L_Arm_Edit_Biceps_A", "L_Arm_Edit_Shoulder_Muscle_A", "L_Arm_Edit_Triceps_A", "L_Arm_Hand", "L_Arm_Lower", "L_Arm_Lower_Twist_0", "L_Arm_Lower_Twist_1", "L_Arm_Lower_Twist_2", "L_Arm_Upper", "L_Arm_Upper_Twist_0", "L_Arm_Upper_Twist_1", "L_Delt_Front_A", "L_Delt_Rear_A", "L_Delt_Side_A", "L_Hand_IndexF_1", "L_Hand_IndexF_2", "L_Hand_IndexF_3", "L_Hand_MiddleF_1", "L_Hand_MiddleF_2", "L_Hand_MiddleF_3", "L_Hand_Palm", "L_Hand_PinkyF_1", "L_Hand_PinkyF_2", "L_Hand_PinkyF_3", "L_Hand_RingF_1", "L_Hand_RingF_2", "L_Hand_RingF_3", "L_Hand_ThumbF_1", "L_Hand_ThumbF_2", "L_Hand_ThumbF_3", "L_Hip_Front_AOffset", "L_Hip_Rear_A", "L_Hip_Rear_AOffset", "L_Hip_Side_A", "L_Lat_A", "L_Lat_AOffset", "L_Leg_Ankle", "L_Leg_Edit_Fat_A", "L_Leg_Edit_Thigh_A", "L_Leg_Foot", "L_Leg_Lower", "L_Leg_Lower_Twist_0", "L_Leg_Lower_Twist_1", "L_Leg_Toes", "L_Leg_Upper", "L_Leg_Upper_Twist_0", "L_Leg_Upper_Twist_1", "L_Pec_A", "L_Pec_B", "L_Pec_BOffset", "L_Serratus_A", "L_Serratus_AOffset", "L_Trap_AOffset", "Neck_0", "Neck_1", "R_Arm_Clavicle", "R_Arm_Edit_Biceps_A", "R_Arm_Edit_Shoulder_Muscle_A", "R_Arm_Edit_Triceps_A", "R_Arm_Hand", "R_Arm_Lower", "R_Arm_Lower_Twist_0", "R_Arm_Lower_Twist_1", "R_Arm_Lower_Twist_2", "R_Arm_Upper", "R_Arm_Upper_Twist_0", "R_Arm_Upper_Twist_1", "R_Delt_Front_A", "R_Delt_Front_AOffset", "R_Delt_Rear_A", "R_Delt_Side_A", "R_Hand_IndexF_1", "R_Hand_IndexF_2", "R_Hand_IndexF_3", "R_Hand_MiddleF_1", "R_Hand_MiddleF_2", "R_Hand_MiddleF_3", "R_Hand_Palm", "R_Hand_PinkyF_1", "R_Hand_PinkyF_2", "R_Hand_PinkyF_3", "R_Hand_RingF_1", "R_Hand_RingF_2", "R_Hand_RingF_3", "R_Hand_ThumbF_1", "R_Hand_ThumbF_2", "R_Hand_ThumbF_3", "R_Hip_Front_A", "R_Hip_Rear_AOffset", "R_Hip_Side_A", "R_Lat_A", "R_Lat_AOffset", "R_Leg_Ankle", "R_Leg_Edit_Fat_A", "R_Leg_Edit_Thigh_A", "R_Leg_Foot", "R_Leg_Lower", "R_Leg_Lower_Twist_0", "R_Leg_Lower_Twist_1", "R_Leg_Toes", "R_Leg_Upper", "R_Leg_Upper_Twist_0", "R_Leg_Upper_Twist_1", "R_Pec_A", "R_Pec_B", "R_Pec_BOffset", "R_Serratus_A", "R_Serratus_AOffset", "R_Trap_AOffset", "Spine_0", "Spine_1", "Spine_2"]

# BodyScaleKey 枚举（Enums_Internal.hpp）名字 → 值
SCALE_KEY_NAMES = {"General": 1115268717, "UpperBody": 4020480302, "LowerBody": 2245788235, "Head_0": 3430261757, "Neck_0": 3276980779, "Spine_2": 1951860438, "Spine_1": 1091167843, "Spine_0": 3992101857, "Hip": 1549972489, "L_Arm_Clavicle": 3422791998, "L_Arm_Upper": 2946273487, "L_Arm_Lower": 3143809854, "L_Arm_Hand": 1808059485, "R_Arm_Clavicle": 3974011611, "R_Arm_Upper": 2881739913, "R_Arm_Lower": 1739409282, "R_Arm_Hand": 626968387, "L_Leg_Upper": 369194603, "L_Leg_Lower": 508059067, "L_Leg_Ankle": 403905640, "R_Leg_Upper": 2515714632, "R_Leg_Lower": 728321845, "R_Leg_Ankle": 617024172, "Leg_Fat": 518513087, "Thigh_Fat": 3718465829, "Knee_Fat": 2170883620, "Calf_Fat": 3381022175, "Shoulder_Fat": 1801196998, "UpperArm_Fat": 1040346479, "Forearm_Fat": 3960407916, "Chest_Fat": 3536738305, "L_Arm_Upper_Twist_0": 397342962, "L_Arm_Lower_Twist_0": 678858174, "R_Arm_Upper_Twist_0": 1708885954, "R_Arm_Lower_Twist_0": 3906783067, "L_Leg_Upper_Twist_0": 936034459, "L_Leg_Lower_Twist_0": 1627815839, "R_Leg_Upper_Twist_0": 250570190, "R_Leg_Lower_Twist_0": 4015156656}


def murmur3_32(data, seed=0xFFFFFFFF):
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
    return h1 & 0xFFFFFFFF


def load(name):
    with open(os.path.join(IN_DIR, name), encoding="utf-8") as fh:
        return json.load(fh)


def rnd3(v):
    out = [round(float(x), 6) for x in v]
    return [0.0 if x == 0 else x for x in out]


def conv_joints(edit, name_of):
    joints = []
    for j in edit["joints"]:
        nm = name_of.get(j["h"])
        if nm is None:
            raise SystemExit("unknown joint hash %s in %s" % (j["h"], edit["key"]))
        joints.append({
            "name": nm, "hash": j["h"],
            "upper": {"t": rnd3(j["ut"]), "s": rnd3(j["us"]), "r": rnd3(j["ur"])},
            "lower": {"t": rnd3(j["lt"]), "s": rnd3(j["ls"]), "r": rnd3(j["lr"])},
        })
    return joints


def _ratio(source_range, v):
    lo, de, hi = source_range
    if v < de:
        return (v - de) / (de - lo) if de > lo else 0.0
    if v > de:
        return (v - de) / (hi - de) if hi > de else 0.0
    return 0.0


def _trace_rows():
    """docs/data-registry.sqlite 的 body_trace_measured：{(slider_key, gender): [(joint, ds_x, ds_y, ds_z)...]}"""
    db = os.path.join(ROOT, "docs", "data-registry.sqlite")
    if not os.path.exists(db):
        return defaultdict(list)
    con = sqlite3.connect(db)
    rows = defaultdict(list)
    for gender, key, joint, sx, sy, sz in con.execute(
            "select gender, slider_key, joint_name, ds_x, ds_y, ds_z from body_trace_measured"):
        rows[(key, gender)].append((joint, sx, sy, sz))
    con.close()
    return rows


def apply_gain_and_range(sliders):
    """每条滑块补 gain{F,M}（UI ±100 实际走完量程的几成 = 实测Δs/表Δs，按骨/轴中位数）与
    range{F,M}（工具滑块范围 = 内部量程(source_range) 按 gain/ui2f 折回 UI，向外取整）。
    数据来自用户手拖每条滑块最大最小那次的录制（body_trace_measured）。"""
    rows = _trace_rows()
    for s in sliders:
        key = s["key"]
        sr = s.get("source_range")
        a, b = UI2F.get(key, [1, 0])
        gain = {}
        for g in ("F", "M"):
            if key == HEIGHT_KEY or sr is None:
                gain[g] = 1.0       # 身高：UI=内部 已由 FusionValue 探针坐实（录制里身高骨测量不均匀）；脸部位置无录制
                continue
            rs = rows.get((key, g)) or []
            jm = {j["name"]: j for j in (s.get("joints") or {}).get(g, [])
                  if j.get("upper") and j.get("lower")}
            if not rs or not jm:
                gain[g] = 1.0
                continue
            umin = s["min"] if s.get("min") is not None else -100.0
            umax = s["max"] if s.get("max") is not None else 100.0
            rmin = _ratio(sr, a * umin + b)
            rmax = _ratio(sr, a * umax + b)
            vals = []
            for jn, sx, sy, sz in rs:
                j = jm.get(jn)
                if j is None:
                    continue
                emin = j["lower"] if rmin < 0 else j["upper"]
                emax = j["upper"] if rmax >= 0 else j["lower"]
                for idx, ds in enumerate((sx, sy, sz)):
                    pred = emax["s"][idx] - emin["s"][idx]
                    if abs(pred) > 0.03 and abs(ds) > 0.001:
                        vals.append(ds / pred)
            med = statistics.median(vals) if vals else 1.0
            gain[g] = round(med if med > 0 else 1.0, 3)
        s["gain"] = gain
        rng = {}
        for g in ("F", "M"):
            k = gain[g] or 1.0
            lo, hi = (-100.0, 100.0) if sr is None else (float(sr[0]), float(sr[2]))
            u1 = (lo / k - b) / a
            u2 = (hi / k - b) / a
            ulo, uhi = min(u1, u2), max(u1, u2)
            rng[g] = [int(math.floor(ulo + 1e-9)), int(math.ceil(uhi - 1e-9))]
        s["range"] = rng


def build():
    name_of = {murmur3_32(n.encode("utf-16-le")): n for n in JOINT_NAMES}
    f_edits = {e["key"]: e for e in load("BodyEditTable_F.json")["edits"]}
    m_edits = {e["key"]: e for e in load("BodyEditTable_M.json")["edits"]}
    key_by_hash = {e["keyHash"]: e["key"] for e in list(f_edits.values()) + list(m_edits.values())}
    formula = load("BodyScaleFormula.json")
    influence = {g: load("Influence_%s.json" % g.lower()) for g in ("F", "M")}

    sliders = []
    for key, ui in UI.items():
        ef, em = f_edits.get(key), m_edits.get(key)
        src = ef or em
        if src is not None:
            drives = [key_by_hash.get(h, str(h)) for h in src["children"]]
            item = {
                "key": key, "hash": src["keyHash"],
                "section": src["main"], "subsection": src["sub"],
                "display": src["display"],
                "source_range": [float(x) for x in src["range"]],
                "joints": {"F": conv_joints(ef, name_of) if ef else [], "M": conv_joints(em, name_of) if em else []},
                "drives": drives,
            }
        elif key in EXTRA:
            ex = EXTRA[key]
            item = {
                "key": key, "hash": ex["hash"],
                "section": ex["section"], "subsection": ex["subsection"], "display": ex["display"],
                "source_range": None,
                "joints": ex.get("joints") or {"F": [], "M": []},
                "drives": ex.get("drives", []),
            }
        else:
            raise SystemExit("no source for slider " + key)
        item.update({
            "label": ui["label"], "hidden": ui["hidden"], "category": ui["category"], "order": ui["order"],
            "min": ui["min"], "max": ui["max"], "neutral": ui["neutral"], "step": ui.get("step", 1),
        })
        sliders.append(item)

    apply_gain_and_range(sliders)

    return {
        "version": 2,
        "generated_at": datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S"),
        "source": "pak: natives/STM/AppSystem/CharaEdit/ch000/EditTable/BodyEditTable_{Female,Male}.user.3"
                  " + BodyScaleFormula + EditInfluenceMap（见 res/probe/data/body-edittable/）；gain/range 由 body_trace_measured 算",
        "orientation": "raw source（upper=源表 _Upper / lower=源表 _Lower，未做翻转）；方向换算看 ui2f",
        "ui2f": UI2F,
        "inheritBones": INHERIT_BONES,
        "sliders": sliders,
        "scaleGroups": [[name_of[h] for h in fm["joints"] if h in name_of] for fm in formula if len(fm["joints"]) > 1],
        "scale_formula": [{"key": SCALE_KEY_NAMES.get(str(fm["key"]), str(fm["key"])),
                           "key_hash": fm["key"], "joints": [name_of.get(h, str(h)) for h in fm["joints"]]} for fm in formula],
        "influence": {g: [{"edit": key_by_hash.get(m["edit"], str(m["edit"])),
                           "others": [{"edit": key_by_hash.get(i["edit"], str(i["edit"])), "min": i["min"], "max": i["max"]}
                                      for i in m["influences"]]} for m in influence[g]] for g in ("F", "M")},
    }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true", help="只校验生成结果与现有文件一致（忽略 generated_at）")
    args = ap.parse_args()
    doc = build()
    text = json.dumps(doc, ensure_ascii=False, indent=1)
    if args.check:
        try:
            old = json.load(open(OUT_FILE, encoding="utf-8"))
        except OSError as e:
            raise SystemExit("cannot read %s: %s" % (OUT_FILE, e))
        a = dict(doc); b = dict(old)
        a.pop("generated_at", None); b.pop("generated_at", None)
        if a != b:
            raise SystemExit("body-sliders.json differs from generated output (run without --check)")
        print("ok: body-sliders.json matches generator")
        return
    with open(OUT_FILE, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)
    print("wrote %s (%d sliders, %d bytes)" % (OUT_FILE, len(doc["sliders"]), len(text)))


if __name__ == "__main__":
    main()
