# 数据登记库（data-registry.sqlite）

> **本文件是生成物**：`python tools/registry.py sync-docs` 重写它，别手改。
> 库文件 `docs/data-registry.sqlite` 是唯一真相（git 跟踪）。

原则：**只登记抓到的东西**。文件元数据、导入的原始数值、脚本自身的注释，以及用 SQL 现算出来的统计。
没有任何「这个好 / 这个废 / 应该是什么」的判断列。

**产物是中间态**：探针跑出来的 json 属于一手证据，放在游戏 `reframework/data/`；
结论和映射收进本库（`observations` / 各数据表），`res/probe/data/` 只留工具的输入
（`body-sliders.json` 提供关节名清单），不留产物副本。

## 表清单

| 表 | 行数 | 内容 |
|---|---|---|
| body_edit_ids | 32 | 滑块 hash ↔ 名字（app.CharacterEditDefine.BodyEditID 枚举） |
| body_edit_influence | 80 | 滑块 × 滑块的影响关系：gender→edit→edit→一对 vec2（**不是**「滑块→骨」） |
| body_edit_joints | 764 | 体型表逐行：性别、关节、edit、Upper/Lower 的 S/T/R 原值（方向：gender→joint→edit） |
| body_scan | 35 | F5 单变量扫描：每条滑块 ±max 各推几根骨（先全部归零再单条推） |
| body_scan_bones | 841 | F5 扫描逐骨明细：位移/旋转/缩放三组差值（只列超过噪声底的骨） |
| body_trace_measured | 763 | — |
| datasets | 58 | 每个探针产物一条：路径/类型/字节/修改时间/sha256/顶层键/数组长度/被哪些文件提到 |
| face_edits | 55 | 脸部 55 条 FusionValue：Name/Display/Min/Max/Default/当前值 |
| face_joint_data | 3942 | 脸部表逐字段：species、关节、edit、字段名、x/y/z/w |
| joint_names | 233 | 骨架 60 个关节名（getJointByName 能用的那套） |
| observations | 74 | 实测结论，每条附可复现的 SQL |
| probes | 28 | 探针脚本、输出文件名、运行时间、state 的 ok、脚本首行注释 |
| scale_groups | 59 | BodyScaleFormula 39 组的成员（含单关节组） |
| scale_keys | 39 | BodyScaleKey 39 个：key_hash ↔ 名字（General/UpperBody/…） |
| slider_joints | 853 | 滑块逐骨：上下端 S/T/R |
| slider_slots | 73 | — |
| sliders | 37 | 当前滑块目录 + 骨数 + scaleGroups 数量 |

## 实测结论（74 条，每条附可复算的 SQL）

| 主题 | 结论 | 来源 |
|---|---|---|
| 体型表-男 | 男：121 个关节（joint_hash 去重）、29 个 edit（edit_hash 去重） | dd2_body_table.json |
| 体型表-女 | 女：109 个关节、32 个 edit | dd2_body_table.json |
| 脸部表 | face_edits 共 55 条（每条带 Name/Display/Min/Max/Default/_Value） | dd2_face_edit.json |
| 脸部位置 | edit 3546631858 的位移字段：[(477866786, '_UpperTranslate', 0.0, -0.004480999894440174, 0.0), (477866786, '_LowerTranslate', 0.0, 0.00748400017619133, 0.0)] | dd2_face_edit.json |
| 脸部位置-关节数 | edit 3546631858 影响 1 个关节 | dd2_face_edit.json |
| 公式分组 | BodyScaleFormula 共 39 组，其中成员数>1 的 10 组 | dd2_body_table.json |
| 215状态 | 身高=215.0 时该链 8 个关节的 local_scale 去重 = [(1.0, 1.0, 1.0)] | dd2_chain215.json |
| Transform遍历 | 从 PreviewModel 的 Transform 只遍历到 6 个节点：['PreviewModel', 'Underwear', 'head', 'Eyebrows', 'HairSwap', 'Hair'] | dd2_world_joints.json |
| 身高 | 男身高：121 个关节，up_sx 有 1 种取值（1.1929999589920044 ~ 1.1929999589920044）；up_ty 非零的关节 = [('Hip', 0.18652500212192535)] | dd2_body_table.json |
| 腰高 | 男腰高：54 个关节，其中 up_ty 非零 1 个；这些是 [('Hip', 0.047359999269247055, -0.03274400159716606)] | dd2_body_table.json |
| 接口-类型存在性 | 存在: app.BodyEditor, app.CharacterBuilder, app.PartSwapper, via.Transform, via.render.CompositeMesh, via.render.Mesh；不存在: via.mesh.Mesh, via.render.MeshResource, via.render.SkinResource, via.render.SkinnedMesh | dd2_api_list.json |
| 接口-包围盒入口 | via.render.Mesh 有 getBoundingVolume；via.render.CompositeMesh 有 get_WorldAABB；app.PartSwapper 有 29 个 get_ 方法（HeadMeshSwapItem/BodySkinSwapItem/UnderwearObj…）；app.CharacterBuilder 有 get_IsEditModel/get_BuildNo/get_IsRuntimeBake/get_PartSwapper | dd2_api_list.json |
| 接口-方法数 | app.BodyEditor=25；app.CharacterBuilder=51；app.PartSwapper=297；via.Transform=50；via.render.CompositeMesh=15；via.render.Mesh=284 | dd2_api_list.json |
| 捏人预览-builder | 身高=215.0 时该 CharacterBuilder：IsEditModel=False, BuildNo=-1, IsRuntimeBake=False | dd2_bbox.json |
| 捏人预览-网格 | PartSwapper 的 5 个对象（get_HeadMeshSwapItem, get_BodySkinSwapItem, get_HeadSkinSwapItem, get_UnderwearObj, get_HairObj）上按字段/方法找 via.render.Mesh：命中 0 个；有包围盒 0 个 | dd2_bbox.json |
| 身高-游戏实测值 | Hip: Δp.y=0.23326, 局部s=[1.193, 1.1434, 1.193]；Spine_1: Δp.y=0.00000, 局部s=[1.198, 1.1019, 1.193]；Neck_0: Δp.y=0.00000, 局部s=[1.193, 1.113, 1.113]；Head_0: Δp.y=0.00000, 局部s=[1.123, 1.123, 1.123]（该滑块实测动 126 个骨） | dd2_body_measure_g2776536455.json |
| 身高-Hip位移比 | 游戏 Δy=0.23326 / 表 t=0.186525 = 1.2506；数据里 weight._BaseMuscleWeight = 0.2，1/(1-0.2) = 1.25 | dd2_body_measure + dd2_body_table |
| 权重分析-总体 | 1453 个（滑块,关节,轴）样本：w=(实测Δs)/(表Δs) 的中位 = 1.000，均值 0.901；无常数权重 | dd2_body_measure_g2776536455.json + body-sliders.json |
| 权重分析-身高x轴 | 身高+max：Hip/Neck_0/Neck_1 = 1.193（=表值），Spine_0/1/2 = 1.198，Head_0 = 1.123 | 同上 |
| 权重分析-身高y轴 | 身高+max 的 y 轴局部缩放：Hip 1.1434、Spine_0 1.1339、Spine_1 1.1019、Spine_2 1.1429、Neck_0 1.113、Neck_1 1.113、Head_0 1.123（表名义 1.193） | 同上 |
| 权重分析-按滑块 | 部分滑块 w 为常数：Arms_Length 0.400、Arms_Thickness 0.884、Arms_Thickness_Upper 0.486、Arms_Thickness_Lower 0.459；身高/脂肪/胸厚为逐关节不同 | 同上 |
| 链连乘 | 身高+max 时 Hip→Head_0 的 y 局部缩放连乘 = 2.2714 | 同上 |
| 压低-已排除1 | app.BodyScaleFormula.JointInfo 只有 _Hash 一个字段；Formula 只有 _Key/_JointInfos —— 不含权重 | dd2_body_table.json |
| 压低-已排除2 | app.EditTable.JointEditData 只有 7 个字段（_JointNameHash + Upper/Lower 的 T/R/S），不含权重 | dd2_face_edit.json typedefs |
| 压低-已排除3 | CharacterEditManager 578 个字段里没有逐关节权重表（只有 clamps/influence/weight 三份，且 influence 是 edit×edit） | dd2_body_resolved.json |
| 压低-已排除4 | 网格 bind 缩放 Hip/Spine/Neck/Head 全部 = 1.0，所以 实测值 ≠ bind × 1.193 | body_000_m boneRest + 实测 |
| 压低-分组连乘 | 身高+max 各公式组 y 连乘：[Hip,Spine_0..2]=1.6328；[Spine_0..2,Neck_0,Neck_1]=1.7689；[Hip+双腿6]=3.2964；左右镜像对各 1.27~1.47 | dd2_body_measure + dd2_body_table |
| ScaleFormula-接口 | app.BodyScaleFormula 只有 1 个方法和 1 个字段：collect(via.GameObject) -> Dictionary<BodyScaleKey, via.vec3>；字段只有 _Formulas。app.FaceScaleFormula 无方法无字段。 | dd2_scale_formula_api.json |
| collect-组数 | collect 返回 39 条，key 名与 app.BodyScaleFormula 的 39 组一致（General/UpperBody/LowerBody/各单关节/各 Fat/Twist） | dd2_body_scale_collect.json |
| collect-组值=成员平均 | General 组值 [1.1629,1.12,1.2038] vs 成员 Hip/Spine_0/1/2 平均 [1.1628,1.1213,1.2044]，差 ≤0.0013；LowerBody 差 ≤0.0049；UpperBody 差 ≤0.0128（未计 Neck_1） | dd2_scale_delta.json |
| 身高-逐关节实际值(第二次独立测量) | Hip x=1.1930 y=1.1563 z=1.1963；Spine_0 1.1528/1.1425/1.2352；Spine_1 1.1528/1.0892/1.1930；Spine_2 1.1528/1.0971/1.1930；Neck_0 1.1930/1.1202/1.1202；Head_0 1.1223/1.1223/1.1235 | dd2_scale_delta.json |
| player-collect | 对玩家角色调 collect 返回 0 条（go=None）；只有捏人 PreviewModel 可调 | dd2_body_scale_collect_state.json |
| 范围-游戏常量 | EditValMin=-100 EditValDef=0 EditValMax=100；HeightMin=140 HeightDef=180 HeightMax=215；PretenderMin=-1.0 PretenderDef=0.0 PretenderMax=1.0 | dd2_consts_pose.json |
| 范围-比率跨度 | 35 条体型 + 55 条脸部的 MinRatio/MaxRatio 全为 -1/+1；23 条非零值滑块的 value/ratio = 100 | dd2_pose_ranges.json |
| 范围-与本地数据一致性 | wwwroot/data/body-sliders.json 37 条滑块的 min/neutral/max 与游戏真值全部一致（身高 140/180/215，其余 -100/0/100），无需修改 | body-sliders.json vs consts |
| 姿势-get_Joints | get_Joints() 返回 192 个 via.Joint，但 get_Name / get_LocalPosition / get_LocalRotation / get_LocalScale 全返回 nil | dd2_consts_pose.json |
| 范围-跨度统一性 | 35 条体型里 25 条可算跨度：其中 24 条 = 100，唯一例外 General_Height_Height（= -760，因 value 带 180 偏移） | dd2_clamp_ranges.json |
| 范围-仍未验的滑块 | 10 条当前值为 0、无法算跨度：Arms__0__Legs_Legs_Thickness, Arms__0__Legs_Legs_Thickness_Lower, Arms__0__Legs_Legs_Thickness_Upper, Core_Neck__0__Head_Head__Length, Core_Neck__0__Head_Head__Width, Core_Neck__0__Head_Traps__Size, Core_Pelvis_Buttock__Size, Core_Torso_Bust__Distance, Core_Torso_Chest__Depth, Core_Torso_Waist__Depth | dd2_clamp_ranges.json |
| 范围-夹取法失败 | setEditValue(±1e6) 后读回仍是 ±1e6 —— BodyEditContext.setEditValue 不做范围夹取，此路不通 | dd2_clamp_ranges.json |
| FusionValue-持有者 | ctrl / ctrl.Edit / Edit.EditCtrl / ModelEditor 的 _ApplyEditValues 全为 nil；<BodyEdit>/<DetailEdit>/BodyDetailEdit/TempEdit/InitEdit/DetailEdit 这些字段本身不存在；只有 me.getBodyEditValue() 能拿到 35 条 | dd2_clamp_ranges.json |
| FusionValue-字段 | app.CharacterEditDefine.FusionValue 字段（18 个）：DefaultRatio, MinRatio, MaxRatio, <Name>k__BackingField, <DisplayName>k__BackingField, <Hash>k__BackingField, _Ratio, <RawRatio>k__BackingField, <LastRatio>k__BackingField, <ParentRatio>k__BackingField, _Value, <DefaultValue>k__BackingField, <MinValue>k__BackingField, <MaxValue>k__BackingField, <RawValue>k__BackingField, <ParentValue>k__BackingField, <Children>k__BackingField, _ValueChanged | dd2_edit_ranges.json (已并入 dd2_probe: pose.body_fusion) |
| ScaleKey-39组名 | BodyScaleKey 共 39 个、与 BodyScaleFormula 的 39 组一一对应；名字见 scale_keys 表（General / UpperBody / LowerBody / Hip / Spine_* / Neck_0 / Head_0 / 各 Fat / 各 Twist / 各 Hand） | dd2_body_scale_collect.json (已并入 dd2_probe: body.body_scale_keys) |
| 骨架-关节名 | 捏人预览骨架的 60 个关节名（右半侧起头，含 root/Hip/Spine_0..2/各 Breast/Arm/Leg/Delt/Pec_*/Hand */Twist）见 joint_names 表；get_Joints() 给 192 个 via.Joint 但 name 全 nil，名字得从骨树/这张表取 | dd2_pose_ranges.json (已并入 dd2_probe: pose.names) |
| 产物去向-滑块副本 | res/body-sliders.json 与 res/pose-sliders.json 两份副本已删除：现役数据只在 wwwroot/data/*-sliders.json（编译期嵌入），res/ 下只放 paths/pfb-templates/rsz/probe 四类，以免 StylesBuilder 的兜底扫描把它们当候选 | docs/architecture.md §11 |
| 腰高-实测失效 | F5 单变量扫描（全部归零后单推 ±100）：腰高 General_Height_Height__Adjust 只让 2 根骨超噪声底——Hip z 位移 -21.8mm/-16.1mm（两个方向都是负的）、L_Arm_Lower 抬 2°（只有左侧，右侧没有）→ 是噪声不是效果。setEditValue 对腰高实质无效，必须人手拖。对照：joint_db 给它列了 54 根（含 Head_0 0.930 / Neck 0.92 / Arm 1.043），按表实现就会「拖腰高、头也变小」。 | dd2_body_scan.json (F5) |
| 身高-实测不均匀 | 身高 +max：104 根骨有响应，但**不是均匀缩放**——Head_0 +12.3%、Hip [+19.3,+14.34,+19.3]%、Spine_0/1/2 的 y 轴只 +13.4/+9.0/+9.9%、C_Spine_2_Edit_Traps_B z +37.6%、手指/脚趾全 +19.3%。joint_db 写的是 121 根全 1.193（均匀）→ 游戏是按关节差异化 + 公式组处理的，按表均匀缩放比例必然错。 | dd2_body_scan.json (F5) |
| 父滑块-游戏自己会传递 | 三条父滑块用 setEditValue 推 ±100 时**骨会动**：General_Fat_Upper 34/19 根、Arms_Thickness 18/18、Legs_Thickness 13/14 —— 说明「父项 drives 子项」是游戏层做的，不是只有编辑器 UI 在做。（编辑器侧 UI 传递那条规则仍然成立，别删；但不要把「body.js 不处理父项」当成游戏不处理。） | dd2_body_scan.json (F5) + murmur3 反查 |
| F5-全量响应 | 35 条滑块全部有骨响应（dead=0）：最短 1 根（Head_Width），最长 104 根（身高）。「先全部归零再单条推」确实把被叠加掩盖的信号救回来了——旧 calib 里腰高被记成「死数据」就是叠加造成的。 | dd2_body_scan.json (F5) |
| 腰高-手拖实测（决定性） | F6 hook 录 200 帧（手拖腰高 0→+100→−100）：Hip 的 local z 从 +0.0059 变到 +0.0444（跨度 38.5mm），**其余 191 根骨零变化**（差值均 <1mm / <1%）。与 F5 扫描里 setEditValue 推腰高得到的「2 根噪声」不同——那是 Hip 两个方向都负的 z 位移 + 只有单侧 L_Arm_Lower 转 2°。结论：腰高的真实作用 = **单根 Hip 的前后位移**，不碰缩放、不碰头/颈/手臂。对照 joint_db 的 54 根（Head_0 0.930 / Neck 0.92 / Arm 1.043）——表里那份是累计快照，按它实现必然变形。 | dd2_body.json game_applied.samples (200 帧) |
| 腰高-滑条范围（FusionValue） | 腰高 General_Height_Height__Adjust 的 FusionValue：MinRatio=-1.0 / MaxRatio=1.0 / DefaultRatio=0.0，_Value = _Ratio × 100（实测 _Ratio=-0.225 → _Value=-22.5）。即**滑条范围是 ±100、中性 0**，不是 0..100。 | dd2_pose_ranges.json (已并入 dd2_probe: pose.body_fusion) |
| 腰高-±100 全程幅度（手拖实测） | 同一次手拖（±100，3 个来回）内部读 Hip 的 local z：峰均 +0.0434、谷均 +0.0070，中点 +0.0252；拖拽起始帧 z=+0.0265 正落在中点 → 跨度 38.5mm 就是 ±100 的全程，即 **腰高 ±100 = Hip local z ±18.2mm**，且只动这一根骨。⚠ 判「拖到没拖到」只能看同一次拖拽内部的跨度；拿另一次归零基线的绝对值去比会得出假结论（其它滑块状态不同，Hip 的绝对 z 本来就不同）—— 这个坑踩过一次。 | dd2_body.json game_applied.samples (200 帧, 3 个来回) |
| UI 实际范围（用户核对，权威） | 33 条体型滑块在游戏 UI 上的实际范围和数量：身体 8 / 头部 7（含脸部位置）/ 上半身 12 / 下半身 6。**范围不是统一的 ±100**：身高 160~215、肌肉程度 0~100、胸部聚拢程度 0~100，其余 −100~100。这与 FusionValue 的 MinRatio=-1/MaxRatio=1 推出的「身高 140~215」不一致 —— UI 为准。躯干长度（General_Height_Torso__Length）在这版 UI 里没有单独滑块。 | 用户游戏内逐条核对（聊天记录），对照 dd2_pose_ranges.json 的 body[35] FusionValue |
| 腰高 = 躯干长度（UI 名与内部槽位不一致） | 游戏 UI 上「腰高」拖到 ±100 时，_EditValues 里变化的是 General_Height_Torso__Length(3845860653)；General_Height_Height__Adjust(2964025353) 恒为 -50 不动。⇒ 编辑器里「腰高」要对齐 Torso_Length，不是 Height__Adjust。这也解释了 33 条清单里为什么没有「躯干长度」—— 它就是腰高。 | dd2_body_trace_F.json |
| 身高联动 Height__Adjust | 拖「身高」时 _EditValues 同时变化 General_Height_Height(1497737450) 与 General_Height_Height__Adjust(2964025353)，后者是派生副本、不是独立滑条。 | dd2_body_trace_F.json |
| 肌肉程度 / 脸部位置 不写 _EditValues | 拖这两条时 fusion 字典无任何键变化，但骨确实变：肌肉程度 9.7mm/1 骨、脸部位置 6.3mm/1 骨。⇒ 只能靠骨差记录，读不到滑条值。 | dd2_body_trace_F.json |
| 父项分两类：可跳过的 vs 必须保留的 | 判断一条 UI 滑条能不能「用子项求和替代」，看**它的子项在 UI 上有没有独立滑条**，不是看它驱动几个槽位： ① 可跳过（子项能单独拖 + 父项零独有骨）—— 手臂粗细 17 骨 = 上臂 11 ∪ 小臂 7；腿部整体 13 骨 = 大腿 9 ∪ 小腿 5；父项独有 0。 ② 不能跳过 —— 上半身幅度驱动 4 个槽位（General_Fat_Upper + Mass/Subcutaneous/Adjust），但那三个子项在 UI 上**没有**独立滑条，33 骨只能整条保留。 ③ 不是父项 —— 下半身幅度只驱动 1 个槽位（General_Fat_Lower），16 骨就是它自己的。 | dd2_body_trace_F.json |
| 腰高槽位符号与 UI 方向相反 | 男体实测：腰高拖到 UI 最大(100) 时 General_Height_Torso__Length = **-100**，拖到 UI 最小(-100) 时 = **+100**。女体那次因读到错误的槽位(Height__Adjust 恒 -50) 没暴露。⇒ 编辑器把腰高映射到 Torso_Length 时必须翻符号。 | dd2_body_trace_M.json |
| NPC体型表(_BodyEdit) | EditDataTable_Npc.user.3 每个 AppearanceData 有 _BodyEdit = 稀疏数组（u32 count + 每项 8B：u32 _EditKeyHash、s16 _Value、2B pad；app.CharacterEditDefine.EditValueData，元素不是 RSZ 实例 Index=-2）。只存非默认滑块；缺键=中性(身高180/其余0)；值是内部值(身高140~215/其余±100)。科洛维丝 appearance0 原 11 条、匹斯提亚 appearance1 原 29 条、表共 35 个身体 edit key。 | EditDataTable_Npc.user.3 (scratch npc-body-probe) |
| NPC体型表-补丁法 | 就地补丁：字段绝对偏移靠 InstanceList 顺序复放 ReadRszField 求（Index==position）；改值只写 2 字节 s16；增/删条目改 count 并把数组后字节整体平移（+8B/条），RSZ 头不存文件大小、不动实例信息表 CRC。必须按 (NPC id, appearance 下标) 定位（一个 id 行可含多套外观：819194497 = appearance0 科洛维丝 + appearance1 匹斯提亚）。校验=重解析+全NPC快照(仅目标变)+尾部字节一致。 | EditDataTable_Npc.user.3 (scratch npc-body-probe) |
| NPC体型表-实测 | 科洛维丝(819194497 appearance0) _BodyEdit 11条→33条（可见31条取内部最大：身高215/腰高-100/胸聚拢-100/胸围60(F clamp)/其余100；Fat_Upper_Mass+Subcutaneous 100；隐藏 Height__Adjust/Fat_Upper__Adjust 不写）写入松散文件后进游戏生效（用户确认 2026-12-26）；1055个NPC里仅它变化，尾部3.6MB逐字节一致。备份 scratch npc-body-probe/EditDataTable_Npc.user.3.orig。 | EditDataTable_Npc.user.3 (scratch npc-body-probe) |
| NPC 外观规模 | 1055 个 Data / 1655 CostumeData / 1576 AppearanceData；_HairStyle 非 0 共 1541 条（68 种取值）、_HeadStyle 非 0 共 1576 条；_BodyEdit 1576/1576 非空（1~56 条，主流 20~33）；1036/1055 个 NPC 有发型 | EditDataTable_Npc.user.3 / dd2_npc_probe.json |
| NPC 列表与名字 | 探针 1142 条真名；1055 个 NPC；下拉 1056 项（含一条「-」）里 1017 项是真名、38 项只剩枚举名；排序把 ch3… 顶最前（第一个真名在第 38 项） | dd2_npc_probe.json + Enums_Internal.hpp |
| NPC 发型枚举 | app.HairStyle 88 个 Style_* 名；Style_028 ↔ 网格 hair_028；CostumeData 没有头发字段（头发在 _Appearances[]._HairStyle） | dd2_npc_probe.json + Enums_Internal.hpp |
| NPC 身高分布 | 身高 General_Height_Height(1497737450) 1576/1576 外观都有值，140~215 共 64 种取值 | EditDataTable_Npc.user.3 (scratch npc-body-probe) |
| 旋转噪声地板 | 同状态重复帧测骨旋转噪声：Twist 骨中位 0.85°（每帧重算）；Pec_BOffset 17.33°、Clavicle 9.78°、Shoulder_Muscle_A 10° 随滑条真转（不是噪声） | dd2 body trace/pose json |
| 体型滑块-采集步数 | F3/F4 四段扫描（按键录制）：女 32 条可见滑块 = 66 步、男 30 条 = 62 步 | dd2_probe.lua 按键录制 |
| 体型表-UI 36 条 vs 表 29 条 | 男 121 个关节 × 29 条 edit；UI 清单 36 条（多出 __Adjust / Both / Arms__0__Legs_* 这类主滑块，表里没有自己的关节数据） | dd2_body_table.json |
| 身高 UI 范围 | 身高 UI 范围 140~215（源表 _Range 也是 140/180/215）；早期 UI 只到 160，后按用户要求解除下限 | EditTable BodyEditTable_*.user.3 _Range |
| 待机姿势-骨偏移 | 静止态骨骼相对 bind：手指中位 47.6°（32/34 弯）、Arm_Upper 24~29°、Arm_Lower 32~38°、脚踝 10~15°、Hip 14.9°；缩放变化全为 0（纯姿势） | dd2_skeleton / pose json |
| 物品名语言-冻结 | 探针 item 名是启动期读取的冻结串（跟 Steam 安装语言）；切 English 重导 772 条里 770 条仍中文；游戏消息表 1058 个（Npc 395），GMSG 容器无明文（UTF-16/8、cp932/1252、zlib/LZ4/zstd 全 0 命中） | dd2_outfit_probe.json + msg 实测 |
| 路径清单-DLC 覆盖 | DLC pak 12 个（最大 27 GB）；扩表后索引 19879 个唯一文件 / 34632 条目 / 28 pak / 360ms；额外 3515 条 .tex；合作款 DLC 带新网格（tops_939_* / pants_940_*） | dd2.list.gz 生成日志 |
| 皮肤表-分部位 | 皮肤表按部位分 28 张（TopsWbSkinID / PantsWlSkinID …）；wb 槽 570 个有效样本全部是 *_wb_*（100% 同部位）；跨部位填 *_wl_* 在该部位表查不到 → 整部位不渲染 | dd2_outfit_probe.json |
| 材质索引规模 | 材质反查索引：2641 个 mdf2 → 2161 个材质名，1.4s；缓存 data/material-index.json（约 300KB），命中 14ms | 启动日志 material-index |
| 路径清单-规模 | 路径清单解压后 26.1 MB / 352444 行，解压 16 ms；每次启动现解现读不落盘 | res/paths/dd2.list.gz |

## 探针执行记录

| 脚本 | 输出 | 运行时间 | ok | 脚本自述 |
|---|---|---|---|---|
| dd2_api_list.lua | dd2_api_list.json |  |  | MME 探针 #20：只列接口清单（方法名/返回类型/字段名），不做任何数值试探 |
| dd2_body_calib.lua | dd2_body_calib.json |  |  | DD2 体型滑块标定工具（手动触发） |
| dd2_body_edit_table.lua | dd2_body_edit_table.json |  |  | MME 体型编辑表探针（合并版，只按 F9 手动跑） |
| dd2_body_hook.lua | dd2_body_hook.json | 2026-12-06 05:30:31 | 1 | MME 体型探针 #8：hook 游戏自己的「应用编辑缩放」函数，抓它真正下发的每关节数值 |
| dd2_body_measure.lua | dd2_body_measure.json |  |  | DD2 体型滑块「实测定值」探针（唯一一个，只按 F9 跑） |
| dd2_body_resolved.lua | dd2_body_resolved.json | 2026-12-06 05:16:53 | 1 | MME 体型探针 #7：直接抓「游戏自己算好的」每关节编辑数据 |
| dd2_body_trace.lua | dd2_body_trace.json | 2026-12-06 04:30:29 | 1 | DD2 体型「跟随录制」探针：不自己设值，只录你手拖滑块时骨发生了什么 |
| dd2_chain215.lua | dd2_chain215.json | 2026-12-06 06:13:48 | 1 | MME 探针 #18：身高=215 状态下读骨链世界矩阵（定继承） |
| dd2_creator_probe.lua | dd2_creator_probe.json | 2026-12-06 06:10:09 | 1 | MME 探针 #14：先确认「读的是不是捏人预览」，再读骨链 |
| dd2_creator_where.lua | dd2_creator_where.json | 2026-12-06 06:11:17 | 1 | MME 探针 #15：找出「捏人里那个 215」到底存在哪个对象/字段 |
| dd2_face_edit.lua | dd2_face_edit.json | 2026-12-06 05:33:13 | 1 | MME 探针 #9：脸部编辑表（FaceEditJointDB）+ 脸部已解算值 |
| dd2_face_joint.lua | dd2_face_joint.json | 2026-12-06 05:36:47 | 1 | MME 探针 #10：把「脸部位置」那个关节的真实名字抓出来 |
| dd2_fusion_values.lua | dd2_fusion_values.json | 2026-12-06 06:12:28 | 1 | MME 探针 #17：找出捏人界面上「身高显示值」——FusionValue 的那条 |
| dd2_joint_api.lua | dd2_joint_api.json | 2026-12-06 06:07:16 | 1 | MME 探针 #12：摸清 via.Joint / via.render.Skeleton / via.render.Mesh 的接口，并读世界矩阵 |
| dd2_joint_chain.lua | dd2_joint_chain.json | 2026-12-06 06:08:38 | 1 | MME 探针 #13：读整条骨链的世界矩阵（判继承） |
| dd2_mesh_bbox.lua | dd2_mesh_bbox.json | 2026-12-06 06:15:59 | 1 | MME 探针 #19：读「网格包围盒」+ via.mat4 真实字段名 |
| dd2_outfit_probe.lua |  |  |  | MME 编辑探针: 一次导出全部装备样式（上衣/裤子/头盔/披风/背包/面饰/内衣） |
| dd2_pose_calib.lua |  |  |  | DD2 姿势（Pretender）标定探针（手动触发） |
| dd2_world_joints.lua | dd2_world_joints.json | 2026-12-06 06:05:52 | 1 | MME 探针 #11：读「世界矩阵」——判断游戏里关节缩放到底继不继承 |
| dd2_api_list.lua | dd2_api_list.json | 2026-12-06 06:22:32 | 1 | 只列接口清单（方法名/返回类型/字段名），不做任何数值试探 |
| dd2_bbox.lua | dd2_bbox.json | 2026-12-06 06:24:26 | 1 | 按真实方法名取烘焙后网格包围盒（PartSwapper.get_* → Mesh.getBoundingVolume） |
| dd2_scale_formula_api.lua | dd2_scale_formula_api.json | 2026-12-06 06:34:13 | 1 | 查 app.BodyScaleFormula 的方法（唯一没看过的结构） |
| dd2_body_scale_collect.lua | dd2_body_scale_collect.json | 2026-12-06 06:35:14 | 1 | 调 app.BodyScaleFormula.collect(PreviewModel)，dump 39 组 vec3 |
| dd2_scale_delta.lua | dd2_scale_delta.json | 2026-12-06 06:39:34 | 1 | 两次 collect 做差（身高 未应用→已应用），逐组比值 |
| dd2_slider_ranges.lua | dd2_slider_ranges.json | 2026-12-06 06:56:39 | 1 | 读 getBodyEditValue()/getFaceEditValue() + CharacterEditDefine 静态常量 + 姿势(递归) |
| dd2_pose_ranges.lua | dd2_pose_ranges.json | 2026-12-06 06:59:35 | 1 | calcEditValueClamp 回填尝试 + get_Joints() 计数 |
| dd2_consts_pose.lua | dd2_consts_pose.json | 2026-12-06 07:01:00 | 1 | 全部数值型静态常量 + get_Joints() 读姿势 |
| dd2_clamp_ranges.lua | dd2_clamp_ranges.json | 2026-12-06 07:10:12 | 1 | 扩大持有者找 _ApplyEditValues + setEditValue(±1e6) 夹取测试 |

## 原始产物（游戏 `reframework/data/`）

一手证据留在游戏目录，**不进仓库**。这里只登记元数据，方便判断哪份比哪份新。

| 文件 | 字节 | 修改时间 | 还在 | sha256 前 12 |
|---|---|---|---|---|
| dd2_body_trace.json | 17537414 | 2026-12-06 04:30 | ✗ | 4977f2e98ba5 |
| dd2_body_measure_g1910070090.json | 15912573 | 2026-12-06 04:46 | ✗ | b3eb377053ea |
| dd2_body_measure_g2776536455.json | 15904827 | 2026-12-06 04:48 | ✗ | 4325330de3cb |
| dd2_body_hook.json | 12287040 | 2026-12-06 05:30 | ✗ | 7df014a1f596 |
| dd2_body_calib.json | 6310162 | 2026-12-05 03:59 | ✗ | bae18b35e106 |
| dd2_body_trace_F.json | 6111569 | 1797143501 | ✗ | 93d4b99c2208 |
| dd2_body_trace_M.json | 5651883 | 1797144490 | ✗ | 74ad82a467ee |
| dd2_body.json | 4428703 | 2026-12-13 13:41 | ✗ |  |
| dd2_body.json | 4428703 | 2026-12-13 13:41 | ✗ |  |
| dd2_outfit_probe.json | 2654169 | 2026-12-05 06:55 | ✓ | 6cc51a8d02d2 |
| mme_edit_probe.json | 2645815 | 2026-12-05 15:07 | ✓ | afb750e88c6f |
| dd2_face_edit.json | 2082078 | 2026-12-06 05:33 | ✗ | 20f37e0a69c8 |
| dd2_pose_calib_g1910070090_1205-035921.json | 1619798 | 2026-12-05 03:59 | ✗ | cb49685dd72a |
| dd2_body_table.json | 1504642 | 2026-12-05 15:07 | ✗ | 71ecd2465fde |
| dd2_body_table.json | 1504642 | 2026-12-05 15:07 | ✗ |  |
| body-table-audit.json | 776646 | 2026-12-06 03:43 | ✗ | 1956262a8f3a |
| dd2_pose_calib_g2776536455_1205-041322.json | 636264 | 2026-12-05 04:13 | ✗ | 0c9cb403720f |
| dd2_pose_calib_g1910070090_1205-041243.json | 616245 | 2026-12-05 04:12 | ✗ | bccd297c0fca |
| dd2_pose_calib_g1910070090_1205-040552.json | 610856 | 2026-12-05 04:07 | ✗ | 693aa370dcfa |
| dd2_body_scan.json | 589543 | 2026-12-13 13:37 | ✗ |  |
| dd2_body_scan.json | 589543 | 2026-12-13 13:37 | ✗ |  |
| dd2_body_resolved.json | 509584 | 2026-12-06 05:16 | ✗ | a6c8cfb48cf3 |
| body-sliders.json | 509548 | 2026-12-06 06:01 | ✓ | 48ede4ceb878 |
| body-sliders.next.json | 454486 | 2026-12-06 04:41 | ✓ | a17546624d92 |
| dd2_body_probe.json | 354925 | 2026-12-05 04:30 | ✗ | b7327cab6805 |
| dd2_pose_calib_g1910070090_1205-041011.json | 335178 | 2026-12-05 04:10 | ✗ | 7589d21ec1f7 |
| dd2_creator_where.json | 287678 | 2026-12-06 06:11 | ✗ | b1a858825eba |
| body-sliders.json | 205851 | 2026-12-04 16:23 | ✓ | 3039cc9ea02d |
| dd2_body_pose.json | 163402 | 2026-12-05 04:30 | ✗ | 7abfb17725ee |
| pose-sliders.json | 101022 | 2026-12-05 04:32 | ✓ | 2b6fdbf1e195 |
| dd2_mesh_bbox.json | 43087 | 2026-12-06 06:15 | ✗ | 525a460c3e45 |
| slider-audit.json | 38805 | 2026-12-06 03:39 | ✗ | 73015c350e08 |
| dd2_pose_calib_g1910070090_1205-040352.json | 15249 | 2026-12-05 04:03 | ✗ | b7e6ec25d5bb |
| dd2_joint_chain.json | 8921 | 2026-12-06 06:08 | ✗ | 5d50def1cb1b |
| dd2_joint_api.json | 7483 | 2026-12-06 06:07 | ✗ | 0a76ff6fbcca |
| dd2_chain215.json | 5627 | 2026-12-06 06:13 | ✗ | f240dda8939f |
| dd2_world_joints.json | 4110 | 2026-12-06 06:05 | ✗ | 2ac59ac39d79 |
| dd2_creator_probe.json | 1059 | 2026-12-06 06:10 | ✗ | 6c250adcb758 |
| dd2_face_joint.json | 606 | 2026-12-06 05:36 | ✗ | 4c09251cded8 |
| dd2_fusion_values.json | 231 | 2026-12-06 06:12 | ✗ | d28d76a19621 |
| dd2_creator_where_state.json | 217 | 2026-12-06 06:11 | ✗ | 4e717a993a60 |
| dd2_pose_calib_state.json | 204 | 2026-12-05 04:13 | ✗ | ace7823a0e66 |
| dd2_chain215_state.json | 152 | 2026-12-06 06:13 | ✗ | 7ff34629f1df |
| dd2_fusion_values_state.json | 143 | 2026-12-06 06:12 | ✗ | 528d4dc5b630 |
| dd2_mesh_bbox_state.json | 137 | 2026-12-06 06:15 | ✗ | c8efda4bb0b3 |
| dd2_body_table_state.json | 133 | 2026-12-05 15:07 | ✗ | a63ec5c60632 |
| dd2_body_hook_state.json | 124 | 2026-12-06 05:30 | ✗ | d7b096cadf3a |
| dd2_face_edit_state.json | 124 | 2026-12-06 05:33 | ✗ | a763fe427295 |
| dd2_body_resolved_state.json | 121 | 2026-12-06 05:16 | ✗ | 7d4629714dff |
| dd2_body_trace_state.json | 119 | 2026-12-06 04:30 | ✗ | 9c8ccb2dd315 |
| dd2_world_joints_state.json | 116 | 2026-12-06 06:05 | ✗ | 966de349b554 |
| dd2_joint_chain_state.json | 115 | 2026-12-06 06:08 | ✗ | 5dd814071339 |
| dd2_joint_api_state.json | 112 | 2026-12-06 06:07 | ✗ | b0ea8d85455b |
| dd2_body_probe_state.json | 112 | 2026-12-05 04:30 | ✗ | f01095feef62 |
| dd2_face_joint_state.json | 108 | 2026-12-06 05:36 | ✗ | 4a5558d0fd6b |
| dd2_body_calib_state.json | 94 | 2026-12-05 03:59 | ✗ | b27a136d518c |
| dd2_body_pose_state.json | 94 | 2026-12-05 04:30 | ✗ | aa97c0252e7d |
| dd2_creator_probe_state.json | 93 | 2026-12-06 06:10 | ✗ | 996a9ce3d3e7 |

## 维护

```bash
python tools/registry.py verify      # 库自检（文件还在吗、表空了吗、有没有没出处的结论）
python tools/registry.py sync-docs   # 重新生成本文件
python tools/registry.py prune       # 清掉指向已删文件的行
```

新增一种数据：库里建表（或加 `observations` 一条，带 `source_file` + 可复算 `sql`）→ 在 `tools/registry.py` 的 `TABLES` 补一句说明 → `sync-docs`。
