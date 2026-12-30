# 探针操作手册（REFramework 探针 · DD2）

> 本手册只讲**操作**：装什么、按什么键、抓什么、产物落在哪、怎么入库、怎么生成编辑器数据。
> **数据是数据**：数值 / 结论 / 映射一律在 `docs/data-registry.sqlite`（`docs/data-registry.md` 是它的生成物，
> 别手改），不写进本手册，也不在手册里维护结论表。找「某条数字/结论的出处」去库里查（`observations` 表）。

探针按**用途**分三个目录，别再往 `autorun/` 里堆文件：

```
res/probe/
├─ autorun/     装进游戏 reframework/autorun/ 后自动加载的**现役**探针（只有 2 个）
│  ├─ dd2_probe.lua          捏人侧全量抓取（体型 / 脸部 / 姿势 / 骨架 / 对象），F 键手动
│  └─ dd2_outfit_probe.lua   装备样式表（编辑器唯一数据源）+ NPC 名字/in-scene 清单，自动跑一次
│       产出唯一一份 reframework/data/dd2_outfit_probe.json（样式表 + 顶层 npc 段 + complete 标记）

**一个脚本一份数据（带 complete 标记）**：`dd2_outfit_probe.lua` 只写 `dd2_outfit_probe.json` ——
整轮跑完（样式表 + `npc` 段都填好）才落盘 `complete = true`；失败/超时也写同一份，`complete = false` + `stage`/`missing`
（`missing_enum` / `no_edit_manager` / `timeout`）。编辑器只看这份文件的 `complete` 判数据完整不完整：
`complete != true`（或读不出来）＝ 当没数据，清掉并保证脚本在，进游戏重抓；完整才删脚本冻结、才加载。
不再有第二份 `dd2_npc_probe.json` 或 `dd2_outfit_probe_state.json`（老版本遗留的会被 `ClearProbeData` 清掉）。

**NPC 名字的坑**：名字来自 `app.NPCManager.get_CharacterDataDict()` → `entry:get_Normal()` → `record:get_Name()`。
`entry:get_Normal()` 是集合（不是能用 `get_elements()` 一把取的数组）：照 Transmogify 用 `GetEnumerator()` → `MoveNext` → `get_Current`，
拿不到再退 `get_elements()` / `get_Count` + `get_Item(System.Int32)`；只用 `get_elements()` 会被 pcall 吞错、`records` 全变 `null`（b1f1be5 踩过）。
探针在捏人界面里跑时 `get_Normal()` 可能是空的 → `npc.names[].records` 全为 `null`（编辑器只能退回枚举名 `ch3xxxx`）。
探针现在会记 `npc.named`；**本次一个名字都没抓到**（`named==0`）时读旧的 `dd2_outfit_probe.json` 保留上一份 `npc` 段（`npc.kept_old=true`），不再一跑空就把好名字覆盖掉；
编辑器侧 `ProbeNames` 读主 dump 的 `npc.names`，空就写日志说明（名字抓空要重抓只能重建 DB）。
NPC 表和样式表走**同一条载入逻辑**：`LoadGame` 成功时在 `Phase=Ready` 之前同步 `NpcTable.Load(Files)`（不再有「面板首帧按需读一次」的路径）——界面解锁时两张表都是这一轮的数据。
已经空跑覆盖过（`records` 全 null）就只能重抓：程序里「重建 DB」→ 进游戏（进到世界里再开捏人/角色编辑界面）→ 回程序「Recheck」。
**NPC 体型数据也在 `EditDataTable_Npc.user.3` 里，不用探针**：每个外观（`app.charaedit.ch000.AppearanceData`）有
`_BodyEdit` 字段 = 稀疏数组（`u32 count` + 每项 8 字节 `{u32 _EditKeyHash; s16 _Value; pad}`，`app.CharacterEditDefine.EditValueData`）——
只存非默认的滑块；键 = `BodyEditTable_*.user.3` 的 `_EditKeyHash`（= `body-sliders.json` 的 `hash`），值是游戏内部值
（身高 140~215、其余 ±100；UI 值换算见 `body-sliders.json` 的 `ui2f`/`clamp`）。数组元素不是 RSZ 实例（`Index=-2`），
增删条目只改 count 并平移后面字节即可（不碰实例信息表 CRC）；一个 NPC id 行可含多套外观（如 819194497 的
appearance 0 = 科洛维丝 / 1 = 匹斯提亚），改哪套看 `(id, appearance 下标)`。详见 `docs/architecture.md` §NPC 表约束那条。
├─ manual/      交互式实测工具，会改游戏内存；**要跑才单独装进 autorun/**（5 个）
│  ├─ dd2_ui_slider_map.lua  手拖滑块按 F8 记帧：读 FusionValue 的 _Value/_Ratio（UI 刻度 ↔ 内部值/比例）
│  ├─ dd2_body_measure.lua   逐滑块三点采样 + 中位数压噪（推荐）
│  ├─ dd2_body_trace.lua     不设值，只录手拖滑块时骨怎么动（setEditValue 推不动的滑块用它）
│  ├─ dd2_body_calib.lua     旧型号：逐项置值读 127 关节，噪声大
│  └─ dd2_pose_calib.lua     姿势 Pretender 标定（F7 开始 / F10 中止）
└─ archive/     历史探针（一问一个，已被 autorun/dd2_probe.lua 取代），只作追根溯源
```

**规矩**：新增要抓的字段 → 加进 `dd2_probe.lua` 对应分类的 `grab_xxx()`，**不要新开文件**。
一个分类一个产物，一次按键抓全。

---

## dd2_probe.lua（主力）

### 装法

把 `dd2_probe.lua` 拷到 `<游戏>/reframework/autorun/`，游戏内 `Insert → Reset Scripts`。
**autorun 里不要同时放 manual/ 的工具**（会抢同一个按键）。

### 按键（站在捏人「详细编辑」界面）

| 键 | 抓什么 | 产物 |
|---|---|---|
| **F9** | **全量**：下面五类一次跑完 | 五份 json 全落盘 |
| F7 | 体型 | `dd2_body.json` |
| F8 | 脸部 | `dd2_face.json` |
| F10 | 姿势 | `dd2_pose.json` |
| F11 | 骨架 / 网格 | `dd2_skeleton.json` |
| F12 | 捏人对象定位 | `dd2_creator.json` |
| F6 | 开关「游戏下发值」hook（默认关） | 开着时 F9 的 body 里多带一段 `game_applied` |

产物都落在 `reframework/data/`（REF 的工作目录）。
每次落盘同时写 `dd2_probe_state.json`（`{ok, file, tag, at}`），外部脚本靠它判完成。

### 每个分类抓到的字段

**body**（`dd2_body.json`）——一次拿全「滑块 ↔ 关节 ↔ 数值 ↔ 范围」

| 键 | 是什么 | 用来干什么 |
|---|---|---|
| `body_edit_ids` | `app.CharacterEditDefine.BodyEditID` 的 字段名 ↔ hash | 把表里的数字换成 `General_Height_Height__Adjust` |
| `body_scale_keys` | `BodyScaleKey` 字段名 ↔ hash | 公式表的 key 空间（和上一条**不是**同一套） |
| `consts` | `EditValMin/Def/Max` 等静态常量 | 滑块取值范围 |
| `joint_db` | `_BodyEditJointDB`：gender → edit → joint → `{_JointNameHash,_Upper/Lower × T/R/S}` | 与 pak 源表 `EditTable/BodyEditTable_*.user.3` 逐值一致；`body-sliders.json` v2 现在直接由源表生成（不再走这份 dump） |
| **`influence`** | `_BodyEditInfluenceMapDict`：gender → edit → joint → `(vec2, vec2)` | **每个滑块管哪些骨、权重多少（权威）** |
| `groups` | `_BodyEditGroupDB` | 官方 UI 分组 / 父子关系 |
| `clamps` | `_BodyEditValueClampDict` | 每个关节的数值上下限 |
| `formula` | `BodyScaleFormula`：key → joint 白名单 | 粗粒度缩放公式（每条 1~7 根） |
| `weight` | `Ch000BodyWeightData` | 肌肉程度权重 |
| `edit_values` | 当前 `_EditValues` | 界面此刻每个滑块的值 |
| `bones` | 骨树 `name ↔ TransformID` | 把 `joint_key` 换成骨名 |
| `scale_collect` | `BodyScaleFormula.collect(GameObject)` | 引擎自己算出来的 BodyScaleKey → vec3 |
| `typedefs` | 12 个类的字段 + 方法签名 | 查「这东西到底怎么算」的接口层 |
| `game_applied` | F6 hook 期间游戏下发的每关节 TRS | 和表数据对拍，判「我们算的和游戏算的一样吗」 |

**`influence` 不是「滑块 → 骨」，是「滑块 → 滑块」**：三层键实测全是 edit 名
（第 2 层 52/52、第 3 层 80/80 命中，**零个**命中 joint 名），值是一对 vec2。
腰高那条只挂 1 条：`身高` → `Item1=(0,1)` / `Item2=(1,1)`，表示两条滑块之间的相互关系/钳制。

**「这条滑块动哪些骨」看 `joint_db`**（`_BodyEditJointDB`：edit → joint → Upper/Lower 端点）。
它是游戏表本体，但把所有 edit 的效果堆在同一格里 —— 直接当「单滑块端点」用会串味
（腰高 54 根里就有 `Head_0` 0.930、`Neck_*` 0.92、`Arm_*` 1.043）。
游戏真正下发的范围还要再过 `formula`（`BodyScaleKey → joint 白名单`，每条 1~7 根）
和 `setupApplyEditScales`；这三层各是什么、已经排除过什么，去库里 `observations` 表查（每条带可复算 SQL）。

**face**（`dd2_face.json`）：`face_joint_db` / `face_sections` / `face_clamp` / `face_influence` /
`face_formula` / `face_edit_ids` / `apply_edit_values` / `face_context` / `face_scale` /
`face_position_hash` / `face_position_joint` / `head_joint` / `blend_target_name` / `head_mesh_*`

**pose**（`dd2_pose.json`）：`consts` / `names` / `pose[]`（每关节 local+world T/R/S）/
`body_fusion` / `face_fusion`（真实值域，`calcEditValueClamp` 调过的）/ `pretender_*`

**skeleton**（`dd2_skeleton.json`）：`api`（`via.Joint` / `via.render.Skeleton` /
`via.render.Mesh` / `via.mat4` / `via.Transform` 的字段+方法）/ `builder`（`IsEditModel` /
`BuildNo`，判「读的是不是捏人预览」）/ `chain[]`（每关节 local+world，判缩放继不继承）/
`meshes[]`（网格包围盒，判身高到底变没变）

**creator**（`dd2_creator.json`）：`candidates[]`（预览模型 vs 玩家角色各自的 `_EditValues`，
用于「捏人里显示 215、探针读到 160」这类问题的分诊）/ `chain_entries` / `typedefs`

---

## 实测工具（manual/）

**只抓表不够时**才用：`influence` 给的是设计值，要确认「引擎实际跑出来是多少」就得让游戏自己算。
这些会写游戏内存，**跑完必须 Reset Scripts** 让脚本自己恢复（只改内存，不写存档、不改 pak）。

| 工具 | 键 | 干什么 | 产物 |
|---|---|---|---|
| `dd2_body_measure.lua` | F9 开始 / F10 中止 | 每滑块 neutral / +max / −max 三点，每档等 24 帧连拍 10 帧取中位数 | `dd2_body_measure_g<hash>.json` |
| `dd2_ui_slider_map.lua` | F8 记一帧 / F9 结束 | 不改内存，只读：手拖滑块到指定 UI 刻度，每到一个位置按 F8，把 `getBodyEditValue()` / `getFaceEditValue()` 全部 `FusionValue` 的 `_Value` / `_Ratio` 连同相对上一帧变了哪些滑块一起落盘 | `dd2_ui_slider_map.json` |
| `dd2_body_trace.lua` | F9 开始录 25 秒 | 不设值，只录手拖过程的骨变化 | `dd2_body_trace.json` |
| `dd2_body_calib.lua` | F9 开始 / F10 中止 | 老型号：逐项置值读 127 关节 | `dd2_body_calib.json` |
| `dd2_pose_calib.lua` | F7 开始 / F10 中止 | Pretender 四条 apply 路径 gate + ±0.5/±1 四点 sweep | `dd2_pose_calib_<tag>_<时间>.json` |

采样口径（照做，别自己发明）：

- 每档「换值 → 等 24 帧 → 连拍 10 帧 → 逐通道取中位数」，待机呼吸是零均值噪声，中位数能压掉；
- 真正的噪声底是**跨档漂移**：M 侧 p95 ≈ 0.4 mm / 1.8°，F 侧 ≈ 1.8 mm / 2.1°，低于它不算变化；
- 算缩放比时跳过 rest scale < 0.2 的退化骨，否则会除出几百 % 的假信号；
- 「空转」判据：`Δp < 8 mm 且 Δs < 1%`；
- 拖拽法换算：`中立→+100 = 端点差 × 100 / 实际拖过的跨度`，缩放按 `ratio^(100/跨度)` 拆（比例不能线性半分），跨度用真正拖过的单位数。

**姿势标定额外两条**（前两轮数据就是踩在这两条上废掉的）：

- **必须先冻结 idle**：预览一直在播 idle，相邻帧残差 8–31°，和姿势信号（13–39°）同量级。
  init 时用 `via.motion.Motion:getLayer(i):set_Speed(0)` 把 clip 停住，结束/中止恢复；
  `discovery.motion_frozen` 记录是否真冻上，屏幕完成行会显示 `frozen=true/false`。
- **性别标签不能用关节数**（同一批 127 个名字男女都能解析，实测 126 根），也不能用
  `_PrevGender`（`Nullable<app.Gender>`，`_Value` 是哈希）；用 `_BodyEditContext._EditValues`
  的键数：**女 32 / 男 29**，取不到才退回 `g<hash>` / `run`。

体型标定的失败提示（屏幕字）：`写入失败 WRITE FAILED` = `setEditValue` 没写进上下文；
`无效果 NO EFFECT` = Height 写进去了但 `Hip` 的 scale 没变；`测试失败 INIT FAILED` = 没找到预览模型 /
`BodyEditContext`；`测试中止 CALIBRATION ABORTED` = 手动按了 F10。

**姿势不走 `_BodyEditJointDB`**：它走 `BodyEditor._PretenderData`，类型是
`app.CharacterEditDefine.Pretender`，只有 4 个 float：`_Age / _SexLowerBody / _SexUpperBody / _SpineBend`，
中性值 0，`_PretenderContext` 字段同名。姿势字段是**非线性目标姿势**（±0.5 不对称，
例如 `_Age` 同一根骨 +5.5° vs −6.8°），生成滑块数据时按 `(0, ±0.5, ±1)` 分段线性插值，不要用单一线性系数。

---

## 库是唯一真相，json 全是生成物

REF 的 Lua 只有 `json` 全局，**没有 sqlite 绑定**，所以工具只能读 json。
但方向是**单向生成**，不是「json 是原始数据」：

```
docs/data-registry.sqlite                     ← 唯一真相（结论 / 映射 / 名字表）
   ├─ registry.py export-probe-data   ──▶  res/probe/data/body-sliders.json   （manual/ 4 个工具的输入）
   └─ （编辑器读的那份）              ──▶  src/DD2OutfitEditor/wwwroot/data/*-sliders.json

reframework/data/dd2_*.json                   ← 探针产物（一手证据，跑一次就有；留在游戏目录，不进仓库）
   └─ registry.py import <文件>       ──▶  写回库：body_edit_joints / body_edit_influence /
                                           body_edit_ids / joint_names / observations / datasets …
```

入库与维护（只有这些命令，别手写 SQL）：

```bash
python tools/registry.py import "<游戏>/reframework/data/dd2_probe.json"   # 产物入库（全量替换对应表）
python tools/registry.py export-probe-data          # 库 → res/probe/data/body-sliders.json（manual 工具的输入）
python tools/registry.py verify                     # 库自检：空表 / datasets 指向不存在的文件 / 结论没出处
python tools/registry.py sync-docs                  # 重新生成 docs/data-registry.md（生成物，别手改）
python tools/registry.py prune                      # 清 datasets 里指向已删文件的行
```

新增一种数据：库里建表（或加 `observations` 一条，带 `source_file` + 可复算 `sql`）→
`tools/registry.py` 的 `TABLES` 补一句说明 → `sync-docs`。

三条规矩：

- `res/probe/data/body-sliders.json` **是生成物，别手改**（姿势滑块的 `pose-sliders.json` 已随姿势模块删除）；
  `wwwroot/data/body-sliders.json`（v2）由 `tools/build-body-sliders-from-edittable.py` 从 `res/probe/data/body-edittable/` 的源表导出生成（`--check` 验一致）。
  要改数据就改库，再导出。
- **跑完探针立刻 `import`**，别手写 SQL。import 是全量替换对应表；解析出 0 行会中止、不动现有数据。
- 两代产物的键名都认（归档探针写 `key`/`value`，新探针写 `k`/`v`）；
  `_BodyEditJointDB` 的方向是 **gender → 关节 → edit**（历史上把这两层写反过一次，
  「腰高影响头部」那轮就是踩在这里）。

## 生成编辑器数据

抓到的 json → `wwwroot/data/*-sliders.json`：

```bash
python tools/build-body-sliders-from-table.py      # 表 → body-sliders.next.json（对账用，不覆盖现役）
python tools/build-body-sliders-from-measure.py M  # 实测 → 现役（M / F 各跑一次）
python tools/build-waist-from-trace.py --span 199 --from 1 --to 1199   # 腰高拖拽实录
python tools/audit-sliders.py                      # 静态审计 → 临时生成 slider-audit.md + .json（不进仓库）
```

`dd2_body_calib.json` → 每根关节相对 neutral 的 delta：`upper.t = plus.p - neutral.p`、
`upper.r = conj(neutral.r) * plus.r`、`upper.s = plus.s`（neutral 通常为 1），lower 同理；
写进 `body-sliders.json` 的 `joints.M/F`，再复制到 `wwwroot/data/`。

## 装进游戏之前先编译一遍

```bash
python tools/lint-lua-globals.py res/probe/autorun/*.lua res/probe/manual/*.lua
# 语法编译（lupa）：check_lua.py 是开发机本地脚本（不在本仓库），<check_lua.py> 换成你本地路径
python <check_lua.py> res/probe/autorun/*.lua res/probe/manual/*.lua
```

`check_lua.py` 用 lupa 编译（查语法错），`lint-lua-globals.py` 查「调了但从没定义」的全局函数。
两个都过再拷进游戏 —— REF 遇到语法错会整份不加载，只在游戏内报一句，代价是一次重启。

LuaJIT 5.1 的两个坑：没有 `//` 整除（写 `math.floor`）；`...` 不是 upvalue
（嵌套闭包里要用得先收进表：`local t = {n = select("#", ...), ...}`）。
