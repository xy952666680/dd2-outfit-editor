# DD2 模型编辑器 — 架构说明

本文按代码实际结构写（类型名、方法名、文件路径都能在仓库里 grep 到），不写设计意图。
标注「尚未」的是知而未做的部分。

> **先纠一个容易搞混的点**：本程序**读**游戏 `.pak`，但**写**出去的是 **FMM 的 `.zip`**
> （里面是 MeshModEnabler 的 `modinfo.ini` + database JSON），不写 `.pak`。

---

## 1. 一句话

Windows 单进程桌面程序：**WinForms 外壳 + 进程内 Kestrel + Blazor Server 前端 + 一块 WebGL 3D 岛**，
把《龙之信条 2》里的样式（Style）数据读出来编辑，导出成 MeshModEnabler 的 mod 装回游戏。

技术栈：.NET 10 / Blazor Server（InteractiveServer）/ Three.js / REFramework（Lua 探针，游戏内读真值）

> 现象对不上归属（「开了 X 还是不显示 / 一操作镜头就跳」）时，先翻 **§17 跨块现象速查**：
> 那里按「现象 → 落在哪两块 → 规则 + 判据」列了，改动前照判据量一遍再说。

---

## 2. 软件构成（七块）

```
 游戏 .pak ──▶ ①数据源 ──▶ StyleSnapshot（只读，永不改）
                                │
                                ▼
                         ②数据编辑（工作副本 / Diff / 落盘）
                        │   ▲                       │
            当前选择/改值│   │改值·命令              │差异 ExportEntry
                        ▼   │                       ▼
                     ③3D 计算                  ⑦导出与发布 ──▶ mods/*.zip
                        │
                        ▼
                     ④3D 输出 ──▶ 屏幕（WebGL）
                        ▲
                        │
                     ⑤UI（Blazor 组件 / 控件 / 文案）
                        ▲
                        │
                     ⑥外壳（窗口 · 本地服务 · 启动管线 · 单实例）
```

三条线：**①→②→⑦** 数据线；**②→③→④** 画面线；**⑤⑥** 只输送，不持有业务数据。

> 一条横切规则：**掩码可见性由 C# 算（`Core/Model/MaskView.cs` 的 `Allows` / `Compute`），JS 只套用**——③ 填 `VisibleByGid`、⑤ 推 `setMask`，用的是同一份实现；`scene.highlightGid` 只管高亮，不管显隐。

| # | 构成 | 一句话职责 | 详细 |
|---|---|---|---|
| ① | 数据源 | pak → 内存里的只读样式表 | §3 |
| ② | 数据编辑 | 只读表 → 可改的工作副本 + 差异 | §4 |
| ③ | 3D 计算 | 选择+改值 → 几何/骨骼/材质/体型 | §5 |
| ④ | 3D 输出 | Group → 屏幕像素 | §6 |
| ⑤ | UI | 输入与呈现 | §7 |
| ⑥ | 外壳 | 进程、窗口、服务、启动 | §8 |
| ⑦ | 导出与发布 | 差异 → FMM zip；源码 → exe | §9 |

### 改一个功能该动哪块（总表）

| 想改的事 | 只动这块 | 典型文件 |
|---|---|---|
| 某个字段能编辑了 | ② + ⑤ 字段面板 | `WorkspaceState.SetSlot/SetExtra`、`PartFields.razor`/`OtherFields.razor` |
| 筛选条件变了 | ② 的谓词 + ⑤ 的参数 | `Core/Editing/StyleFilter.cs` |
| 3D 里某个部件不对 | ③ | `viewer/mesh.js`/`island/preview-island.js`/`body.js` |
| 画面/取景/灯光 | ④ | `viewer/scene.js` |
| 排版、间距、颜色 | ⑤（变量优先） | `tokens.css`、组件 `<style>` |
| 打包内容/路径 | ⑦ | `ExportService`、`Packer` |
| 启动/关窗/单实例/端口 | ⑥ | `MainWindow.cs`、`Program.cs`、`ApiServer.cs` |
| 读不到游戏文件 | ① | `GameFiles`、`SteamLocator` |

---

## 3. ① 数据源（读取与解析）

### 职责

把游戏目录里的 `.pak` 与散文件读成**内存索引**，再把样式表解析成 `StyleSnapshot`。
这一层**只读**：没有任何写操作，也不认识 UI。

### 内部结构

| 类型 | 干什么 |
|---|---|
| `SteamLocator` | 从注册表/常见路径找游戏安装目录 |
| `GameFiles` | pak 装载与索引：`Load(gameDir, includeMods, progress)`、`Read(name, kind)`、`PathOf`、`SourceOf`、`Has`、`Resolve`、`PathsLike`、`ProbePath`、`PakStats`、`MeshNames/MdfNames/MotlistNames`；静态 `EnumeratePaks` / `DumpManifestPaths`。路径清单只读本地（`data/dd2.list` → 游戏目录 → 内置 `res/paths/dd2.list.gz`），**不联网**；清单文件在不在由 `InstallCheck` 判，不在这里。`_probeCache` 上限 512（满则清，`/api/tex` 不能让它无限涨） |
| `GameFiles.FileRef` | `(Name, Path, Kind, IPakArchive Pak, IPakEntry Entry)`：一条文件指向哪只 pak 的哪个 entry |
| `IPakArchive` / `IPakArchiveStore` | `Core/Data/IPakArchive.cs` 的 pak 读取插座：`Open(pakPath, knownPaths, includeUnknowns)` / `Entries` / `Read(entry, stream)` / `ManifestPaths` / `HashOfPath`。唯一实现 `RslibPakArchive`（`Core/Data/RslibPakArchive.cs`）——REE-Lib 的 `PakFile` / `PakEntry` / `PakReader` / `PakUtils` **只许出现在那个文件**（`A16-pak-archive` 守着）；`GameFiles` 构造 `GameFiles(IPakArchiveStore? store = null)` 可注入，默认 `RslibPakArchiveStore.Instance` |
| `StylesBuilder` | `Build(files, gameDir, log)` → `DataPayload(styles, present)`；`HashName` 复刻游戏的样式名哈希；附加类 `ExtraCats` = Helm / Mantle / Facewear / Underwear / **Backpack**（各按 `_MeshID` 建单部件 `one` 行，背包补进来）；探针 JSON（`dd2_outfit_probe.json`）整份只读 / 解析一次（`JsonDocument` 共享给 part_flags 与 styles 两段） |
| `StyleRow` / `PartSlots` | 一行样式：`Style / Category / Gender / Number / Item / Parts[12] / Extra`；每槽 `MeshId / SkinId / SubMeshId / SubSkinId / PartsEnable / SubPartsEnable / UseChain / UseGpuCloth / UseShellFur / SubUseChain / SubUseGpuCloth / SubUseShellFur` |
| `StyleFeed` | 把快照按列表/批量的需要喂出去（缓存 + 失效） |
| `MdfReader` / `TexReader` / `MeshReader` / `MotReader` / `ChainReader` | 各格式解析（材质 / 贴图 / 网格 / 动作 / 挂件链） |
| `PartShells` | 皮肤壳 `Parts/<cat>/skin/<name>.pfb` 的明文路径解析：`MdfPathInShell`（从壳字节取第一条 `.mdf2` 引用）、`IsSkinShellPath`（路径 → 壳名，分类白名单 —— 有 36 个壳的名字前缀 ≠ 所在目录，不按前缀猜）、`PreferKitOverCh`（同名多份时 `_kit` 优先）。给 `GameFiles` 判「同名 mdf2 该读哪份」用，**不需要 REE-Lib 类型库** |
| `MeshCatalog` | 纯字符串解析：网格名 → 分类/编号/部位/性别，给替代项和同族件用 |
| `MeshLookup` | Blazor 侧查网格伴随信息的**直连 Core** 门面：`GidsAsync`（`MeshReader.GroupIds`，LOD0 全量组号含空组）/ `GroupInfoAsync`（`MeshReader.GroupCounts`，每组有几何的 submesh 条数）/ `DepsAsync`（`CompanionReader.Read` → clsp/chain 数量）/ `MaterialsAsync`（`MeshMaterials.Resolve` 候选）/ `OpenMmeDirAsync`（本进程直接调 explorer 打开 `MmeDb.DirOf`）。**不再走本机 HTTP 回环**（以前 HttpClient 打自己的 `/api/mesh` 序列化整张网格只为几个 int）；读失败返回 null/空并**撤掉缓存让下次重试**（不把空数组记住）；不持有 HttpClient。**和 `MeshCatalog` 不是一回事**，不要合并。浏览器 3D 岛仍走 `/api/*` HTTP 网关 |
| `MaterialIndex` | 材质名 → mdf 清单（编辑器选材质用）；`AppHost.Materials` 就是它的实例，重建走 `ClearMaterialsAsync`。`Rank(mats)` 按覆盖数排序 |
| `MeshMaterials` | **网格 → 材质表 → 候选 mdf** 的唯一来源：`Resolve(host, mesh)` 读网格文件自己的材质名，再 `MaterialIndex.Rank` 找覆盖它们的 mdf2；按（网格，数据代次）缓存，`ClearCaches` 清。**读不到字节 / `Materials.Ready == false` 时不写缓存**（空候选不能记到本代结束）；`LoadGeneration` 变了自动清两张缓存；`Materials.Build` 完成后（`LoadGame` / `ClearMaterialsAsync`）调 `Clear()` |
| `MmeDb` | 扫 `reframework/data/MeshModEnabler/database` 下已装 MME 条目（`MmeEntry(style, gender, category, relPath, keys)`） |
| `ModIndex` | 「被 mod 影响过的样式」统计：MME JSON + `natives/` 散文件，按「样式｜性别」去重；`Count` / `Breakdown` 共用同一份 15s 缓存（`Invalidate` 清），顶栏徽标只在初始化 / 状态变化时取（不在渲染表达式里扫目录） |
| `NpcTable` | 读 pak 里 `AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3`（RSZ `via.UserData`）→ 每个 NPC 的…。细节见下文「`NpcTable`」。 |
| `MotlistCompat` | 动作兼容表（`data/motlist-compat.json`）：`Ensure`（没有缓存才扫）/ `Invalidate` / `Entries` / `Compatible`（`Pct >= 90`）/ `ScanProgress` / `Changed`；启动管线 3/3 阶段用它，`AnimationPanel` 订阅 `Changed`（列表另按 `humanoidMinPct = 80` 即 `Pct >= 80` 过滤，两条判据并存） |
| `BodySliderCatalog` | 读 `wwwroot/data/body-sliders.json` → 滑块键 / 范围 / 默认值交给 ③（**不存显示名**：滑块名住语言包 `mq.slider.<key>`，`MannequinPanel` 用 `L.T("mq.slider." + slider.Key)`，缺键退 key）；`Categories` 给 `(Id, LabelKey)`（`mq.bodyCat.*`，UI 用 `L.T`，Core 不硬编码中文）。细节见下文「`BodySliderCatalog`」。 |
| `CompanionReader` | 伴侣/附带文件读取 |

#### `NpcTable`

读 pak 里 `AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3`（RSZ `via.UserData`）→ 每个 NPC 的 `_CharacterID` / `_Costumes[]._XxxStyle` / `_Appearances[]` 每份外观的「探针名字（`npc.names[].records[]`，按 `appearance` 下标对上；`ParseProbeNames`，同一 NPC 第二份外观也有自己的名字，如 819194497 的 外观 0 科洛维丝 / 外观 1 匹斯提亚）」+ `_HairStyle` + `_Gender` + `_Species` + 体型 `_BodyEdit`（原始条目 `NpcBodyEntry(Hash, Value)`，顺序与重复 key 原样保留、不换算；`BodyEntriesOf`）+ 脸部位置（`FacePositionOf`：hash = `BodySliderCatalog.FacePositionHash`（`body-sliders.json` 的 `Face_General_Face__Up__1__Down`），存在 `_FaceEdit` 里**不在** `_BodyEdit`，没存 = null）。`NpcEntry.Appearances`（`NpcAppearance(Index, Name, Gender, Species, Hair, Body, FacePosition)`）按外观列出，`Name` / `Hair` / `Gender` / `Species` 仍是第一份的便捷值；`CodeName` = 枚举名 `ch3xxxx`（没有头文件时数字 id），外观没真名时显示用；`CostumeData` 里**没有头发 / 性别 / 种族字段**，后三者都只在外观数组里。**性别与种族的值是名字哈希**（`app.Gender`：`Male=2776536455` / `Female=1910070090`；`app.Species`：`Human=2501532887` / `Beastman=3666037007`，来自游戏根 `Enums_Internal.hpp`，`ParseEnumNames` 解析），所以「0=男 1=女」这种下标猜法一律错；读不到就留空。多份外观性别不一致的按第一份显示并计数（实测 6 个）。`NpcCostumeMap.Resolve` 把样式哈希换成 `StyleRow`；名字：每份外观的真名 = 探针 record 的名字（`appearance` 下标对上、不是 `ch3xxxx` 编号）；整只 NPC 的主名 `Name` = 第一份有真名的外观名字，没有就退 `CodeName`（`Enums_Internal.hpp` 的 `app::CharacterID` 枚举名 → 数字 id）。每轮载入读完发 `Loaded`（面板据此刷新）；**只在 `AppHost.LoadGame` 里读**（与样式表同一轮、`Phase=Ready` 之前，`_loadGate` 串行化）——没有「面板首帧按需读」那条路径。游戏根 `Enums_Internal.hpp` 整轮 `Read` 只读一次（`ReadEnumsHpp`，CharacterID / HairStyle / Gender / Species 共用同一份文本）


#### `BodySliderCatalog`

读 `wwwroot/data/body-sliders.json` → 滑块键 / 范围 / 默认值交给 ③。`body-sliders.json` = v2：由 `tools/build-body-sliders-from-edittable.py` 从 pak 的 `EditTable` 源表重建（输入 `res/probe/data/body-edittable/`，带 `source_range`/`drives`/`ui2f`/`inheritBones`/`influence`/`scale_formula`；UI 侧每条带 `min`/`max`（游戏 UI 能拖的范围 = 轨道绿段：身高 160..215、胸部聚拢 0..100、其余 ±100）、`gain{F,M}`（UI ±100 实际走完量程的几成 = 实测Δs/表Δs，取 `docs/data-registry.sqlite` 的 `body_trace_measured` 按骨/轴中位数；身高固定 1；女胸围 F 0.209 / M 0.268）、`range{F,M}`（工具滑块范围 = 内部量程 `source_range` 按 gain/ui2f 折回 UI 向外取整：女胸围 ±479、手臂长度 ±250、身高 140..215、胸聚拢 −100..100）与 `step`（胸部聚拢 0.5，缺省 1）；源表 `EditValueClamp` 不进生成物（数值 120/170/165/110 超内部硬顶 ±100，不是内部值的界）；`genders` 来自源表该性别有没有这条 edit（男性缺 `Core_Torso_Bust__Distance` / `Core_Torso_Bust__Vertical`；脸部位置两性都有）；`drives` 来自源表 `_Children`（Fat_Upper / Arms_Thickness / Legs_Thickness）；共 36 条 / 32 可见；肌肉程度走 `Ch000BodyWeightData` 权重、表里无骨端点、预览没通路 → 不生成）。**数据里不存文案**：32 个可见滑块的显示名唯一来源是 `Language/*.json` 的 `mq.slider.<key>`（14 语言齐全，`tools/lang-audit.py` 校验 en / zh-CN 不缺键），`body-sliders.json` 已无 `label` 字段、生成器 UI 映射也不写名字。滑块 UI（`MannequinPanel` 体型页）：滑条范围 = 当前性别的 `range`、步长 = `step`（`UiSlider` 的 `Step`）；行尾数值框可填（`.mq-num`，回车 / 失焦提交 → `BodySliderMath.Quantize` 按步长对齐并夹到该性别 range，拖滑条与填数字共用 `ApplyBodyValue`）；滑条轨道 `.ui-range--band`（`UiSlider` 的 `BandMin/BandMax` = `slider.Min/Max`）按百分比分色：绿段 = 游戏 UI 能拖的范围、白段 = 超出 UI 量程只有工具能调的可调段（对应内部超过 UI 量程的部分）。换算（`BodySliderMath` 与 `viewer/body-eval.js` 的 `internalOf` 同一口径）：钳到 range → `ui2f` → × `gain[性别]` → 钳到 `source_range`；`ratio` 仍按 `source_range` 分段归一（女胸围 UI 100 → 内部 20.9 → ratio 0.209；UI 479 → 内部 100 → ratio 1）。姿势模块已整套删除（`PosePanel` 组件、滑块目录、3D additive 层、`pose-sliders.json` 数据、`ViewerPrefs.Pose` 都没了）


### 流程（启动时一次性）

```
SteamLocator / 设置里的游戏目录
        │
        ├─ 路径清单：data/dd2.list → 游戏目录 → 内置 res/paths/dd2.list.gz（离线，不联网）
        ▼
GameFiles.Load(gameDir, includeMods)
        ├─ EnumeratePaks → 逐个打开 .pak → 读 MANIFEST
        └─ 建 name → FileRef 索引（含 natives/ 散文件覆盖）
        ▼
StylesBuilder.Build(files, gameDir)
        ├─ 读样式表（名称哈希 + 槽位 + 掩码 + 额外字段）
        └─ 合并 mme 数据库 / 散文件影响 → present 位图
        ▼
AppHost.Snapshot = StyleSnapshot（不可变）
```

### 数据结构

```csharp
record FileRef(string Name, string Path, string Kind, PakFile Pak, PakEntry Entry);

StyleRow { Style, Category, Gender, Number, Item,
           Parts: Dictionary<string, PartSlots>, Extra }
PartSlots { MeshId, SkinId, SubMeshId, SubSkinId, PartsEnable, SubPartsEnable,
            UseChain, UseGpuCloth, UseShellFur, SubUseChain, SubUseGpuCloth, SubUseShellFur }   // Count = 12
```

### 契约

- **只读**：不接受 UI 参数改数据；`StyleSnapshot` 建好即不可变。
- **缺就报缺**：找不到文件/字段写 `LastLoadError` / `GameFiles.Error`，不猜默认值。
- `natives/` 散文件覆盖同名 pak 内容；`includeMods` 决定是否并进来。
- **同名 mdf2 由皮肤壳裁决**：同一个材质表名在包里可能有两份（通用件 `_kit` 那份与角色专属
  `ch28_000` 那份，实测 16 个、900~903 系列）。名字索引是 `name → 一条`，
  后写覆盖前写，胜者取决于 pak 条目顺序 —— 读到角色变体那份时，网格引用与表里材质名零交集
  （症状：3D 里一片紫色裸金属，`applyMaterials` 走到 `applyBareMetal`）。现在 `GameFiles.Read` /
  `PathOf` 命中 `_dupKeys`（同 key 且路径不同）时先读皮肤壳
  `AppSystem/CharaEdit/ch000/Parts/<cat>/skin/<name>.pfb` 里明文写的 mdf2 路径、按那条路径取文件；
  壳缺失时退回 `_kit` 优先（`PartShells.PreferKitOverCh`）。壳里是 UTF-16LE 明文，
  **不许调 `PfbBuilder.ReadNames`**（要解 49 MB 类型库，这是读材质表的热路径）。
  读数：`helm_900_m` 修前 3 条 `hl_502_*`、修后 8 条 `hl_900_*` / `hl_507_*`；
  `/api/materials?mesh=helm_900_f` 候选首位从 `helm_201_m_00 3/8` 变 `helm_900_m 8/8`。

### 扩展点

- 新格式：加一个 `XxxReader` + 在 `GameFiles` 登记 kind，不动 `StylesBuilder` 主流程。
- 新数据源：进 `StylesBuilder.Build`，产物仍是 `DataPayload`。

### 坑

- **探针的四类（Helm/Mantle/Facewear/Underwear）把开关 Boolean 写成字符串 `"true"` / `"false"`**：
  `StylesBuilder` 槽 6~11 一律走同一个 `GetBool`（认 JSON 布尔也认字符串 `"true"`），别当未知值落 `"U"`。
  落了会同时出两个毛病：开关按钮显示关（实际数据是 `"true"`）、点回去写 `"0"` 跟原件 `"U"` 不等 →
  差异一直留一条 `_UseChain: false`（断言 `probe.switch.*`；Tops/Pants 那条本来就走 `GetBool`）。
- 未装载完时 `Read` 返回 null；UI 要区分「没这文件」和「还没加载完」（看 `AppHost.LoadState`）。
- 排查「改了没生效」先看 `SourceOf(name, kind)`：可能是另一只 pak 或散文件赢了。

---

## 4. ② 数据编辑（工作副本 / Diff / 落盘）

### 职责

把只读快照复制成**工作副本**，承接全部改动，算出**差异**并持久化。
它是全程序唯一可写的数据面。

### 内部结构

| 类型 | 干什么 |
|---|---|
| `WorkspaceState` | 编辑态核心：`Select(row)`、`SelectPart`、`SetSlot(part, slot, value)`、`ApplyBatch(changes) → (Count, Saved)`、`SetEx…（`Silence(flushOnDispose?)`：作用域内 `NotifyChanged` 只记 pending；`Silence(false)` 期间所有 `Changed` 被压住、由 `AppState` 样式命令改完统一提交 `AppState.Changed(StyleDoc)`；`Silence(true)` 释放时补发一次；直接调 `WorkspaceState` 仍照旧发一次 `Changed`）。细节见下文「`WorkspaceState`」。 |
| `NpcEditStore` | `data/npc-edits.json` 落盘（`Core/Editing/NpcEditStore.cs`）：`Load/Save`、`FilePath`、`LastError` / `LastBackupPath` / `LoadWarning`；`NpcEditsPayload`（`version` + `costumes` / `hair` / `body` 三张已应用表，null 意义保真）；**原子写**（`AtomicFile`（`Core/AtomicFile.cs`：`WriteText/WriteBytes/WriteJson/Commit/Discard` + `BackupText` 统一损坏/高版本备份命名 `.tag-backup-时间.json`）
| `EditStore` | 落盘：`Load/Save/Collect/Apply`、`FilePath`、`LastError`；**原子写**（只经 `AtomicFile`，见 §19.2）；`Save` 返回 bool，失败不抛；`Load` 按 `EditsPayload.CurrentVersion` 校验——更高版本只备份不载入（`LoadWarning` / `LastBackupPath`），更旧版本走 `Migrate` 并留备份，**JSON 解析失败也先原样备份（`LoadWarning = "corrupt"`、`LastBackupPath`）再当空表**，不静默丢；顶栏 `action.editsCorrupt` 提示 |
| `StyleDiff` | 唯一比对实现：`Diff(...)`、`NumOrStr`、`EditedCount`；额外字段用 `ExtraPrefix = "#x#"` 区分 |
| `ExtraFields` | 额外字段（掩码 / 枚举）的字段定义与分组 |
| `StyleFilter` | 唯一筛选谓词：`StyleFilterState(Category, Part, Gender)` + `MatchRow`（网格）/ `MatchRef`（批量扫描）+ `MatchEditFilter`（状态，转 `EditFilterRules.Match`） |
| `EditFilter` / `EditFilterRules` | 左栏三张列表「状态」下拉的三态（`None` 不筛选 / `Edited` 已修改 / `Editing` 编辑中）+ 唯一判定 `Match(EditFilter, isEdited, isDraft)`；两个非空值和行上两枚徽标同口径（已落盘 / 未保存草稿），列表只喂值 |
| `BatchReplace` / `BatchSession` | 批量：源/目标、命中集、计划、执行；第2批起状态 / 计划 / 应用逻辑全在 `Web/State/AppState.Batch.cs`（AppState Batch 切片），`BatchSession`（`Web/BatchSession.cs`）退成薄视图转发；静态纯函数 `NavSpace` / `PosOfId` 转调 AppState |
| `MeshGroupSurgery` | 网格分组手术（「网格修改」页的落盘核心）：`ReadTree(bytes, path)` 读 LOD0 的组 → submesh → 连通块（三角形共用顶点 union-find，…。细节见下文「`MeshGroupSurgery`」。 |
| `NpcPresetEdit` | NPC 预设写回（`Core/Editing/NpcPresetEdit.cs`，纯逻辑）：`Apply(original, edits, hairValues)` → 把 `EditDataTable_Npc.user.3` 里目标 NPC 目标套的分类字段 + 外观级 `_HairStyle` + 外观体型 / 脸部 `_BodyEdit` / `_FaceEdit`（`NpcEdit.Hairs` = `NpcHairEdit(外观下标, 发型名)`，`hairValues` = `NpcTable.HairStyleValues`；`NpcEdit.Appearances` = `NpcAppearanceEdit(外观下标, Field, NpcValueEdit(Hash, 内部 s16 值))`）就地补丁后读回自证（**`SnapshotAll` 每轮整表只扫一遍**同时取槽位 / 头发 / 体型三份值，读回用 `SameAfterPlan` 按计划对账，不再三份快照各扫一遍、也不复制整份期望表）。细节见下文「`NpcPresetEdit`」。 |
| `NpcDraftHistory` | NPC编辑 草稿步历史（`Core/Editing/NpcDraftHistory.cs`，纯逻辑）：按 (NPC, 套) 各存一份 undo / redo 栈，纯内存；一步 = `RecordSlots(before, after)`（改一个槽 / 克隆套用）、`RecordBody(before, after)`（体型滑块）或 `RecordHair(before, after)`（头发，外观级，挂当前套的栈）；快照 `NpcDraftSnapshot(Slots?, Body?, HairChanged, Hair)` 深拷贝；同值不记步、新步清 redo；`StepCount` / `CanUndo` / `CanRedo` / `TryUndo` / `TryRedo` / `Clear(npcId, costume)`（只清当前套）/ `ClearNpc(npcId)`（清该 NPC 各套，角色面板 应用 / 取消 / 恢复 用）/ `ClearAll()` |

#### `WorkspaceState`

徽标判定：`IsDraft(row)`（草稿未保存 = `_working` ≠ `_applied`）→ 左栏「编辑中」；`IsSavedEdit(row)`（已落盘 = `_applied` ≠ 原件）→ 左栏「已修改」；`IsEdited(row)` 仍是粗略口径（working ≠ 原件，含草稿），底栏计数、修改管理、导出候选继续用它；左栏「状态」下拉的「已修改」「编辑中」分别吃 `IsSavedEdit` / `IsDraft`（与两枚徽标同口径，判定走 `EditFilterRules.Match`）。`DraftVersion` 草稿/落盘每变一次 +1（列表刷新信号）。

编辑态核心：`Select(row)`、`SelectPart`、`SetSlot(part, slot, value)`、`ApplyBatch(changes)`、`SetExtra*` 全家（`ExtraRaw` / `ExtraGroups` / `ExtraMaskValue` / `ExtraBitChecked` / `SetExtraBitHidden` / `SetExtraMaskBits` / `SetExtraMask` / `SetExtraEnum` / `ResetExtra`）、掩码编辑（`MaskRaw(sub)` / `SetMask(sub, …)` / `ToggleMaskBit(gid, on, sub)` / `SetMaskBits(gids, on, sub)` / `ResetMask(sub)` / `IsMaskBitOn(gid, sub)` —— `sub=false` 读写槽 4 `PartsEnable`，`true` 读写槽 5 `SubPartsEnable`；**没有主/子切换模式**）、`HideWholePart` / `UnhidePart`、`ResetSelected`、`ResetAll`、`OriginalOf`、`DiffOf`、`CurrentExport` / `CurrentDiff` / `ExportEntries` / `EditedCount`、`NameOf/IdOf`、`TryParseMask`、锁（`IsLocked` / `RefreshLocks` / `ReloadLocks` / `LocksVersion`）、落盘（`SaveEdits` / `FlushEdits` / `DiscardPendingEdits`）、落盘状态（`SaveError` / `SaveStateChanged`）


#### `MeshGroupSurgery`

网格分组手术（「网格修改」页的落盘核心）：`ReadTree(bytes, path)` 读 LOD0 的组 → submesh → 连通块（三角形共用顶点 union-find，号按最小顶点号排）；`Apply(bytes, path, plan)` 按目标树整段重排顶点/索引缓冲并重建组与 submesh（拆/并/换组/删空 submesh 都是同一次重排）；多 LOD 时先按组 + 几何把 LODk 的 submesh 配到 LOD0（`MatchLodSubmeshes` / `LodSubmeshShape`：同 gid 内按包围盒中心 + 对角线长配，粗模删掉的小件记 -1、本 LOD 不给几何；材质号不参与；粗模比 LOD0 多或出现 LOD0 没有的组号才回 `lod_submesh_unmatched`），再把 LODk 连通块按「质心最近三角形投票」多数归边映射到 LOD0 连通块；写后读回，三角形位置签名多重集必须逐条相同才交字节。纯逻辑 `ComponentLabels` / `MapCoarseComponents` / `ValidatePlan` / `MatchLodSubmeshes` 有测试断言（`comp.*` / `lodmap.*` / `plan.*` / `lodmatch.*`）


#### `NpcPresetEdit`

NPC 预设写回（`Core/Editing/NpcPresetEdit.cs`，纯逻辑）：`Apply(original, edits)` → 把 `EditDataTable_Npc.user.3` 里目标 NPC 目标套的分类字段（`NpcEdit(NpcId, CostumeIndex(1 起), Styles：分类→样式名，null/空 = 不穿写 0)`，分类名 = `NpcTable.SlotFields` 的 `Category`，值 = `StylesBuilder.HashName`）**就地改 4 字节**；`NpcEdit.Hairs` = 外观级头发改动（`NpcHairEdit(AppearanceIndex 0 起, Style = 发型网格名；null/空 = 写 0)`）→ 写 `_Appearances[AppearanceIndex]._HairStyle`（`app.HairStyle` 枚举值，经 `hairValues` 把网格名反查成枚举值；未知名字回 `unknown_hair`、外观下标越界回 `appearance_out_of_range`；清空写 0 不需要枚举表）——头发和槽位同一批就地补丁 + 同一趟读回自证（`SnapshotAll` 整表一遍取槽位 / 头发 / 体型脸部三份值，读回再一遍，`SameAfterPlan` 逐 NPC / 套 / 外观对账：除计划格外逐值等于原表、计划格等于新值）。`NpcEdit.Appearances` = 体型 / 脸部改动：`NpcAppearanceEdit(外观下标 0 起, Field ∈ {`_BodyEdit`, `_FaceEdit`}, NpcValueEdit(Hash, 内部 s16 值))`——字段是 `u32 count` + 每项 8 字节 `{u32 _EditKeyHash; s16 _Value; 2B pad}` 的内联数组：已有 hash（**同一 hash 的重复条目全部**——原表实测有重复 key、读侧按最后一条生效；4.2.0.0 表 1576 份外观实测：`_BodyEdit` 7 份有重复 / 163 组 163 条多余，`_FaceEdit` 10 份有重复 / 258 组 533 条多余 / 单 hash 最多重复 165 条）改 `_Value`、没有的 hash 按稀疏规则追加到尾部（不删条目、不改已有顺序），写前先核对旧 count 与旧条目字节，条目数变了按偏移从高到低整段替换（count + 新条目块，后面的字节整体平移）；值夹到 s16 范围。定位：`NpcTable.ReadTable` 解析后按 `InstanceList` 顺序复放 `ReadRszField` 取字段的绝对文件偏移（要求 `Index == position`）→ 该处 4 字节必须等于解析出的旧值 → 只改这 4 字节 → 读回重解析，逐格等于「原值 + 计划改动」才交字节。错误码 `nothing_to_edit` / `rsz_library_missing` / `table_read_failed` / `npc_not_found` / `costume_out_of_range` / `unknown_category` / `field_not_found` / `locate_mismatch` / `verify_failed`；新值 == 旧值算没改（`Changed` 不计数，全没改就回原样字节）。**不许改成 `UserFile.WriteTo` 整份写回**：那会把实例信息表的类 CRC 换成内置类型库那份（`CostumeData` / `AppearanceData` / `EditDataTable.Data` 等 19/20 个类对不上，数据负载本身逐字节相同），进游戏全身乱（实测）；就地补丁不碰 CRC / 头部，实测游戏认（科洛维丝两套 `Tops_2104`/`Tops_2065` → `Tops_001` 后衣服变了）。测试断言 `npcPreset.*`（离线迷你表 fixture：读回 / 单字段 / 两套 / 两分类 / 清空 / no-op / 各错误码）与 `npcBodyWrite.dup*`（重复 key fixture：同 hash 多条一起改、条数不变）


### 流程

```
EditStore.Load() ──(重开)──▶ 工作副本 Apply
        │
UI 改值 → WorkspaceState.SetSlot / SetExtra*
        │        └─ 只改工作副本那一行，原件不动
        ├─ StyleDiff.Diff → DiffOf(row)
        └─ Changed 事件 → UI 重绘（列表 / 字段面板 / 3D 推一次）
        ▼
WorkspaceState.SaveNow()          ← 每次「保存 / 复原 / 批量执行 / 网格手术补掩码 / 修改管理」立即整份写
        └─ 失败：SaveError + SaveStateChanged → 顶栏 tb-hint 显示 action.saveFailed；下次写成功自动收掉
```

### 数据结构

```csharp
EditsPayload { Version = 1, … }                                  // edits.json
record ExportEntry(StyleRow Row, Dictionary<string, object?> Diff);
```

### 契约

- **不许改 `AppHost.Snapshot`**；读原件只经 `OriginalOf(row)`。
- **所有写都走 `WorkspaceState`**（它负责 `Changed` 与 Diff 失效）；绕过它直接写行，UI 与导出都会不同步。
- 判定逻辑（筛选 / 比对）只在这层，UI 不许复制。
- **批量三筛一次落地**：`BatchSession.ApplyFilter(filter)` 一次收三个值，先校验「部位属于所选分类」
  再统一 `NormalizeSelection`。分成 `SetCategory` / `SetPart` / `SetGender` 三次调，后一次会用旧快照
  把前一次改写回去（选裤子又被上衣部位拽回上衣）。
- **批量默认全空**：进入批量不自动挑组件（`SrcId` 为空，三筛空 = 全部；`UiFilterBar BlankAll` → 框里灰字占位 装备槽 / 网格槽 / 性别，不筛选；恢复未完成会话时保留上次筛选；选源组件后 `AdoptSelection` 自动套用该组件的分类/部位/性别）；组件只从当前筛选的候选集里选，
  点中组件之后才由 `AdoptSelection` 把分类 / 部位 / 性别回写成它自己的。筛选是意图，组件是结果，不能反过来。
- **批量要等数据定稿才让进**：判据只有一处 `BatchSession.CanEnter` = `Phase == Ready` 且行集非空。
  载入中 / 重建库 / 换目录时按钮灰着、标题落到 `list.notReady`——那时进去只会建出一个 0 行会话
  （还会把 0 行当基线记下），症状就是「列表空的，退出来再进才行」。
  进批量以后行集又变了（重载、MOD 切换、换目录）：三个列表的 getter 走同一条 `EnsureFreshItems`，
  戳变了就重扫重建、勾选清空，不用退出重进。
- **源 / 目标 / 勾选全是用户输入**：目标选完源也不自动挑、左侧样式行**默认全不勾**
  （`On = false`，勾哪些由用户决定）。少一个输入就少一次「不知道它替我选了什么」：
  没有目标 `CurrentPlan()` 返回空、执行按钮禁用；没有勾选同样禁用。

  **3D 看什么：一份数据、三条策略、岛只套用**。数据只有 `PreviewSpec`（`Core/Preview/PreviewSpec`）：
  一组网格 `Parts` + 每件自己的掩码 + `Focus`（当前组件所在部位）+ 角标；`PreviewPart` 带 `Style`（所属样式名，
  3D 高亮按它收窄到当前项）。
  **三条策略互不共用、都住在 `Core/Preview/`**：样式编辑（装备修改页）= `EditorPreview.Build`（**整行全部位** + `Focus`；主件与子件**同时**预览，不再有主/子模式、也没有「主件显示子件」开关）；网格编辑 = `FileEditPreview.Build`（**只画绑定的那一张网格**，`Focus` = 它的部位；有样式上下文取该槽位本侧材质（槽 1/槽 3），网格列表来的无上下文时材质走 `MeshMaterials.Resolve(...).BestMdf2`；**掩码恒留空 = 全 gid 可见**，样式槽 4/槽 5 的 `PartsEnable` 不能锁住网格编辑页）；批量页 = `BatchPreview.Build`（**当前焦点那一份**：组件 1 条 / 装备全部位，`Focus` 为空；子件有槽位就常显）；
  Web 侧只有一段把会话态翻成 `BatchPreviewRequest` 的薄代码，`BatchSession.Preview` 仍是出口。
  以前两页共用一条路，批量页的 spec 从编辑页那条路里分出来，谁的判断一漂就是「网格取自这一行、材质取自那一行」。
  **不要整类换一个网格**：`MannequinState.PreviewComponent` / `Request.OverrideCategory|OverrideMesh`
  已经不在了。留着它 = 同一条网格被两条路各放一次（`Pants|pants_001_lg_f|lg|current` 又有一条
  `Pants|pants_001_lg_f|null|mannequin`），画面上就是「莫名多出一条裤子」。组件的材质 / 组勾选 / 掩码
  全部走 spec → `SetPreviewParts`，没有第二个入口。
  **装配只有一条路**：永远走角色骨树（`island:showMannequin`），不存在「浮空画」分支——那是坐标错的根源。
  `payload.visible` 只决定「头身发 + 6 槽件」显示与否；`current` 件按 `Focus` 走（开假人 = 整件/单网格全显示，关假人 = 只显示焦点部位，其余 `current` 部位做幽灵白膜，见 §5「3D 高亮与幽灵件」）。
  **NPC 编辑 + 假人显示不套覆盖**：NPC 列表开着装备修改页（`Context.IsNpcEquipOpen`）且假人显示中 → `SetPreviewParts(null, null)`
  （`ViewerPanel.NpcSuitOverrides`），3D 只按 NPC 套装槽装配 —— 覆盖按 `分类|部位` 把正在编辑那一类的槽件整条顶掉，
  槽位下拉（下披风 / 换上衣）改了 3D 不动；中栏改那件仍即时可见（NPC 槽解析走工作副本）。假人隐藏时仍走覆盖（单件预览）；
  模拟 / 样式列表 / 批量照旧覆盖。错误示范：NPC 编辑里也把 `EditorPreview` 当覆盖塞给假人 → 编辑披风时把披风下了 3D 还有披风、换同分类装备不跟预览。
  **编辑页那件 = 假人槽那件**（这条是上面那条不套覆盖的前提）：角色面板「编辑」/ 展开区点装备名 → 先把这件写进当前 NPC 当前套草稿
  （`Preset.SetSlot` → 同步假人槽）；编辑中换槽 / 切套 / 撤销后 `MannequinPanel.FollowNpcEquip` 把中栏换开新槽那件（槽清空 / 解析不到就关编辑页）——
  两件不同一 3D 画的是槽里那件，中栏改什么都看不见。**克隆预览只在克隆页有效**：离开克隆页 / 切出 NPC编辑 / 换或取消 NPC →
  `Preset.ClearClonePreview()` 丢套装来源 + 体型来源，假人回到当前 NPC 草稿。错误示范：克隆页选了来源（乌利卡）后切到装备页不清 →
  3D 一直穿乌利卡全套，标题 / 下拉还是科洛维丝，点 Tops「编辑」开的是科洛维丝的 `Tops_2104` 却改不到 3D 的 `Tops_3060`。
  实测读数见 `data-registry` 的 `ui_scene_readings` 表（编辑页假人关 `pants_001_lg_f`；开假人 57 网格；批量无 focus 两件 26 组）。
  `__dd2Island.previewMode()` 给读数（`component` / `equipment`），这条规格靠它断言。
  两栏装各行不同：**原装备行 = 这件装备原样**；**目标装备行 = 这件装备、该部位已换成目标组件**
  （其余部位仍是这件自己的）。实测（假人关）组件 / 原装备行 / 目标装备行的组数与三角面见 `ui_scene_readings` 表。

  
- **骨树的生命周期 = 一组网格**：`character.js` 的骨树跨 push 复用（只在性别变化时重建），但**网格集合变了必须整树重建** ——
  换第三方件后，旧件的同名骨（`Hair_A_0` 这类，rest 与新件完全不同）还留在树里，新件的同名骨就会被「复用」成旧件的休息姿势，
  顶点跟着错骨跑（头发糊脸、辫子朝上，而且结果随切换顺序变化）。判据：连换发型时 `inspectSkeleton().bones` 不再一路涨
  （修前 394→433、`conflictRest` 8→37；修后 `hair_026` 稳定 424、`conflictRest` 回到 8）。
- **清空网格就把材质一起清**：`SetSlot(part, 0|2, "0")` 时同一部位的材质槽（1 / 3）一起写 `"0"` ——
  网格没了、材质表还挂着，面板上就会显示上一件的材质（用户报「清空网格后材质还是之前那个」）。
  「这一槽算不算空」的判据只有一处 `PartSlots.IsEmpty`（空串 / `"0"`），面板与 `SetSlot` 都调它。
- **换网格就把掩码设成全开**：`SetSlot(part, 0|2, 非空)` 时同一部位的掩码槽（4 / 5）写 `-1`（`ulong` 全 1）
  —— 旧掩码按旧网格的组序号写，照搬常一位都不沾 → 3D 整件不渲染；用户口径「换网格的时候，默认设置掩码全开」，
  要收哪些组由用户再勾（全开时进制显示 `0xffffffffffffffff`）。伴生槽规则只有一处
  `WorkspaceState.ApplySlotSideEffects`（清空网格→材质清 `"0"` 也在里面），测试 `slots.mesh.mask-all-on`。
- **槽位空 ≠ 没改**：把某个网格选成「不穿」存的是 `MeshId = "0"`。参数层**不能把这些空槽过滤掉** ——
  过滤掉 = 这一大类没人接管，假人自己的槽件继续穿着（用户报「改不穿裤子，裤子还穿着」）。
  空槽也要出一条 `PreviewPart(Mesh: "")`，装配层据此「跳过槽件 + 不放覆盖件」= 真的是空的。
- **选中即预览**：`SelectSource` / `SelectTarget` 只改会话态（`SrcId` / `DstId` + `SetHighlight`）并 `Changed?.Invoke()`，
  出图统一由 `ViewerPanel` 的 push 走 `Batch.Preview` —— 假人模式不用再点一次选择框；
  选中侧的高亮（`.bp-pick.hl`）与 3D 永远是同一个对象。
- **材质表不许猜**：默认材质取自样式槽位（`BatchSession.PrimaryMaterial` → refs 指向的样式 slot1）；
  裸网格才扫候选。候选与下拉都只经 `MeshMaterials.Resolve`（网格自己的材质名 → 候选 mdf2，
  顺序按 `MeshMaterials.PartnerCounts` 的配对次数）。编辑页换网格自动填材质（`PartFields`）同样只按服务端候选顺序取第一条全覆盖的、没有就第一条 `Hit>0` 的（`MeshMaterials.IsFullCoverage`）；旧的 `MeshLookup.PickMaterial`（按名字前缀 / 性别后缀打分）已删。
- **落盘失败必须可见**：`SaveNow()` 返回 false 时 `SaveError` 非空 + 发 `SaveStateChanged`，`TopBar` 把 `action.saveFailed` 写进 `tb-hint`，并显示「重试保存」按钮（`action.retrySave`：只重试仍报错的那份——edits 走 `SaveNow()`，NPC 走 `NpcPreset.RetrySave()`）；不许 catch 掉当成功。没有定时器/关窗兜底重试——失败就留 `SaveError`，下次保存成功自动清掉。调用方必须看返回值：`WorkspaceState.ApplyBatch` 返回 `(Count, Saved)`，`BatchSession.Apply` 落盘失败时 `StatusKey = batch.saveFailed`（不报 `batch.applied`）；`SetPartMaskBits` 返回 `bool?`（null = 没改动 / true = 已改已落盘 / false = 已改未落盘），`FileEditState.Apply` 收到 false 时返回 `save_failed` 且**不** `ForgetMesh`（草稿留着可重试）。
- **版本不认识就不覆盖**：`edits.json` 的 `version` 高于本程序 → 原样备份成 `edits.json.v<n>-backup-<时间>.json`、本次不载入（顶栏给提示），绝不写空表盖掉它。
- **「看原始外观」只切 3D 的数据来源**：装备修改页头部「对照」按钮 = `WorkspaceState.ShowOriginal`
  （两态 `.on`，没有改动时禁用）。为 true 时 `EditorPreview.Build` 拿 `OriginalOf(row)` 那行的槽位
  （网格 / 材质表 / 掩码 / 子件全取原件），正在编的 `maskRaw` 不参与；**字段面板 / 列表 / 差异 / 导出照旧吃工作副本**，
  所以面板上的值不会跟着跳。换选另一件装备、重载数据、`ResetSelected` / `ResetAll` 之后自动收回 false
  （那时原件 == 改后，留着只会让按钮卡在按不动的选中态）；原件查不到退回工作副本，不画空人。
  断言 `preview.original.*`。
- **重载**：`WorkspaceState` 只在 `StylesChanged`（定稿）里重建工作副本；一切编辑在「保存 / 复原 / 执行」时已立即整份写盘（`SaveNow()`）。

### 扩展点

- 新可编辑字段：`WorkspaceState.SetXxx` + `PartSlots`/`ExtraFields` 定义 + `StyleDiff` 认得它。
- 新批量策略：`BatchReplace` 里加计划生成，不动 `Packer`。

### 坑

- `ResetAll()` 是**全局**还原（所有样式回原件），不是「撤销上一批」；修改管理的 `ResetRows(rows)` 是按行还原，同样立即落盘 `edits.json`。UI 入口统一走 `EditorContext.ResetAll()` / `ResetRows(rows)`（→ `AppState.ResetStyleAll` / `ResetStyleRows` 静默调工作区后一次 `StyleDoc` 提交），不直接写 `WorkspaceState`。
- 掩码是 64 位，解析用 `TryParseMask`，别自己 `Convert.ToUInt64`。
- 落盘只有一个同步入口 `SaveNow()`（整份写）；失败只记 `SaveError` + 发 `SaveStateChanged`，不假装成功。
- **NPC 表（`EditDataTable_Npc.user.3`）只许就地补丁、不许 REE-Lib 整份写回**：`UserFile.WriteTo` 把实例信息表（`typeId + crc`）的 CRC 列换成内置类型库那份——随包 `res/rsz/rsz_template.json.gz` 与上游 `REE-Lib-Resources` 的 dd2 库同一份、比当前游戏旧（实例条数、CRC 对不上的类数与示例见 `data-registry` 的「NPC表-实例信息表」「旧类型库-CRC对照」）；数据负载 5.19 MB 重写后与原文件逐字节相同（只差补丁的 8 字节），所以「读回一致」拦不住——进游戏症状是**全身衣服乱**。就地 4 字节补丁不碰 CRC、头部只差 REE-Lib 对齐的 4 字节也不碰，实测游戏读松散文件生效（`DD2PakBridge.log` 的 `loose: natives/STM/AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3`）。要整份写回得先把那 20 个类的 `crc` 改成游戏文件里的值（或等上游出新库），且旧安装的 `data/rsz_template.json` 缓存会盖过换了的新 gz（`BundledGz.EnsureExtracted` 的 `LooksValid` 不看版本）
- **NPC 体型（`EditDataTable_Npc.user.3` → `_Appearances[]._BodyEdit`）结构、补丁法与实测（已接入：`NpcPresetEdit` 的 `NpcEdit.Appearances` / `NpcAppearanceEdit`）**：
  - 字段：`app.charaedit.ch000.AppearanceData._BodyEdit`（行 132，`Struct` 数组）；数组前 1 个 `u32` count，元素 `app.CharacterEditDefine.EditValueData { u32 _EditKeyHash; s16 _Value; 2B 填充 }`，**步长 8 字节**。**稀疏**：只存非默认的滑块（科洛维丝原 11 条 / 匹斯提亚 29 条 / 上限 35 个身体 edit key，不含脸部表那条）；缺键 = 中性（身高 180、其余 0）。
  - `_Value` 是**游戏内部值**（身高 140~215、其余 ±100）：UI 值 ↔ 内部值 = `gain[性别] · ui2f(ui)`（`ui2f` 腰高 / 胸部聚拢 / 脸部位置为 `[-1,0]` 纯取反，其余恒等；`gain` = UI ±100 实际走完量程的几成，实测 `body_trace_measured` 中位数：女胸围 0.209 → 工具 ±479；身高 gain 1，UI=内部）；`FusionValue._Ratio` 是滑条刻度层读数（女胸围 UI 100 → 1.0），落骨实测（女胸围整段 Δs_y≈0.347 vs 源表端点 Δ 1.708 = 0.209 倍）才是实际乘的 gain；换算与步长对齐走 `BodySliderMath`（`UiToInternal` / `InternalToUi` / `Quantize`，和 `body-eval.js` 同一公式，性别参数决定 gain/range）；性别取该 appearance 的 `_Gender`（`1910070090`=女 / `2776536455`=男）。
  - 定位：与 `NpcPresetEdit` 同法（`InstanceList` 顺序复放 `ReadRszField` 求字段绝对偏移，要求 `Index == position`）。数组元素**不是** RSZ 实例（`Index=-2`，不计入 `InstanceList` / 实例信息表），所以改值可 2 字节原地；**增/删条目只改 count 并把数组后数据整体平移**（每增 1 条 +8 字节），RSZ 头不存文件大小、实例信息表 CRC 不动 —— 与「整份 WriteTo 会换 CRC」那条禁令无关。
  - 必须按 **`(NPC id, appearance 下标)`** 定位：一个 `EditDataTable.Data` 行（`_CharacterID`）可含多个 `_Appearances`（如 819194497 = appearance 0 科洛维丝 + appearance 1 匹斯提亚；1055 个 id 装 1142 个名字），改一个外观不能碰同 id 的别套。
  - 校验：REE-Lib 重解析 → 全 NPC 逐值快照（仅目标外观变）→ 数组后尾部字节（该例 3.6 MB）逐字节一致。
  - 实测（松散文件 `natives/STM/AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3`）：科洛维丝 appearance 0 由 11 条扩成 33 条（可见 31 条取内部最大：身高 215、腰高 −100、胸聚拢 −100、胸围 60、其余 100；被「上半身幅度」驱动的 `General_Fat_Upper_Mass`/`_Subcutaneous` 也 100；隐藏的 `Height__Adjust`/`Fat_Upper__Adjust` 不写）→ 进游戏生效（用户确认）。改动前备份在 scratch `npc-body-probe\EditDataTable_Npc.user.3.orig`。

---

## 5. ③ 3D 计算（几何 · 骨骼 · 材质 · 体型 · 物理）

### 职责

把「当前选择 + 当前改值」算成可渲染对象：几何、骨树与蒙皮、材质贴图、体型偏移、挂件物理。
**只算不画**：不碰 `root`、不写导出、不读 DOM。

### 内部结构

C# 侧（决定「要什么」）：

| 类型 | 干什么 |
|---|---|
| `SceneAssembler` | `Core/Scene/SceneAssembler.cs`；`Assemble(Request)` → `MannequinPayload`；持有 `Categories` / `PartsByCategory`；纯函数。`_gidCache` 绑 `AppHost.LoadGeneration`（换代自动清，`ClearGidCache` 仍给网格手术用） |
| `SceneAssembler.Request` | `(Gender, Slots, Hair, OnlyStyle, OnlyCategory, OverrideParts, Visible, HideGear, FocusPart)`；`OverrideParts` = **按部位的覆盖清单**（`OverridePart(Mesh, Mdf, Mask, Sub, SubMdf)`；旧的 `OverrideMdf` / `OverrideMask` 死字段已删），`Visible` = 假人本体（头身发 + 6 槽件）是否显示，`HideGear` = 隐藏外观（不装配七槽件与 `OverrideParts` 覆盖，部位表 6 个装备大类全 ×，body / head / hair 照常），`FocusPart` = 编辑页当前网格；全部由 `Web/MannequinState.BuildPayload` 填。`OverrideParts` 沿参数传递（`Assemble` → `AddStyleMeshes` / `OverriddenCategories` / `PartTable`），**不存在实例字段**（单例并发装配不串） |
| `SceneAssembler.BuildMesh`（内部） | 单件参数：`Name/Mdf/Tag/Style/Part/Sub/Alts/EnableMask/AlwaysVisible/Gids` + `HideHair/HideMasks/HidesWholeWhenNoGid/IsHair` |
| `UnderwearRule` | `Core/Scene/UnderwearRule.cs`；内衣按部位显隐：有上衣藏上半（gid 1）、有裤子藏下半（gid 0），槽位与覆盖部位都算穿着（见 §5 契约） |
| `MannequinPayload` / `MannequinMeshPayload` / `MannequinPart` | 跨进程 DTO（`Core/Scene/ScenePayload.cs`，见下） |
| `Fixtures` | 测试夹具 A/B/C（`/api/debug/fixture`），端点**只在 `--headless` 注册**，无人干预下稳定断言 |
| `BatchPreview` | `Core/Preview/BatchPreview.cs`；`Build(request, labels, nameOf)` → `PreviewSpec?`（子件有槽位就常显，不再有 `showSubMesh` 开关）——批量页「当前装备」策略（原 `BatchSession.CurrentEquipment` 的私有实现），与 `EditorPreview` 并排；请求记录 `BatchPreviewRequest` 只带数据，不认识 Blazor |

「当前装备」里按部位覆盖这一件走 `OverrideParts`（不再有整份 `OverrideMdf` / `OverrideMask`）。**假人在不在只看 `Mannequin.Visible`，不看 `PreviewSpec.Mode`**：`ViewerPanel.BuildDesired` 对批量一律取 `Batch.Preview`（组件行 / 装备行、源 / 目标都一样），不要再按 `Mode` 把目标装备行排除出去，否则选了目标装备假人就整个消失（用户报「假人弹不出来」）。

JS 侧（决定「怎么建」）：

| 文件 | 干什么 |
|---|---|
| `viewer/mesh.js` | `buildGeometry` / `assemblePreview` / `fetchMeshData` / `registerGroups` —— 造 `THREE.Group` |
| `viewer/character.js` | 唯一骨树 + skin 全局重映射（跨 `showMannequin` 复用） |
| `viewer/mesh.js:applyMaterials` | **材质注入唯一出口**：albedo / normal / MaskMap / mdf2.BaseColor / 无 albedo 的金属兜底 / 假人皮肤与眼睛（`skinMdfOf()` 把 `*_000_<f\|m>[_mannequin]` 回退到 `*_200_<f\|m>`，按材质名逐条取 `AlbedoMap`/`BaseMap`）/ 睫毛掩码 / 全局贴图开关。单件预览与假人都走它 |
| `viewer/body-eval.js` | **体型求值器（纯函数：不 import THREE / 不碰 DOM / 不 fetch）**：`internalOf`（钳到 range → `ui2f` → × gain）→ `rati…。细节见下文「`viewer/body-eval.js`」。 |
| `viewer/body.js` | 体型滑块：状态 + 逐骨调 `localOf` 写 THREE 骨（`position = p`、`scale` 一律 rest、`quaternion = rest.q × 旋转…。细节见下文「`viewer/body.js`」。 |
| `viewer/animation.js` | `THREE.AnimationClip` 装配与播放（C# 只给扁平关键帧，秒已换算） |
| `viewer/chain.js` | 挂件链条 verlet 物理（只驱动挂件自己的链骨）；带黑匣子：每帧比当前位置与建链时记的 `restWorld`，偏 >5cm 记一行（见本节坑） |
| `viewer/preview.js` | 装配网关：让批量等调用方复用同一套装配 |

#### `viewer/body-eval.js`

**体型求值器（纯函数：不 import THREE / 不碰 DOM / 不 fetch）**：`internalOf`（钳到 range → `ui2f` → × `gain[性别]` → 钳到 `source_range`）→ `ratioOf`（分段 `_Ratio`，`source_range`）→ `evalTargets` 每骨 `{s: 绝对目标比, t: 位移增量, q: 旋转增量}`；`tableBoneNames`（「表内骨」= 任一非脸部滑块的关节表里出现过的名字）、`inheritBoneNames`（「随父」= 头网格专属的脸/牙/眼/唇/舌等 202 个，数据里 `inheritBones`）与 `localOf`（落 local 的纯函数。**缩放/旋转在骨自己的 rest 局部系**（FacialJnt_Face rest 轴世界对齐 X=左右/Y=上下，父骨 Head_0 是 X=上下/Y=左右）：`A`(3×3 局部线性映射) = 点名 → `diag(rest.s×ent.s)`；随父 → `R_localᵀ·A_parent·R_local`（换到自己的轴里）；其它 → 单位阵；头网格「随父」骨自己也被滑块点名时（脸部表 FacialJnt_Face，只有位移）→ `A = D·R_localᵀ·A_parent·R_local`（自己这格的点名缩放叠在继承缩放上，否则拖身高时脸骨掉回 1.0：140 脸凸出来、215 牙爆出来）。**位移 t 分表**：体型表（BodyEditTable）t 直接是父系位移（`body_trace_measured` 的 local dp 逐值 == 表 t：身高/腰高 Hip y=上下、脖子/胸部位置/腰宽）；脸部表（`Face_` 开头）t 在骨自己的 rest 局部系（要经 `R_local` 旋到父系，否则上下变左右）；**位置 `p = A_parent ⊙ (rest.p + tParent)`**；`local.s` 保持 rest）、`quatMat`/`matMul`/`matT`/`matVec`/`diag3`；`scaledQuat` / `quatMul`。自检 `body-eval-selftest.mjs` 直接跑它


#### `viewer/body.js`

体型滑块：状态 + 逐骨调 `localOf` 写 THREE 骨（`position = p`、`scale` 一律 rest、`quaternion = rest.q × 旋转增量`），再 `applySkinScale` 把每骨的 `A`（3×3）左乘进各 `SkinnedMesh.skeleton.boneInverses` 的 3×4 块（`A·restInv` = 「该骨自己的线性变换」）。**骨链里不放缩放** → 无剪切（锁骨被扯宽 14%、胸被压扁那种）；父骨 `A` 推开子骨偏移、位移 `t` 先经 `R_local` 旋到父系 → 腰高/身高/脖子长度/脸部位置方向都对；未点名表内骨与身体 aux 的 `A=I` → 腰高不拽头、肩不宽、胸不动；头网格「随父」骨把父骨 `A` 换到自己的轴里 → 身高不爆牙、头长/头宽时脸跟着同方向伸缩（不再「上半高低/下半宽窄」）。读 `wwwroot/data/body-sliders.json`（v2）


### 流程

```
WorkspaceState（选中行 + 槽位）
        ▼
SceneAssembler.Assemble(Request)
        ├─ PartsByCategory：分类 → 部位清单
        ├─ 每件：mesh 名 + mdf + tag + 掩码(gids) + 替代项(alts) + 可见性
        └─▶ MannequinPayload
                ▼ JSRuntime.InvokeAsync("__dd2Island.showMannequin", payload)
mesh.js assemblePreview → 取网格数据 → 建几何/材质 → Group[]
                ▼
character.js 上骨 + 蒙皮；island 装配 + 掩码，材质统一由 mesh.js:applyMaterials 注入；body.js 改 TRS
                ▼
交给 ④（scene.show）
```

### 数据结构

```csharp
MannequinPayload(Gender, Hair, Meshes)
MannequinMeshPayload(Name, Mdf, Tag, Style, Part, Sub, Visible, Alts, VisibleByGid)

// 「当前装备」= 数据，不是画法
PreviewPart(Mesh, Material, SubMesh?, SubMaterial?, Part?, Mask = "", Mode = "main", Category?, SubMask?)
PreviewSpec(Name, Parts, Mode, Badge, Focus = null)
```

### 契约

- **不碰 `root`**：造好 Group 交给 `scene.show(kind, items)`。
- **不写导出**：这里算的一切都是视图，导出只来自 `StyleDiff`。
- **不引用会话态**：只吃 `Request`；`Gender` 与预览范围由调用方（`Web/MannequinState`）填，Core 里没有 `MannequinState`。
- **「当前装备」只有两份策略工厂，别处不许再拼**（`A12-preview-two-policies`）：两条都住在 `Core/Preview/`——
  样式编辑 `Core/Preview/EditorPreview.cs`（整行全部位 + `Focus`）、网格编辑 `Core/Preview/FileEditPreview.cs`（绑定那一张网格）、批量页 `Core/Preview/BatchPreview.cs`
  （当前焦点那一份，`Focus` 为空）。编辑页的 `Build` 收 `(row, original, showOriginal, …)`：
  `showOriginal` 为 true 就整件改用 `original` 那行的槽位、掩码也取原件（`Workspace.ShowOriginal` 由底栏那颗
  `原始` 按钮翻），`original` 为 null 时退回 `row`。这个「取哪一行」的选择只在这一处，`ViewerPanel` 只递数据。
  批量页的会话态（焦点在哪、选中哪个组件、这一行改过材质没有）由
  `BatchSession` 翻成 `BatchPreviewRequest`，规则本身不认识 Blazor，单测直接吃请求记录。
  `ViewerPanel.BuildDesired` 只做「哪一页」的分发，不写规则。
- **覆盖部位不看假人槽位**：`OverrideParts` 里的部位，即使假人槽位是空的（批量页就是这样）也必须进 payload
  ——`SceneAssembler` 在遍历完 worn 样式后，把没被消费的覆盖部位直接补成网格；否则假人 payload 里没有这件衣服，
  岛按「payload 覆盖不到」回落浮空单件，用户看到「假人弹不出来 + 衣服坐标不对」。
- **主件空 ≠ 这一部位什么都没有**：覆盖部位里 `Mesh` 为空只跳过**主件那一条**，`Sub` 有照画
  （`SceneAssembler` 的 `hasMain` / `hasSub` 两个判断）——按主件早退会把「主件没网格、子件有」的件一起吞掉
  （用户报「主件没有网格，子件也显示不出来」）。两件都空才是「接管但没有件」，槽件已按覆盖键跳过。
  批量页同一条规则（`Core/Preview/BatchPreview`：`!mesh && !subMesh` 才 `continue`，主件空时材质留空、子件用自己的）。
- **内衣按部位显隐**（`Core/Scene/UnderwearRule.cs`）：内衣网格分两组（gid 0 = 下半身 shorts、gid 1 = 上半身 bra；男款只有 gid 0），
  游戏按 `app.UnderwearPartFlags`（Pants = 1、Top = 2）处理——**没穿上衣才显示上半、没穿裤子才显示下半**。
  `SceneAssembler.Assemble` 用 `UnderwearRule.HiddenMask(slots, OverriddenCategories(OverrideParts))` 算位图，经 `ApplyHides`
  作为 `Underwear` 的 `HideMasks`：有上衣藏 gid 1、有裤子藏 gid 0，两件都有则两 gid 全藏（整件不画）；槽位有值或覆盖部位
  有带网格的件都算穿着，模拟 / NPC编辑 / 批量 / 编辑页预览同一套。数据见 `docs/data-registry.md` observations「NPC 内衣与套装」。
- **装配一条路、画法一个开关**：`island:show` 永远 `showMannequin(payload)`；
  **假人本体 = 头身发 + 6 槽装备**，`visible=false` 时它们全隐藏，「当前装备」（`current`）继续可见。
  取景 `frameAll(force)` 只框**可见**网格（读数见 `ui_scene_readings`）。**关 / 开假人本体是会回中的**，
  隐藏态下换装备 / 换焦点件也重新框（单件屏中）——那是显示开关与隐藏态内容变化（用户按专门的按钮切显示逻辑），
  和「显示态的编辑数据」不是一类（分类见 §6 契约）。
  **取景距离按可见顶点采样投影（`FILL = 0.8`）**：`frameAll / frameVisible` 在居中原点后按网格抽 ≤800 个可见顶点
  （`setFitPoints`；整只假人约 90k 顶点，轮廓误差毫米级——用包围盒 8 个角会因空角落到 66%），
  按当前相机 right/up/dir 投影，`dist = max(采样点 w + max(|u|/(tanH·0.8), |v|/(tanV·0.8)))`——限制那一维占画布 80%，
  不再用包围球半径 + `min(vFov,hFov)`（竖长画布下球半径会把模型缩到 46%）。`scene.js:frameAll / frameVisible / fitDistance`
  与 `mesh.js:frameEdit`（从 `data.groups` 顶点采样，限定在 `robustBox` 内）共用这一份。
  读数 `__dd2Island.previewMode()`（`component` / `equipment`）。
- **相机状态只在「换场景类型」时重置**：`clearScene()` 不再动 `userZoom` / `pan`（编辑页每换一次网格都会走
  `show('edit')`，在那清就等于把用户手调的视角打回一半 —— 用户报「操作按钮导致镜头半复位」）。
  `show(kind)` 里只有 `S.sceneKind !== kind` 时才 `userZoom=false` + `pan=0`。
  「复位」按钮 = `resetOrbit()`（`az/elv` 回 0.5/0.12、`dist` 回初值、`pan=0`）+ `frameAll(true)`（按当前内容重新取景）。
  读数 `__dd2Island.inspectCamera()` → `{az, elv, dist, pan, userZoom, pos}`；实测换网格前后四个值逐位相同。
- **掩码一律取自槽位数据**：每个 `PreviewPart` 都带 `Mask`（槽位 4 `PartsEnable`）与 `SubMask`（槽位 5
  `SubPartsEnable`），**有就原样带、没有就空**（空 = 不过滤）；不再写 `"U"` 占位、也不让子网格借用主件掩码。
  正在改的那一部位带编辑中的值（`WorkspaceState.MaskRaw()`），其余部位带各自的 `PartsEnable`。
- **「key 没变」不等于「屏幕上有东西」**：换 MOD / 重载数据时 `clearCaches` 清空岛里的组，
  之后同一个 payload key 再来，推送直接跳过（`PushOnceAsync` 的 key 相等分支）→ 3D 永远停在空场景（用户报「开关 MOD 假人消失」）。
  判据改成 `__dd2Island.hasContent()`：key 相同也要先问岛有没有内容，没内容就强制重建。
- **「岛报 ok」也不等于「每件都建出来了」**：`/api/mesh` 取不到的网格原先被静默丢掉（`if (data) fetched.push(...)`），
  日志照样 `ok=True`，只有三角数少一截 —— 用户看到的是「点开下拉框之后那一件才出现」（下一次推送重新取才补上）。
  现在两边一起收口：岛在取数失败时**当场重试一次**（`fetchMeshData` 失败会从 `geoCache` 删条目，第二次是真重取），
  仍失败就把名字放进 `missing[]` 随结果返回；推送见 `missing > 0` **不记 `_builtKey`** 并最多自动重推 5 次
  （`_meshRetries`）。一件都没取到 = `ok=false` + `error=mesh_missing`，不再冒充成功。
  日志指纹：`push#N missing 1 mesh (名字), retry K` → 下一帧 `missing=0`。
- **MOD 文件替换件的骨骼 root 可能带旋转**（实测 loose 版 `pants_001_wl_f`：root 的 rest 是 -90°X，
  角色 root 是单位阵）。骨名全对得上、只有 root 的 rest 不同 → 共享骨树用角色的 root，几何被拧到别处
  （那件「裤衩」出现在 `[0,-0.89,0.82]`，整个人体在原点附近）。修法：`character.js` 的 `addMesh` 算出
  `rootDelta`（本网格 root 的 rest 矩阵），`bindMesh` 把它左乘进 `bindMatrix`——静止时两侧抵消、几何回到
  作者摆放的位置，动画/链条只动骨头，Δ 不参与。探针 `inspectSkeleton()` 每网格带 `rootDelta` 标记。
- **`.ui-btn.on` 不能被 hover 盖掉**：`controls.css` 里悬停选择器写成 `:hover:not(:disabled):not(.on)`，
  否则鼠标停在选中按钮上时底色变回 `--bg-hover`，用户根本看不出哪个是选中的（`.hover:not(:disabled)` 的
  选择器权重比 `.on` 高）。
- **可选中按钮未选中 = 灰字（`ui-tog`）**：`.ui-seg > button.ui-tog:not(.on)` 与 `.ui-btn.ui-tog:not(.on)`
  在 `controls.css` 一处写 `--fg-dim`；选中仍走 `.on` 的绿字（`--accent-fg`）+ 底 + 描边。纯动作按钮
  （全开/全关/默认/导出/还原/复位）不标 `ui-tog`，保持 `--fg` —— 别把 `.ui-seg > button` 整条改灰。
  例外：样式列表标题行右侧的 `.ui-btn.batch-toggle`（只有样式列表显示 + 批量源面板保留退出入口，文案固定「批量替换」开关不改名）：进入 / 退出同一种金态 = 金框 `--warn` + 金字 `--warn` + 金底 `--warn-bg`，悬停也保持金色；`.mq-npc-row.on` 不变；导出弹窗的男/女分段 `.ui-seg.mq-gender` 保持性别色。
- **主件掩码 / 子件掩码是两份**：`Mask` = 槽位 4（`PartsEnable`），`SubMask` = 槽位 5（`SubPartsEnable`）。
  子网格单独门控——实测 `Pants_007` 的 `lg` 子件 `SubPartsEnable = 1<<33`（只有一组），
  而主件 `PartsEnable` 放行一大片。以前「当前装备」那条路把主件掩码套到子件上，
  同一件裤子当当前装备时就多出护膝/毛边，当假人槽件时就少——用户报「裤子不是当前装备时会变」。
  非焦点部位也不再写 `"U"`（= 放行全部），一律带该部位自己的掩码。
- **样式编辑（装备修改页 `PartFields`）没有主/子切换，两块同时列、都可编辑**：每个部位页签里，自上而下：
  `分界线 │12│ 行盒 24（部位件分组 + 右对齐 隐藏部位/取消隐藏 = 原隐藏整件，清 0~3 槽）│12│ 字盒 12（主件 + 右对齐灰色 `0x…` 掩码）
  │12│ 行盒 24（全开 全关 默认 + 右对齐 编辑）│6│ 主件组列表 │12│ 字盒 12（子件 + 右对齐灰色掩码）│12│ 行盒 24（全开 全关 默认 + 编辑）
  │6│ 子件组列表 │12│ 分界线`。主件块读/写槽 4（`PartsEnable`）、子件块读/写槽 5（`SubPartsEnable`），两块都有 `编辑`
  （绑对应主/子网格进网格修改页）；掩码只留十六进制灰色读数（十进制纯数字读数已取消）；没有主件/子件时整块不显示。
  `WorkspaceState.MaskMode` / `SetMaskMode`、`ShowSubMesh`（设置页「主件显示子件」开关）、`EditorPreview` 的 `maskMode` / `showSubMesh` 参数、
  JS `S.maskMode` / `mesh.js` 按模式选主/子槽的分支、`pickGid` 的 `wantSub` / `highlightGid` 的 `wantSub` 收窄、子件只读 CSS 全部删除。
- **换了网格，掩码就得跟着新网格走**：批量「目标装备行」把该部位的网格换成目标组件后，掩码取组件自己的
  `PartsEnable`（沿 `component.Refs` 找到引用它的样式，`BatchSession.Request.PrimaryMask`，与 `PrimaryMaterial` 同一条路）；
  拿原样式的掩码去门控新网格时 gid 编号对不上 → `visible` 全 false → 整件不渲染
  （用户报「选中 4120 不显示，点开下拉框才出现」——点开才跑 `EnsureGroupsAsync` 按目标网格重算掩码）。
  实测（掩码值见 `data-registry`「原版掩码示例」）：`[Pants_4120]` 目标组件 805 时用原样式掩码 → gid 0 false；改用 805 自己的掩码（与原版用 805 的样式一致）→ gid 0 true、第一帧就出来。
- **「换成目标组件」只有一份换法**：`Core/Editing/BatchReplace.cs` 的 `Resolve(slots, sourceId, targetId)`
  —— 槽 0..3 里凡是等于源组件的槽写成目标组件，**其余槽原样**（换主件不动子件、换子件不动主件；
  主/子不按名字判：全表 1029 个网格里 327 个既当过主件又当过子件）。写盘（`Plan` = 它与原值的差异）
  和 3D 预览（`Core/Preview/BatchPreview` 的目标行直接用它的 0/2 格）都调这一份。
  参数层不许再写「无条件换 slot0」：那样执行换的是子件、预览换的是主件，或者换主件时把子件整条丢掉
  （用户报「目标装备行换了主件，子件不显示」）。
  读数：`[202] 斥候护膝` lg 换 `pants_007_lg_f` → payload 两条
  `pants_007_lg_f | pants_007_lg_m | sub:false` + `pants_507_lg_f | pants_202_lg_m_01 | sub:true`，53 件（顶点数见 `ui_scene_readings`）；
  左栏同件不变 55 件 / 79858。
- **候选池按 id 合并主/子两种用法**（`BatchScan.Components`）：同一个网格既当过主件又当过子件时只出一条候选，
  refs 取 `(Mesh, id)` ∪ `(SubMesh, id)`（`BatchScan.RefsOfId`）；只在子件槽出现过的 37 个网格现在也能选到，
  下拉与组件框标「主件 / 子件 / 主件/子件」（复用 `mask.mainShort` / `mask.subShort`，不加新文案键）。
  以前写死 `kind != BatchKind.Mesh`，于是「替换子件」这门没有入口。
  读数：源 `pants_517_wl_f`（只在子件槽出现）→ 候选 `pants_517_wl_f · 2 · 子件`；目标 `pants_008_wl_f`
  → `[2101] pants_523_wl_f` 目标行 = 主件 `pants_523_wl_f` 原样（gid 门控 1025 不变）+ 子件换成
  `pants_008_wl_f | pants_008_wl_m_01 | sub:true`；左栏同件仍是 `pants_523_wl_f` + `pants_517_wl_f`。
  取材质/掩码也按引用的槽位分：主件引用取 1/4、子件引用取 3/5（`BatchSession.Request.PrimaryMaterial|PrimaryMask`）。
- **左栏（原装备行）恒取槽位原值**：它是只读参考，不参与换网格、不套目标材质/掩码；材质下拉（`MatTouched`）
  只作用于目标行。实测换材质（哈希见 `data-registry`「材质哈希示例」）：右栏 mdf 变 `pants_302_lg_m_01`，左栏仍 `pants_202_lg_m_00`。
- **子件与主件同名不叠第二份**：判定只有 `PreviewPair.Sub`（`Core/Preview/PreviewSpec.cs`），编辑页与批量共用；
  有子槽位就常显（「显示子网格」开关已删，批量里被换的子件也照画）。
- **覆盖键必须带分类 `分类|部位`**（`Core/Preview/OverrideKeys`）：`one` 被 `Helm / Mantle / Facewear / Underwear`
  四个分类共用，只按部位做键时「穿了披风」会被当成「头盔这一槽也被接管」，
  槽件整条跳过、9 大类表里永远标 `Helm|current|×`（用户报「披风和头盔不能同时穿戴」）。
  `PreviewPart.Category` 由两处策略填（编辑页 `row.Category`、批量 `item.Row.Category` 或 refs 的分类），
  `SceneAssembler` 的跳过判定与 `PartTable` 都按键前缀判。实测：Helm_001 + Mantle_001 同时穿，
  groups 里 `helm_001_f` 与 `mantle_001_f` 两条都在。
- **掩码跟 part 走**：`PreviewPart.Mask`。整件装备只有一个掩码挂在整份上，会把其它部位的 gid 一起藏掉
  （`wl` 的位是 0 → 整条消失）。`MannequinState.SetPreviewParts` 把掩码写进 `OverrideParts`，
  岛按每件的 `VisibleByGid` 显隐（`setVisibleFromMask`）；不要按 part 合成一张 gid 表（浮空路径）。
- **预览取参一个来源**：同一件装备在三个地方必须长得一样 —— 假人（`AddStyleMeshes`）、MME 编辑
  （`EditorPreview.Build`）、批量（`BatchSession.Preview`）只能取「样式槽位」或「网格自己的材质」，
  不许到 refs 里借别的样式的槽位。批量不要用 `SubNameOf` 借 slot2（`pants_001` 借到 `pants_507` 的子件）、
  `PreviewSubMaterial` 回退主件 mdf，于是同一件装备在批量里从 16 个网格变 18 个、贴图对不上。
  现在：组件（单个网格）**没有子网格**，只有落到具体某一行时才有配对；mdf 一律走材质名反查（见 §5 坑）。
- **3D 高亮与幽灵件**：高亮仍只表达「鼠标现在停在哪个部件上」（选中不点亮），但**作用域由 `EditorContext.Snapshot` 最高优先级的活动编辑层决定**，
  `ViewerPanel` 每次推送先 `__dd2Island.setHighlightScope({ kind, part, style, gender, mesh })`（`highlight.js:S.hlScope`）：
  高亮只有一条路径：`viewer/highlight.js:highlightTris(parts)` —— 临时叠加网格（共用原网格顶点/骨骼属性、只换索引，绑同一 skeleton + bindMatrix，不登记 `S.groups`、不参与拾取）+ 克隆原材质做 emissive 混色（`HL_COLOR 0x6fa8ff`、`HL_MIX .55`，原材质不动）；整张 / 组 / submesh / 连通块四层观感一致；整张（`index: null`）与 submesh 取原始完整索引，被眼睛隐藏的连通块 / 组 / submesh 也照样点亮；不再有改 `mesh.material` 的材质高亮那条路；
  - **网格编辑**：单向（树行悬停 → `hoverFileEdit` 点亮绑定网格的组/submesh/连通块；3D 拾取不点亮、不改列表）；
  - **样式编辑（可发生在样式列表或 NPC 列表）**：**双向**。`highlightGid(gid, on, scroll, sub)` 只点亮
    「当前装备（`userData.style.s === scope.style`）· 当前部位（`part`）· 当前主/子（`sub`）· 该 gid」的那一张网格；
    行描边用作用域键 `data-hl-key = 样式|性别|部位|main|sub|gid`（`PartFields.HlKey`），非当前项的装备（裤子/其它槽件）即使同 gid 也不亮；
    3D 拾取（`scene.js:pickHit`）按同一作用域过滤，命中后点亮网格并 `scrollIntoView` 对应行（只有 3D 那一路 scroll）；
  - **NPC编辑**（无样式/网格编辑活动）：只由 3D 悬停触发，`highlightNpcItem(style, on)` 点亮命中那一件装备的全部网格（`userData.style.s`），
    不涉及任何列表行；优先级最低；**高亮入口不接三张左栏列表**（悬停列表行不点亮 3D）。
  - **幽灵件（单色平涂剪影）**：`preview-island.applyBodyVisibility` 在 `bodyVisible === false && payload.focus` 时，
    非焦点部位的 `current` 网格不隐藏，改调 `mesh.js:setGhost(mesh, true)`（共享 `MeshBasicMaterial`：`color 0x262626`（= 原单层白膜 0.15 白叠黑观感）、无贴图、`transparent:false`、`depthTest:false` / `depthWrite:false`、`side:FrontSide`、`renderOrder -1`、`raycast = () => {}` 不可拾取；先画膜、当前部位正常材质后画盖上去，重叠 / 毛发壳 / 反面都是同一个颜色，不叠亮）；开假人 / 换焦点 / 非样式编辑时 `setGhost(mesh, false)` 还原原材质。
    网格修改页的 spec 只有一条 `current`，所以不会出幽灵件。
  **`scrollIntoView` 只许 3D 那一路传 `true`**：指着模型时列表要滚到那一行；行悬停时行就在鼠标底下，
  再滚就把中栏自己拽走（用户报「鼠标滑到分组列表 列表会乱滚」——实测行悬停 `scrollTop` 0 → 324，
  改后 0 → 0；3D 拾取仍然 0 → 234）。
  行悬停视觉 = 描边：`:hover`（鼠标停在行上）与 `.ho`（点亮中，行/3D 悬停都算）同一套样式；
  选中仍是 `.on` 的底色，两者不混。
  **拾取必须覆盖 `S.groups`**：假人网格挂在角色骨树（`scene` 下），不在 `root` 下；
  只 `intersectObjects(root.children)` 时假人身上永远打不中，3D 悬停无反应。
- **可见性归 C#**：每件的 `Visible` 与 `VisibleByGid` 都是 `Core/Model/MaskView.cs`（`Allows` / `Compute`）算出来的；⑤ 推 `setMask` 用的是同一份 `Compute`。JS 只套用（`applyVisibility` / `applyMannequinMask`），不许再有第二份掩码解析。`scene.highlightGid` 只管高亮，不管显隐。
- **材质注入一个出口**：`viewer/mesh.js:applyMaterials(meshes, meshData, mdfName, { alts, mask })`。
  albedo / normal / MaskMap / `mdf2.BaseColor` / 无 albedo 的金属兜底 / 假人肤色 / 全局贴图开关全在这一份里；
  albedo 的槽位按 shader 选（`Character_Detail` → `BaseDielectricMap`，`Character_Recolor` → `ColorMaskDieletricMap_1`）；
  「材质表没就绪」的重试策略也在这一份（解析失败 → 让该材质表的缓存与反查记忆失效 → 隔 120ms 再试一次），
  单件预览（`assemblePreview`）与假人（`island.scheduleTextures`）都只给它入参、不自己数次数。
  **贴图采样一律重复**：`mesh.js:loadTex`（以及缝线 alpha 的 PNG）设 `wrapS/wrapT = RepeatWrapping` —— 网格 UV 经常越出 `[0,1]`
  （`pants_516_wl_f` 两腿各占 u `0..1` / `1..2`，贴图只有 512×1024 一列；`pants_007_lg_f` v 到 -6.7、`helm_001_f` v -3.3..4.4），
  three.js 默认 ClampToEdge 会把越界部分拉成贴图边缘那一列，看上去就是「有一只袜子被横向拉伸成一条色带」。
  `__dd2Island.texStats()` 给读数：`calls / unresolved / retries / retryOk`。
  **贴图取高清那份**：pak 里每张贴图有两份——低清（`Character/...`，如 537 ALBD 128×256）与高清（`streaming/...`，512×1024 / 1024×2048），游戏的 High 档用的就是 streaming 那份（游戏目录 config.ini：`TextureQuality=High`、`StreamingTextureQuality=High`、`StreamingTextureBufferSize=_03_00`）。`GameFiles.Load` 去重同名同 kind 时由 `PickDupWinner` 裁决：tex 有 streaming 路径就选它，其余照旧走 `PreferKitOverCh`（_kit 优先）；不裁决的话命中哪份取决于 pak 扫描顺序（曾出现 ALBD 低清、ATOC 高清混着用，3D 里靴子发糊）。
  不要在 JS 里另做第二份材质出口（`viewer/mannequin.js:applyTexToMeshes` 少了 `BaseColor` → 批量里换「同贴图不同配色」的材质
  在假人上无反应）；材质应用只走 C# `applyMaterials`，由 `A10-js-material-exit` 守着。
- **可见性一个出口**：`island/preview-island.js:setVisibleFromMask(mesh, map)`。掩码里**明确给了** gid → 按掩码；
  **没给** → 回落到装配层基线 `__dd2BaseVisible`（`decorateGroup` 按 `VisibleByGid` 写，`buildGeometry` 给默认 true）。
  装配、假人掩码、单件掩码三条路都调它，不许各写一套「没有就默认全开」—— 那会让装配层隐藏的 alt/sub 件被掩码放出来。

### 扩展点

- 新部位：`SceneAssembler.PartsByCategory` 加映射 + `Fixtures` 加断言。
- 新计算（布料等）：独立模块，只吃 payload，不 import `scene.js`。

### 坑

- 假人 mdf 的 albedo 是 `NullWhite.tex`，真实肤色在 `body_200_f_ALB.tex` / `head_200_f_ALB.tex`；皮肤**不能**走 `applyMaskMap`（会把 `metalness` 设 1，渲成金属紫）。
- **男女头都走 `head_000_<f|m>_mannequin`**：`head_000_m` 是空壳（`NormalMap_Low` 等全 Null），而 `skinMdfOf` 靠
  `_mannequin` 这个形状去取 `head_200_<g>` 的皮肤贴图——给男头开特例就等于让男头没有皮肤贴图（实测一片 `#fff6f1`）。
- **眼睛也要按材质名回退**：假人表里 `l_eye_mat/r_eye_mat` 的 `BaseMap` 是 `NullWhite`，而 `head_200_<g>` 的同名材质有
  `BaseMap = eye_000_ALB`（真眼球贴图）→ 回退时把 `BaseMap` 也认成 albedo，否则男/女的眼睛都是白色球。
- **睫毛只有掩码没有 albedo**：`eyelashes_000_<upper|lower>_MSKM` 当 `alphaMap`（`alphaTest .35`、深色），
  不套就是把眼珠糊成一块白布。
- **花纹材质（`Character_Pattern`）**：贴图语义与 mdf2 参数见下文「花纹材质（Character_Pattern）」小节。
- **眉毛（`eyebrows_000..00N`，材质 `eyebrows_mat`）假人表里是空位**：`Eyebrow_MaskMap = NullBlack`、
  脸部 albedo 也没画眉毛；要做到得再加一层覆盖壳（同睫毛/缝线那套 `ALP` 掩码），目前没做。
- 骨架必须复用同一棵（`character.js` 持有），每次重建会丢蒙皮。
- **哪张表「是这块网格的」由数据决定，不按名字猜**：样式表每个槽位存的就是 (网格 id, 材质表 id)，
  `MeshMaterials.PartnerCounts` 数这些配对，候选按「配过次数多的在前、次数相同按覆盖度原序」排
  （`OrderByCooccurrence`，唯一一份排序实现在 C#；JS `pickMaterial` 只按服务端顺序取第一个 `hit > 0` 的，
  **不再自己筛全命中**——3D 只负责显示，服务端首位就是数据里配得最多的那份，再判一次覆盖度等于对数据做第二遍裁决）。
  覆盖率判据只有一份：`MeshMaterials.IsFullCoverage(hit, total)`（`total` = 网格去重后的材质名数，见 `MaterialIndex.Rank`），
  编辑页「材质只列全命中」开关与 `BestMdf2` 兜底都调它。实测：60 个网格抽样，候选首位 13/13 都是全命中，
  但单个网格的非全命中候选平均 121 个（`ch21_004`：586 个候选里只有 2 个全命中）——所以这个开关是**下拉的降噪网**，
  不影响 3D。
  反例：`pants_805_wl_f` 只有一个材质名 `wl_805_0_0_Cloth_mat`，`pants_036_wl_00_f` / `pants_232_wl_f_01`
  也覆盖它（都 1/1 平手）——按名字同族猜或按命中数排都会挑到别人的表，贴图对不上 UV、渲成白底黑斑。
  数据里只有 `pants_805_wl_f` 和它配对（×3），所以 805 排第一。
  **有装备上下文时默认材质一律取自槽位**（`BatchSession.PrimaryMaterial` 先看 refs 指向的样式槽位），
  候选只在裸网格（样式里没人引用）时兜底。
- **改色材质（`Character_Recolor`）没有底色**：表里只有 `ColorMaskDieletricMap_1`，实测 R 通道恒 255、
  只有 G/B 变（`wl_523_0_MSKM` 主色 240,0,0 占 41%）——那是**调色掩码**，当 albedo 用会渲成一身纯色。
  底色在**同一材质名**的 Detail 表里，`mesh.js:albedoFromDetailTables` 按服务端候选顺序（配对次数）
  逐份找第一份带 `BaseDielectricMap` 的。实测：改前 `[200] 工人腿甲` 裤子红成一片，改后回到布料本色。
- **缝线（`Character_Stitch`）不是缺数据，也不是缺底色**：它的表里只有 `Stitch_NAM`——
  实测 A 通道非零像素 12.3%（缝线那几条线），即一张**覆盖层**，游戏把线画在布料上。
  现在按覆盖层渲：`mat.alphaMap` = 服务端 `/api/tex?name=…&as=png&channel=a` 出的灰度 PNG
  （`TexReader.ToPng` 用包里已有的 DirectXTex 解 DDS → A 摊进 R8 → PNG，512² 约 260 KB，前端按路径缓存）。
  为什么不在前端解：DDS 到浏览器是 `CompressedTexture`，没有 `image` 可画进 canvas。
  读数：`materialReport()` 里这三条 `alpha:true / stitch:true`。
- **mdf 名 ≠ 网格名**：女性网格常见（`pants_003_lg_f` 的 mdf 叫 `pants_003_lg_m`，材质名相同）。
  贴图解析一律走 `mesh.js:resolveMdfFor`：先试传入的名字，**覆盖不到这份网格的材质**就用
  `/api/materials?mesh=` 的候选（`pickMaterial`），按网格名记忆化。直接 `getMdf(网格名)` 会整组没贴图
  → 落到 `applyBareMetal` 的蓝紫金属，看起来就是「丢材质」。
  验收用 `__dd2Island.materialReport()`（每个网格的 `map`/`normal`/`bareMetal`），别看截图猜。
- **「每隔一会儿链骨/头发飘一下」这类间歇症状先装仪表，别改 verlet**：`chain.js` 每帧比当前位置与建链时
  记的 `restWorld`，偏 >5cm 的**第一次**记一行 `group=… bone=… dist=… rest=(x,y,z)`（每组只记首次），
  经 `__dd2Island.inspectChains().drift` / `chainDrift()` 交给 `ViewerPanel`（**不 await**，见下「预览网关」），每次 push 打成
  `push#N chain drift: …`；**读失败也落一行**（`push#N chain drift read failed: …`），否则「日志里没这行」
  会把「没漂」和「读不到」混成一件事。
  **`rest=` 是分支判据，两种修法完全不同**：`rest` 本身离谱（在脸前 / 在头顶）= 建链那一刻骨还没摆好
  → 改建链时机；`rest` 正常、只有 `dist` 大 = verlet 把它推走的 → 改物理参数。
  这类症状在 headless 里测不出来（`setChainEnabled(true)` 后 `bodyBonesChanged=0`、rAF 不推进），
  所以别拿 headless 的读数下「改好了」的结论。

---


### 花纹材质（Character_Pattern）

**花纹材质（`Character_Pattern`，如 `pants_925` 的 `lg_805_0_0_Cloth_mat`）**：`BaseDielectricMap = NullWhite` 占位，真正的图案在两张贴图：`Pattern_BaseDielectricMap`（ALBD 64x128，RGB 暗像素=网线、格子较亮，**alpha 是 59..190 的软覆盖**）与 `Pattern_NormalRoughnessMaskMap`（NRRA 256x512，**B 通道二值 0/224+ = 遮罩**）。**游戏里 `pants_925` 是纯黑渔网丝袜透肉**。mdf2 参数（`/api/mdfdump` 返回全部 Parameters）：`PatternMap_UseAlphaTest=1`、`AlphaTestRef=0.5`、`PatternMap_UseALBC=0`、`PatternMap_UseSecondaryUV=0`、`Pattern_Rotation=0.03`、`Pattern_Tiling_Offset=(55,16,0,0)`。**语义已被 Nsight 抓帧钉死（抓帧 event / PS 编号见 `data-registry`「Nsight抓帧-event」）**：`Tiling=(scaleU,scaleV,offsetU,offsetV)` 是 **UV 乘数**；`Rotation` 单位是**圈**（`θ=0.03×2π≈10.8°`）；`u'=(u·cosθ−v·sinθ)·x+z`、`v'=(u·sinθ+v·cosθ)·y+w`；**遮罩取 NRRA 的 B 通道，不是 ALBD 的 alpha**（拿 ALBD.a 做 alphaTest 0.5 必碎——那 59..190 的软覆盖只参与 GBuffer 颜色/金属混合）；alpha test 在 **ZPrePass（PS 724）里 `discard`**（GBuffer 对已通过预通道的像素走 Depth `Equal` 只测不写），`w=(NRRA.b−0.5)×UseAlphaTest` 与 `AlphaTestRef=0.5`、`DissolveRate`、蓝噪阈值比较，等效 b≥0.5 保留 → **硬边镂空，不是透明混合**。预览做法（`viewer/mesh.js`）：`isFishnet` 分支用 `/api/tex?...&channel=b` 取 NRRA.b 作 `alphaMap`，`texture.repeat/rotation/offset` 设成 Tiling/Rotation（three 的 `alphaMapTransform` 与 shader 公式等价），材质 `alphaTest=.5`、`transparent=false`、`depthWrite=true`、`FrontSide`、网线近黑 `0x17110d`；参数由 `MdfReader.Export` 的 `pattern` 字段下发（`ReadPattern` 读上面 6 个参数，`TexReader` 的 `channel` 支持 `r/g/b/a`）。**只有花纹贴图名带 `Fishnet` 的才走渔网遮罩**（`canvas_mat`、`fakefur_mat` 等其它花纹回退成把花纹贴图当底图——用户实测反馈过）。**`Character_Pattern` 还有第二种用法**（如 `tops_9004_wb_f` 的 `wb_012_0_0_Chainmail_mat`）：`BaseDielectricMap` 是真实底图（`wb_012_0_0_ALBD` 深色布），`Pattern_BaseDielectricMap = Detail_Chainmail_1_ALBC.tex`（512²，RGB=锁子甲纹、A=覆盖度）只是叠加层 + `Pattern_NormalRoughnessMaskMap = Detail_Chainmail_1_NRRM.tex`（B 二值遮罩）+ `Pattern_Tiling_Offset=(6,18)`、`PatternMap_UseALBC=1`——**非 Fishnet 的 pattern 不能直接当底图**（否则就是灰波浪条纹）；`applyPatternOverlay` 在片元里 `mix(底图*BaseColor, ALBC.rgb*BaseColor, ALBC.a)`（近似）+ **按 PS 724 原式做 alpha test**（`s=ATOC.r`，`Ignore_AlphaMap=1` 时=1；`w=(NRRM.b−0.5)·UseAlphaTest`；`term=clamp(2s−1)(0.5−w)+clamp(2s)(w+0.5)`；`cov=((AlphaTestRef·DissolveRate−AlphaTestRef)+term)/max(|D|,1e-5)`；游戏再与 `BlueNoise32·0.9999+1e-4` 比做抖动，预览用 `cov<0.5` 等效硬边）+ **花纹法线按 724 的八面体解码**（`.g/.a→2c−1→sgn(x)x²→(x+y)/2,(x−y)/2→z=1−|x|−|y|→normalize`→按花纹角旋转→与底图切线法线相加 normalize→按 `Base_NormalBlend` 混），经过 `chainPatch` 与 `applyMaskMap` 的 onBeforeCompile 链共存；`/api/mdf` 的 `pattern` 另导 `ignoreAlphaMap/dissolveRate/normalBlend/baseRoughnessBlend/patternMetallic/patternCavity`。**粗糙度/金属度也按 722 公式接上了**（`roughness=mix(q=NRRM.r, term(s=NRMR.a,q), Base_RoughnessBlend)×Roughness参数`；`metalness=UseALBC?Pattern_Metallic:Pattern_Metallic×(1−ALBC.a)×Metallic参数`；普通件粗糙度改用 `NRMR.a`，因为 722 里 NRMR.b 是法线 Z），`applyMaskMap`/`applyPatternOverlay` 合并成一份 `installSurfacePatch`（配置存 `userData.__dd2Surface`）。**AO/遮蔽也接上了**：722 里 ATOC.b（Occlusion，`%1192/%1242`）经 `%2781` 进 Color3.z（`%3845`）；采样 UV 按 mdf 的 `OcclusionMap_UseSecondaryUV` 在 uv0/uv1 间 lerp——抓帧（`pants_523_wl_f`/`pants_537_wl_f`，PS_GBuffer 反汇编）实证：游戏把 ATOC 采两次（uv0/uv1），B 通道按 slot 56c0 插值、G 通道按 56c1 插值，结果进 SV_Target3.z。`/api/mdf` 的材质因此新增 `uvSwitches` 字段（`occlUseSecondaryUV`/`cavityUseSecondaryUV`/`maskUseSecondaryUV`，全 0 不出），预览在 `aomap_fragment` 后把 `indirectDiffuse/indirectSpecular *= texture(dd2Atoc, vDd2AOuv).b`（`vDd2AOuv = mix(uv, uv1, 开关)`，走 `USE_UV1` define），修掉了普通件 AO 按 uv0 错采出的黑白条纹。同一套开关也接到了 MSKM（`vDd2MaskUv`，`maskTexel` 采样改用它）和 ATOC.g（`vDd2CavUv` 按 `CavityMap_UseSecondaryUV`；ATOC.g × `SpecularReflectance`——`/api/mdf` 材质新增 `specularReflectance` 字段——在 `lights_physical_fragment` 后乘进介电 `material.specularColor`，近似 56c1/slot58c0 那条链）；ATOC.a 走 translucency 那路仍未接。**DetailMap + 第二套 UV 也接上了**（PS 571 = Character_Detail：DetailMap 的 r/g 是细节切线法线、a 是细节粗糙度 q、b 是颜色/金属权重；uv = R(DetailMap_Rotation·2π)·uv0/uv1 × (DetailMap_Tiling_Offset×BaseDetail_TilingScale) + offset；`/api/mdf` 的材质新增 `detail` 字段、`/api/mesh` 的 group 新增 `t2`（TEXCOORD1，MeshReader 读 `sub.UV1`）、JS `applyDetail` 走 `installSurfacePatch` 的 `vDd2DetUv` 与法线/粗糙度/**反照率调制**（571 `%1403–%1437`：`w=(1−2b)·invert+b`、`F=w+mode·((1−w)+(1/max(albedo)−1)·w)`、`albedo'=sat(albedo+(albedo·F−albedo)·colorIntensity)`）分支；**按数据判定的跳过项**：ATOC.g（lg_925 实测 0.996±0.019、wb_012 0.985±0.030，近常量）、ATOC.a（恒 1.0）、Detail_Cavity（Leather=0）、Detail 金属混合（Detail_MetalicMode=0）、DitherFade/Vfx/Illusion（运行态）。**预览只影响 3D 显示，导出数据原样透传**。

## 6. ④ 3D 输出（渲染）

### 职责

唯一持有场景根、相机、灯光、渲染器；把 ③ 造的 Group 挂上去、取景、点选、掩码高亮。
**全工程只有 `viewer/scene.js` 能 `root.add()/remove()`。**

### 内部结构

`viewer/scene.js` 的导出：

| 导出 | 干什么 |
|---|---|
| `scene / camera / root / raycaster / ndc` | 场景对象（全工程共享） |
| `initViewer()` | 建 renderer、环境、灯光、能力探测 |
| `show(kind, items)` / `reconcile(kind, {add, remove})` | 整组替换 / 增量对账 |
| `frameAll()` / `frameVisible(group)` / `fitDistance()` / `updateCamera()` | 取景 |
| `highlightGid(gid, on, scroll = false, sub = false)` / `highlightNpcItem(style, on)` / `setHighlightScope(scope)`（实现住 `viewer/highlight.js`，`scene.js` 转出） | 部位/装备高亮（唯一路径 `highlightTris` 叠加网格：克隆材质 + emissive 混色，原材质不动；按 `S.hlScope` 精确收窄到当前项；**样式编辑 `highlightGid` 不看网格显隐（隐藏组 / 掩码关掉的 gid 也亮）；NPC 整件是纯预览，只亮看得见的网格（保留 `!m.visible`）**） |
| `setTextures(on)` / `texturesVisible()` | 贴图开关（角色面板的「贴图」按钮已删、全局恒开：`S.texOn` 默认 true） |
| `setKeyLight(v)` | 主光强度（纯视图） |
| `addFrameHook` / `removeFrameHook` / `setFrameHook` | 每帧回调 |

`island/preview-island.js` 是 C# 唯一入口：

```js
window.__dd2Island = {
  init, show, showMannequin, clearMannequin, setMask, previewMode,
  resetCamera, setTex, setLight,
  setBodyValue, applyBodyValues, resetBody, …
}
```

`show(opt)` 收 `{ spec, mannequin: { payload } }`：`payload` =
`gender / visible / parts[] / meshes[]`。
**`parts[]` 是假人的 9 条大类表**（`body / head / hair` + `Tops / Pants / Helm / Mantle / Facewear / Underwear`）：
每行 `Category / Source / Visible`。`Visible=false`（×）只有一种意思——**这一大类不显示假人自己的东西**
（被「当前装备 / 当前组件」全量替换，或整体隐藏：关掉假人时 9 条全 ×）。
组件（`am/bd/bt/wb/lg/wl/one…`）不单独占行，它们是挂在大类下面的网格。
`payload.focus` = 编辑页的「当前网格」部位（批量页为空）。岛只做两件事：套这张表的显隐
（`applyBodyVisibility`）、在该取景的时候取景一次（`frameIfDisplayChanged`：显示开关 / 首次有内容，见 §6 契约——编辑数据不动镜头）。
**关掉假人时只画接管的那部分**：有 `focus` → 只画这一条（当前网格优先于当前装备，编辑页）；
没有 `focus` → 焦点给几条画几条（批量页：装备给多条、组件给一条）。
两页的差别不在规则而在数据：编辑页的组件带装备上下文（能定位到整件装备），批量页的组件不带。
`previewMode()` → `component` / `equipment`；`previewParts()` → 逐条 `category|source|visible`（visible 为 `1`/`0`，探针断言用）。

渲染配置（现状）：

```
renderer.outputColorSpace = SRGBColorSpace；toneMapping = ACESFilmic；exposure = 1.0
background = #000000（读 tokens.css 的 --bg-3d；取不到退回 #000）
环境（PMREM 预过滤）：STOPS_NEUTRAL 给全场；STOPS_METAL（蓝紫）只给裸金属件 → S.metalEnv
灯光：Hemisphere(0xffffff, 0x22262e, 0.55)
      key  DirectionalLight(0xffffff, 1.35) @ (.8, 1.4, 1.2)   ← UI 可调（3D 岛左上角灯光浮空控件 LightControl）
      fill DirectionalLight(0xdfe4ec, 0.38) @ (-1.2, -.3, -.8)
能力：S.caps = { webgl2, bptc, rgtc, s3tc }（WebView2 的压缩贴图扩展）
```

### 流程

```
initViewer() 一次 → 每帧 hooks → renderer.render(scene, camera)
C# push（ViewerPanel.PushOnceAsync）→ __dd2Island.show / showMannequin / setMask
  └─ opt = { spec, mannequin: { payload }, body: 体型快照, bodyVersion }：体型与装备同一次推、同一帧换场
  └─ 调度只有一处：Web/PreviewGateway（进程内预览网关）—— 每次 Changed 先 90ms 去抖（`Schedule`），
     single-flight（同一时刻只推一轮），推的过程中再有改动只记 pending，当前这轮结束后按最新状态最多补推一轮（latest-wins）；
     语言切换 / 初始化走 `RequestNow()` 不走去抖；没变化不推、同 key 跳过
  └─ 场景判定（原 ViewerPanel.BuildDesired）与 key / 重试规则已抽成纯类 Web/PreviewSceneBuilder.cs
     （PreviewSceneBuilder.Build + PreviewSceneRules.ResolvePart/SpecKey/PushKey/Decide），ViewerPanel 只提供读数与 JS 调用；
     单测见 `src/DD2OutfitEditor.Tests/Program.PreviewScene.cs`
  └─ 想改 3D 的输入是 `SetPreviewParts`（只由 PushOnceAsync 调）→ `BuildPayload`；**SetPreviewParts 不发 Changed**
     （发了就是 push 自己触发 Mannequin.Changed → 网关再排一轮，同一 key 再画一遍 —— 实测每点一次列表行推两遍、预览分步跳）
  └─ showMannequin 取网格数据并行（Promise.all，保序），首次换装的 70~90 份 /api/mesh 不再串行；
     chainDrift 黑匣子查询 fire-and-forget，不挡网关（否则首帧上传/编译把主线程堵 0.6~0.9s 时会顺带卡住下一次推送）
  └─ scene.show(kind, groups)：先清同类旧组，再 add 新组；可见性应用后 frameIfDisplayChanged 取景
  └─ 没选装备 ≠ 清空：`desired` 为 null 时照样 `SetPreviewParts(null)` + `BuildPayload()`，
     装配路径只有一条，覆盖部位为空就只剩 body/head + 六槽（默认性别 F）；只有 `payload.Meshes` 真为空才清屏。
     以前这里直接 ClearCore，用户报「开了假人不显示，得先选一件装备」。
```

### 契约

- 只有这里能动 `root`；要显示什么必须「造 Group + 调 show」。
- **取景分三类，别混**（用户口径：「位置属于显示」；但「显示开关」和「复位」是两个独立操作）：
  ① **编辑数据**（显示态下的换装备 / 换性别 / 勾部件组 / 换材质）→ **镜头一点不动**，数据跟相机没有因果；
  ② **显示开关**（关 / 开假人本体）与**隐藏态下的内容变化**（隐藏时换装备 / 换焦点件）→ **回中 + 重新取景**
  （`frameAll(true)`：角度保持、`pan` 归零、距离按 `FILL = 0.8` 重算，忽略 `userZoom`）；
  ③ **复位按钮** → 角度 + 取景一起回默认（`resetOrbit()` + `frameAll(true)`）。
  **「该不该取景」的判断全在 C# `Web/PreviewFrameState.cs`（状态机），JS 只执行**：`ViewerPanel.PushOnceAsync`
  每次实际 `show` 前用 `PreviewDisplayKey.FromPayload(payload)` 算显示态键（`BodyVisible`；隐藏态 = `focus` +
  可见 `current` 网格 `名:部位:主子` 按名排序）→ `ShouldFrame(key)` 决定 `opt.frame = true`；岛只按 `opt.frame`
  调 `frameAll(true)`，并把框成没有放在 show 结果的 `framed` 里回传；C# 收到 `ok && framed` 才记账清「待框成」，
  没框成（全隐藏 / 空包围盒）待框成保留 → 下一次推送继续带 `frame = true`。`clearCaches` / 清屏（`ClearCoreAsync`）
  时 C# 调 `PreviewFrameState.Reset()`（岛被切到空 edit 场景后下一次同键也要重框）。
  **`frameAll` 失败不留副作用**：全隐藏时包围盒为空 → 把刚归零的 `root.position` 还原、`pan` 也不提前清（镜头一点不动）。
  错误示范：把 `framedKind/framedBody/framedContent` 这类「上次框的状态」记在 JS 里、失效才记 → 全隐藏时框不成不记账，
  再切回显示判成「显示开关没变」不取景，`root.position` 停在 `frameAll` 提前归零后的原点，脚底落在镜头中心、模型飞到视口上方。
  **可见性必须在取景之前应用**：整场重建路径先 `applyBodyVisibility(payload)` 再 `showScene('mannequin', groups)`，
  `scene.show` 自己不再给假人自动 `frameAll()`。**体型 / 链组 / 动画也要在取景之前落地**：两条路径都是
  `body.applyTo(root)` → `chain.attach(...)` → `anim.attachRoot(...)` → `root.updateMatrixWorld(true)` → `frameNow ? frameAll(true) : false`。
  读数（`inspectCamera()`）：显示态调过视角（`az -0.2 / elv 0.52 / dist 4.5839 / pan [-0.3716,0.2427,0.1697]`）后
  换装备、勾组 → 逐位相同；关本体 / 隐藏态换件 → `pan` 归零、`dist` 按单件重算、角度不变。
- 不解析业务数据、不改编辑模型、不写导出。
- 金属发紫 = `S.metalEnv` 作用于 `applyBareMetal` 的件，属预期；皮肤/布甲不该有。

### 扩展点

- 新渲染通道（描边/后处理）：加在 `initViewer` 与帧回调里，别改 `show` 语义。
- 新相机模式：加导出函数，角度/距离存 `ViewerPrefs`。

### 坑

- WebGL `canvas.getImageData` 在本环境返回全 0 → 画面断言只能截图离线解码。
- 直接给 `scene.environment` 裸 CubeTexture，会让 `metalness=1` 的件发白/发黑（必须 PMREM）。
- `S` 与 `state.js` 共享，改字段前确认没被别处当缓存。

---

## 7. ⑤ UI（Blazor 组件 · 控件 · 样式 · 文案）

### 职责

布局与交互：四栏骨架、各面板、控件长相、文案切换。
**只表达「开哪些功能」，不复制样式与判定。**

### 组成

| 层 | 文件 | 只负责 |
|---|---|---|
| 页面骨架 | `Pages/Home.razor` | 四栏 grid（300fr 300fr 300fr 600fr）+ 三个分界条；按 `EditorContext` 的 `Snapshot` 切面板：左栏按 `Snapshot.LeftList`（网格列表 / 样式列表 / NPC 列表；`Snapshot.BatchActive` = `BatchPanel`）、中栏按 `Snapshot.Center`（`StyleEditor` → 装备修改页、`MeshEditor` → 网格修改页、`None` → 空白、`BatchPanel` → 批量目标）、栏3 角色面板（`MannequinPanel`）、栏4 3D（`ViewerPanel`，按 `ActiveEdit × MannequinVisible` 查表）。左栏三颗列表按钮走 `EditorContext.SwitchLeftList`（意图在 `AppState` 里一次改完并一次提交）。**四栏是所有页面的通用框架** |
| 路由与布局 | `Routes.razor`、`Layout/MainLayout.razor` | 只有 `Home` 一个页面；布局不做业务 |
| 面板 | `ListPanel` `EditorPanel` `PartFields` `OtherFields` `ViewerPanel` `LightControl` `BatchPanel` `FileEditPanel` `AnimationPanel` `ClonePanel` `MannequinPanel` `TopBar` `TitleBarButtons` `UpdateBadge` `BatchToggle` `SettingsDialog` `GateOverlay` `CloseConfirm` `LeftListBar` `LeftActionBar` `MeshListPanel` `EditManagerDialog` | 各自区域的布局与接线 |
| 左栏顶栏（三行 + 筛选 + 搜索） | `ListPanel` / `NpcListPanel` / `MeshListPanel` 的 `.lp-head`（共用 `LeftListBar` + `LeftActionBar`）+ `Web/ListState` + `Web/MeshListState` + `Web/StatusHint` | 三张列表（左栏）的顶栏从上到下同一套骨架（左/中/右三栏统一高度节奏：**顶 12 | 行 24 | 12 | 行 24 | 12 | 行 24 | 12 | 分界线** = 120 + 1px 线）：① 标题行 `.lp-titlerow` 高 24（标题字 18 居中：`list.title` 样式列表 / `npcPreset.listTitle` NPC 列表 / `list.meshTitle` 网格列表；原右端的「NPC / 样式」切换钮 `NpcListToggle` 与 `EditorModeState.ToggleNpcList` 已删）；**样式列表标题行右侧有 `BatchToggle`「批量替换」**（仅 `ListPanel` 有，网格/NPC 面板没有 → 只有样式列表显示；关闭绿框灰字 / 开启金框金字金底同 MOD 徽标，开关不改名）② `LeftListBar`：`网格列表` / `样式列表` / `NPC 列表` 三颗独立按钮（`.lp-btnrow` 三段均分、间距 12，`.ui-btn ui-tog` 当前那张亮）→ `EditorContext.SwitchLeftList(LeftListKind.Mesh|Style|Npc)`：一次换三处（全在 `AppState.SwitchLeftList` 一把锁内改完：左栏列表 + 中栏页 + `Workspace.Select(null)` / 清空绑定与 NPC 装备行 + 3D 模式网格·样式 → `Simulate`、NPC → `NpcEdit`，再提交一次 `AppState.Changed`；`LeftListState` / `CharacterPanelModeState` 只是读 AppState 的薄视图）。中栏页：网格 = 网格编辑页、样式 = 装备修改页，NPC = 空白；两页没选中时都画**空骨架**（顶栏三行 + 分界线 + 底栏常驻，四个顶栏按钮和步数 / 撤销 / 重做全禁用，正文区空着、不写任何提示字；`.e-empty` / `.fe-empty` 与 `editor.empty` / `fileEdit.pickMesh` 词条已删）；`EditorContext.Changed` 驱动 `Home` / 各列表 / `ViewerPanel`；同一张列表再点一次也重新置空；三张列表各自的筛选 / 搜索状态和假人穿着不动③ `LeftActionBar`：`导出` / `网格管理` / `修改管理` 三颗同规格（`网格管理` 按钮 + `NewAssetDialog`；`修改管理` → `EditManagerDialog`，提示 `action.manageEditsTip`）；导出按钮 + `ExportDialog` 从 `TopBar` 挪到这里，反馈写 `StatusHint`（`TopBar` 的 `.tb-hint` 是唯一渲染点，顶栏自己的提示也写它）；当前打开的模态弹窗（导出 / 修改管理 / 网格管理 / 设置）真值在 `AppState.Ui.Dialog`（`DialogKind`，`Context.OpenDialog` / `CloseDialog`），组件只按 `Context.Ui.Dialog` 渲染；弹窗内部选区 / 搜索 / 页签留各自组件（`@if` 重新挂载即默认）④ 中间区拆两块：**筛选区** `.lp-fgrid`（`ui/filter-grid.css`，3×2 满铺格子：直角、不留缝，**线全由 `.lp-fgrid` 容器底色画，全是 1px**（`padding: 1px` 画四周外框、`gap: 1px` 画内部横竖线；`.lp-head` 不再写 `border-bottom`，否则顶边叠成 2px；整块高 51 = 24×2 + 1 + 2），格内控件圆角 0、无自带描边（按钮自己不描边），悬停 / 打开 / 聚焦用底色反馈；`.lp-head` 只到第三行按钮为止，其下分界线后就是它，通栏满宽；`UiFilterBar` 的根 `.fb` 用 `display: contents` 让三个下拉直接当栅格格子）+ **滚动区** `.lp-list`（列表行，只有这一段滚）。格子排法（第一行三格；第二行 搜索跨前两格 + 状态占第三格）：样式 = `UiFilterBar` `BlankAll CategoryWide`（装备槽占 2 格 · 性别，`ListState`）+ `.lp-search` + `UiEditFilter`；NPC = 性别下拉 · 种族下拉 · 排序下拉（`UiSelect`：置空灰字「排序」/ 默认 / 首字母，`NpcListPanel` 私有字段）+ `.lp-search` + `UiEditFilter`；网格 = `UiFilterBar Equal BlankAll`（装备槽 · 网格槽 · 性别，`MeshListState`，`FilterScope.ForBatchSource`）+ `.lp-search` + `UiEditFilter`。三张列表的筛选下拉首项都是空值项、不填内容（`UiFilterBar BlankAll` / 直接 `new("", "")`），框里显示字段名的灰色占位字（`UiSelect.Placeholder`：装备槽 `filter.slot` / 网格槽 `filter.meshSlot` / 性别 `mq.genderAny` / 种族 `mq.speciesAny` / 排序 `npc.sortTitle` / 状态 `filter.edit`）；「不筛选」只是这个空状态的叫法，界面上不出现这三个字 |
| 网格修改页（网格分组） | `FileEditPanel` + `Web/FileEditState` + `ui/file-edit.css` | 改组件在导出库；网格管理「改组网格列表（N）」/ 修改管理的还原（删导出库那件）走 `NewAssetState.RevertReplace` → `MeshReverted` 事件 → `FileEditState.InvalidateMesh`。网格修改页**绑定网格、不绑定装备**：左栏展开区 / 网格列表点网格行 → `EditorContext.OpenMeshEdit(MeshEditTarget(Mesh, Part, Sub, Gender, Style))`（显式关 NPC 装备页 + 绑定 + `Center = MeshEditor`，一次发 `Changed`；假人性别由状态机在 `Commit` 里按 `TargetGenderNoLock` 跟到网格性别，见「假人性别」条）；顶栏已没有模式切换按钮（`ModeSwitch` 已删；网格修改页只从左栏网格行 / 部位块「编辑」进入），没有绑定网格时中栏画空骨架（顶栏三行 + 满铺三段条 + 分界线 + 底栏照画，保存 / 取消 / 复原 / 展开 / 默认 / 折叠与撤销 / 重做全禁用，正文空着、不写提示字；第二行 `.fe-meta` 空时放一个 `\u00A0` 保住行高）。顶栏第一行 = 网格名（`.fe-item`，收藏的网格金色 `.fav`），第二行 = `部位代码 · 性别`（部位硬编码 `AM` / `BD` …，不翻译不加注释）。编辑页主件块 / 子件块的行盒 24 行右端各有「编辑」按钮（`group.edit`，右对齐 `.pf-gedit`；主件块绑主网格、子件块绑子网格）→ `EditorContext.OpenMeshEdit`（模板同一个）→ 再点「编辑」必能进网格编辑（旧 `Modes.Switch` 同值早退导致「再点无效」的 bug 已消）；切进网格修改页后 `ListPanel` 渲染完用 `__dd2List.revealSel` 把左栏高亮行（`.lp-row.sel` / `.lp-drow.sel`）拉回屏中。中栏树只画这一张网格：网格 → 组（`Group {gid}` + 组名，行尾不显示条数，`N 条 submesh` 走 `.fe-gname` 的 `data-tip` 气泡）→ submesh（只写 `Submesh N`，材质名走 `.fe-sub-name` 的 `data-tip` 气泡；可见词条 `fileEdit.subShort`、气泡 `fileEdit.submesh`）→ 连通块（只写 `连通块 N`，顶点/面数走 `.fe-comp-name` 的 `data-tip` 气泡；可见词条 `fileEdit.compShort`、气泡 `fileEdit.comp`；叶子行不留箭头占位，文字紧跟展开线格），没有装备层。**眼睛逐项改 3D 预览**（不写样式行掩码、不写文件）：`FileEditState.SetHidden(mesh, [(源 submesh, 连通块号)], hidden)` → `ApplyPreview` 给 payload 的该网格加 `hiddenComponents`（源 submesh 下标 → 要藏的连通块号）→ 岛 `preview-island.js:applyHiddenComponents` 只在索引缓冲里滤掉那些连通块的三角形（顶点缓冲不动；连通块号与 C# `MeshGroupSurgery.ComponentLabels` 同一套 union-find，按最小顶点号排序）。树行可折叠（网格 / 组 / submesh 头部的 `.fe-chev` 箭头，`arrow-down.svg` mask，收起转 -90°；状态是面板本地的 `_collapsed` 集合，键 `m|mesh` / `g|mesh|gid`，以及 `_openSubs` 集合存**展开的 submesh** `s|mesh|gid|idx`——**submesh 默认折叠、不显示连通块行**，切绑定的网格时清空回到默认；`IsClosed(s|…)` = `!_openSubs.Contains`，点箭头/ToggleCollapse 切换；组 / 网格默认展开）；展开线走 `.fe-g` 格子（每层 12px：`.v` 整格竖线、`.e` 上半竖线+横折=最后一个兄弟、`.ec` 整格竖线+横折=下面还有兄弟；叶子行不留箭头占位（`.fe-chev-sp` 已删），文字紧跟展开线格）。**展开箭头与展开线共列**：`.fe-chev` 用 `margin-left: calc(-1 * var(--sp-2))` 与前一列 0 间距（抵消行 `gap: 6`），箭头（按钮 24 居中）中心 = 展开线格中心（行盒内 42 / 60 / 78…），下一层竖线正对上一行箭头中心；**组间不留空隙**：`.fe-mesh { gap: 0 }`（组是 `.fe-mesh` 的兄弟，有 gap 会把 `::before` 竖线切断），网格头到第一组的 3px 用 `.fe-mesh-head { margin-bottom: var(--sp-1) }`。眼睛按行：组 = 它的全部连通块、submesh = 它自己的、连通块 = 它自己、网格行 = 整张；全部藏在最左同一列（`.fe-eye` + `eye-on/eye-off.svg` mask）；行盒走全局规则——**左右边距 12**（`.fe-body { padding: var(--sp-3) 0 }` 不设左右 padding、无 margin-right；`.fe-mesh { margin: 0 var(--sp-3) }` 给行左右各 12 → 行盒 = 栏左+12 … 栏右−12，与左栏 `.lp-row` 同一条线；滚动条是统一浮层（见 §7），不占布局宽、不挤压内容）、盒内与内容边距 6（四类行 `.fe-mesh-head/.fe-group-head/.fe-sub-head/.fe-comp` 都 `padding: 0 var(--sp-2)`，`.fe-mesh-head` 不再清零 padding-right；眼睛落 栏左+18、组管理按钮右缘 = 栏右−18，正好贴浮层 thumb 左缘（thumb 6~18））。**组管理按钮 = 行盒高 24、顶行盒右边**（去掉 `data-size="sm"`，`.fe-mesh-head { padding-right: 0 }`；实测按钮 561..609 / 182..206，高 24 = 行盒高、右 = 行盒右）。**组件行（网格行 `.fe-mesh-head`）不给描边和阴影、悬停不做特效**：hover 只管组内行 `.fe-group-head:not(.sel)` / `.fe-sub-head:not(.sel)` / `.fe-comp:not(.sel)`（背景 `--bg-hover` + `outline: 1px var(--accent)`），网格行悬停什么都不变（实测：force :hover 下 mesh-head 底色透明、outline none；其余三行有底有描边）。**选区（多选）**：`FileEditPanel._selected: HashSet<string>`（键 `mesh|gid|source|comp`，换绑定的网格清空）；点一行 = 切换（这页本身就是 Ctrl 式多选，不用按 Ctrl：行内连通块全在选区 → 取消，否则 → 全选）；Shift+点 = 从锚点（最近一次点击的行）到这一行的范围（按当前可见树序 `FlatRows()`，替换选区）；选组 = 它的全部连通块、选 submesh = 它的连通块；选中态走通用样式（组内行 `.fe-group-head.sel` / `.fe-sub-head.sel` / `.fe-comp.sel` 一个样式 = `--accent-bg` 底 + `inset --accent` 1px，同 `.lp-row.sel`）；眼睛 / 折叠箭头按钮都 `@onclick:stopPropagation` 不触发行选中。**高亮选项一次性拖动**：拖动源行的连通块全在选区里 → `_dragKind="sel"` → drop 到组头 `FileEdit.MoveComponents(mesh, [(fromGid, source, comp)…], toGid)`（`MeshGroupDraft.MoveComponents` 批量挪 + `Absorb`；同组 / 重复 / 目标不存在跳过；一条没挪返回 false 不算步）→ 选区键跟着改到目标组（只挪与目标组同一张网格的连通块）。**拖动时全组折叠**（用户口径：「是全组折叠啊 不是其他组折叠」）：`OnDragStart` 把所有网格的全部组 `g|mesh|gid` 都塞进 `_collapsed`（被拖的那组也折）。源行随之被拆出 DOM → 源节点上的 dragend 冒泡不到 document（Blazor 委托收不到）→ 另挂 JS 兜底 `__dd2Island.fileEditDragGuard(dotNetRef)`（document 捕获监听 dragend / mouseup / mousemove / Esc，拖完后第一个信号回调 `[JSInvokable] OnDragGuardEnd` 只还原折叠、不动拖拽状态），drop 走 Blazor 的 `OnDropGroup`→`OnDragEnd` 还原；`_dragCollapsed` 是拖动前快照。实测真鼠标（CDP `Input.dispatchMouseEvent`）：拖动中 44 sub / 499 颗 → 0 / 0（23 组只剩组头）→ 落到 Group 23：修改 1 步、Group 23 10→11 颗、树展开回 45 sub；松开在空白处取消 → 下一次 mousemove 还原 44 / 499（原生拖拽里取消不补发 mouseup、dragend 发在被拆掉的源节点上）。**拖拽贴边自动滚动**：同一份 JS 兜底里挂 `dragover`（document 捕获）记指针位置，指针进 `.fe-body` 顶/底感应区（`EDGE = 24` = 行高，x 要在 `.fe-body` 内）就用 `requestAnimationFrame` 按帧改 `scrollTop`——越靠边越快（`step = 2 + (1 − 距边/24) × 16`，最大 18px/帧）；指针回中间即停，滚到头停；拖完（guard 的 `off()`）一并 `cancelAnimationFrame`。实测（视口 560、拖动中折叠态 scrollHeight 753 / clientH 341 → 可滚 412）：底边 dragover 0.5 s → scrollTop 0→412（到底）；中间 → 停住 412=412；顶边 0.5 s → 回 0；Esc 还原折叠后 scrollTop 0。实测（Tops_007 am）：点 Group 14 → 9 颗连通块 + 组行 + sub 行全选中；再点 → 归零；点 sub#0 → 10 颗；点连通块 0 + Shift 点连通块 5 → 6 颗；加选跨组 1 颗 → 7 颗；拖前 44 sub / 499 连通块 → 拖动中 1 sub / 10 连通块（23 组只剩被拖那组）→ 落到 Group 23：修改 1 步、Group 23 = 4 sub / 17 连通块、Group 13 剩 4 颗、选区 7 颗跟着进 23；撤销 → 0 步、13 回 10 颗、23 回 10 颗。岛里连通块编号只对原始索引（`__dd2FullIndex`）算一次钉住，过滤/恢复都从它重建（拿过滤后的索引重算会重新编号）。**3D 部位高亮（行悬停）**：`__dd2Island.hoverFileEdit({ mesh, parts: [{ sub, comps }] }, on)` —— 统一走 `highlight.js:highlightTris`（叠加网格 + 克隆材质 emissive 混色，见上文高亮条）：`comps: null`（网格/组/submesh 行）取该 submesh 的原始完整索引 `__dd2FullIndex`（被眼睛隐藏的连通块也包含 → 隐藏的组 / submesh / 整个网格悬停同样点亮）；`comps: [块号]`（连通块行 / 部分组）用 `compTriangles`（同样取原始索引）；不再改原网格材质，`clearHl` 销毁叠加；行自身描边走 CSS `:hover`。顶栏与编辑页 `.efixed` 同一套（标题 / 副标题 / 第三行）+ 顶栏下沿一条满铺三段：第三行左侧 = `保存` / `取消` / `复原` 三颗 `.ui-btn`（左对齐 12；取消 = 丢弃这张网格的草稿；复原 = `NewAssetState.RevertReplace(mesh)` 删导出库那件（原版回 pak / 导入件回导入库原件）——与「网格管理」的还原 / 修改管理「恢复」同一条路（`MeshReverted` → `InvalidateMesh`），只在 `Assets.CanRevert(mesh)`（replace / edited 件）时可点，结果写 `_message`（`fileEdit.restored` / `fileEdit.restoreFailed`）；面板注入 `NewAssetState` 并订 `Assets.Changed`、`Dispose` 成对退订）。顶栏下沿 = 满铺三段（`展开` / `默认` / `折叠`）：容器直接用左栏筛选区 `.lp-fgrid`（在 `</header>` 之后、不在 `.fe-head` 的 padding 里，通栏满铺、直角、不留缝、1px 线由容器底色画、三格等分；`.fe-head` 不再画 `border-bottom`，条的上框即分界线），格内按钮 `.fe-viewseg-btn` 照 `.lp-fgrid` 里的下拉（铺满格子、直角、无自带描边；常态 `--bg-2` 底 / `--fg` 字，悬停 `--bg-hover`，选中 `--accent-bg`，禁用 `--fg-off` 字 + `--bg-0` 底）；亮态按树的实际状态算、不记「上次点了谁」——网格节点收着 → `折叠`、没有收着的组且所有 submesh 都开着 → `展开`、其余 → `默认`；展开 = 网格/组/submesh/连通块全开，默认 = 清 `_collapsed` + `_openSubs` 回默认展开度（网格 + 组展开、submesh 连通块收起），折叠 = 网格下全部收起只留网格头。都只针对这一张绑定的网格：保存 = `FileEditState.Apply(mesh, part, sub)`（部位 / 主副来自绑定；写替换件 `NewAssetState.WriteMesh` 同步落盘 + 新 gid 掩码补位 `WorkspaceState.SetPartMaskBits` 立即 `SaveNow()` 整份落盘）；`ViewerPanel.BuildDesired` 在网格编辑层用 `FileEditPreview.Build`：只画绑定的那一张网格（`Focus` = 它的部位，**Mask 恒留空 = 全 gid 可见**，从样式点「编辑」进来也不被样式掩码锁住）；开假人 = 假人着装 + 这张网格，关假人 = 只剩这张网格。步历史（`FileEditState` 每网格一份 undo/redo 栈，元素是 `MeshGroupDraft.Snapshot()` 的 Before/After 深拷贝 + 全局递增 Seq；「新建组」空组不进计划不算一步）：底栏 `padding:12px` + 行盒 24 → 文字「修改 X 步」（超长省略，X = 这批网格未撤销的 undo 步数）| flex 自动 |「撤销」「重做」两颗 `.ui-btn`（跨网格按 Seq 先撤销最近一步、重做下一步）；「应用 / 全部撤销 / 换数据 / 丢弃草稿」都清对应网格的步历史。左栏底栏 `.lp-count` 同步为上下 18、左右 18、行盒 12（外高 49）。拖拽先落草稿（`Core/Editing/MeshGroupDraft`：组→组合并；submesh / 连通块→组换组，目标组同源 submesh 自动吸收，连通块拖进新组自动建 submesh；拖空的 submesh 自动删、空掉的旧组跟着删；网格行的「组管理」按钮开弹窗（壳用网格管理的 `.na-mask/.na-dlg` 上标题 / 中列表 / 下按钮）：列表按**部位固定组表**（`WorkspaceState.GroupTable` → `MaskView.Groups`，查 `TopsAmPartFlags` 等）逐位列出全部组，每项卡片 = `Group {位号} {组名}` + 下一行 `包含 submesh x`，右侧「开启 / 关闭」按钮（开启 = 这个组存在；关闭 = 删掉它；组里有 submesh 时锁死在开启、按钮禁用）；**整张卡片可点**切换（卡片 `@onclick="() => DlgToggle(r)"`，按钮 `@onclick:stopPropagation` 防冒泡双触发；可切卡 `cursor: pointer` + 悬停 `--bg-hover`，含 submesh 的锁卡 `.locked` 点击无效、`cursor: default`）；卡片刻意排版 6|字盒12|6|字盒12|6，按钮 24 高上下居中（上右下 9）。字色只有一个绿：组号 / 按钮字 = 文字绿 `--fg`，组名与「包含 submesh」= 灰 `--fg-dim`，框线只在框上用：卡片边框 / 按钮边框开 = 描边绿 `--accent`；关 = 字与框全灰（`--fg-dim` / `--fg-off`）。描边绿（`--accent` / `--line*`）不许出现在 `color` 上。下按钮「取消」「确定」：确定才把这一批开 / 关一次写进草稿（`MeshGroupDraft.ApplyGroupEdits`，一个 `HistoryStep`，可撤销 / 重做），取消全退。（不提供新建组 / 改名的编辑：能用的组号与组名由部位表固定决定；新开的空组按 gid 插进组列表——插在最后一个 `Gid ≤ 新号` 的组后面、没有就最前，不追加到末尾。**空组要落盘**：组管理里开启的组 / 新开的占位组在计划里留一条 `Submeshes = []` → 手术给每个 LOD 建一个 0 条 submesh 的 `MeshGroup`（`submeshCount/vertexCount/indicesCount = 0`，按计划组序插好），`ToPlan()` 不再丢空组（`IsDirty` 因此把「开了一个新组」算改动、应用可点）；`/api/mesh` 的 `groups` 只有有几何的条目，所以 `MeshJson` 另带 `gids`（本 LOD 全量组号含空组）；C# 侧 `MeshLookup.GidsAsync` 直接调 `MeshReader.GroupIds`（同样取 LOD0 全部 `MeshGroups`，含空组）；落盘后 `MeshLookup.Invalidate(mesh)` 撤掉 gid 缓存（原先只在 `StylesChanged` 清），否则退回编辑页「部位件分组」还是旧组表、新开的组列不出来。提示语是 `fileEdit.applied`（「已写入 {0}」），不是 `fileEdit.appliedN`（那是批量页的词条）。）树里「＋ 新建组」已换成「组管理」；空组不进计划），点「应用」才 `MeshGroupSurgery.Apply` → `NewAssetState.WriteMesh` 写盘，新建的 gid 自动补进该部位（主/子）掩码位（`WorkspaceState.SetPartMaskBits`）。写盘成功后 `SceneAssembler.ClearGidCache` + `FileEditState.GeometryVersion` 让 3D 重取几何 |**拖拽先落草稿**（`Core/Editing/MeshGroupDraft`：组→组合并；submesh / 连通块→组换组，目标组同源 submesh 自动吸收，连通块拖进新组自动建 submesh；拖空的 submesh 自动删、空掉的旧组跟着删；「＋ 新建组」立空组当落点，空组不进计划），点「应用」才 `MeshGroupSurgery.Apply` → `NewAssetState.WriteMesh` 写盘，新建的 gid 自动补进该部位（主/子）掩码位（`WorkspaceState.SetPartMaskBits`）。写盘成功后 `SceneAssembler.ClearGidCache` + `FileEditState.GeometryVersion` 让 3D 重取几何 |
| 角色面板顶部三行 | `MannequinPanel` 头部 `.mq-top` | 高度节奏对齐左栏顶栏（顶 12、左右 12、下 12 到分界线，行高 24、行间 12，背景 `--bg-panel-head`）：① 标题行盒 24（`.mq-title` 18 号粗体 + 左缩 6），**没有男/女分段**（已删；假人性别由状态机跟随当前编辑目标自动切换（样式行 / 网格修改页绑定的网格 / 批量穿着行），或选 NPC 外观切换，初值 `F`）；**NPC 编辑态下选中 NPC 时标题改成该外观的显示名**（同 `NpcRow.DisplayName`：有真名用真名，没真名 `{代号}·p{N}` 如 `ch300021·p2`；未选中仍是「角色面板」）；标题行右侧一组（`.mq-head-right`，间距 12）：**收藏星 `.ui-star` 在左**（仅选中 NPC 时显示，点它 `Favorites.ToggleNpcAppearance(Preset.Selected.Id, Preset.SelectedAppearance)`（按当前外观条目 P{N}），收藏后标题名称变金 `--warn`；名称样式同网格名 `.fe-item` / 样式名 `.e-item`：18/700/line-height 1 超长省略） + `NPC` **纯状态标记**在右（`.mq-npc-badge`，仅在 `PanelMode.IsNpcEdit` 显示，金框金底金字，`--warn` / `--warn-bg`，提示 `mq.npcEditTip`，不可点；原「模拟」按钮已删）；② `隐藏角色` / `显示角色`、`动作` 两颗（左对齐、间距 12）：假人开关按钮用通用 `.ui-btn ui-tog on` 绿框绿底绿字（两态样式不变），假人显示中 = 文案「隐藏角色」、已隐藏 = 「显示角色」（提示 `mq.visible`，`mq.hideChar` / `mq.showChar`）· `动作` 按钮（独立动作页，提示 `mq.actionTip`；**开关**：点进动作页、再点退出回进动作页之前的模式（模拟 / NPC编辑），`Context.ToggleActionPanel()` → `AppState.ToggleActionPanel`，进动作页时记 `_panelBeforeAction`）。3D 模式由左栏列表按钮经 `EditorContext.SwitchLeftList` 切（网格 / 样式 → `Simulate`，NPC → `NpcEdit`），`CharacterPanelModeState` 仍是三态（`Simulate` / `NpcEdit` / `Action`）；③ `保存` / `取消` / `复原` / `对照` 四按钮（同装备修改页 `.e-actions`，左对齐间距 12；**作用在 NPC 修改上、只作用当前 NPC（套 + 外观），只在 NPC编辑 模式下可用**；提示 `mq.npcEditOnly`）：`保存` = `Preset.ApplyCurrentNpc()`（只提交当前 NPC 的草稿＝各套槽位 + 该 NPC 头发 + 体型 / 脸部，清该 NPC 步历史；当前 NPC 有草稿才可点）· `取消` = `Preset.CancelCurrentNpc()`（当前 NPC 全部草稿＝套 + 头发 + 体型 / 脸部清零、清该 NPC 步历史、对照弹起；`Preset.NpcChangesCleared` 让面板从 `Preset.NpcBodyUi` 重新载入 `_npcBody`）· `复原` = `Preset.RestoreCurrentNpc()`（删当前 NPC 已应用改动（各套 + 头发 + 体型 / 脸部）回原表 + 草稿 / 步历史一并清掉、对照弹起；当前 NPC 有已应用才可点）· `对照` = `.ui-tog` `Preset.ToggleCompareOriginal()`（按下时 `SyncMannequin` 改用原表外观 = `Baseline(…, withApplied:false)` + 原表发型，面板推 `IslandBodySnapshot()` = NPC 原身形、面板下拉仍显示草稿；当前 NPC 有改动才可点，改动没了（撤销 / 取消 / 复原 / 换 NPC / 换外观）自动弹起） |
| 角色面板 装备页签 | `MannequinPanel` 装备行 | 七个分类行（Tops / Pants / Helm / Facewear / Mantle / Underwear / Backpack；头发已挪到 体型→头部，标题与占位都叫「发型」`mq.hair`)= 标签 + 下拉 + 末尾「编辑」（`.ui-btn` 默认档 **24 高**，不是 sm；贴右；按钮右边缘距面板边界无滚动条 **12**、有滚动条时「→6→条12→6→边界」；下拉左边缘落 12、类别字落 18，都是 12+6）。七个槽下拉空项不填文案 + `Placeholder` 灰字 = 游戏内槽位名（`mq.slot<分类>`：Helm 头部护甲 / Head Armor，Tops 身体护甲 / Body Armor，Pants 腿部护甲 / Leg Armor，Mantle 披风 / Cloaks，Facewear 面饰 / Facewear，Underwear 内衣 / Underwear，Backpack 背包 / Backpack）。点「编辑」= `EditorContext.EditFromMannequin(Workspace.RowOf(样式, 性别))`：模拟 → 左栏切回样式列表 + 中栏装备修改页 + 3D 模拟 + 选中这件；NPC编辑 → 中栏开这件的装备修改页（`OpenNpcEquip`）、左栏留 NPC 列表；**这一格就是当前装备时按钮保持 `.on` 选中态**（与显示/隐藏按钮同一个 `.ui-btn.on`）。装备页七槽列表最后一行 = **「隐藏外观」/「显示外观」满宽按钮（仅 NPC编辑 渲染；通用 `.ui-btn ui-tog on` 绿框绿底绿字，两态样式不变，文案 `mq.hideGear` / `mq.showGear`）**：纯 3D 预览开关，挂在假人切片的 NPC 预览那份（`OutfitSet.HideGear`，`Mannequin.ToggleGearHidden()` → `AppState.ToggleMannequinGearHidden`，一次 `Man` 提交）——不写盘、不记 prefs、不进 NPC 草稿步数；`MannequinState.BuildPayload` 传 `Request.HideGear`，装配时七槽件与「当前装备」覆盖都不进 payload、部位表 6 个装备大类全 ×，body / head / hair 照常。**批量页锁住**（`Batch.Active` → `disabled`，title 换 `mq.editLocked`）；空槽也禁用 |
| 角色面板（假人卡片）几何 | `MannequinPanel` 的 `.mq-panel` | **四栏骨架的栏 3**：独立常驻栏，宽高 100%、底色 `--bg-panel`、`padding: 0`（顶栏 `.mq-top` 自带 12/12/12 内边距，正文 `.mq-pane` 自带左右下 12，底栏通栏）；栏宽归 `Home.razor` 的 grid（默认 300、下限 300，可经「栏2|栏3」分界条拖）。**不再是 3D 上的浮层**：没有折叠态 / 淡显 / 「固定」按钮（`prefs.json` 的 `Pin` 字段已随之删除，`--bg-glass` / `--w-mq-col` / `--h-mq-collapsed` 三个 token 一并删）。内容 flex 撑满，只有 `.mq-scroll` 滚 |
| 角色面板 行序 | `MannequinPanel` | 顶部三行（见上）→ 分界线 → 正文：**动作模式**整页换 `AnimationPanel`（动作集 / 曲目 / 加载中 / 播放中真值在 `AppState.Ui`：`AnimSet` / `AnimMotion` / `AnimLoading` / `AnimRunning`，面板只读 + 调 `Context.SetAnimSet` 等；`_motions/_sets/_amps/_snap/_timeText` 是面板本地派生缓存，mixer 推进与时间采样仍在 JS；第一行 = 标题 `动作列表`（`mq.animList`，文字落 18）；第二行起是原有内容：选择框（动作集 `UiSelect`）+ `停止` 按钮在上（+ 扫描/错误提示），动作列表在下面全部展开 + 滚（**隐藏滚动条**：`.an-scroll` 走 `scrollbar-width:none` + `::-webkit-scrollbar{width:0}`，滚轮仍可滚、不再给滚动条让位；第一行距上方 12（`.an-row` 的 margin-bottom）、最后一行距底栏分界线 12（`.mq-pane` 的 padding-bottom，`.an-list` 自己 margin 0）；行 = 框边│6│名称（flex 吸收空白）│静态│12│时间│12│星标│6│框边——`.an-item` 高 24、左右 padding 6，hover / `.on` 同原逻辑；**列表行不再显示幅度度数**（没有匹配度 / 度数文字），四肢 ≤5° 的行在时间左侧多一格 `静态` 标签（`.lp-edited`「已修改」同款纯字金色），非静态行不占这一格；时间固定 `00.0s` 规格（`duration.ToString("00.0")+"s"`，灰字等宽数字，左距 12）；行尾一颗收藏星 `.lp-star`（距时间 12、星右缘离框边 6）= `Favorites.ToggleAnim(动作集, motion 全名)`，键 `anim:<动作集>#<motion名>`，收藏后置顶（`FavoritesStore.Pin`）+ 名称金色 `.an-mname.fav`）；没有页签行）；其余模式是页签行（`装备 / 体型 / 克隆`；当前页签、二级页签与体型预设名真值在 `AppState.Ui.MannequinTab` / `MannequinBodyTab` / `MannequinBodyPreset`，`SetMannequinTab` / `SetMannequinBodyTab` / `SetMannequinBodyPreset` 一次 `Ui` 提交；离开 NPC编辑 时 Commit 把停在 clone 的页签落回 gear）→ **装备**（**七槽**：`MannequinState.Categories` = `StyleTerms.CategoryOrder` = Tops / Pants / Helm / Facewear / Mantle / Underwear / **Backpack**；**模拟**改假人 `Mannequin.SetSlot` / `Mannequin.Slots`，**NPC编辑** 改当前 NPC 那套的草稿 `Preset.SetSlot` / `Preset.Slots`，候选也换成 `Preset.Candidates`；背包只进数据 / 草稿 / 导出，3D 不画 = `SceneAssembler.PartsByCategory` 没有 Backpack）/ **体型**（二级页签 + 滑块；体型值是两模式各一份：模拟 = `_bodyValues`（落 prefs），NPC编辑 = `_npcBody`（基线来自当前 NPC 外观，改动记草稿步、不落 prefs）；切模式 `OnPanelModeChanged` 把激活那份推给岛、进 NPC编辑 先载入 NPC 身形；`_npcBody` 只是面板显示缓存（从 `Preset.NpcBodyUi` = 草稿 → 已应用 → 原表载入；「有没有草稿」问 `Preset.CurrentNpcHasDraft`）/ `IslandBodySnapshot()`（NPC编辑 对照中推 NPC 原身形、不改 `_npcBody`）/ `Preset.NpcChangesCleared` → 按 `Preset.NpcBodyUi` 重载 `_npcBody`；**头发**从装备页挪到这里——`头部` 子页签最后一项：标签「发型」+ `UiSelect`（候选 `Mannequin.HairOptions`，首项空值不填文案 + 灰字占位「发型」）；模拟改 `Mannequin.SetHair`，NPC编辑 改当前 NPC 外观的草稿 `Preset.SetHair` / `Preset.Hair`；**体型预设行**（四部位子页签下面，`.mq-presetbar` = 一个分段控件（同 `.ui-seg` 观感：外框 1px `--line` + 圆角、段间 1px 分隔线）= 选择框 `UiSelect` 2fr + `新建` / `删除` 1fr:1fr 满铺）：下拉候选 = `BodyPresetStore.Presets`（首项空值 + 灰字占位 `mq.bodyPreset`）；选中即套用（`OnPresetPicked` → `ApplyBodyPreset`：`Body.BeginStep` → `Body.Copy(当前模式, 当前性别, PresetValues)` → `Body.CommitStep`，NPC修改 下记一步可撤销；套到别的性别按 `BodySliderMath.Quantize` 夹到当前性别范围 / 步长，缺键回中性）；`新建` 弹简单卡片 `.mq-pcard`（无标题栏 / 无分隔线：`预设名称` 标签 + 输入框 + `确认` / `取消`；空名 / 重名禁用确认，`mq.bodyPresetExists` 提示；回车同确认），确认 = `Body.Snapshot(当前模式, 当前性别)` + `BodyPresetStore.Add(名字, 当前性别, sim|npc, 值)` 并选中；`删除` 弹同款简单卡片（`mq.bodyPresetDeleteAsk` + `确认` / `取消`），确认 `BodyPresetStore.Delete` 并清空选择；选中名真值在 `AppState.Ui.MannequinBodyPreset`（`SetMannequinBodyPreset`）；`BodyPresetStore.IsReadOnly` 时新建 / 删除禁用；手动改滑块 / 重置体型 / 换 NPC 外观 / 换性别 / 切模式 / NPC 草稿撤销重做都清掉预设选择（再选同一预设才能重新套用）；头发归外观、不归装备；当前性别没有的滑块（`BodySliderDef.Available(性别)` = `body-sliders.json` 的 `genders` 不含该性别，如男性胸部聚拢 / 胸部位置）整行 `.mq-f.off` 灰掉：名字 / 数值框 `--fg-off`、数值框底 `--bg-0` + 降透明、滑条降透明，输入与滑条都 `disabled`，事件入口再兜底拦掉；套用体型预设时这些滑块保持当前值不改；体型页签常开）/ 克隆（`ClonePanel` = 替换NPC套装模块；**只在 NPC编辑 模式可用**——模拟时按钮 `disabled` + 提示 `mq.npcEditOnly`，停在克隆页签切回模拟时 `_tab` 落回装备页）。底栏（`.fe-bar`，外高恒 49 同左栏 `.lp-count`：`.mq-panel > .fe-bar { min-height: var(--h-bar) }`，内容不满 24 高的动作时间 / 空克隆底栏也撑齐）按模式：**模拟** = 按当前页签一颗占满整行的重置按钮（`.mq-reset`：装备页 → `重置装备` = `Mannequin.ResetSlots`：清当前性别那套七槽，但**保留当前装备（`_workspace.Selected` 同性别、同分类、槽位值就是该行 Style）占着的那一格**——选中样式行时它会写进同一份七槽记录，重置只清假人额外穿着的、不把当前装备一起清掉；没选行 / 性别不符 → 全清。体型页 → `重置体型` = `OnBodyReset`，克隆页无；**两颗都只重置当前性别那套，不一起重置男女**；正文页里不再有这两颗按钮）；**NPC编辑** = `修改 N 步` + `撤销` / `重做`（N = `Preset.StepCount`；草稿步历史 `NpcDraftHistory` 按 (NPC, 套) 各存一份 undo / redo 栈，纯内存、关软件即丢；一步 = 改一个槽 / 克隆套用一次 / 体型滑块拖动松手或数值框提交一次（`UiSlider` 的 `Change` 事件收尾，拖动中 `Input` 只拍开始前快照）、同值不记步、新步清 redo；撤销 / 重做写回草稿、体型那一步由 `NpcPresetState` 直调 `BodyShapeState.ApplyNpcBodyDraft` 写回 NPC 体型那份 + 发 `Changed` 推 3D（不再经面板事件转发）；NPC编辑 与 模拟 完全独立，模拟不记步）；重置由顶部 取消 / 复原 代替；**动作** = 时间（`mq.animTime` 绿粗标签 + `1.23s / 2.0s` 灰值，由 `AnimationPanel` 的 `TimeChanged` 回传，不是步数统计）。**已删除**：灯光滑块行（挪到 3D 岛左上角 `LightControl`）、贴图 / 物理 / 复位 三按钮（贴图与物理全局恒开、复位绑 3D 中键）、整个姿势页签与 `PosePanel`、NPC 选择组件（性别/种族/套装 筛选 + NPC 列表 + 展开区） |
| 角色面板 克隆页签 | `ClonePanel`（`MannequinPanel` 克隆页签内） | 两块：**替换NPC套装** + **替换NPC体型**（`NpcPresetPanel` 已删，克隆区只在角色面板）。每块同一套布局（三列等分栅格 `.np-cfilters` / `.np-crow`，列距 12，行盒 24，块内行距 12，块间 24，`.cl-block` 包一块）：① 标题行 `.np-clone-title` 高 12（字盒，不是 24；文字 `npcPreset.clone` / `npcPreset.cloneBody`）② 筛选行 `.np-cfilters`：**性别（强制锁当前 NPC 性别，`Disabled` 只读）/ 种族 / 排序**（种族 / 排序置空灰字占位，排序候选 默认 / 首字母；来源候选走 `NpcFilter.ApplyNpcs`，性别固定当前 NPC）③ NPC 选择框 `.np-row > .np-pick`（通栏；空值项不填文案 + 灰字占位 `npcPreset.pickNpc`「选择 NPC」）④ 操作行 `.np-crow`：套装块 = 套装下拉占左列 + `应用`（`.cl-apply`，`grid-column: 3`）占右列；体型块 = 只有 `应用` 占右列。**体型克隆的来源选择框另有体型预设**（排在收藏的 NPC 下面、其余 NPC 上面；只列与当前 NPC 同性别的；名字 `* {预设名}`、候选项值 `preset:{名字}` 与 NPC id 区分；来源 NPC 与预设互斥，`Preset.SetCloneBodySource` / `Preset.SetCloneBodyPreset`，两边互相清；预设来源选中即预览该预设体型（`CloneBodySourceUi` 在预设来源下 = 当前 NPC 体型叠上预设可用滑块、按当前 NPC 性别量化，该性别没有的滑块保持当前值），`应用` 走 `Preset.ApplyBodyClonePreset` 写进当前 NPC 当前外观体型草稿记一步可撤销；`BodyPresetStore.Changed` 驱动候选刷新。**没有预览按钮：选完来源 NPC 或预设即预览**（套装块：套号自动回套1、3D 立刻预览来源套1，换套号预览跟着换；体型块：3D 体型立刻预览来源角色体型）；清空选择回当前 NPC。**预览只在克隆页有效**：离开克隆页（`MannequinPanel.SwitchTab` → 装备 / 体型）、切出 NPC编辑、换或取消 NPC 都 `Preset.ClearClonePreview()`（套装 + 体型来源一起清，假人回当前 NPC 草稿）。`ClonePanel` 的来源下拉跟 `Preset.CloneNpcId` / `CloneBodyNpcId` 对齐（Preset 清了这边也清，不留旧选择）。错误示范：预览挂着不丢 → 假人一直穿来源 NPC 全套，面板 / 编辑页还是当前 NPC 的，编辑什么都看不到。两块的筛选 / 来源互不共用；当前 NPC 换性别时已选来源性别不符会被清掉。样式复用 `ui/npc-preset.css`（外层 `.cl-wrap` 把 `.np-row` / `.np-cfilters` / `.np-crow` 的左右 margin 12 归零，贴合角色面板正文 12 内边距；自滚、滚动条离边 6）；状态在 `NpcPresetState`（`SetCloneSource` / `ApplyClone` / `SetCloneBodySource` / `ApplyBodyClone`），依赖当前选中的 NPC（`Preset.Selected`） |
| 3D 岛 灯光浮空控件 | `LightControl`（`ViewerPanel` 的 `#cvWrap` 内，左上角） | 一个太阳图标的亮度按钮 `.vp-light-btn`（24 高，`.on` = 弹出中）；点一下按钮右边弹出滑条 `.vp-light-range`（`UiSlider`，class 带 `.mq-light`——App.razor 的 JS 胶水按它读写 `prefs.light` / `setLight`；不传 Value，值由 JS 写 DOM），再点收起；范围 / 默认值不变（0..3 / 1.35；宽 `--w-light-slider` 140）。3D 鼠标：左键旋转 · 右键平移 · 滚轮缩放 · **中键复位**（`resetOrbit()` + `frameAll(true)`，在 `viewer/scene.js` 的 mousedown button 1，中键不再参与平移）；左下角提示 `viewer.hint` 同文案 |
| NPC 列表页（NPC 套装） | `NpcListPanel` + `Web/NpcPresetState` + `ui/npc-preset.css` | 左栏顶栏第二行 `LeftListBar` 的「NPC 列表」按钮（`EditorContext.SwitchLeftList(LeftListKind.Npc)` → `AppState.SwitchLeftList`：左栏 NPC 列表 + 中栏置空 + 3D 进 NPC编辑）：左栏 = NPC 列表（骨架同 `ListPanel`：标题 / 3×2 满铺筛选格子 `.lp-fgrid`（第一行 性别下拉 · 种族下拉 · 排序下拉（`UiSelect`，置空灰字「排序」/ 默认 / 首字母）；第二行 搜索框跨两格 + 「状态」下拉 `UiEditFilter`（`NpcQuery.Edit`：不筛选 / 已修改 = `NpcPresetState.EditedIds` / 编辑中 = `NpcPresetState.DraftIds`）） / 列表 / 底部按**套**统计 `共 N 套 · 当前 M 套` + `已改 K 套`（不按 NPC 口径；已改数为 0 时整段不显示，与样式列表 `lp-edited-count` 同规则）；**列表按外观列行**（`NpcFilter.Rows(entries)` 把每个 NPC 的 `_Appearances[]` 各展开一行 = `NpcRow(Npc, Appearance)`，P1..Pn：同一 NPC 的 p1 / p2 相邻、**共享它的套**（展开内容一样、改装备两份一起变）；行 = 名字(+套数) | 空白（弹性 1fr） | 编辑标签（「编辑中」`.lp-draft`（`Preset.HasDraft(npc.Id)` 有未保存草稿）/「已修改」`.lp-edited`（`Preset.IsEdited(npc.Id)` 已应用落盘），同时显示时两者间距 12） | 种族（`.lp-species`，在性别左边，灰字，`npc.species.*` 同筛选下拉） | 性别 | 收藏星（`.lp-star`，`Favorites.ToggleNpcAppearance(row)`，`Favorites.PinRows` 收藏置顶 + 名称金色）；六列间距统一 12、元素到行盒 6；判定只走 `NpcFilter.Apply`（**行级**：性别 / 种族看这份外观自己的 `Gender` / `Species`；搜索只匹配**这份外观自己的真名**（搜「匹斯提亚」只命中 p2 行、不带上科洛维丝行），没名字的 `ch3xxxx·pN` 不参与搜索；已改按 NPC 判（同一 NPC 每行都算）；首字母排序每行按自己的名字排、没名字的排最后）；**行名** = `NpcRow.DisplayName`：这份外观有真名 = 名字（科洛维丝 / 匹斯提亚），没真名 = `{CodeLabel}·p{N}`（`CodeLabel` = `NpcEntry.CodeName`，N = 外观下标 + 1、**p 小写**，如 `ch300021·p2`；`.lp-name` 没真名加 `.noitem`）；底部 `当前 M 套` 按 NPC 去重再加总（p1 / p2 两行不重复计同一批套）；`ClonePanel` 来源下拉走 `NpcFilter.ApplyNpcs`（同一份行判定再按 NPC 去重）；**选中即展开**（同 ListPanel：`Preset.SelectedId == npc.Id && Preset.SelectedAppearance == Appearance.Index` 的那行套 `.lp-acc.open` 金框，点行 `Pick(row)` → `Preset.Select(npcId, appearanceIndex)`；普通 `@foreach`、没有折叠也没有箭头）：展开区按套列出该 NPC 每套的装备 —— `套N`（`NpcCostume.Index`，1 起；**空套也照列标题**；**可点** = `Preset.SelectCostume(index)`，与 `Preset.CostumeIndex` 同一个状态，选中行 `.np-cost-head.sel` 高亮 + 3D 预览该套；换 NPC 时 `Preset.Select(npcId, appearanceIndex)` 把套号回 0 → 默认高亮套1 / 预览套1（同一 NPC 换个外观行只改选中行，套号与草稿不动）；套行高亮与装备行 `.np-eq.sel` 两套同时存在、互不清除；**点装备行先切套再写草稿**：`NpcItem` 把整条 `NpcEquipView`（含 `CostumeIndex`，1 起）交给 `OnOpenStyle`，`NpcListPanel.OpenStyle(eq)` 调 `Preset.SetSlotAt(eq.CostumeIndex - 1, eq.Category, eq.Row.Style)`（`AppState.SetSlotAt`：一次提交里切套 + 写该套草稿，越界夹回范围）再 `Context.OpenNpcEquipFor(eq.Row)`——错误示范：只拿 `StyleRow` 直接 `Preset.SetSlot` → 写进当前套，点套二的装备把套一改掉、再点套一也切不回去（预览「套二装备变成套一装备」）；断言 `npcSetSwitch.*`）下面每件一行（**没有树状连接线**）：`分类 物品名 徽标 收藏星` 四列（`分类` 左、`物品名` 1fr、徽标列在收藏星左边放 `编辑中` `.lp-draft` / `已修改` `.lp-edited`（与 NPC 行同两枚、同时显示间距 12），末尾收藏星 `.lp-star`（`Favorites.Toggle(styleRow)`，`stopPropagation` 不打开装备编辑页；收藏后名称金色 `.np-eq.fav .np-eq-name`），**没有性别列**）：`Tops 物品名` / `Pants 物品名` …，分类固定顺序 `StyleTerms.SortCategories`（Tops Pants Helm Facewear Mantle Underwear Backpack，背包 / 内衣也列），样式按 NPC 性别（`MannequinState.GenderCode`）用 `Workspace.RowOf(样式名, 性别)` 解析（解析不到 / 分类对不上跳过）；槽值读**草稿**（`Preset.DraftSlotsOf(npcId, 套下标 - 1)`：草稿 → 已应用 → 原表，不建草稿条目；跟角色面板下拉同源，`Preset.DraftRevision` 变了 `RefreshOpen`）；每行的两枚徽标按槽位状态（`Preset.SlotStates(npcId, 套下标 - 1)` → `AppState.SlotStates`：已修改 = 该槽在 `_applied` 里有键；编辑中 = 该槽草稿偏离已应用基线，与 `HasDraftLocked` 同口径；`Preset.Changed` 里集合或草稿版本变了都 `RefreshOpen`）；**点装备名** = `Preset.SetSlot(分类, 样式)`（写进当前 NPC 当前套草稿 → 同步假人槽）+ `EditorContext.OpenNpcEquipFor(row)`（一步：`Workspace.Select(样式行)` + 焦点 / 中栏一次提交；左栏留在 NPC 列表（NPC 行仍展开高亮，那件装备行 `.np-eq.sel` 跟 `Context.IsNpcEquip`），中栏 `Center = StyleEditor`、`ActiveEdit = StyleEdit`（优先于 NPC编辑），没开装备修改页时中栏空着（不画提示）；**点 NPC 行**（`Pick`：`Preset.Select` + `Workspace.Select(null)` + `Context.CloseNpcEquip()`）= 中栏置空；左栏切走（`SwitchLeftList`）也会清掉装备行。**中栏 NPC 预设编辑页（`NpcPresetPanel`）与顶栏 `ModeSwitch` 已删**：NPC 的槽位 / 头发 / 体型 / 脸部改动走角色面板 NPC编辑 模式的 保存 / 取消 / 复原 / 对照；**「保存」/「复原」立即写 `data/npc-edits.json`**（`NpcEditStore`，启动载回已应用改动，「已改」徽标 / 导出候选 / 恢复按钮重启后都在；「取消」不写盘）。原分界线 + NPC 克隆区已搬到角色面板的「克隆」页签（`ClonePanel`，同样走 `NpcPresetState` 的 `SetCloneSource` / `ApplyClone` / `SetCloneBodySource` / `ApplyBodyClone`）。**七个槽（含背包、内衣）都列、都克隆、都改**（旧「背包、内衣不改」口径已取消）；**头发按外观存**：`Preset.SetHair(hair)` / `Preset.Hair`（键 (NPC, 外观下标)，`_hairDrafts` / `_hairApplied`，基线 = 外观自己的 `_HairStyle`），角色面板「保存」一并提交、「取消」一并回退该外观的头发草稿；导出走 `NpcEdit.Hairs`（`NpcHairEdit(外观下标, 发型网格名)`；只有外观改动（头发 / 体型 / 脸部）的 NPC 在导出行里补一行 套1）。草稿进 `NpcPresetState`（`Select` / `SelectCostume` / `SetSlot` / `ApplyClone`）：**草稿按 (NPC, 套) 各存一份**（`_drafts`），切换 NPC / 切换套装不丢操作；改动只落当前那格草稿，角色面板「保存」把**当前 NPC 的草稿**记进 `_applied`（导出弹窗 NPC 列 + 左下角 `已改 N 套` + 导出按钮可用都看它）；克隆的 `应用` **只把来源 NPC 所选那套七格替换进当前草稿**（假人同步），**不记录、不取代「应用」**——要进导出列表还得再点角色面板的「应用」。**草稿步历史**（`NpcDraftHistory`，`NpcPresetState` 持一份）：`SetSlot` / `ApplyClone` / 头部页签的头发选择 / 面板体型滑块各记一步（头发步挂当前 (NPC, 套) 的栈），角色面板「保存」/「取消」只清该 NPC 的历史（别的 NPC / 套不动），表重读 `ClearAll`；`Undo` / `Redo` 只回退草稿，不碰 `_applied`。3D：每次草稿变化走 `MannequinState.ApplyNpcPreset(性别码, 草稿发型, 七槽)`（性别 / 七槽 / 发型直接设，发型 null = 不显示头发，**不碰 `Workspace.Selected`**），`ViewerPanel.BuildDesired` 按 `Snapshot.ActiveEdit` 查表：只有 NPC编辑（没有活动样式/网格编辑）时回 null（只画假人自己的槽：选套走 `ApplyNpcPreset`，开假人 = 整套 NPC 套装 + 体型；**关假人 = 不显示**）；装备行打开后 `ActiveEdit = StyleEdit` → 走 `EditorPreview.Build`（开假人 = 当前装备 + 假人着装；关假人 = 当前部位 + 同件其它部位幽灵白膜）；进入网格编辑 → `FileEditPreview`（开假人 = 假人着装 + 绑定网格；关假人 = 只该网格）。「对照」= `showOriginal`（整件取 `OriginalOf` 槽位），同样走 `EditorPreview.Build` |
| 网格列表页 | `MeshListPanel` + `Core/MeshListing`（+ `MeshCatalog.SplitName`）+ `Web/MeshListState` + `ui/lists.css` | 左栏第三张列表（顶栏第二行 `LeftListBar`「网格列表」→ `EditorContext.SwitchLeftList(LeftListKind.Mesh)`：左栏切网格列表、中栏切网格编辑页且绑定置空、3D 进模拟）：骨架同 `ListPanel`（标题 `list.meshTitle` / `LeftListBar` / `LeftActionBar` / 3×2 满铺筛选格子 `.lp-fgrid`：`UiFilterBar Equal BlankAll` 装备槽·网格槽·性别（`FilterScope.ForBatchSource`）+ 搜索框（跨两格）+ `UiEditFilter`（`MeshListState.EditFilter`：已修改 = `Assets.IsReplaced`（导出库有同名派生件）/ 编辑中 = `FileEdit.IsDirty`）/ `.lp-list` / `.lp-count`）。数据 = `Host.Meshes.Names` 里 `MeshListing.Equipment` 收窄后的**装备网格**（`MeshCatalog.SplitName` 解析得出分类的名字；`13_ch50_…` 身体件 / 场景件 / 特效件不进）；每行 = 网格名 | 两枚徽标：「编辑中」`.lp-draft`（`FileEditState.IsDirty` 未应用草稿）/「已修改」`.lp-edited`（`NewAssetState.IsReplaced` 导出库有同名派生件），可同时出现 + 部位（`SplitName` 解析出的部位段（am / bd / …）大写，无部位段留空）+ 性别（`f`/`m` → 女/男）+ 收藏星（`Favorites.ToggleMesh`，`PinMeshes` 置顶）；`.lp-row.ml-row` 五列；**没有展开态**；列表走**统一虚拟列表**（`Core/VirtualWindow` + `__dd2VList`，见下「左栏三张列表」；只画可视切片，行距由 JS 量 CSS 实际值）筛选 / 搜索（网格名包含，不分大小写）/ 状态 的规则全在 `MeshListing.Filter`（分类 = 名字前缀映射；状态走 `EditFilterRules.Match`）。**分类 → 部位 → 网格 逐级二次筛**：部位候选 = 所选分类里出现过的部位（`MeshListing.Parts(names, category)`，分类空 = 全部），换分类后原部位不在新清单里清回「全部」；网格行再按分类 + 部位 + 性别筛。点一行 = `EditorContext.OpenMeshEdit(new MeshEditTarget(mesh, part, null, gender, null))` → 中栏网格修改页（文件修改页第二行只写有的部位 / 性别；主 / 子件不确认，「应用」不补掩码位）；选中行高亮跟 `Context.MeshTarget.Mesh`（`Context.IsMeshEditor` 时；每行同样式列表套 `.lp-acc` 外壳，`selected && detailCount > 0` 才 `.open`，网格列表当前无子内容 → 不展开；选中框沿用 `.lp-acc > .lp-row.sel` 金框 `--warn`，不写专用规则，底色仍 `--accent-bg`）。底栏 `共 N 个 · 当前 M 个` + `已改 K 个`（0 不显示 `meshList.editedCount`）；滚动位置存 `MeshListState.ScrollTop` |
| 装备修改页头尾（草稿 / 应用模型，同网格修改） | `EditorPanel` + `WorkspaceState.Draft.cs` + `LeftActionBar` | **头部 `.efixed` 三行**（顶 12 | 行 24 | 12 | 行 24 | 12 | 行 24 | 12 + 下方 1px 线，与左右栏对齐；中栏骨架常驻：未选装备时补一个空 `.ebody` 占 1fr + 底栏 `.fe-bar` 有 `margin-top: auto`，顶栏贴顶、底栏贴底，两条分界线不会顶到一起；`FileEditPanel` 绑空网格同样补空 `.fe-body`）：① 标题（`[编号] 名称` + 收藏星 `.ui-star` 24×24）② `样式 · 性别`（行盒 24、垂直居中）③ 原部位页签位置改成 **保存 / 取消 / 复原 / 对照** 四按钮（左对齐间距 12；`保存` = `Workspace.CommitDraft()` 写 edits.json 立即整份落盘并清步历史（`SaveNow` 先做跨槽网格引用转资产，见 §9），禁用于无草稿；`取消` = `Workspace.CancelDraft()` 草稿回上次保存后，禁用无草稿；`复原` = `Workspace.ResetSelected()` 删除这件在 edits.json 的落盘数据并回原件、立即落盘，禁用无落盘改动；`对照` = `Workspace.ToggleOriginal()` 原「原始」两态，无差异禁用）。**部位页签（AM、BD、其他）下放到中栏正文第一行** `.e-parts`（`ui-seg`，左右顶边 12，各按钮 `flex:1` 均分整行，下方到内容 12）。**草稿模型**：`_working` 是内存草稿（不写 edits.json，关程序丢弃），`_applied` 是已落盘那份（Reload = 原件 + edits.json；批量 `ApplyBatch` / 网格手术 `SetPartMaskBits` 各自即时落盘并同步 `_applied`）；每次槽位 / 掩码 / 材质 / Extra 改动记一步，步历史按「当前选中这件」的 key 分开存（`DraftStepCount` / `CanUndoDraft` / `CanRedoDraft` / `UndoDraft` / `RedoDraft`）；已落盘相关的 `CollectEditsLocked` / `ExportEntries` / `EditedCount` 只读 `_applied`，列表徽标 `IsEdited` 仍看草稿+落盘。「编辑中」/「已修改」两枚徽标是其细分（互斥口径、可同时出现）：绿色「编辑中」`.lp-draft` = `WorkspaceState.IsDraft(row)`（草稿 `_working` ≠ 已落盘 `_applied`，未保存）；金色「已修改」`.lp-edited` = `WorkspaceState.IsSavedEdit(row)`（`_applied` ≠ 原件，已保存落盘）；草稿/落盘一变 `DraftVersion` 就 +1，`ListPanel.OnWorkspaceChanged` 比它重画（`EditedCount` 不变也刷）。**底栏**换成与网格修改页同款 `.fe-bar`：`修改 N 步` + `撤销` / `重做`（`fileEdit.steps/undo/redo` 文案，常驻）。**没选中装备时顶栏三行 + 分界线 + 底栏照画（空骨架）**：标题行 / 副标题空着，四个按钮和步数 / 撤销 / 重做全禁用，正文区空着（原 `editor.empty` 居中灰字提示已删）。 |
| 样式列表展开（组件） | `ListPanel` + `Web/StyleComponents` + `ui/lists.css` | 标题行高 24（`height: var(--h-md)`，18 号标题字居中）；右侧是 `BatchToggle`「批量替换」开关（见「左栏顶栏」行）；标题行下面两行（`LeftListBar` / `LeftActionBar`）见「左栏顶栏」行。**选中即展开（没有折叠状态，但内容为空不展开）：高亮的行有组件（`_components.Count > 0`）才展开该样式的组件列表，空组件只上选中金框、不画大框也不显示空提示**；没有展开箭头。点行 / 键盘 ↑/↓ 换行 / 选中被别处改走（角色面板「编辑」等）都展开新的高亮行；键盘 ↑/↓ 只换装备行、不换绑定网格。点装备行 = 置当前焦点（选中 / 穿装）+ 编辑栏回装备修改页（`Context.OpenStyleEdit(row)`）；**点展开区网格行 = 网格修改页绑定这张网格**（`Context.OpenMeshEdit`，部位取 `[AM]` 的小写 key、主/子取 `IsSub`）。**展开区高亮行跟着「当前项」走**（`.sel` 同一套底色）：网格修改页绑定着这一行的某张网格 → 高亮那张网格行（`.lp-drow.sel`），否则默认高亮装备行（初次切到这件装备时高亮装备行）。 展开内容 = 这件装备各部位的**网格**（不是组）：按 `row.Parts` 顺序，每部位主件在前、子件在后（显示不区分）；一行 = `[部位代码]`（`part.ToUpper` 加方括号，如 `[AM]`，落编号列，同装备行 `[001]` 的写法）+ 网格名（如 `tops_003_am_f`，落装备名列；槽位哈希 id 经 `WorkspaceState.NameOf` 翻回名字，和 `PartFields` 同一条路）+ **主/子**标签（落装备行的性别列，`list.mainTag` / `list.subTag`，灰字 `--fg-mute`；`IsSub` = 子件网格）+ 每行末尾一颗收藏星（落收藏列，和父行星上下对齐）→ `Favorites.ToggleMesh(mesh)`（键 `mesh:<网格名>`）。**徽标列 = 网格自己的两枚标签**（同装备行口径）：绿色「编辑中」`.lp-draft`（`list.draftBadge`）= `FileEditState.IsDirty(mesh)`（未应用草稿）；金色「已修改」`.lp-edited`（`list.editedBadge`）= `NewAssetState.IsReplaced(mesh)`（导出库有同名派生件）；可同时出现（`ListPanel` 订 `FileEdit.Changed` / `NewAssetState.Changed` 刷新）。 **装备行 + 它的网格行一起装在同一个大框里**（`.lp-acc.open`；照批量「目标组件」候选框 `.bp-cands` 的观感：`--bg-raise` 底 + `inset 0 0 0 1px --warn` **金框**（当前行 = 焦点框，同批量焦点框口径）+ 圆角，描边走 `.lp-acc.open::after` 覆盖层不占布局）；组件区自己不再另画框，框内装备行不再叠自己的选中描边（底色照旧）；框内只有当前项那一行有 `.sel` 底色（装备行或网格行，同一个 `--accent-bg`）。网格行 `.lp-drow` 高 24、**行间 0**、悬停整行 `--bg-hover` 无描边、整行可点（`.lp-drow` cursor pointer，点 = 网格修改页绑定这张网格）；不联动 3D、不改掩码、不列组。 读取走 `Web/StyleComponents.Get(style, gender)`：每次从 `WorkspaceState.RowOf` 的**工作副本**现取（槽位哈希 id → `NameOf` 网格名），**不缓存**——在编辑页或批量里替换了网格，展开区的网格名跟着变（`ListPanel` 在 `Workspace.Changed` 时重取并比对新旧，变了就刷新展开区）；列表走**统一虚拟列表**（见下「左栏三张列表」）：只画可视切片，选中行是整个列表里唯一展开变高的一行（展开高度由 JS 量 DOM） |
| 收藏 | `FavoritesStore` + `EditorPanel` 标题行 + `ListPanel` / `NpcListPanel` 行 + `UiSelect` | 按行收藏（装备 `样式|性别`、NPC 外观条目 `npc:<id>#p{N}`）：**同一个逻辑**。编辑页标题行（装备编辑 `.e-title` / 网格修改 `.fe-title` / NPC 套装 `.np-title`）名称右边一颗收藏星 `.ui-star`（`controls.css`，18×18 = `--sp-4`、mask 同 `star-on/off.svg` 金色 `--warn`，贴右 `margin-left:auto` + `margin-right: 6` → 右缘距面板边 18，不撑高标题行）：分别 `Favorites.Toggle(row)` / `ToggleMesh(mesh)` / `ToggleNpcAppearance(当前外观)`。左栏样式行末尾（性别列之后）是收藏星 `.lp-star`：金色 `--warn` + mask（`star-off.svg` 空心 = 未收藏 / `star-on.svg` 实心 = 已收藏），点它只 `Favorites.Toggle(row)`、`stopPropagation` 不选中行；收藏后照旧置顶 + 名称金色。动作列表行尾同一颗星（`Favorites.ToggleAnim`，键 `anim:<动作集>#<motion名>`，`AnimationPanel` 订 `Favorites.Changed` 置顶重排 + 名称金色 `.an-mname.fav`）。**所有展示可收藏对象的地方一律跟随收藏画金**（`--warn`）：NPC 列表展开区装备行 `.np-eq.fav .np-eq-name`、批量两栏 `.lp-row.fav .lp-name`、网格修改页树头 `.fe-mesh-name.fav`、导出弹窗 `.ex-name.fav`（装备按 `row.Key`、NPC 导出列用 `Favorites.IsFavoriteAnyAppearance(row.NpcId, 外观数)`（导出列是「NPC · 套N」，没有外观维度：任一外观被收藏即画金；克隆来源下拉同一口径）），加上前面各标题行 `.ui-star` 与下拉框 `.ui-select-label/.ui-select-row.fav`。NPC 列表行末也有同一颗星（`Favorites.ToggleNpcAppearance(row)`，键 `npc:<id>#p{N}`（外观条目，同 NPC 的 P1/P2 各收各的）、`stopPropagation` 不选中 NPC；收藏置顶走 `PinRows`、名称金色 `.lp-row.fav .lp-name`）。展开区里每个网格行末尾也有同一颗星（`Favorites.ToggleMesh(mesh)`，键 `mesh:<网格名>`，见「样式列表展开」行）：收藏后该网格名画金色（`.lp-drow.fav .lp-name` = `--warn`），编辑页 `PartFields` 的网格 / 子网格下拉候选经 `Favorites.PinMeshes` 置顶并标 `Favorite`（候选行与框里当前值金色，同 `UiSelect` 既有收藏口径）。NPC 列表展开区装备行末尾也有同一颗星（`Favorites.Toggle(styleRow)`，键 `样式|性别`，`stopPropagation` 不打开装备编辑页）：收藏后名称金色（`.np-eq.fav .np-eq-name`）。金色名称 `--warn`：编辑页 `.e-item.fav`、网格修改页 `.fe-item.fav`（只变色）、左栏 `.lp-row.fav .lp-name`（装备列表与 NPC 列表共用；无名称行仍是 `.noitem` 斜体、只换颜色）、角色面板 NPC 候选/选中 `.mq-npc-row.fav .mq-npc-id` / `.mq-npc-pick .mq-npc-id.fav`。置顶规则只有 `FavoritesStore.Pin` / `PinNpcs` 一份（收藏在前、其余在后、组内原序）：编辑页列表与 NPC 列表在筛选/搜索之后套用；下拉候选同样先 Pin 再建 `SelectOption(…, Favorite: true)`，`UiSelect` 候选行 `.ui-select-row.fav` 与框里当前值 `.ui-select-label.fav` 画金色（角色面板六槽装备、NPC 套装五部位、NPC 来源下拉）。状态落 exe 同级 `favorites.json`（`Version` + `Items`（装备键与 `npc:<id>#p{N}` 同表），`AtomicFile.WriteJson`；高版本只读不写并备份） |
| 控件（唯一实现） | `Ui/UiSelect`（自绘：触发按钮 + 悬浮弹层；候选走 `Ui/SelectOption.cs` 的 `SelectOption(Value, Label, Disabled)`；`Placeholder` = 当前值对应候选文案为空时框里的灰色占位字）；**所有下拉的空值项一律 `new("", "")` + `Placeholder` 灰字**（不把说明文字做成选项）：角色面板装备 7 槽占位 = 游戏内槽位名 `mq.slot<分类>`（Head Armor / Body Armor / Leg Armor / Cloaks / 面饰 / 内衣 / 背包；头发标题与占位都叫「发型」`mq.hair`）、克隆页 NPC 选择框 = `npcPreset.pickNpc`「选择 NPC」、修改管理 NPC 栏性别 / 种族同左栏、`PartFields` 网格 / 子网格 / 材质 / 子材质 = `field.mesh/subMesh/material/subMaterial`；值选择器没有空态（动作集 / 批量材质 / 语言 / 枚举 / 部件筛选 / 克隆套装 / 锁定的性别）`Ui/UiSlider` `Ui/UiFilterBar`（`BlankAll` = 首项空值不填文字 + 字段名占位字；`CategoryWide` = 装备槽占两格）`Ui/UiEditFilter`（左栏「状态」下拉：不筛选 / 已修改 / 编辑中）`Ui/UiModal` `Ui/UiFieldRow` | 长相 + 交互 |
| 样式变量 | `wwwroot/ui/tokens.css` | `--sp-1..5`(3/6/12/18/24)、`--r-1..3`(3/5/8)、`--fs-*`(12/18/24)、`--font-ui` / `--font-mono`（都是内置等宽 Sarasa Mono SC，两个 `@font-face` 400/700）、`--h-md`=24、`--line/--bg-*/--fg*`；**`--bg-*` 非 3D 区域统一 `#111513`、`--bg-3d` 纯黑**（颜色只写在 `tokens.css`，面板一律 `var()`） |
| 控件样式 | `wwwroot/ui/controls.css` | `.ui-select/.ui-input/.ui-btn/.ui-seg/.ui-row`；下拉弹层 `.ui-select-pop/.ui-select-row/.ui-select-srch` 也在这里 |
| 共用行样式 | `wwwroot/ui/lists.css` | 左栏列表 `.lp-*`（行 `.lp-row`、批量变体 `.has-ctl`、样式列表展开 `.lp-acc`/`.lp-detail`/`.lp-drow`、收藏星 `.lp-star`）；编辑页列表与批量两列共用这一份 |
| 共用行样式 | `wwwroot/ui/parts.css` | 部位件行 `.pf-gitem`（字段面板与批量部件组共用） |
| 面板样式 | `wwwroot/ui/batch.css` | 批量两列 / 底栏 / 组件展开区；`BatchPanel.razor` 内已无 `<style>` |
| 面板样式 | `wwwroot/ui/file-edit.css` | 网格修改页的树行（`.fe-*`）；`FileEditPanel.razor` 内无 `<style>` |
| 文案 | `Core/Localizer` + `Language/*.json` | `Localizer` 唯一实例挂 `AppHost.Loc`（Web 经 DI 注入，WinForms 壳 `MainWindow` 的托盘菜单 / 托盘气泡 / 文件对话框标题与筛选器也用 `shell.*` 键，`Loc.Changed` 时换字）；`T(key,args)` / `Has(key)` / `ErrorKey(code)`（Core 短错误码 → `err.<code>`，无键原样） / `ExceptionText(e)`（`UserError` 查 `err.<code>` 并填 `Args`，其余异常原样 Message）。Core 面向用户的失败一律抛 `UserError(code, args)`（`PfbBuilder` 的 pfb 壳重打失败等），不许抛中文句子；存储层错误码（如 `NpcEditStore.LastError = "npc_edits_newer_version"`）由界面 `ErrorKey` 译。点分嵌套键；**可不可选只看 `Language/<code>.json` 在不在**（`Localizer.IsAvailable`）——设置里的语言下拉把 `Localizer.AllLanguages` 14 种全列出，没文件的 `disabled` 灰着；没有 `_enabled` 开关（14 种语言都带翻译：`en` / `zh-CN` / `ja` / `zh-TW` / `ko` / `fr` / `it` / `de` / `es-ES` / `es-419` / `pt-BR` / `ru` / `pl` / `ar`）。首次启动自动选语言走 `LanguageDetect`：Steam 界面语言（`SteamMap`）→ Windows 显示语言（`MapCulture`）→ 英文，映射到上面这 14 个代码，包里缺哪个 json 就落回英文（`EnsurePack`）。性别显示全仓只有一套短式 `gender.F` / `gender.M`（1 个字母或 1 个字）：en / fr / it / de / es-ES / es-419 / pt-BR / pl / ar `F`/`M`、ru `Ж`/`М`、zh-CN / zh-TW / ja `女`/`男`、ko `여`/`남`；样式行 / NPC 行 / 性别下拉 / 导出分段 / 克隆页 / 修改管理弹窗都用它（原全词键 `npc.gender.*` 已删） |

### 四栏骨架

```
grid-template-columns: 300fr 300fr 300fr 600fr      /* 1500 基准 = 300/300/300/600 */
栏1 ListPanel 或 NpcListPanel 或 BatchPanel(IsSource=true)
栏2 EditorPanel 或 FileEditPanel 或 BatchPanel(IsSource=false)（NPC 模式没开装备修改页时为空）
栏3 MannequinPanel（角色面板，常驻；不再是 3D 上的浮层）
栏4 ViewerPanel（3D）
分界条 .sp × 3：宽度由 App.razor 的 window.__dd2Cols 写成内联 px（只在当次打开期间生效，**UI 布局不落盘**）
下限 300/300/300/600；往右拖 = 分界条左边那栏变宽（先吃右邻余量，右邻到下限继续往右吃，最后吃 3D 栏——3D 是余量池）
往左拖 = 左边变窄（自己到底再往左借）宽度给右邻栏；窗口正好 1500 时四条都贴下限、拖不动
只点不拖不改宽度；没拖过时走 fr 比例随窗口缩放；拖过之后多余宽度归 3D 栏（1fr）；重启回默认 300:300:300:600（`settings.json` 不记 `ColWidths`）
```

### 契约

| 不许 | 该去哪 |
|---|---|
| 写判定（筛选 / 差异） | `Core/StyleFilter`、`StyleDiff` |
| 写文件 / 拼导出文本（`File.Write*`、`SerializeDiff`） | `ExportService`：`JsonTextOf` / `SaveJsonTo` / `PackFmm`；组件只留「选路径 + 提示」 |
| 改完设置自己 `Settings.Save()` | `AppHost.UpdateSettings(s => s.X = v)`（唯一写者：改完立刻 `Settings.Save()` 并发 `SettingsChanged`，调用方不用再手动 `NotifySettingsChanged`，以后加校验/迁移只改这里；`Localizer.SetLanguage` / `MainWindow.PickGameDirCore` / `ApiServer.Game` 的 `GameDir` / `ModsDir` / `LoadMods` 都走它） |
| 自己算掩码位（`1UL << gid`、`mask & bit`） | `WorkspaceState.MaskBit(gid)` / `IsMaskBitOn(gid)`；位语义归 `MaskView` |
| 自己探测清单/目录（`Directory.GetFiles("*.list")`） | `Core/InstallCheck`（随包文件齐不齐）/ `AppHost.ProbeState`（游戏侧 lua/json 在不在）；状态类数据都在 Core |
| `localStorage` / `sessionStorage` | `settings.json`（`Settings`）或 `prefs.json`（`ViewerPrefs`）——端口随机、origin 每次变 |
| 把「跨切换还要活着」的 UI 状态放组件字段 | `Web/ListState`（Singleton）：筛选 / 搜索 / 滚动位置。批量模式进出会把 `ListPanel` 整个换掉，组件字段必然丢 |
| 写控件外观（`select {}`） | `controls.css` + `Ui*` 组件 |
| 自己再写一套列表行 / 部位件行样式 | `ui/lists.css` 的 `.lp-row`（批量只加 `.has-ctl` 一列控件位）；`ui/parts.css` 的 `.pf-gitem` |
| 硬编码颜色 / px 字号 / px 间距 | `tokens.css` 变量 |
| 中文字面量 | `Language/*.json` + `L.T()` |
| 用 CSS 类改分栏宽度 | 改 JS 或 settings（内联样式打不过） |
| 推「锁不锁」/ 算筛选候选 | `Core/FilterScope`（见 §7.1） |
| 自己拼「当前装备」/ 自己判断该画组件还是整件 | `Core/Preview/EditorPreview`（样式编辑）、`Core/Preview/FileEditPreview`（网格编辑）、`Core/Preview/BatchPreview`（批量）、`island:show`（选入口）——`A12` 守着 |

**顶栏 MOD 分段**（`TopBar.razor`，`.ui-seg.mme-seg`）：左段 `MOD {n} 件`（`status.mmeBadge`，**数量与加载开关无关** = `ModIndex.Count(gameDir)` 始终显示真实数量，点击打开 mod 目录，原 `mme-badge` 行为保留），右段 `加载` / `卸载`（`action.loadModsShort` / `action.unloadMods`，点击走 `OnLoadModsToggleAsync`）；整组同色——未加载绿框绿底绿字（`--accent` / `--accent-bg` / `--accent-fg`），加载后加 `.on` 变金框金底金字（`--warn` / `--warn-bg` / `--warn`），段间 1px 线同外框色，高 24。

**弹窗尺寸与关闭约定**（`tokens.css` 的 `--w-*` / `--h-dlg-max`）：设置 300；导出两列 300×2=600；修改管理宽 900、高最高 600；修改管理确认卡片 / 新增网格 450；网格修改·分组管理 300；批量替换确认 600；顶栏确认 450；启动闸门 450；**所有弹窗高度最高不超过 `--h-dlg-max` 600**（仍按视口留白收窄：常规 40、修改管理/导出/新增 48、闸门 32）；**弹窗一律不准点遮罩（框外）关闭**——`UiModal .ui-mask`、导出 `.ex-mask`、修改管理 `.em-mask` / 确认层 `.em-cmask` 都没有 `@onclick` 关闭，只能点按钮；下拉候选的 `.bp-backdrop` 点外面关闭保留（菜单不是弹窗）。纯文字确认（顶栏 `.tb-modal`、修改管理确认卡片 `.em-card`）内容与按钮居中；批量替换确认的标题/目标/按钮居中，变更列表左对齐。

**颜色只住在 `tokens.css`**：`wwwroot/ui/*.css` 与所有面板 `<style>` 里不再有 `#hex` / `rgba()` 字面量（`--ui-lint` 的 `hardcoded-color` 基线已清零）。**尺寸也一样**：面板级实测尺寸（滑块高、MOD 徽标高、窗口键 48、闸门卡 450、四栏分界热区 7……）收在 `tokens.css` 的「面板级尺寸」段，面板 `<style>` 里 `px-size` 与 `px-spacing` 都已清零（原先超五档的间距已归并到五档，见 `docs/ui-spec.md` §9）。背景：非 3D 区域统一 `#111513`（`--bg-0/1/2/panel/panel-head/raise` 同值，语义名保留），3D 岛画布纯黑 `--bg-3d`（`viewer/scene.js` 读变量，取不到退回 `#000`）；WinForms 壳 `MainWindow.BackColor` 同为 `#111513`。

全局还原 = 修改管理弹窗「已修改」页的「全部恢复」（清三栏：网格 + 样式 + NPC，带无标题确认框，见下）。`BatchPanel` 底栏两颗按钮 = `复原`（`action.reset`，清全部样式改动，弹确认） / `保存`（`batch.run`，执行批量替换；确认弹窗按钮 `batch.confirmApply` 也叫 `保存`）；进入批量后左栏切为源面板 `BatchPanel`，其标题行右侧保留同一颗 `BatchToggle`（on 金态、文案仍「批量替换」）用于退出批量——样式列表被替换后不能没入口退出。**原组件 / 目标组件两栏顶区高度节奏统一**（`ui/batch.css`）：`顶 12 | 行 24 | 12 | 行 24 | 12 | 行 24 | 12 | 行 24 | 12 | 分界线`（行 = 标题 `.bp-title`（文字落 18、右侧开关贴 12）/ 筛选 `.bp-row` / 组件框 `.bp-pickwrap` / 编号+按钮 `.bp-idrow`，行高都锁 24；组件框里的展开箭头按钮同样 24×24）。

**修改管理（左栏顶栏第三行 `LeftActionBar` 的「修改管理」→ `EditManagerDialog`，`.em-mask` 浮层 `z-index: 950`，尺寸宽 `min(var(--w-mgr), vw−48)` = 900 × 高 `min(var(--h-dlg-max), vh−48)` = 600，`tokens.css` 的 `--w-mgr` / `--h-dlg-max`）**：顶 = 标题行（`修改管理` + 后跟分段开关 `.ui-seg em-seg` 两段 `已修改` / `编辑中`，`ui-tog`；每次打开默认 `已修改`，不记上次页签）；中 = 三栏等宽（网格 / 样式 / NPC），每栏上部固定（`.lp-fixed`：筛选 + 搜索）、下部滚动列表（`.lp-list`）；网格列 / 样式列的 `UiFilterBar` 都传 `BlankAll`（空项不填文案，灰字占位：网格 = 装备槽 / 网格槽 / 性别，样式 = 装备槽 / 性别）；NPC 列性别 / 种族 `UiSelect` 空项不填文案 + `Placeholder` 灰字（性别 / 种族）；底 = 左侧已选计数器 `.em-selcount`（`editMgr.selectedCount`「已选 {n} / 共 {m}」= 当前页三栏选区合计 / 当前页三栏总数，0 也显示）+ 右对齐 `.ui-btn`：`已修改` 页 = `恢复`（选中项 > 0 才可点）/ `全部恢复`（全部已改 > 0 才可点）/ `关闭`；`编辑中` 页 = `保存` / `全部保存` / `恢复` / `全部恢复`（可点条件同前两颗）/ `关闭`。两页布局不动（筛选 / 搜索 / 行组件 / 收藏星 / 多选全复用）。
- 已修改页的数据（已落盘的项目）：网格栏 = `NewAssetState.ReplacedNames()`（导出库全部派生件 replace / edited / cross-slot，目录在的；有样式引用的「恢复」会被拒 asset_in_use）；样式栏 = `Workspace.EditedRows()`（含草稿）；NPC 栏 = `NpcPresetState.AppliedEditGroups()` 的 **NPC 编辑树**（见下「NPC 编辑树」）。**三栏行上都不画「已修改」「编辑中」徽标**（样式栏的 `MOD` 锁标记保留）。
- 编辑中页的数据（所有草稿，走 `IDraftSource` 两份适配器 `Web/State/DraftSources.cs`：`MeshDraftSource(FileEdit)` 键 = 网格名、`StyleDraftSource(Context)` 键 = 「样式|性别」）：网格栏 = `FileEdit.DirtyMeshes()`（`MeshGroupDraft.IsDirty`）；样式栏 = `Context.DraftStyleRows()`（即 `WorkspaceState.DraftRows()`，`_working` ≠ `_applied`，与 `IsDraft` 同口径）；NPC 栏 = `NpcPresetState.DraftEditGroups()` 的同一棵编辑树（只收真偏离「已应用那份」的草稿，与 `HasDraftLocked` 同口径——点选中行时 `DraftLocked` 按基线建的空草稿不算改动）。草稿仍住各自切片（回退基准与落盘副作用不同，不合并数据模型）；`IDraftSource`（`Core/Editing/DraftSource.cs`：`Kind` / `Keys()` / `Save(keys)` / `Discard(keys)`）只收「列出 / 保存 / 丢弃」的调用口径，键按栏各用各的（NPC 栏的「全部保存 / 全部恢复」仍走 `NpcDraftSource` → `ApplyNpc(id)` / `CancelNpc(id)` 整只）。
- **NPC 编辑树**（`Web/Components/NpcEditTree.razor` + `Web/NpcEditTreeViews.cs` + `wwwroot/ui/npc-edit-tree.css`；修改管理 NPC 栏与导出弹窗 NPC 列共用）：组 = 一只改过的 NPC，父行只显示编号（`NpcEntry.IdLabel` = 枚举代号 `chxxxxxx`，没代号退数字 `_CharacterID`；名字挂在外观上，父行不显示名称）+ 右侧性别（`NpcEditGroup.GenderCode` = 第一份外观的性别码）；子行 = 只列**有改动**的叶子，顺序固定先外观（下标升序）再防具（套号升序），缩进 12、灰字：外观叶 = `- 外观 · 科洛维丝`（有真名）/ `- 外观 · p2`（没真名，`N = 下标 + 1`），防具叶 = `- 防具 · 套装 N`（N = 套下标 + 1）；外观叶来源 `_hairApplied` ∪ `_npcBodyApplied`（编辑中页 `_hairDrafts` / `_npcBodyDrafts`），防具叶来源 `_applied`（编辑中页 `_drafts`）——**不需要额外记录「从哪个入口改的」**（外观级 / 套级本来就分开存）。没有改动的 NPC 不出现；行距：父行与子行 0、子行之间 0、NPC 组之间 6（`--sp-2`）。**不画组标题**（没有「外观 / 防具」分节行）。收藏星挂在**外观叶子行**末尾（收藏键本来就是外观条目 `npc:<id>#pN`，`Favorites.ToggleNpcAppearance(npcId, appIdx)`；父行没有外观维度不放星；导出弹窗 `ShowStar=false` 不画）。**选中逻辑只有 `NpcEditTreeLogic` 一份**（纯逻辑、可单测）：选中集 = 叶子键 `{npcId}|a|{app}` / `{npcId}|c|{costume}`（`NpcLeafKeys`）；点父行 = 未选或部分选中 → 全选它的叶子、已全选 → 全不选（`CheckOf` 三档 None / Partial / All）；点子行 = 单叶切换；Shift+点 = 锚点到这行的平铺行范围（`Flatten` 把树摊平成父行 + 叶子行，父行算它的全部叶子）。父行三态样式：全选 `.sel`（底色 + 修改管理 `.lp-list` 内 1px `--accent` 内描边）、部分 `.part`（只底色）、未选无。**行距那条坑**：`lists.css` 的 `.lp-list > .lp-row:nth-last-child(2) { margin-bottom: 0 }` 是旧 Virtualize 占位留下的，会把普通 `.lp-list`（修改管理三栏）的倒数第二行行距吃掉（症状：最后一行和上一行没间距）——已删掉，只留 `.lp-row:last-child`，`.vlist` 自己那条还回行距。错误示范：把它加回基规则。左栏 NPC 列表（`NpcListPanel`）不动（仍一行一外观、`EditedIds` / `DraftIds` 按 NPC 筛）。
- 草稿页的按项命令（不碰当前选中）：样式 `WorkspaceState.CommitRows` / `CancelRows(keys)`（`WorkspaceState.DraftManage.cs`；`Context.CommitStyleDraftRows` / `CancelStyleDraftRows` 静默调 + 一次 StyleDoc 提交）——保存 = 写进已落盘那份并整份落盘 `edits.json`（锁定 / 没草稿的行跳过），丢弃 = 回已落盘那份、不写盘（同 `CommitDraft` / `CancelDraft`）；NPC 按叶子：`AppState.ApplyNpcDraftLeaves(id, leaves)` / `CancelNpcDraftLeaves(id, leaves)` / `RestoreNpcLeaves(id, leaves)`（`AppState.NpcDocManage.cs`；`NpcPresetState` 转发；提交 / 丢弃走 `CommitCostumeDraftLocked` / `CommitHairDraftLocked` / `CommitBodyDraftLocked` 三条与整只 `CommitDraftsLocked` 共用的换算 helper）——保存 = 只把选中叶子草稿提交进已应用（防具叶 = 该套槽位；外观叶 = 该外观头发 + 体型 / 脸部）、清掉这几项草稿并清该 NPC 步历史、立即落盘 `npc-edits.json`（落盘失败草稿 / 步历史保留）；丢弃 = 只删选中叶子草稿、清步历史、不碰已应用、不写盘；恢复 = 只删选中叶子的已应用项（空套 / 空 NPC 收掉）并落盘；整只的 `ApplyNpc(id)` / `CancelNpc(id)` / `RestoreNpc(id)` 保留给「全部保存 / 全部恢复 / 面板应用取消恢复」。网格 `AppState.DirtyMeshes()` / `ApplyDraft(mesh)`（`AppState.MeshDocManage.cs`；`FileEditState` 转发）——保存走 `Apply`（部位 / 主副取 `OpenMeshEdit` 时记下的 `MeshEditTarget`（`RememberMeshTarget`）；没记过就按 `MeshCatalog.SplitName` 解析部位、主副未知不补掩码位），丢弃走 `Discard(mesh)`。
- 筛选/搜索：网格栏 `UiFilterBar`（分类/部位/性别）+ 名称搜索、`MeshListing.Filter`；样式栏 `UiFilterBar`（分类/性别）+ 样式/物品名搜索、`StyleFilter.MatchRow`；NPC 栏性别/种族 `UiSelect` + 真名搜索：**按组判定** —— `NpcFilter.Apply(NpcFilter.Rows(整表), query)` 得出命中的 NPC id 集合，整组显示（组内叶子不裁剪），收藏置顶按 `Favorites.IsFavoriteAnyAppearance` 分组前后稳定分区。行样式：网格 `MeshListPanel`（`.ml-row`）/ 样式 `ListPanel`（`[编号] 名称 | MOD | 性别 | 星`）沿用 `.lp-row`（`ui/lists.css`），NPC 栏用 `NpcEditTree`（`ui/npc-edit-tree.css`）。
- 选择（同网格分组页 `FileEditPanel.ClickRow`）：网格 / 样式栏 —— 点行 = 切换选中（Ctrl 式多选，不用按 Ctrl）；Shift+点 = 锚点到这行的范围（替换选区）；锚点 = 最近一次普通点击的行；NPC 栏走 `NpcEditTreeLogic`（父行 = 全选 / 全不选它叶子，子行 = 单叶切换，Shift+点 = 平铺行范围选）；三栏各自记选区、**两页也各自记选区**（切页不清另一边），筛选后选区保留，只剔掉已不存在的叶子键。计数器 / 确认框的 NPC 计数**按叶子数**（`AskNpc` = 选中叶子数 / 全部叶子数）。
- 操作（都先弹确认框，确认后才动手）：已修改页 `恢复` = 只处理当前页三栏选中项（网格 `NewAssetState.RevertReplace`、样式 `Context.ResetRows(rows)`（→ `AppState.ResetStyleRows`；只还原传入的那些行，与编辑器「复原」同口径）、NPC 按选中叶子 `RestoreNpcLeaves`（立即落盘 `npc-edits.json`））；`全部恢复` = 三栏全清（`Context.ResetAll()`（→ `AppState.ResetStyleAll`）+ `NpcPresetState.RestoreAll` + `NewAssetState.RevertAllReplaces`，与左栏「恢复默认 (N)」只清样式**不是**同一件事）。编辑中页 `保存` / `全部保存` = 选中项 / 全部草稿逐栏提交进已落盘（保存后该项从编辑中页消失、落到已修改页）；`恢复` / `全部恢复` = 丢弃选中草稿 / 全部草稿、回已落盘那份（**不删已落盘修改**；丢弃草稿不可撤销，步历史一并清）。
- 确认框（`.em-cmask` 盖在弹窗上，无标题栏，只有两行正文 + 底部按钮）：问句按动作分三个 key（`editMgr.ask` 删除已落盘修改 / `editMgr.askSave` 保存草稿 / `editMgr.askDiscard` 丢弃草稿）+ 同一行 `editMgr.byCol`「网格 {m} / 样式 {s} / NPC {p}」；确认按钮写动作名（`恢复` / `全部恢复` / `保存` / `全部保存`）——保存类 `data-kind="primary"`（绿框），恢复类红字 `danger`；取消 `data-kind="cancel"`。确认后弹窗保持打开、列表刷新。已修改页的 `恢复` 原名「恢复默认」，与编辑中页的 `恢复` 配对统一改名。
- 订阅 `Context.Changed` / `NpcPresetState.Changed` / `NewAssetState.Changed` / `Host.DataChanged` / `Favorites.Changed` / `L.Changed`（`Dispose` 成对退订）。

落盘失败、`edits.json` 版本不认这类「数据面出问题」，统一在顶栏 `tb-hint` 一行说，不在 3D 区或弹窗里重复。

**体型值的唯一真值在 C#**：`Web/BodyShapeState`（Singleton，独立模块；**模拟 / NPC编辑 × 男 / 女** 四套彻底分开，只在内存——**假人数据不记录**，启动回中性、关闭丢弃、不写 `prefs.json`；`/api/prefs` 的 `MergeFrom` 只收 JS 管的 `Light`（`AnimName` 非空才跟））。
体型进预览网关、和装备**同一帧**换场：换性别 / 切 NPC / 切模式 / 撤销重做 / 重置 / 对照开关都只改 C# 状态并由 `AppState` 一次提交（`BodyShapeState.Changed` 只是薄视图转发）→ `ViewerPanel` 统一从 `Context.Changed` 收（第5批起不再单独订 `Body.Changed` / `FileEdit.Changed`）的 `PreviewGateway` 推一次；`ViewerPanel.BodySnapshotForPush()` 取当前模式/性别那套（NPC「对照」中 = 该 NPC 原表身形，覆盖走 `BodyShapeState.Snapshot(overrideUi)`，不写回状态），随 payload 一起放进 `__dd2Island.show` 的 `opt.body` / `opt.bodyVersion`；岛在 `showMannequin` 的 `showScene` / `reconcileScene` 之后**同一个 JS task** 里 `body.applyTo(root)`，浏览器不会画出中间帧（以前 `MannequinPanel` 直连 `__dd2Island.applyBodyValues`，换装时先变体型、装备再跟上 → 两段变）。`BodyShapeState.Revision` 每次改动（含拖动）递增；岛记 `bodyRevision`，推送快照版本比本地旧就跳过 → 慢推送不会把用户正在拖的滑块回退。**拖动滑块是直连 JS 的、不更新 ViewerPanel 的 `_builtKey`**：所以 `Body.Changed` 走单独的 `OnBodyChanged`，先把 `_builtKey = null` 再排网关（取消 / 恢复 / 重置 / 对照把体型还原成和上次相同的值时，不强制推就会被判 `unchanged` 跳过，3D 停在拖过的体型）；`showMannequin` 接受 `bodyValues` 后还要调 `body.syncDom()` 把面板滑块/数值框写回。
`MannequinPanel` 只留拖动直连：`ApplyBodyValue` 写 `BodyShapeState.Set` + `__dd2Island.setBodyValue(key, value, Body.Revision)`，由 `queueBodyApply()` 在 `requestAnimationFrame` 里一帧最多 `body.applyTo(root)` + `syncDom()` 一次（拖动时每格 input 一次事件，不合并会掉帧）；不再每格 `StateHasChanged`（数值框回写靠 JS `syncDom`）。
**点 NPC → 读出身形显示**：`NpcPresetState.Select`（装备照旧同步 = 新 NPC 默认套 1）/ 换外观 → `MannequinPanel.OnPresetChanged` → `ApplySelectedNpcBody()`：`NpcBodyValues.ToUi(外观, 性别, 滑条)` 把该外观 `_BodyEdit`（+ `_FaceEdit` 的脸部位置）内部值经 `BodySliderMath.InternalToUi` 换成 UI 刻度并按步长 Quantize 填进 `BodyShapeState.SyncNpcSelection` 的 NPC 那套（同 NPC 同外观不重复载入 → 切套装不清用户改过的值；模拟那套不动；按外观 `_Gender` 取 gain/range；缺键 neutral；未知 hash 忽略；重复 key 后者为准），并发 `Changed` → 网关推一次；**不写 prefs**（点 NPC 只是看它的身形；模拟那份体型也只在内存）。**表重载 / 没选 NPC**：`NpcChangesCleared` → 面板清跟踪后按新表重载（同 id 同外观也会重读）；`Preset.Selected == null` 时 `BodyShapeState.ClearNpc()` 把 NPC 那套两性别的值都回中性并清跟踪（不把上一个 NPC 的身形留在滑块/3D 上）。
`MannequinPanel` 不再有首帧 `applyBodyValues`：启动时 `ViewerPanel` 的首次推送自带 `BodyShapeState.Snapshot()` 中性体型（JS 不读 `/api/prefs` 的 body）；`applyBodyValues` / `resetBody` 仍留在岛 API 里给探针用，正常界面不再调。

`App.razor` 是**静态 SSR 外壳**（没有 `@rendermode`，每个 HTTP 请求渲染一次就丢）：它不许订阅 `Localizer.Changed` 这类长生命周期的单例事件——那样每刷新一次页面就泄漏一个 handler。需要跟随语言的只有 `window.__dd2I18n` 与 `__dd2SetLanguage`，都在 JS 侧。

**子组件跟语言切换**：Blazor 对「参数全没变」的子组件不调 `SetParametersAsync`、不重画（参数 diff）。所以渲染 `L.T(...)` 的叶子组件要么自己订 `L.Changed`（常驻面板），要么有一个随语言变的参数 `Lang="@L.CurrentLanguage"` —— `StyleItem` / `NpcItem`（`Lang` 进 `ShouldRender` 快照）、`ListCountFooter`、`LightControl`、`CloseConfirm` 都是这一口径；参数里没有随语言变的项的常驻组件（`UiEditFilter` / `UiFilterBar` / `UiSelect` / `AnimationPanel` / `NewAssetDialog` / `NpcEditTree`）自己订 `L.Changed`，`Dispose` 成对退订（不订的话换语言后占位字「状态」、下拉候选、树行文案会停在旧语言）。**状态里不存 `L.T` 的翻译结果**：`ViewerPanel` 的 parts/verts 存原始数字、`_msg*` 存语言键 / 错误码，渲染时现译（换语言后的重推会因为 key 相同命中 `unchanged` 早退，缓存文本不会重算）；`AnimationPanel` 的错误 `_errorDetail` + 前缀标记、`FileEditPanel` 弹窗失败位 `_dlgFailed`、`SettingsDialog` 的 `_docTitleKey` / `_logStatusKey` 同理；`OtherFields` 的 `_errors` 仍存文案，但在 `OnLanguageChanged` 里整体重写；`TopBar` 的 MOD 徽标提示在 `OnLanguageChanged` 里重算 `RefreshModBadge()`。

**悬停提示只有一套**：元素写 `data-tip="…"`（`App.razor` 的全局气泡脚本挂一个 `.ui-float-tip` 节点在 `body`：悬停 0.5s 或键盘聚焦即弹、宽按内容上限 `--w-tip`（260）、高自动、默认贴元素下方左对齐、底部放不下翻到上方、左右夹回视口、空文案不弹、自动补 `aria-label`）；**不许再写原生 `title=`**（Chromium 对 disabled 表单控件不弹 title，样式也不可控）；`UiSelect` 的提示参数叫 `Tip`，`UiFieldRow` 的 `Hint` 走同一个气泡。**省略即给全文**：没写 `data-tip` 的元素只要被 `text-overflow: ellipsis` 裁掉（`scrollWidth > clientWidth` 且 `nowrap`），`hostOf` 沿祖先找到它当宿主，气泡文字 = 被裁的全文；宿主本来是 `data-tip` 的（下拉框的字段说明）→ 说明在上、`\n` + 被裁全文另起一行（`.ui-float-tip` 的 `white-space: pre-line`）。判据是浏览器事实，不新增属性、随宽度 / 语言自动变。

**下拉（`UiSelect`）是自绘的，没有原生 `<select>`**：根节点 `.ui-select` 包着触发按钮 `.ui-select-btn` + 悬浮弹层 `.ui-select-pop`
（面板里的 `.xxx > .ui-select` 宽度/flex 规则仍挂在根上，所以布局规则不用改）。`data-tip` 只挂在触发按钮 `.ui-select-btn` 上（不挂根：弹层是根里的兄弟子树，挂根会让弹层里悬停/聚焦时 `closest('[data-tip]')` 命中根、把气泡弹出来），`App.razor` 气泡的 `hostOf` 另加一条 `.ui-select-pop` 内一律不弹的守卫。候选只走 `Options`（`SelectOption(Value, Label, Disabled)`），
`bare-option` 守着不许再写 `<option>` 子节点。外观/尺寸在 `wwwroot/ui/controls.css`（`.ui-select*`），位置与开关只在 `App.razor` 的 `__dd2Drop`：
固定定位贴触发框下方 **6**（下方放不下翻上方 6）、**与触发框等宽**、左边对齐（靠边向内收）；页面滚动/窗口变化重算位置；
在这个下拉根节点之外 pointerdown → 回调组件 `CloseFromJs`（弹层里点搜索框不算外面）。
几何：行盒 **24**、行距 **6**、弹层内边距上下左右 **6**（边界|6|行盒|…|行盒|6|边界）→ 最多 10 行（列表 `max-height: calc(24×10 + 6×9)` = 294，弹层 **306**）；
**超过 10 条候选**首行是固定搜索框（24 + 6 → 弹层 **336**）；搜索只筛候选、不改已选；没有匹配显示 `select.noMatch` 一行；
滚动条走全站统一浮层（见 §7「统一浮层滚动条」），不占布局宽、不挤候选内容。
交互：同时只开一个（`Opening` 静态事件，每个实例 `Dispose` 里退订）；打开后焦点进搜索框（无搜索框则在当前高亮行）；
↑/↓ 走可选项（跳过禁用项）、Enter 选中（行上原生点击；搜索框里由 `OnSearchKeyDown` 调 Pick）、Esc 关并把焦点还给触发框；
关着且焦点在触发框上按 ↑↓ = **直接切到相邻可选项（不开层）**：跳过禁用项、到界停住不循环，当前值不在候选里时 ↓ 落第一个可选项 / ↑ 落最后一个可选项——「下一个是谁」只有 `Core/Editing/SelectNav.cs` 的 `Step` 一处实现（组件只把按键意图交进来）；**焦点留在触发框（`button`）上没法不滚**：`__dd2Drop` 挂一条 document 级 keydown，目标是 `.ui-select` 内且不是输入控件时对 ↑/↓ `preventDefault`（只吞默认动作、不转 `StepRow`；搜索框是输入控件不拦）；值真变了才回调 `ValueChanged`；`LabelOf(null)` 当 `""`（空槽显示第一项「-」，与原生一致）；
按钮宽度由隐藏的 `.ui-select-size`（最宽候选文案）撑住，换选项框不会跟着字变宽变窄。

`--ui-lint`（`Core/UiLint.cs`，12 条规则）是这条边界的机器化：
`bare-select` / `bare-option` / `bare-range` / `bare-checkbox` / `hardcoded-color` / `px-font` / `px-size` / `px-spacing` / `css-orphan` / `css-undefined` / `stroke-color-in-text`（文字色里出现描边系 token：`--accent` / `--line*` / `--ok-line` / `--sb-thumb*`，`.arrow` 箭头除外） / `text-color-in-frame`（框线 `border*` / `outline*` / `box-shadow` 里出现文字绿 `--fg` / `--accent-fg` / `--ok`；灰色 `--fg-dim` 不算）。后两条扫 `wwwroot/ui/*.css` + 面板 `<style>`（原先 wwwroot 是盲区）——字色只有一个绿、描边绿只上框线，靠这两条守。
`bare-option` 禁 Razor 标记里再写 `<option>`（下拉已自绘，候选一律走 `Options`；写回去会编译不过或变成死节点）。
`bare-*` 只查 Razor 标记区（`<style>` 里的 CSS 选择器与 `<script>` 里 JS 拼的 HTML 不算面板控件）；
`css-orphan` 的「有人用」把 `Web/Components/Ui/*.razor` 渲染的类（`ui-select` / `ui-range` …）也算进去——
`UiSelect` 换成组件后，面板里 `.mq-frow > .ui-select` 这种布局规则仍是活的。
基线 `UiLint.allow`，`--ui-lint --write-baseline` 重写；**`over baseline` 必须 0**。

`UiLint` 只扫 `Web/Components/*.razor` 内联的 `<style>`，所以跨面板共用的样式一律住在
`wwwroot/ui/{tokens,controls,parts,lists,batch}.css`（`App.razor` 按这个顺序 `<link>`）：
搬过去既受不到 px/颜色的棘轮约束，也让「两处长得一样」有唯一实体。**组件里不许再留第二份**。

**列表行的口径只有一份**（`ui/lists.css`）：**行盒左右恒 12**（`.lp-row` / `.lp-acc` 的 margin 左 12 + 右 12，行内 padding 左右 6 → 文字/控件右缘离栏边 18）；栅格 `var(--w-col-num) 1fr auto auto auto`（编号列 40 固定 → 展开区组件名才能和装备名对齐）、`gap 12`、行高 24、圆角 5、行间 6。行宽不再随有没有滚动条改变——每个滚动容器（三张左栏列表 / 中栏编辑页 / 网格修改页 `.fe-body` / 角色面板 `.mq-scroll` / 批量 / 弹窗 / 下拉候选）都吃同一套浮层滚动条。
**统一浮层滚动条**（`ui/scrollbar.css` + `App.razor` 的 `__dd2Scroll`；tokens `--w-sb: 12px` / `--w-sb-gap: 6px` / `--w-sb-hot: 6px` / `--w-sb-hot-off: 3px` / `--h-sb-min: 44px`）：
- 原生滚动条全站隐藏（`*::-webkit-scrollbar { width: 0; height: 0 }` + `scrollbar-width: none`），**不占任何布局宽度**（旧的 18 槽 / `margin-right: 6` 口径作废，各滚动容器的 6 都删了）。
- thumb 浮在 `.ovsb-layer`（fixed，`z-index: 1600`）上：竖条**离容器右边界 6、宽 12**（6~18 带），横条同理离下边界 6、厚 12；最短 44；颜色 `--sb-thumb` / 悬停 `--sb-thumb-hi`（同值）。行内容右缘 18 正好贴 thumb 左缘，不压文字/按钮；只有行盒外侧 6px（12~18）与 hover 底色在 thumb 下面。
- 显示：容器在滚动时、或鼠标进入**热区**时淡入。热区 = **离容器右边界 3~9px 的 6px 带**（`--w-sb-hot-off` + `--w-sb-hot`），让开 0~3px 的列宽拖拽热区（`--w-split: 7px` 仍跨边界 ±3，未改）；横向热区 = 离下边界 3~9px。停手约 0.9s 淡出；thumb 可拖（改 scrollTop/scrollLeft），滚轮 / 键盘 / 触控板照旧；滚动位置不需要时状态自动回收。
- **判定只认最上层**：`elementsFromPoint` 返回该点**全部**元素（被弹窗 / 遮罩盖住的也在里面），所以热区判定只看 `stack[0]`（该点最上层命中元素）的祖先链——弹窗开着时只有弹窗内部的滚动容器能唤出 thumb。已显示的 thumb 也每帧校验容器还**露在最上层**（`isExposed`：热区带中点 `elementFromPoint` 命中自己 / 子孙 / 自己的 thumb），被盖住即隐藏；`showAxis` 同理。错误示范：按 `elementsFromPoint` 逐个元素往上找滚动容器，thumb 画在全局 `.ovsb-layer`（z 1600）会浮在弹窗（z 950）上面，位置是背后容器的坐标；`isScrollAxis(st, …)` 传状态对象（要传 `st.el`）会 `getComputedStyle` 抛 TypeError，tick / pet 当场中断（thumb 不跟布局、被盖住不隐藏）。
- 位置按滚动容器 `getBoundingClientRect` + `clientWidth/Height/scrollTop/scrollLeft` 实时算（rAF）。中栏 `.mq-scroll` / `.xf-glist` 用负 margin 探到面板边界、内边距 12 保持内容在 12。
- **每个滚动容器自己的开关 `data-ovsb="on|off"`（缺省 on）**：`__dd2Scroll.sbEnabled(el)` 认 `el.closest('[data-ovsb="off"]')` → 只关这一个容器的浮层滚动条（不画、不响应滚动/热区，其它容器照常）；**样式编辑页 `.e-scroll` 标 `data-ovsb="off"` 保持隐藏滚动条**，其余滚动区默认显示。属性和「全局隐藏」无关，不做全局开关。
- **不许再给单个容器写 `::-webkit-scrollbar` 覆写**（全站一套；`.ui-scroll` 只剩 `overflow: auto`；旧的 `.e-scroll` / `.an-scroll` / `.bp-cands` 局部隐藏规则已删，隐藏只靠容器的 `data-ovsb="off"`）。
批量两列 = 同一个 `.lp-row` 加 `.has-ctl`：前置一列 **14**（复选框/箭头本体）放在 18，
控件到编号由 `gap 12` 给（编号落 54 = 行边距 12 + 行内 6 + 控件列 24 + gap 12），其余列位与编辑页逐像素相同。
不要另造行度量——历史上就是这么漂出「12/6/24 三种说法」的。

**列表键盘导航只有一份**（`App.razor` 的 `__dd2Keys` = 键委托、`__dd2VList` = 左栏统一虚拟列表滚动/量高、`__dd2List` = 滚动恢复与 revealSel、`__dd2Scroll` = 全站浮层滚动条、`__dd2Drop` = 下拉弹层定位，五份都不进 `wwwroot/js`）：
document 上挂**一个** keydown 委托，只认 ↑/↓，且**焦点在 `input` / `textarea` / 可编辑元素上时一律装死**；
焦点在自绘下拉（`.ui-select`，触发框或弹层）里、或弹层开着（`.ui-select.open`）时也不接管——↑/↓ 归下拉自己走候选（关着按 ↑↓ 直接切值、开着按 ↑↓ 换高亮、Enter 选中、Esc 关）；
弹窗开着（`.ex-mask` / `.ui-mask` / `.cask` / `[role=dialog]`）同样不接管。
委托用 `owner` 记「现在谁在听」：编辑页样式列表与 NPC 列表都 `attach("list", …)`（三张列表常驻、只切显隐，每次切回显示的那张在 `OnAfterRender` 里重新 attach 接管；网格列表接管时 `__dd2Keys.detach("list")` 把上一张的摘掉）、批量两栏 `attach("batch", …)`，
`detach(name)` 只清自己那一份（进出批量时两个组件的卸载顺序不定，按名字退订才不会把新主人踢掉）。
JS 只把「按了哪个键」转给组件的 `StepRow`，**「下一个是谁」只有一处实现在算**：
编辑页 = `Core/Editing/ListNav.cs` 的 `Step`（范围 = 当前筛选后的列表、到头停住不循环、没选中时 ↓ 落第一条 /
↑ 落最后一条、选中项被筛选掉时按方向重新落位）；批量 = `BatchSession.StepItem` 内部仍调同一个 `Step`，
只多一条「右栏只走勾选过的行」（`BatchSession.NavSpace`，右栏本来就只画勾选行）。
**候选弹层（原组件 / 目标组件）开着时 ↑/↓ 只走候选**，而且**焦点在组件框上时根本不用展开弹层**——
键跟着刷 `Batch.Focus` 走（批量本来就是焦点模型）：`Source` / `Target` → `StepComponent` 直接在候选里换
（`PosOfId` 找当前位置 + 同一个 `Step`，落点走点候选同一条 `SelectSource` / `SelectTarget`），
`Item` → 装备行两栏，弹层开着优先走候选。焦点由「最后点过哪一处」决定：点组件框 = `HighlightComponent`、
点行 = `HighlightItem`、**进批量默认 `Source`**（第一步本来就得选源）。用户口径原话：
「不需要展开弹窗 直接在选择框上上下切」。键被这一处吃掉后不许漏到背后的行列表——
漏了就是「不能上下选，会直接滑到装备列表里」。
**上下键只移动「现在看哪一行」，一个字都不改勾选状态**——勾选只由复选框决定（批量）。
落点仍走点行那条路：编辑页 `Select`（`Workspace.Select` + `Mannequin.Wear`）、NPC 列表 `Pick`（`Preset.Select` + `Workspace.Select(null)` + `EditorContext.CloseNpcEquip()`：下一个 NPC 选中、默认套1 高亮/预览、中栏置空）、批量 `HighlightItem`。
选中之后把那一行滚进可视区（`ListPanel` 挂载时若 `Modes.Mode == Mme && _selected != null` 就置 `_revealActive`，从网格修改页等切回来也把选中行拉回屏中）：三张左栏列表走统一虚拟列表，落点不在渲染切片里就按窗口算偏移 `__dd2VList.scrollTo(_vlist.ScrollFor(index))`（`ListPanel.StepRow` 记 `_revealIndex`、`NpcListPanel` 落点后置 `_revealActive`），在切片里就用 `__dd2List.revealSel` 对当前显示那张列表做 `scrollIntoView`（`.lp:not(.off) .lp-list` / `.lp:not(.off) ` 前缀；三张列表常驻，隐藏的列表也可能留着 `.sel`）；批量两栏照旧直接 `scrollIntoView`。

#### 左栏三张列表（常驻 / 行组件 / 统一虚拟化）

- **三张列表常驻**：`Home.razor` 不再按 `Context.LeftList` 有条件地挂一个，而是 `NpcListPanel` / `MeshListPanel` / `ListPanel` 三个一起挂着，只传 `Visible`（`section.lp` 加 `off` → `.lp.off { display: none }`）。隐藏的面板不重渲染：**闸门逻辑只有一份 `Web/ListPanelGate.cs`**（三张列表 `@inherits ListPanelGate`，各自只提供 `GateVisible => Visible` 并在 `OnInitialized` 调 `InitGate(Visible)`、`OnParametersSet` 调 `BeginParametersSet(Visible, 切回显示时的重算回调)`）：`ShouldRender` 只在三种情况下放行 —— 显隐切换那一帧（`_visibilityRender`，根的 `.lp/.off` class 要改）、自己 `RequestRender()` 过一次（`_selfRender`）、框架事件回调结束后的自动渲染；`Home` 因别处状态重渲染带出来的那次参数设置（`_parentRender`）直接跳过，但**首轮参数设置（`_firstParameters`，`OnParametersSet` 第一次进入）不算父组件驱动**——否则首帧 `ShouldRender` 直接 false、DOM 不产出（`Visible` 为真的那张列表首屏空白，直到下一次事件才补画）。切回显示时 `OnParametersSet` 按当前状态补一次 `Rebuild` / `RefreshComponents` / `RebuildFilter` 并置 `_needAttach`：`OnAfterRender` 里 `__dd2VList.attach`（同时把记着的滚动位置 `ScrollTop` 带过去，`display:none` 回来 `scrollTop` 会归零）+ `__dd2Keys.attach` 接管（`MeshListPanel` 接管时 `__dd2Keys.detach("list")`）；滚动位置分别存 `ListState` / `MeshListState` / `NpcListState`（后两个是 Singleton，批量进出重建后也恢复）。批量页仍把左栏换 `BatchPanel`（面板随批量进出重新挂载）。
- **行组件化**：`StyleItem.razor`（样式列表一行 + 展开区）/ `NpcItem.razor`（NPC 行 + 展开区）只吃父列表算好的事实（`StyleCompView` / `NpcEquipView` / `NpcCostumeView`，定义在 `Web/StyleComponents.cs`、`Web/NpcListViews.cs`），`ShouldRender` 比「上次真正画完的参数快照」`_rendered` —— **快照只在 `OnAfterRender` 里记，不在 `ShouldRender` 里记**（渲染排队期间参数又变时 Blazor 会跳过 ShouldRender 却仍写入新参数，记早了会把旧 DOM 判成最新、之后不再重画）；父列表或别的行重渲染时没变的行不重画。徽标判定由父列表一次算好（NPC 行用 `_editedIds` / `_draftIds` 集合成员，不再每行加锁；网格行的 `FileEdit.IsDirty` / `Assets.IsReplaced` 在 `ListPanel.RefreshComponentViews` 里算）。
- **统一虚拟列表（三张列表共用一套）**：只渲染可视区那几十行，上下垫 `.vlist-sp` spacer。窗口计算 = `Core/VirtualWindow`（纯逻辑、可单测，`DD2OutfitEditor.Tests/Program.VirtualList.cs`）—— 定高行距 `Pitch` + 至多一行展开（`OpenIndex` / `OpenHeight`，样式列表选中行、NPC 列表选中行；网格列表无展开）+ 容器上下内边距 `PadTop` / `PadBottom`；`Compute` 返回 `[Start, End)`、`TopSpacer` / `BottomSpacer`、`Total`，`OffsetOf` / `IndexAt` / `ScrollToShow` 供键盘与选中 reveal；spacer 只垫行高（内边距由 CSS `padding` 自己占），`PadTop + spacer + 行块 + spacer + PadBottom == scrollHeight`。每张面板持有一个 `Web/VirtualListState`（`Pitch` / `OpenHeight` / `PadTop` / `PadBottom` 不写死像素：`OnAfterRenderAsync` 里用 `__dd2VList.measure(rowSel, openSel)` 量当前渲染 DOM 的实际块高（行高 + margin-bottom）与内边距，变了就写回并重画一次）；展开行换行先按 `Pitch` 占位再按实测量修正。滚动由 `__dd2VList`（`attach(el, ref, top)` 单槽、16ms 节流上报 `scrollTop` / `clientHeight`）回调 `[JSInvokable] OnVScroll` → `VirtualListState.ApplyScroll`，**只有可视区间 Start/End 变了才重画**，滚动位置顺手回写 State；`.lp-list.vlist` 里 `.lp-row:last-child` / `:nth-last-child(2)` / `.lp-acc:last-child` 的 `margin-bottom` 在 `lists.css` 被强制保留 `--sp-2`（否则行距模型和实际 DOM 差 6px）。`NpcListPanel` / `MeshListPanel` 的渲染源直接是 `_rows` / `_filtered` 的切片：排序 / 筛选 / 搜索只换切片和 `VirtualListState.Count`，不再保留全表 DOM（旧的 flex `order` + `.hide` / 原生 `Virtualize` 都删了）。三张列表的搜索框都是 250ms 防抖 + Enter / blur 立即提交（共用 `Web/ListSearchDebounce.cs`，Dispose 取消）。
- **`NpcFilter.Apply` 排序缓存**：`SortedByName` 把「整份源列表按真名排好序」挂在源对象上（`ConditionalWeakTable<object, ConcurrentDictionary<语言, 排好序的列表>>`），再在已排序表上筛选（稳定排序取子序列，与先筛后排同序）；同一个 `_allRows` 同一语言只排一次，NPC 表重读换新对象自动作废。
- **`NpcListPanel` 事件收窄**：去掉 `OnParametersSet → Rebuild`；`Preset.Changed` 先比签名（`EditedIds` / `DraftIds` 集合是否变、选中 NPC / 外观、套号），都没变不重建也不重画（拖体型滑块等只改草稿内容）；集合或草稿版本（`DraftRevision`）变了调 `RefreshOpen()` 重算展开区（草稿槽值 + 槽位徽标 `SlotStates`）；`Context.Changed` 只认中栏 NPC 装备行（`EquipKey()`：`style|gender`）变化；`Host.Npcs.Loaded` 重建 `_allRows` / `_total`；样式表按性别的哈希解析表 `_byHashM` / `_byHashF` 缓存（样式表换一代才重建）。

**批量展开区是这个行的一部分**（`ui/batch.css`）：`.bp-acc` 是行容器（`.lp-row` + `.bp-detail` 都装在里面），
**焦点 = 描边**（`.bp-acc.hl` / `.bp-list .lp-row.hl`，1px `var(--accent)`（当前 `#305c32`），跟组件框 `.bp-pick.hl` 一套；
装备行那圈走 `.bp-acc.hl::after` 的覆盖层，不用 `outline`——`outline` 在容器自己的绘制阶段就被行底色盖掉了），
**不用底色**——列表选中本来就是底色，两者叠一起就分不清「选中」和「当前焦点」。描边把「行 + 材质下拉 + 组列表」
整个圈住；展开（`OpenIndex`）与焦点（`DstHl`）各自独立，展开不改焦点、不换 3D。
竖向（标注图左侧数字）：列表顶 **12** → 行 **24** → 行间 **6**（与编辑页同一条，实测三处一致）→ 行到材质框 **6** → 材质框 **24** → 材质框到组行 **6** → 组行 **24** → 组间 **6**。
装备行的**底色贴到焦点框边**：行盒/内边距不动，底色画在 `.bp-acc > .lp-row::before` 上、左边外扩 6（`inset: 0 0 0 -6px`），
正好顶到 `.bp-acc` 的左边；右边行边就是框边（行右不再留 6）。`z-index: -1` + 行上 `isolation: isolate`，所以底色在文字下面（不给负值会压住行名）。
框线在 `.bp-acc.hl::after` 那层，底色贴边也不盖线（实测 x=602/986 是 1px 蓝线、中间整片 `--bg-hover`、行内文字正常）。
组行横排（标注图：红线=栏分界 / 绿线=高亮框 / 品红线=组件行 / 黄线=材质框）：
**栏边 →12→ 高亮框 →6→ 组行 →6→ G 编号 → 12 → 名称 → 空白 → 掩码 hex → 6 内边** →
6 → 高亮框；不要勾选框与色块（选中态 = `.pf-gitem.on` 的底色，整行可点）；
材质框左右各缩 6（`width: calc(100% - 12px)`，别用 `width:auto`——select 会缩到内容宽）；右边那 6 必须留着
（选择框→6→高亮框）；滚动条是浮层（见 §7），不占布局、不让位。
实现：`.bp-acc` 左右各让 12（`.bp-list` 不再吃 margin）、里面的 `.lp-row` / `.pf-gitem` 让 6、组行内边 6、`gap 12`；`.bp-groups` 浮层滚动条不挤压，组行右边恒 6。
（编辑页那套 `pf-gitem` 是紧凑 6 间距，批量展开区在 `.bp-groups .pf-gitem` 里覆写，不搬动编辑页。）
**组列表最多 5 行**（`max-height: calc(5 * 30px - 6px)` = 144），多了在框内滚。
最后一行 `margin-bottom: 0`（`.bp-groups .pf-gitem:last-child`）——行距 6 只在行与行之间；不归零那条 margin 会进 scrollHeight：5 行也会多 6px 可滚、滚到底时行盒到展开区底边是 12（margin 6 + `.bp-detail` 底 6）而不是 6。
滚动条规则跟 `.lp-list` 同一条：浮层滚动条不占位、不挤压内容（见 §7「统一浮层滚动条」）；`.bp-list` 不再写 `margin-right: 6`。

### 7.1 筛选：值 / 锁 / 候选 / 判定四件事

筛选面上有三个「跟随」规则，它们**不是同一个策略**，但表达形状是同一个 `Core/Editing/FilterScope.cs`：

| 面 | 值（用户意图，存哪） | 锁（谁锁的） | 候选 |
|---|---|---|---|
| 样式列表（`ListPanel`） | `AppState.Ui.StyleList`（`ListState` 是薄视图；`Category/Gender/Search/EditFilter`；`EditFilter` = 筛选格子第二行第三格的「状态」下拉 `UiEditFilter`：不筛选 / 已修改 = `Workspace.IsSavedEdit` / 编辑中 = `Workspace.IsDraft`，判定走 `StyleFilter.MatchEditFilter` → `EditFilterRules.Match`；写入一次 `AppChange.Ui` 提交，跨组件重建仍在） | 无锁（假人不再锁性别筛选：显示 / 隐藏都能自由筛男女） | 快照里的分类 |
| 字段面板（`PartFields`） | `AppState.Ui.FieldFilter`（网格行）· `AppState.Ui.SubFieldFilter`（子网格行）；null = 跟随当前件。两行各一份、各算各的候选（`meshOptions` / `subMeshOptions`），一行的筛选不牵动另一行；换选样式行 / 重新锁上跨装备锁定 → `ResetFieldFilters` | 跨装备锁定 → 分类/部位都只读（两行一起锁） | 分类全量 + `PartsOf(分类, 性别)` |
| 批量·原组件 | `BatchSession.SrcCategory/Part/SrcGender` | 无锁（假人不再锁性别筛选） | `BatchSession.Categories/Parts` |

| 批量·目标 | 锁定时取目标件自己的 refs；解锁后是 `DstCategory/DstPart/DstGender` | **跨装备锁定开**＝三个字段全锁（镜像）；**关**＝三个字段可改，目标件可来自别的装备 | 锁定时同「批量·源」；解锁后 `PartsOfCategory(DstCategory)` |

四条硬规矩：

- **值 / 锁 / 候选分开**：值是用户意图（owner 存），锁和候选是派生（每次算，不进存储）。
- **锁只有一个来源**：`Settings.CrossEquipLock`（字段面板与批量目标栏共用）。别再写无条件 `Locked="true"`——那会多出用户没要的第二套锁。
- **工厂一个面一个**：`FilterScope.ForRows` / `ForItem` / `ForBatchSource` / `ForBatchTarget`。规则写在工厂里，组件不写 `Mannequin.Gender ?? …`（`A9` 机器查）。
  假人不再参与筛选锁：`FilterScope` 里没有 Mannequin 锁（`FilterLockReason` 只剩 `TargetComponent` / `CrossEquip`），左栏列表 / 字段面板 / 批量原组件三处的性别筛选都由用户自己选。
- **判定吃生效值，不吃原始值**：批量的引用样式列表按 `SourceScope.Value.Gender` 过滤（`BatchSession.BuildItemsFromSource`），
  不是按 `SrcGender`。
- **男 / 女两套穿戴记录彻底分开**：`MannequinState` 存 `_outfits["M"]` / `["F"]`（各七个槽 + 发型），切性别 = 换整套、另一套原样留着，第一次切到某性别 = 空槽 + 无发型。**点装备（`Wear(row)`）先切到那一行的性别那套、再落对应槽位**（样式列表 / 批量 / NPC 列表装备行走同一个入口；隐藏状态下只切记录、不自动显示假人）。`SetGender` 不再重穿选中件、不改另一套。**假人性别由状态机统一控制（各命令不自己设性别）**：`AppState.Commit` 在提交前调 `ApplyTargetGenderNoLock()`——`TargetGenderNoLock` 按 `ActiveEdit` 取当前编辑目标：批量 = `_workspace.Selected`（穿上的那行）、网格修改 = 绑定的 `MeshEditTarget`（`target.Gender` 优先，缺了取网格名尾缀 `MeshCatalog.SplitName` 的 `M/F`）、样式编辑 = `_npcEquip`（仅 NPC编辑 面板）或 `_workspace.Selected`；目标无性别（头发等无尾缀网格 / 没选）→ 不切。性别真的变了就在同一次提交补 `AppChange.Man` 并通知假人视图（`SetOutfitGenderNoCommit` 是改穿戴记录 `Gender` 的唯一写点，不碰槽位 / 发型 / Workspace 选中）。例外：NPC 预览那份的性别是整套预设（性别 + 发型 + 七槽）一起写的文档值（`ApplyNpcPresetNoCommit`，性别未知可置 `null`），不参与目标推导。断言 `mannequin.gender.same` / `mannequin.gender.other` / `genderSync.*`。
- **换性别 = 换版本，不是清空**：`AppState` 的 `Commit` 在 Man 切片变化时调用批量同步（原 `BatchSession` 订阅 `Mannequin.Changed` 已并入），性别真的变了才 `RemapSelection`——
  找对应件与编辑页**同一个入口**：`WorkspaceState.RowOf(样式名, 目标性别)`（`MannequinState.FindStyle` 也走它），
  查不到就不出现；命中最多网格就是新的源组件，所以对面多出来的样式照常列出；
  勾选按键搬过去（`BatchItem.Key` = `样式|性别|部位`）。
  性别没变时**必须直接返回**：`BuildItemsFromSource` 会重建 `BatchItem`，`On` 跟着清空——假人每次高亮/预览都会发 `Changed`，
  重算一次就把用户刚勾的框擦掉。
  实测：`pants_001_lg_f · 9`，勾 3 条 → 切「男」变 `pants_001_lg_m · 9`，9 行全「男」、**还是同 3 条勾着**
  （守卫下装/工人腿甲/斥候护膝）→ 切回「女」原样回来。
- **UI 只回抛单字段意图**：`UiFilterBar` 的 `FieldChanged(field, value)`；不许 `State with { … }` 整份回写（旧快照会把别的字段改写回去）。
- **下拉 `@key` 带候选指纹**：`value + Scope.OptionsKey`——自绘下拉（`UiSelect`）不再有「`select.value` 落回第一项」的坑，`@key` 现在只负责候选变化时重建组件（把打开态/搜索词一起重置），沿用以保持与筛选面一致。

判定仍只有一份：`Core/StyleFilter.MatchRow/MatchRef` + `Core/Editing/EditFilter.EditFilterRules.Match`（谓词不吃锁，只吃生效值）。

### 扩展点

- 新筛选面：加一个 `FilterScope.ForXxx` + 一行 §7.1 表；不要在面板里写推导。
- 新面板：`Components/Xxx.razor` + `@inject` 服务 + 在 `Home.razor` 挂位置。
- 新筛选框：`UiFilterBar` 加 `ShowXxx` 参数，判定进 `StyleFilter`；独立下拉做成 `Ui/UiEditFilter.razor` 这样的专用组件（判定进 `Core/Editing/EditFilter.cs`）。
- 新文案：`Language/*.json` 加键（启用中的语言都要加，否则回落成键名）；数据文件（`wwwroot/data/*.json`）、Razor 标记、JS 字面量里**不许写文案**（`tools/lang-audit.py` 一票否决）；Core 抛给界面的失败用 `UserError(码)` + 语言包 `err.<码>`，壳层（WinForms）文案走 `AppHost.Loc` 的 `shell.*` 键。

### 坑

- 替换子元素时旧外壳（如 `<div class="bp-row">`）忘记删 → 双重边距、整段下移 12。
- 批量行自己写行度量（`.bp-li { height/padding/grid }`）→ 跟编辑页只差几个 px，两栏永远对不齐；
  这类样式改完要**量**（`getBoundingClientRect` 相对栏左边），不要看截图判断。
- `<style>` 块花括号出错 → 后面的属性掉到规则外，整块静默失效。
- 拖分界条只在相邻两栏之间换宽度 → 两栏都贴下限时（1500 基准下点一下就存了 px、或把窗口缩回 1500 又放大）分界条彻底拖不动，用户看到「只有第 3 条能拖」；必须从右邻一路吃到 3D 栏（余量池），且**只点不拖不记 base**（见 §7「四栏骨架」、`App.razor` `__dd2Cols.move/stop`）。
- 锁定态就该灰（全局 `.ui-select-btn:disabled`）；要「只读但不像禁用」必须显式覆盖，且两处一致。
- 叶子子组件只吃「不变的基础类型参数」或**没有参数**、自己又渲染 `L.T` → 换语言时父面板重画了它不重画（列表底栏计数停在旧语言；3D 灯光 tooltip、关闭确认框同形）。错误示范：新写一个只传常量 key、0 参数的叶子组件 → 用户切语言后那一块不跟；同样，把 `L.T(...)` 的结果存进字段（`_statsText = L.T(...)`、错误提示字符串）→ 缓存命中或没有新事件时也不重算、停在旧语言。现行做法见 §7「文案」的「子组件跟语言切换」（传 `Lang="@L.CurrentLanguage"`；状态只存键 / 数字 / 错误码，渲染时现译）。

---

## 8. ⑥ 外壳（进程 · 窗口 · 服务 · 启动）

### 职责

进程生命周期、窗口与 WebView2、本地 HTTP 服务、启动管线、单实例、桌面动作。

### 内部结构

| 类型 | 干什么 |
|---|---|
| `Program.Main` | 工具分支（`--dump-paths` / `--ui-lint` / `--ui-audit`）→ 单实例 → `AppHost` → `ApiServer` → `StartupPipeline.Start` → `MainWindow` |
| `SingleInstance` | `TryAcquire(out Mutex, headless)` / `ActivateExisting("DD2OutfitEditor")`；第二个实例只把已有窗口拉到前台后退出 |
| `Shell/MainWindow` | WinForms 宿主：`WebView2`（`AutoScaleMode.None`，边缘 `WM_NCHITTEST` 自己回报缩放热区）；**关闭检查**：`OnFormClosing` 是唯一卡点（标题栏 ✕ 的 postMessage `close` → `Close()` / Alt+F4 / 托盘「退出」都走这里）——`AppState.DraftTotal`（`Web/State/AppState.DraftCheck.cs`；口径 = 修改管理「编辑中」页那三份读法：网格 `DirtyMeshes` / 样式 `DraftStyleKeys` / NPC `DraftIds`，**已落盘的不算**）> 0 时 `e.Cancel = true` 并 `ExecuteScriptAsync("window.__dd2CloseGate.show()")` 叫页面弹 `CloseConfirm`（纯文字确认，复用顶栏 `.tb-modal*` 样式：`closeGate.ask`「有未保存的修改，是否继续关闭。」+ `关闭` / `取消`；点「关闭」→ `postMessage('close-confirm')` → `_closeConfirmed = true` 再 `Close()` 放行，点「取消」只收框）；没有草稿直接关；`--ui-audit` 自关（`AuditScriptPath` 非空）不拦；托盘「退出」先 `RestoreFromTray()` 再 `Close()`（确认框要在可见窗口里弹）；确认真关时清托盘 + `WorkspaceState.Dispose()`（关窗仍不兜底写盘——一切编辑保存即整份落盘）。`MainWindow(host, server.AppState)` 拿 `AppState`（`ApiServer.AppState`）。窗口每次打开都是 **1500×900 DIP 居中**、最小同值（`MinCssW/H` = `DefaultCssW/H`）；**窗口尺寸/位置/最大化不记忆**（`settings.json` 不存窗口矩形；小屏工作区装不下时最小尺寸降级并写 log） |
| `Core/AppHost` | 领域根：`Settings`、`Files`、`Snapshot`、`Materials`、`LoadState`、`LoadGeneration`、`LastLoadError`、`Startup`、`Phase{Idle,Loading,Ready,Failed}`、`LoadStarted`、`StylesChanged`、`DataChanged`、`SettingsChanged`；`RequestLoad(dir)`、`ClearCaches()`、`RebuildProbeData()`、`RebuildDatabase()`、`ProbeState/ReadProbeReport/EnsureProbe/FreezeProbe/PrepareProbe`、`ClearMaterialsAsync` |
| `StartupPipeline` | `Stage{Idle,Probe,Data,Compat,Ready,Failed}` + `Current/Detail/Done/Total` + `Changed`。**界面不订这个 `Changed`**（闸门自己每秒重算，见下）；阶段只当日志指纹用 |
| `Core/InstallCheck` | 软件完整性：8 件随包文件「在 + 非 0 字节」→ 返回缺哪几件（`InstallItem(Key, Path)`）。**唯一判定处**，闸门第一道就判它；不校验哈希、不解压任何东西 |
| `Shell/WebViewCache` | WebView2 磁盘缓存：`BrowserArguments()`（`--disk-cache-size` 64 MB 等）、`PruneIfLarge()`、`TotalCacheBytes()`；**不是** 3D 贴图/网格缓存 |
| `Web/ApiServer` | 建 WebApplication、注册 DI（14 个 Singleton）、全部 `/api/*`；5 个 partial：核心（DI / 工具方法 / catch-all）· `Status` · `Game` · `Assets` · `Debug`；**生产只注册 UI 真用的 12 条，其余 20 条仅在 `--headless`**（`/{**path}` 仍在核心文件最后）；同源门槛（Host=127.0.0.1/localhost、Origin==http://Host、Sec-Fetch-Site∈{same-origin,none}）在 `UseAntiforgery` 之后 |

### 启动流程（串行）

```
1/3 probe      探针 = 一个脚本 + 一份数据（lua + dd2_outfit_probe.json）：数据文件自带 complete 标记；
               complete==true = 数据就位；有文件但 complete!=true（失败/超时/读不出来）= 当没数据：
               ClearProbeData 清掉（含老版本遗留的 dd2_npc_probe.json / dd2_outfit_probe_state.json）再保证 lua 在；
               没数据且没 lua → 装 lua（判据只在 AppHost.PrepareProbe）
2/3 data       等游戏数据（GameFiles + StylesBuilder + Materials.Build）→ host.Styles / Snapshot
3/3 compat     motlist 兼容表
    → Ready     UI 解禁（GateOverlay 收起）
```

日志指纹（`logs/app.log`）：`[startup] 1/3 probe` → `[startup] probe: <reason>` → `[startup] 2/3 waiting for game data`
→ `[startup] data ready: N files` → `[startup] 3/3 motlist compat` → `[startup] ready`；
等不到（300 s 超时或 `Phase==Failed`）落 `Stage.Failed` 并停在那一步。

**路径清单没有独立阶段**：`GameFiles.Load` 按 `data/dd2.list` → 游戏目录 → 内置 `res/paths/dd2.list.gz` 取一份，
不联网；清单本身在不在属于第一道闸门（软件完整性）的事。

**闸门按需轮询**：`GateOverlay` 只在不是 `Ok` 时挂 1 秒定时器自己重算「现在能不能用」（过了闸门就停表，不常驻扫描），并订 `Host.SettingsChanged / DataChanged / LoadStarted` 在换目录 / 载入 / 改设置后重新判一次并重挂表（Dispose 全部退订）。判据按这个顺序落（先命中先落）：

| 顺序 | 模式 | 触发 | 按钮 |
|---|---|---|---|
| 1 | `Install` | `InstallCheck.Check()` 非空（8 件随包文件缺任一） | 打开程序目录 / 退出 |
| 2 | `Pick` | 没游戏目录 / 目录不存在 | 选择 DD2.exe / 退出 |
| 3 | `NoRef` | 游戏目录里没有 `reframework/` | GitHub / 打开目录 / 重新检测 / 退出 |
| 4 | `FetchFail` | `ReadProbeReport` 报 `Ok:false`（`dd2_outfit_probe.json` 的 `complete != true`；`stage` 带失败步骤） | 重新检测 / 重建数据库 / 退出 |
| 5 | `Ok` | **`Host.Usable`** = `Phase == Ready` 且样式表非空（`LoadGame` 定稿，含材质索引）。**不是** `Styles != null`——那个值在材质索引还在扫时就非空了 | — |
| 6 | `Importing` | `Phase` 还是 `Idle` / `Loading` | 退出（读完自动收起，不用点） |
| 7 | `Bad` | `Files.Error != null`（目录选错 / 没有 pak） | 选择 DD2.exe / 退出 |
| 8 | `Waiting` | 数据文件不在（`probe.json` 不在；没数据时由 `1/3 probe` 补装 lua） | 重新检测 / 重建数据库 / 退出 |
| 9 | `FetchFail` | 数据在但 `LastLoadError` 非空（损坏 / 旧格式 / 空表） | 重新检测 / 重建数据库 / 退出 |

`Importing` / `Waiting` 是同一个面板的两种文案：前者「正在导入数据表，请稍后」盖住界面、数据到位自动消失；
后者「进游戏跑一次，30 秒后回来点重新检测」。探针的装 / 删各只有一处：装 = `AppHost.PrepareProbe`，
删 = `AppHost.FreezeProbe`（导入**成功**之后才删，导入失败要留着探针以便重新导出）。
**一个脚本一份数据（带 complete 标记）**：`ProbeState` 查两样（lua / `dd2_outfit_probe.json`）；
`ReadProbeReport` 读同一份 json 的 `complete`（true → Ok；false / 缺字段 / 读不出来 → Ok:false + `stage`/`missing`，
读不出来固定 `stage="unreadable"`），`ProbeDataComplete` 就取它（文件不在 = 没数据）。
数据完整才算就位 → `FreezeProbe` 才删 lua（且要求 json 比 lua 新）；有文件但 `complete!=true` → `PrepareProbe` 走
`stale_cleared`：`ClearProbeData` 清掉（主 json + 老版本遗留的 `dd2_npc_probe.json`、`dd2_outfit_probe_state.json`），
保证 lua 在，等进游戏重抓。`RebuildProbeData` 同样用 `ClearProbeData`。
闸门 `Waiting` 条件 = `!probe.json`；`/api/status` 回 `probeComplete`。
错误示范：探针曾把 NPC 名字单独写 `dd2_npc_probe.json`、失败状态写 `dd2_outfit_probe_state.json`，判据要求「两个 json 都在」——
npc 那份先落盘、样式表后落盘，中间态点重新检测就被当成「不完整」清掉，陷入「正在导入数据表 → 获取样式数据表」死循环；
现在合并成一份 + `complete`，没有中途态。
**闸门等到「列表真的能用了」才解禁**：判据是 `AppHost.Usable`（`Phase == Ready` 且样式表非空），
即 `LoadGame` 跑完（pak 索引 + `StylesBuilder` + `Materials.Build`），不是 `Styles != null`、也不是 `FileCount > 0`。
两个错的判据各有实测读数：`Styles` 是在 `Materials.Build` **之前**赋值的，按它解锁会早 **3.68 秒**
（日志 `13:13:45.185 Styles 1813` → `13:13:48.863 [startup] data ready`，中间那行是 `Material index: … 3492ms`），
用户看到的就是「闸门收了、列表空着几秒」；`FileCount > 0` 更早，连样式表都没建完。
`AppHost.Usable` 同时是流水线 `WaitForDataAsync` 的判据 —— 两处判「能用」读同一个属性，别再各拼一遍。
**材质索引有缓存**（`data/material-index.json`，签名 = 解析规则版本 + mdf 数 + pak 文件名）：命中约 60ms，未命中才扫
mdf2 数量与索引耗时见 `data-registry`「mdf2 数量」。`MaterialIndex.Reset()` 只清内存、**不删缓存文件**——删了就等于每次启动都重扫。
**改了「同一名字读哪份文件」的规则必须递增 `MaterialIndex.Build` 里的 `ResolveVersion`**：名字集合和
pak 文件名都没变，签名不会失配，缓存会一直停在被覆盖前的结果上（同名 mdf2 改按皮肤壳裁决那轮就是
这样，候选 / hit 数全是旧的）。

### 端点分组

**生产/桌面模式只注册 UI 真用的 12 条**（其余全部只在 `--headless` 下注册；dev 脚本一律跑 `--headless`）：

| 组 | 端点 |
|---|---|
| 状态/偏好 | `/api/appinfo`（设置弹窗用：当前版本 + `LICENSE` / `THIRD-PARTY-NOTICES.md` 在不在；游戏版本行已取消，不读 `DD2.exe`）、`/api/doc`（设置弹窗「查看」许可证 / 第三方致谢，只认 `license` / `thirdparty` 两个固定文件名）、`/api/prefs`（GET/POST） |
| 桌面动作 | `/api/open`（`mods` / `mmemods` / 默认游戏目录） |
| 3D 岛资源 | `/api/tex`、`/api/mesh`、`/api/meshes`、`/api/materials`、`/api/mdf`、`/api/mot`、`/api/chain` |

**仅 `--headless`（诊断 / 自动化 / 旧前端遗留，19 条）**：

| 组 | 端点 |
|---|---|
| 状态 | `/api/status`、`/api/pakinfo` |
| 游戏与目录 | `/api/game`、`/api/modsdir`、`/api/mods`、`/api/rebuild-db`、`/api/clear-cache` |
| 数据 | `/api/data`、`/api/edits`（GET；POST 只回 `edits_api_retired`）、`/api/entries` |
| 资源调试 | `/api/raw`、`/api/probe`、`/api/where`、`/api/deps`、`/api/mdfs`、`/api/mdfdump` |
| 动作 | `/api/lang` |
| 调试 | `/api/debug/fixture`（夹具 A/B/C） |

合计 31 条 API 路由（`Map*` 调用数，`/api/edits` 的 GET/POST 算两条）+ 最后一句 `/{**path}` 静态回落。
`/api/pack`、`/api/save-file` 不存在（前端从不调；别再按旧文档加回来）。`/api/raw` 等调试端点只在 `--headless` 存在，桌面模式打过去是 404/405。

`--headless` 只起服务不起窗口，`Thread.Sleep(Infinite)` 保活 —— 自动化验证用它。

**一次重载只有一个时序**：`LoadStarted`（数据即将失效，要落盘的在这里做，**不要**重置 UI）→ `StylesChanged`（数据管线内部：`StyleFeed` / `WorkspaceState` / `MeshLookup` / `AssetRegistry` 登记）→ `DataChanged`（定稿后的唯一界面入口：Ready 或 Failed，此刻 `Snapshot`、NPC 表与 Workspace 重载都已完成，每次载入只发一次）。`Styles` / `Snapshot` / `Meshes` 绑定成一个不可变 `StyleState` 一次性 Volatile 发布（setter 不发事件，中间的空快照不对外——订阅方不需要写「载入中」分支，读方也不会拿到半新半旧的组合）。`RebuildProbeData` 清数据也走同一条：`LoadStarted` → 清 → `StylesChanged(Failed)`，且只能由 `RebuildDatabaseAsync` 在 `_loadGate` 内（顺带自增代次让在途 `LoadGame` 作废）调用。

### 契约

- 不放业务规则；不改数据（要改就调 `WorkspaceState`）。
- 端口随机、单实例；桌面动作（资源管理器、剪贴板、对话框）都在这里落地。

### 坑

- 重复启动只打印 `Another instance is running, exiting`，先 `taskkill` 再起。
- exe 被占用 → publish 失败，先关进程。
- WebView2 的 CSS px = 物理 px ÷ 缩放比，版式基准 1600×900 实际达不到（别按它算）。
- **跨屏 DPI 变化（主副屏缩放不同）**：`MainWindow.OnDpiChanged` 先按旧 DPI 记下逻辑（DIP）尺寸 → `base` → 按新 DPI 还原物理 `ClientSize`（CSS 视口不变）+ 重算 `MinimumSize`。**WebView2 的自动跟随 DPI 在这个 WinForms 宿主里跨屏不触发**（症状：低→高界面不变、高→低界面超大，要手拖窗口边才切；试过把窗口缩 1px 再放回，无效），所以改由壳自己管：`ApplyRasterizationScale(dpi)` 反射拿 WinForms `WebView2._coreWebView2Controller` → `ShouldDetectMonitorScaleChanges=false` + `RasterizationScale=dpi/96`（初始化完成后、每次 `OnDpiChanged` 都调；文档给「宿主自己管」的口径）。日志指纹：`DpiChanged: old → new … client=… dip=…`、`dpi: RasterizationScale 1.5 → 2.5 (dpi 240)`、`dpi: page before/after {"dpr":…,"w":…,"h":…}`（验收看 dpr 是否跟着变）。窗口最大化时不改尺寸。

---

## 9. ⑦ 导出与发布（回游戏 / 发版）

### 职责

把 `ExportEntry[]` 序列化成 MeshModEnabler 认识的 mod 包，打成 FMM zip；以及源码 → 单文件 exe。

### 内部结构

| 类型 | 干什么 |
|---|---|
| `ExportEntry(Row, Diff)` | 一条待导出：哪行 + 差了什么 |
| `ExportGrouping.Build(entries)` | 把条目摆成导出弹窗的行：**每（样式, 性别）一行，男女分两条写、不合并**（用户口径：「男女分两条写 不要合并到一条 还是按照这个格式 只是后边性别那里 男是男 女是女」）。`ExportRow(Key, Number, Label, HasItem, Genders, Entries)`，`Key` = `样式|性别`、`Genders` 只有本行那一个性别；`Label` = 显示名（同 `StyleRow.DisplayName`：**有物品名显示物品名，没物品名退回样式名**；编号只在分类内唯一——`Tops_3060` / `Pants_3060` / `Mantle_3060` 同号，没物品名的行靠样式名分；无物品名的行 `HasItem=false` 走 `.ex-name.noitem`） |
| `ExportService` | `SerializeDiff`（唯一序列化口径）、`DefaultJsonName`、`JsonPathOf`、`FolderOf`、`ModInfo`、`BuildPackFiles`（每样式先 `modinfo.ini` 再 database JSON）、`PackFmm` |
| `Packer` | `Pack(modsDir, name, files)` → **先整批校验条目名（`IsSafeEntryName`，坏名字直接回 `bad_entry_name`、不建临时文件）** → 写同目录临时文件（`AtomicFile.TempPathOf`），整包成功后 `AtomicFile.Commit` 改名（失败 `Discard`），重名自动 `_2`；`FolderOf(cat,no,gender)` = `{cat}.{no:000}.{gender}`；`ModInfo(folder, style, gender, changed)`；`PackFile(folder, path, content)` |
| `FmmBundle` | 包形状：`Build(scripts, assets, modName)` → `PackBinFile[]`——`a0.Scripts/` + `a1.<条目>/`、`b0.Assets/` + `b1.<条目>/`；**没有根条目文件夹**（不要套 `DD2OE/` 这类根目录），全部平铺在 zip 根，每条 `modinfo.ini` 带 `NameAsBundle=<MOD名>`（FMM 按它归成一个 bundle）、不写 `AddonFor`；文件夹名 = `Name=`，顺序靠 `a0. < a1. < b0. < b1.` 前缀压；默认名 `FmmBundle.DefaultName`（`DD2OE`），zip 包名同 MOD 名；第四个可选参数 `npcTable` 给了就在最后加一条 `C0.NpcPresets`（顶层文件夹：`modinfo.ini` + `npcTable` 写到 `NpcTable.TablePath`）——全空才回空列表 |
| `NpcPresetPack` | NPC 预设导出项（`Core/Export/NpcPresetPack.cs`）：`Build(tableBytes, modName)` / `Pack(modsDir, tableBytes, modName)` → 委托 `FmmBundle.Build([], [], modName, tableBytes)`；包里顶层**只有一条** `C0.NpcPresets`（`modinfo.ini` + 写回后的整张 `EditDataTable_Npc.user.3`，路径复用 `NpcTable.TablePath`）——不管导出时选了几个 NPC 都只有这一条（NPC 是一张总表）。与样式行/资产同包（同一个 zip），由 `NewAssetState.Pack(dir, scripts, modName, npcTable)` 拼；`ActionBar.ExportPackAsync` 在后台线程里 `NpcPresetEdit.Apply(pak 原表, NpcPreset.EditsFor(选中的 NPC 叶子))` 打出这张表。断言 `npcPack.*`（C0 条目 / modinfo 全 ASCII / 字节一致 / 与样式行同包顺序 / 真打 zip 读回 / 目录不存在） |
| `LogExporter` | 导出日志打包（排障） |
| `IShellBuilder` / `RszShellBuilder` | 壳生成插座：`IsReady` + `Rebuild(template, payload)`；唯一实现 `RszShellBuilder` 转手 `PfbBuilder`（背面是 REE-Lib 类型库），`NewAssetService.Build` 是唯一调用方——不 ready 直接回 `pfb_library_missing`，**绝不出坏包**；换实现时调用方一行不用改，测试能注入假实现 |

### 入口：全局「导出」按钮 = 导出弹窗

左栏顶栏第三行 `LeftActionBar` 的**导出**按钮不再直接打包，先开 `ExportDialog`（`.ex-mask` 浮层，`z-index: 40`）：

| 部位 | 规格 |
|---|---|
| 卡片 | 宽 `--w-dlg` × 2 = 600（两列：左 = 装备列表、右 = NPC 列表，中间 1px 竖线 `.ex-col + .ex-col`），`--bg-raise` 底、`--r-3` 圆角；**整窗 1px `--line` 描边画在 `.ex-dlg::after` 覆盖层上**（以前用 inset box-shadow 会被 head/foot 的不透明底 `--bg-panel-head` 盖住，只剩中间透明的 list 那一段现出线 = 看着像「列表描边、弹窗没边」） |
| 标题行 | 高 `--h-dlg-head`(40)：左「导出」+「共 N 项」（= 装备行数 + NPC 组数）；**两列的列头各一套**（`.ex-colhead` 同 40 高：列名 + 「共 N 项」= 当前筛选后的条数 + 全选/全不选 + 全部/女/男 分段；装备列与 NPC 列各有自己的 `_selected`/`_npcSelected` 与筛选，口径一致） |
| 列表 | 两列各一份，**固定**高 `--h-dlg-list`(306)：不满 10 条也留空位，弹窗高度不随条目数变；超出滚动。左列行 = 每（样式, 性别）一条（男是男、女是女，不合并）；右列 = `NpcEditTree`（`NpcGroups` = `NpcPresetState.AppliedEditGroups()`，与修改管理 NPC 栏同一棵树：编号父行 + 只列有改动的叶子 `- 外观 · …` / `- 防具 · 套装 N`，行距父 0 子 0 组间 6、缩进 12、灰字、不带收藏星；空时 `.ex-npc-empty`「没有修改过的 NPC」）；弹窗也订 `L.Changed`（Dispose 退订），换语言时文案跟着刷新 |
| 行内容 | `[序号] 名称` + 右端性别（只读，不加复选框）；整行点击切换选中 |
| 底部选项 | 列表与按钮之间两行（`.ex-opts`，栅格 `max-content 1fr`、行盒间隔 12）：`边界\|18\|包名：\|6\|文本框\|12\|边界` 与 `边界\|18\|目录：\|6\|路径（灰字 `--fs-sm`、超长省略）\|12\|选择按钮\|12\|边界`。包名写 `Settings.ModName`（默认 `FmmBundle.DefaultName`）；**只许英文/数字/空格/`_ - .`，但绝不静默剔除**（用户口径：不许替用户改字）——`FmmBundle.IsValidName` 判，非法时输入框红框 + 框下一行红字 `export.badName`、两个导出键禁用（`data-tip` 同句），`NewAssetState.Pack` 再拦 `bad_mod_name`；`NormalizeName` 只 trim、空回落默认名；目录存 `Settings.ModsDir`，「选择」走 `__dd2Save.pickFolder`（宿主原生选文件夹）。没选目录时两个导出键禁用并给 `action.noExportDir` 提示 |
| 底部 | 上面两行选项 + 底行：左「已选 N 项」（= 装备选中 + NPC 选中叶子数，金字 `--warn`），右 `导出 N 项`（两列都空时禁用） / `全部导出`（= 全部样式条目 + 全部已修改 NPC 的全部叶子，不看筛选） / `取消` |

行盒左右恒 12（`.ex-row` margin 左右 12，行内 6）；浮层滚动条离容器右边界 6、宽 12（`ui/scrollbar.css` + `__dd2Scroll`），不占布局宽——有没有滚动条行宽不变。
**别用 `scrollbar-gutter: stable`**：它预留的宽度随引擎不同（实测 15），和浮层 thumb 分开算，多出一条隐形缝。

- **选中只高亮**：没有复选框，`_selected` 存 `ExportRow.Key` = `样式|性别`（永远分表）；NPC 列 `_npcSelected` 存叶子键 `NpcLeafKeys.Of`（`NpcEditTreeLogic` 管：父行 = 全选 / 全不选它叶子、子行 = 单叶、Shift+点 = 平铺行范围选；顶部「全选」按当前筛选可见组的全部叶子、全不选清全部）；`已选 N 项` = `_selected.Count + _npcSelected.Count`。
- **两个按钮的差别**：`导出 N 项` 只导选中的行对应的条目 + 选中的 NPC 叶子（`ExportRequest(entries, npcPicks, modName, dir)`，`npcPicks = NpcLeafRef[]`）；`全部导出` 不看选择与筛选，导全部改动。`LeftActionBar.ExportPackAsync` 调 `NpcPreset.EditsFor(npcPicks)`：按 NPC 分组，防具叶 = 该套槽位覆盖（每选中套一条 `NpcEdit`），外观叶 = 只带该外观的头发（`_hairApplied`）与体型 / 脸部（`_npcBodyApplied`）挂在第一条 `NpcEdit` 上，只选外观叶时兜底 `CostumeIndex = 1` + 空 `Styles`；一个叶子没选的 NPC 不进包。
- **产物不变**：仍是 FMM 直装 zip、内部按单件分开；合表只是列表的摆法，不影响包结构。

### 流程

```
WorkspaceState.ExportEntries()
        ▼
ExportGrouping.Build(entries)   ← 弹窗只负责挑，不负责算（每 样式|性别 一行；全选 = 当前筛选可见行）
        ▼
选中/全部的 ExportEntry[]
        ▼
ExportDialog（底部填 MOD 包名 / 选导出目录）→ ExportRequest(entries, npcPicks, modName, dir)
        ▼
LeftActionBar.ExportPackAsync → NewAssetState.Pack(dir, entries, modName)（薄壳 = PlanExport + ExecuteExport）
        ├─ PlanExport（只读）：Refresh 对账 → ExportPlanner.Build（纯校验：悬空引用检查；跨槽引用在保存时已转成目标槽资产）
        │      + SelectUsed / 替换件纳入 / 资产 fp 过期校验（asset_stale）——失败直接回错码、零写盘
        ├─ ExecuteExport（写盘）：只拼包写 zip（不生成任何资产）
        ├─ FmmBundle.Build(scripts, assets, modName) → a0.Scripts/ + a1.<条目>/ + b0.Assets/ + b1.<条目>/
        │      每条 modinfo.ini：Name / Version / Author / NameAsBundle=<MOD名> / Description（无 AddonFor）
        └─ Packer.PackBinary(dir, modName, files) → <dir>/<MOD名>.zip（同名加 _2；UTF8 / Optimal；IsSafeEntryName 白名单）
        ▼
返回 PackResult（C# 直调，不经 HTTP；没有 /api/pack）；settings.json 记下 ModsDir / ModName
```

### 契约

- **只写差异**：没动过的行不进包（`DiffOf` 为空就不导出）。
- **两库**：**导入库** `data/imports/`（只放手动导入的原件，导入后不改）＋ **导出库** `data/exports/`（所有派生件）。每件清单 `asset.json` 的 `Kind`：导入原件为空；导出库 `replace`（原版网格改组覆盖件）/ `edited`（导入件改组副本）/ `cross-slot`（跨槽生成件）；`From` = 源网格名（replace / edited = 源自己的名字，跨槽件 = 原网格名）。两库可同名同 id 并存，生效优先级 **导出库 > 导入库 > pak**（`AssetCatalog.ApplyToHost` 按 导入库 → 导出库 顺序挂 `GameFiles.SetImportRoots`，后挂的覆盖先挂的）。登记表 `data/imports/index.json` 两库共用，记的是「这个名字当前有效内容」的 fp。
- **派生件随包带**：`replace` 由 `ReferencedByExport` 补进 picked（原版改组时样式行的槽位值没变，差异里不点名它）；`edited` / `cross-slot` 走「有效件」表（同名时导出库盖过导入库）由 `SelectUsed` 选中。
- **网格修改页保存只写导出库**（`MeshWriteStore.WriteMesh`）：原版网格 → `exports/<名>/` `replace`（原名 + 原版条目路径的松散覆盖，只有 mesh 一个文件，不造壳 / 不写 prefab 登记）；导入库原件 → `exports/<名>/` `edited`（复制导入库那件全部文件、只换 mesh 字节，同名同 id 覆盖导入库原件）；导出库已有件（含跨槽件）→ 原地更新它的 mesh + `Gids`（`Files` 保留）。导入库原件永不被改 → 天然可还原：**还原 / 删除 = 删导出库那一件**（`MeshWriteStore.RevertReplace` / `AssetImportService.RemoveDerived`，原版回 pak、导入件回导入库原件，样式行 id 不动），`data/backups/mesh-group` 备份机制已废；还原成功经 `MeshReverted` 事件让 `FileEditState.InvalidateMesh` 清树 / 草稿 / 3D 几何缓存。有样式槽位引用一律拒（`asset_in_use`）。
- **导入原件也算派生件引用**：`NewAssetState.RefCount` = 样式槽位引用 + `AssetCatalog.DerivedChildrenOf(名字)`（由它派生的改组件 / 跨槽件）；有派生件时导入原件不可删（`RemoveImport` 拒 `asset_in_use`）。删派生件后同名导入原件还在的，登记行按导入原件恢复 fp。
- **截断清单修复**：旧版 `asset.json` 的 `Files` 被截成只有网格的，由 `HealTruncatedFiles`（`RegisterImported`）按磁盘补回，日志 `asset manifest files healed: <名> +N [...]`。
- 包结构固定（唯一实现 `FmmBundle`）：每样式 / 每资产一个**顶层**子目录（`modinfo.ini` + database JSON 或资产文件），
  **没有根条目文件夹**（不要套 `DD2OE/` 这类根目录）；每条 `modinfo.ini` 写 `NameAsBundle=<MOD名>`（FMM 据此把平铺的条目归成一个 bundle）、不写 `AddonFor`；zip 包名 = MOD 名（`Settings.ModName`，默认 `FmmBundle.DefaultName`）；**zip 根上不放 `modinfo.ini`，子项也不许塞进父目录**（FMM 只扫一层）；条目路径一律 `/`。
- **打包原子**：先写同目录临时文件（`AtomicFile.TempPathOf`）再改名，失败丢弃、不留半截 zip（FMM 会把半包当真包装）。
- **不写游戏目录、不替用户往 FMM 的 `Mods/` 里塞**：包名（`Settings.ModName`，默认 `DD2OE`）与输出目录都由用户在导出弹窗填 / 选；软件只往用户选的那个目录写 FMM 兼容 zip。
- 发布产物只允许：`DD2OutfitEditor.exe` + `DirectXTex.dll` + `Language/` + `res/` + `LICENSE` + `THIRD-PARTY-NOTICES.md`；禁止 `wwwroot/`、`.pdb`、`settings.json`、`logs/`、`data/`。
  `DirectXTex.dll` 是原生解码器（缝线覆盖层 `ToPng` 用），**必须跟 exe 同目录**：Hexa 的加载器不去找单文件里解出来的副本，
  csproj 里用 `ExcludeFromSingleFile="true"` 让它留在发布目录，`tools/release.sh` 会一起复制。
  `LICENSE` / `THIRD-PARTY-NOTICES.md` 的出处是仓库根 `LICENSE`（MIT，项目自身）与 `docs/THIRD-PARTY-NOTICES.md`（逐组件版本/许可/版权行 + 许可正文），
  由 csproj 带进输出目录、`tools/release.sh` 复制到发布目录；设置弹窗的「许可证 / 第三方致谢」读 `/api/appinfo` 的 `license` / `thirdParty`
  （判据 = `AppPaths.BaseDir` 里这两个文件在不在）——少拷任何一个，界面就显示「缺失」。

### 9.1 两库（导入库 / 导出库）与登记表（`data/imports/index.json`）

`AssetRegistry`（`Core/Export/AssetRegistry.cs`）只回答一件事：**这个 id 当初指向的是哪一份内容**。

id = `HashName(名字)`，而名字和编号都会被复用 —— 「注销 9004 再导入又拿到 9004」时两件东西的 id
一模一样。所以身份不能看 id，要看**内容特征**：

| 字段 | 含义 |
|---|---|
| `id` / `name` / `number` | 身份与编号（`HashName(名字)` 就是 id） |
| `fp` | **网格字节的 sha256**（`AssetRegistry.FingerprintOf`），边读边算不攒内存 |
| `material` / `source` | 当初的材质表名、原始网格名（恢复时用） |
| `kind` / `from` | 只写在导出库派生件的 `asset.json`（`NewAssetManifest`）：`Kind` = `replace` / `edited` / `cross-slot`；`From` = 源网格名（改组件是源自己的名字、跨槽件是原网格名）；导入库原件没有这两个字段 |

三条「不存」同样重要：

- **不存引用关系**：唯一真相是工作副本的槽位值。`WorkspaceState.Referrers(id)` 现算，
  只算**会进包**的（原值本来就是它的不算 —— 用户改回去了，删掉资产也不影响那一格）。
  另存一份引用表就是第二份会漂的数据，而且写者不止一个（`SetSlot` / `ApplyBatch` / 载入）。
- **不存 missing**：目录在不在是磁盘事实。`NewAssetState.Assets` 每次取列表按 `Directory.Exists` 纠正；
  `Refresh()` 在导入/打包前重建「候选 + 索引」，缺失的**不进** `ImportedMeshes`（否则下拉里能选到一个取不到网格的幽灵）。
- **不存退役行**：注销就是删行 —— 前提是引用已清零，所以复用安全。

配套的四条规则：

1. **编号占用 = 散文件索引 ∪ 登记表所有名字**（含缺失的）。`NewAssetService` 的撞名判据**两处都看**：
   只看索引的话，目录被外面一删，索引里查不到 → 同名文件直接复用那个号 → id 撞车。
2. **注销先算引用**：`NewAssetState.Remove` 有引用就回 `asset_in_use` + 数量，一个字节都不删。
   注销成功后要顺手把名字从 `WorkspaceState` 的名字↔哈希表摘掉（`UnregisterExtraName`；pak/散文件还能读到同名网格的不摘），
   否则 `IsKnownAssetValue` 仍把它当已知资产、出包悬空检查会漏；`PartFields` 的网格下拉订阅了 `NewAssetState.Changed`
   才会在删完立刻重绘（`Workspace.Changed` 只在导入时经 `RegisterExtraName` 发，不订阅的话下拉里会一直留着已删的名字）。
3. **恢复只校验特征**：用户自己选 `.mesh` → `fp` 对不上回 `restore_fp_mismatch`（不落盘）；对得上才走 `ImportCore`（带 `expectedMeshFp`），在**换入前**用临时目录里重算的 fp 再校验一次：不符就删临时目录、旧目录 / 登记行一个字节不动（旧资产原样还在）；相符才换入、登记。
   **导入是事务（`ImportCore`）**：`NewAssetService.Build` 抛异常也收成 `build_failed`（不穿到 UI / 导出）；先写 `data/imports/.tmp-<名>-<guid>/`（文件齐了最后写 `asset.json`，临时目录没有清单不会被当成资产）→ 旧目录挪 `.bak-<guid>` → 临时目录换入正式名 → 删 `.bak` → 才 `Assets.Upsert`；任何一步抛异常就删临时、把 `.bak` 挪回原处、回 `io_error`，不留半截目录也不改登记行。`FixLegacyShellsCore` 逐件独立 `try/catch`，一件坏不打断后面。
   **登记表自身也防覆盖**：`data/imports/index.json` 的 `version` 高于本程序 → 原样备份 `index.json.v<n>-backup-<时间>.json`、本次只读（`AssetRegistry.IsReadOnly`，`Upsert`/`Remove` 都不写回）；JSON 损坏 → 先备份 `index.json.corrupt-backup-<时间>.json` 再按空表处理。
4. **出包前两道闸**（`Pack`，都不产包）：差异里 `*MeshID` 的值 `IsKnownAssetValue` 为 false → `asset_missing`；资产磁盘 `fp` 与登记行不一致 → `asset_stale`。`Refresh()` 在这之前先按磁盘对一次账。跨槽要转的资产转不出来（源网格缺失 / 取不到目标名 / 写入失败）→ `asset_retarget_failed`，直接阻断打包（不带着还指向错槽位的差异出包）。
5. **网格分组（gid）可改，但改完要同步三处**：gid = `.mesh` 里 `MeshGroup.groupId`（byte，0–63，就是掩码位号）；
   REE-Lib 0.8.2 的 `MeshFile.SaveAs` 是**重序列化**（实测），能增删 `MeshGroup` → 拆组/合并组都可做；
   数据事实、两次实拆读数（`pants_9000_wl_f` 3→5 组、`tops_9004_wb_f` G0 拆上衣/下衣）与已实现的功能（`MeshGroupSurgery` + `MeshGroupDraft` + `FileEditPanel`）
   见 `docs/mesh-gid-split.md`（手册）。**手术实现已落地**在 `src/DD2OutfitEditor/Core/Editing/MeshGroupSurgery.cs`：
   读树（LOD0 组 → submesh → 连通块）+ 计划校验 + 整段缓冲重排（多 LOD 同规则；LODk 的 submesh 先按组 + 几何配到 LOD0、
   再按质心最近三角形投票把连通块映射回 LOD0 连通块；写完读回验三角形位置签名）。外部改了 `.mesh` 必须同步 `asset.json` 的 `Gids` 与 `index.json`
   的 `fp`（否则打包回 `asset_stale`），并重启编辑器才看到新 gid。
6. **跨槽网格引用在保存时就转成目标槽资产**（原版网格与导入库资产同一逻辑；导出只导出、不生成任何东西）：
   差异里某个 `*MeshID` 槽位的值指向**不是这个槽位**的网格（例：`pants_018_wl_f` 写进 `Tops_2109` 的 `_Wb*`，或导入的
   `tops_9000_wb_f` 写进 `Pants_003` 的 `_Wl*`）——游戏每个槽位各有一套零件目录（`_TopsWbMeshCatalog` / `_PantsWlMeshCatalog`…，
   prefab json 落在 `prefabs/<CatalogKey>/` 才进那一套），按登记位置查不到这个 id → **整个部位不渲染**（「进游戏
   不显示」的根因；3D 预览按名字取材质表，看不出来）。
   处理：**保存前一步**（`WorkspaceState.SaveNow`）把已落盘行里的跨槽引用转成目标槽资产并原地改写槽位值
   （主件 / 子件网格槽与对应 Skin 槽写资产 id、UseChain/SubUseChain 与 UseGpuCloth/SubUseGpuCloth 关掉 = `CrossSlotRefs.RewriteSlots`，
   与导出 `AlignSkinIds` 同一口径；主件槽 0 / 子件槽 2）。**手选材质跟着资产走**：改写前先经 `CrossSlotRefs.MaterialNameOf`
   读该网格槽的材质槽（网格槽 + 1，空 / `0` / `U` = 无），作为 `materialName` 传给 `CrossSlotResolver`（`CrossSlotService.Resolve`），
   新资产打包的 mdf2 副本用这份材质（`NewAssetInput.MaterialName` → `NewAssetService.Build`，优先于导入 mdf 文件与网格反查；
   读不到就退回原逻辑）、清单 `Material` 记它 —— **Skin 槽改写后是资产 id，手选材质只活在这份副本里**（游戏按皮肤壳里的路径读副本）。
   两种源一个入口：
   - 导入库资产 → 复制它的文件（mesh / mdf2 / chain / clsp）；
   - 原版网格（pak 里有）→ 从 pak 取网格字节，按手动导入同一条路（材质按上面那条规则定：行里手选 > 网格反查原版 mdf2、借用原网格自己的 clsp / chain、造壳、prefab 登记）；
     临时网格文件名带原文件的版本后缀（`CrossSlotRefs.MeshVersionSuffix(原路径)`，取不到回 `.260421070`；`VersionOf` 同样把空/非数字后缀回落默认）——
     `GameFiles.NameOfPath` 只认 `名.mesh.数字`，写出无后缀的 `x.mesh` 扫不进导入索引 → `/api/mesh` 取不到 → 3D `missing 1 mesh`、那件不显示。
   都走 `AssetImportService.ImportCore(…, kind: cross-slot)`：写**导出库** `data/exports/`；名字只换分类 + 部位段、编号从 9000 起挑空号，壳与 prefab 登记落目标槽位，
   `asset.json` 记 `Kind: cross-slot` + `From: <源网格名>`。同一（源 → 目标槽 + 材质）只有一份：按 `From + 分类 + 部位 + Material` 找到已有跨槽件直接复用
   （行里没选材质时 `Material` 不参与匹配；手选材质不同的不复用，另建一件，不一路 9001 / 9002…）。
   分工：Core 扫 / 改写（`WorkspaceState.CrossSlot.cs`，目标槽判定是 `CrossSlotRefs.TargetSlot`、材质名取值是 `CrossSlotRefs.MaterialNameOf`，建资产经注入的 `CrossSlotResolver`），
   Web 建 / 复用 / 回滚（`Web/State/CrossSlotService.cs`，`NewAssetState` 构造时挂到 `WorkspaceState.CrossSlotResolver` / `CrossSlotRollback`）。
   日志指纹：`cross-slot asset: <新名> (id <id>) from <源名> for slot <分类>|<部位> material <材质名>`。
   **资产行上再换材质 = 换资产自带的副本**：装备修改页材质下拉在网格是资产（导入 / edited / cross-slot，`replace` 不算）的行上选中别的 mdf2 时，
   走 `NewAssetState.SetAssetMaterial(name, mdf)`（`AssetImportService.SetAssetMaterial`）：把选中 mdf2 的字节写到资产那份副本、清单 `Material` 与登记行 `Material` 改成它
   （壳里的路径不变，所以只换字节不重做壳）；槽位照编辑器惯例写选中 mdf 的 id（3D 用它），导出 `AlignSkinIds` 仍把 SkinID 对齐成资产 id。
   同一行选资产网格时默认材质取清单的 `Material`（它的副本内容），不是候选第一条。
   材质下拉对资产行：候选按源网格（`From` / `Source`）算（配对次数 / 顺序与保存前一致），当前值槽里是资产 id 时显示清单的 `Material`
   （不显示资产名，也不因为网格改名而换一张候选表）。读数/断言：`crossSlot.material.*`、`crossSlot.reuse.material.name`、`crossSlot.materialMismatch.notReused`。
   **失败即阻断保存**：任一处转不出来（源网格读不到 / 目标槽不认识 / 建资产失败）→ 本次已建的 auto 资产回滚
   （`CrossSlotService.Rollback`：删导出库那件 + 撤登记行 + 撤名字登记 + 刷索引），`edits.json` 不写，`SaveError = asset_retarget_failed`
   （顶栏提示 + 重试）；edits.json 写盘失败同样回滚本次新建的（`WorkspaceState.RollbackCreated`）。
   **导出不再生成任何资产**：`ExportPlanner.Build(entries, isKnownAssetValue)` 只剩悬空引用检查（`asset_missing`），
   `ExportExecutor.PlanExport / ExecuteExport` 只选入包资产 + 拼包（`ExportPlan` 没有转槽计划了）。
   NPC 编辑里改装备槽位走的是样式编辑（`CommitDraft` → 同一条保存路径）；NPC 服装槽存的是样式名（`_TopsStyle` 等），不涉及网格引用。
   旧版本保存的跨槽原值不追溯转换（不兼容旧数据）。旧数据（2.0.0 单库：派生件也在 `data/imports/`，清单用 `Origin: "auto"` / `Replace: true`）
   用仓库根的独立脚本转换：`migrate-old-data.ps1` + `migrate-old-data.cmd`（不随包、不进构建）：按 `Origin == auto` → `Kind: cross-slot`、`Replace == true` → `Kind: replace`、
   补 `From`、删旧字段、按磁盘补齐被截断的 `Files`、把派生件目录从 `data/imports/` 移到 `data/exports/`（同名冲突保留 exports、旧的移到 `data/backups/migrate-conflicts-*`），
   改前把 `imports` + `exports` 压缩备份成 `data-backup-<时间>.zip`，幂等；`edits.json` 里的旧跨槽原值不离线转换（打开 2.0.1 对相关样式点一次保存即由保存期转换）。
   断言 `crossSlot.*`（目标槽解析 / 槽位改写口径 / 复用 / 同槽不转 / 不支持的槽拒绝）、`exportPlan.*`（悬空）。

清单界面（`NewAssetDialog` 的已添加列表）**分三段、顺序固定**：导入网格列表（N）→ 改组网格列表（N）→ 跨槽网格列表（N）
（语言键 `newAsset.secImportList` / `secRegroupList` / `secCrossSlotList`；按 `IsImport` / `IsReplace || IsEdited` / `IsCrossSlot` 分；哪段为空就不显示哪段；
跨槽那段 `来自 <from>` 并入第二行）。
三个列表**同一套行、每项固定三行**：① `网格名 · N 处引用`（`Referrers` 现算：当前已落盘改动里指向它的槽位，改回原值的不算；缺失时后跟 `· 缺失`）
② `来自 xxx · 编号 · N 个文件 · 材质`（`来自 xxx` 只有跨槽段有；长文本省略 + 气泡全文）③ 两颗按钮「查看」「删除」（缺失行多一颗「恢复」，平时不出现）。
`N > 0` 时「删除」禁用（`asset_in_use` 的前置提醒）；`N = 0` 时「查看」禁用。
「删除」按列表分派：导入网格列表 = 删导入库原件（`RemoveImport`，引用含派生件）；改组网格列表 = 删导出库那件、源重新生效（`RevertReplace` → `MeshReverted` → `FileEditState.InvalidateMesh`）；
跨槽网格列表 = 删导出库那件跨槽件（`RemoveDerived`）。导入原件的引用明细里，派生件以 `→ <派生件名>` 补在样式引用后面。引用数是算出来的，不是存的。

### 发布命令（四参数）

```bash
dotnet publish src/DD2OutfitEditor/DD2OutfitEditor.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

体积参考：**64.5 MB**（只写前两个参数会变 1.41 亿字节且散装 dll）。

日常发布用 `tools/release.sh`（上面的四参数 + 同步到目标目录）：

```bash
bash tools/release.sh                 # → ~/Desktop/DD2OutfitEditor
bash tools/release.sh "D:/some/dir"   # → 指定目录
```

它只替换 `exe + DirectXTex.dll + Language/ + res/`（外加 `LICENSE`、`THIRD-PARTY-NOTICES.md`）；目标目录里已有的 `data/`、`logs/`、`settings.json` **原地保留**
（那是用户的游戏目录、偏好和改动）。**目标目录会校验**：解析成绝对路径后如果等于仓库根、在仓库内、或是仓库的上级（含 `/`），直接 `FAIL` 退出——下面 `rm -rf "$DEST/Language" "$DEST/res"` 不能瞄准仓库自己（`bash tools/release.sh .` 会删掉仓库的 `Language/`、`res/`）。发布前会先 `Stop-Process` 一次，避免 exe 被占用导致 MSB3021。

**对外发版用 `tools/package.sh`（不杀进程、不碰桌面）**：与 `release.sh` 共用构建步骤 `tools/_publish.sh`（dotnet 检查 + 四参数 publish + 产物校验，只有这一份），
组装 `dist/` 下一份干净目录并压 zip（顶层只允许 `DD2OutfitEditor.exe` + `DirectXTex.dll` + `Language/` + `res/` + `LICENSE` + `THIRD-PARTY-NOTICES.md`，禁止 data/logs/settings.json/prefs.json/wwwroot/pdb），
然后解压到临时空目录起 `--headless` 冒烟：`/api/appinfo` 的 `version` 等于 csproj `<Version>`、`license`/`thirdParty` 为 true、Release exe 里 `--web-from-disk` 命中 0。文件名带版本号（`dist/` 已入 .gitignore）。

### 坑

- 输出是 **zip 不是 pak**；`modsDir` 不存在时返回 `mods_dir_not_found`。
- 文件名非法字符替换成 `_`；同名不覆盖而是加 `_2`。
- 发布少写后两个参数 → 1.41 亿字节且散装 dll；四参数齐全才 64.5 MB。

---

## 10. 进程结构

```
DD2OutfitEditor.exe
├─ Program.Main
│   ├─ 工具分支：--dump-paths / --ui-lint / --ui-audit（处理完即 return）
│   ├─ SingleInstance.TryAcquire           ← 单实例
│   ├─ AppHost                              ← 领域根
│   ├─ ApiServer.StartAsync() → URL         ← Kestrel + Blazor + /api/*
│   ├─ host.Startup.Start(host)             ← PathList → Data → Compat → Ready
│   └─ MainWindow(WebView2) ── HTTP ──▶ 同进程 Kestrel
└─ 3D 岛在 WebView2 里跑 WebGL；数据经 /api/* 取，状态由 Blazor 推
```

没有第二个进程、没有外部服务；窗口只是 Kestrel 的容器，端口随机。

---

## 11. 目录与分层

```
src/DD2OutfitEditor/
├─ Program.cs                 组合根（工具分支 → 单实例 → AppHost → ApiServer → Startup → MainWindow）
├─ Shell/                     ⑥ 外壳：MainWindow（WinForms + WebView2）· SingleInstance · WebViewCache
├─ Web/                       ⑤ 呈现与 API
│  ├─ ApiServer.cs            DI 注册 + 全部 /api/*（核心；四个域各自一个 partial 文件：Status / Game / Assets / Debug）
│  ├─ MannequinState.cs       UI 会话态（假人体型/性别）
│  ├─ BatchSession.cs / EditorContext.cs / DialogFeedback.cs / PreviewSceneBuilder.cs / State/AppState.cs（核心快照/提交）+ State/AppState.{Nav,Man,StyleDoc,Batch,Batch.Interaction,Batch.Preview,NpcDoc,NpcDoc.Internal,NpcDocManage,MeshDoc,MeshDocManage,Body}.cs 切片 · State/AssetCatalog.cs · State/AssetImportService.cs · State/ExportExecutor.cs · State/CrossSlotService.cs · State/MeshWriteStore.cs · State/DraftSources.cs（IDraftSource 三份适配器）
│  └─ Components/             App.razor（<html> 骨架）· Routes · Layout · Pages/Home · 各面板 · Ui/
├─ Core/                      领域（子目录只是分组，命名空间都是 DD2OutfitEditor.Core）
│  ├─ Data/         GameFiles · SteamLocator · 五个 Reader
│  │                MeshCatalog · MeshLookup · MaterialIndex · MeshMaterials · MmeDb · ModIndex · MotlistCompat
│  │                NpcTable · CompanionReader · StylesBuilder · PartShells
│  │                IPakArchive / RslibPakArchive（pak 读取插座，REE-Lib 只在这一个文件里）
│  ├─ Model/        StyleRow/PartSlots · StyleFeed(StyleSnapshot) · MaskView · NameTable
│  ├─ Editing/      WorkspaceState（12 个 partial：核心 / Draft / DraftManage / Lookup / Editing / Mask / Extra / Locks / Persistence / Export / Manage / CrossSlot）· CrossSlotRefs（跨槽槽位判定 + 改写口径）· EditStore · NpcEditStore · StyleDiff · ExtraFields · StyleFilter · FilterScope · BatchReplace · ListNav · SelectNav · NpcPresetEdit · DraftSource（IDraftSource：草稿的列出 / 保存 / 丢弃唯一入口）
│  ├─ Preview/      PreviewSpec（一份数据：网格 + 每件掩码 + 焦点 + Style；`PreviewPair.Sub` = 子件与主件同名不叠，三页共用）· EditorPreview（样式编辑策略）· FileEditPreview（网格编辑策略）· BatchPreview（批量页策略）
│  │                OverrideKeys（覆盖键 `分类|部位`，SceneAssembler 与 PartTable 共用这一份）
│  ├─ Scene/        SceneAssembler · ScenePayload · UnderwearRule · Fixtures · Body/Mot 目录 · RestPose
│  ├─ Export/       ExportService · Packer · LogExporter
│  │                PfbBuilder（零件壳）· IShellBuilder / RszShellBuilder（壳生成插座）· NewAssetService（网格管理四件套）· FmmBundle（FMM 包形状：条目全部平铺在 zip 根，分组靠 `NameAsBundle=<MOD名>`，无根条目）· NpcPresetPack（NPC 预设包：b1.NpcPresets 整表覆盖）
│  │                AssetRegistry（导入资产登记表：id ↔ 内容特征 sha256，见 §9.1）
│  ├─ Import/       ModPackageReader（读 MOD 包 → 分类/部位/原项目树（树上的分类/部位按 `StyleTerms` 硬编码原值显示：`Tops`/`Pants`…、`BD`/`AM`…，不翻译）；解压有上限 `ModPackageLimits`：条目数 / 单条目 / 总大小 / modinfo 读取量，超限回 package_too_large，Extract 回 null 不留半截文件）
│  ├─ Favorites/    FavoritesStore（装备 / NPC / 网格 / 动作收藏：favorites.json，键 `样式|性别` / `npc:<id>#p{N}` / `mesh:<网格名>` / `anim:<动作集>#<motion名>`；置顶排序唯一规则）
│  ├─ Presets/      BodyPresetStore（体型预设：body-presets.json，名字 → 性别 / 模式 / 全量滑块 UI 值；名字唯一、立即原子落盘、高版本只读）
│  ├─ Localization/ Localizer · LanguageDetect
│  ├─ Update/       ReleaseChecker（云端版本：GET GitHub Releases latest 的 tag_name，单次 10s 超时、最多 5 次请求；进程内缓存成功结果，失败不缓存；由 `Web/UpdateState` 在服务端调，不走 HTTP 端点）
│  └─ 根：AppHost · AppPaths · AtomicFile（安全写文件 + JSON 三档格式）· BundledGz（随包 .gz 唯一读法）· InstallCheck（软件完整性）· Settings · StartupPipeline · ViewerPrefs · UiLint · ArchLint · WebAssets · UserError（Core 面向用户的失败：错误码 → 语言包 err.<code>）
├─ wwwroot/                    编译期嵌进 exe（改它必须 rebuild；开发期可用 --web-from-disk 从磁盘读，仅 Debug）
│  ├─ js/core/     api.js cache.js hooks.js state.js util.js     （不 import three/scene）
│  ├─ js/viewer/   scene.js mesh.js body-eval.js body.js
│  │               animation.js chain.js preview.js character.js highlight.js
│  ├─ js/island/   preview-island.js                              （C# ↔ 3D 唯一桥）
│  ├─ ui/          tokens.css controls.css lists.css parts.css batch.css new-asset.css file-edit.css npc-preset.css
│  │               new-asset.css file-edit.css chevron-down.svg
│  ├─ fonts/                      SarasaMonoSC-Regular.woff2 · SarasaMonoSC-Bold.woff2（全局等宽，400/700）
│  ├─ three.min.js                （r160 本地，不走 CDN）
│  └─ data/        body-sliders.json

src/DD2OutfitEditor.Tests/     console 断言工程（Check/Eq/Skip，不打包；约 1180 条断言：Program.cs 核心 + 20 个领域 partial — Assets/BodyShape/BodySliders/Context/Editing/Export/ExportPlan/CrossSlot/Favorites/Masks/MeshGroups/MeshTx/NpcDraftHistory/NpcPresets/Preview/PreviewGateway/PreviewScene/Replace/Runtime/Storage/VirtualList；`Main` 把 `AppPaths.DataDir` 指到临时目录（`UseDataDir`）整轮结束删掉，测试不共享落盘状态；依赖本机游戏的断言（`pfb.rsz.rebuild`）缺失时打 `SKIP <名> — <原因>` 并计入末尾 `skipped`，不许静默变绿）
tools/check.sh                 build + tests + js-syntax + ui-lint + arch-lint + ui-clean + doc-lint + registry-verify + lang-check + lang-audit + ui-audit（可选）一条命令
tools/js-imports.mjs           前端模块图检查：import 路径必须存在、具名导入必须在目标里真有导出（零依赖）
scripts/check-cycles.mjs       wwwroot/js 循环依赖检查（Tarjan SCC；check.sh 第 3 步里跑；旧的 scripts/check-modules.mjs 与 js-imports 重复已删）
tools/body-eval-selftest.mjs   体型求值器自检（node 零依赖：默认=rest / 身高 215 / 腰高 ±100 / gain·range 换算 / 步长 / 旋转；check.sh 第 3 步里跑）
tools/ui-clean.mjs / tools/ui-clean.baseline  UI 清理检查（node 零依赖：wwwroot/ui/*.css 死样式 / 孤儿 .razor / 未用 JS 导出；基线只减不增；check.sh 第 6 步）
tools/lang-check.py            语言包检查（自动扫 `Language/*.json`，en 为基准：缺键、多键、空键名、空值、占位符与 en 不一致一票否决；check.sh 第 9 步）
tools/lang-audit.py            硬编码文案检查（Razor 标记正文 / 可见属性字面量、wwwroot/js 字符串字面量里的中文、wwwroot/data/*.json 的 label/title/desc 等字段含中文、体型滑块每个可见 key 在 en/zh-CN 的 mq.slider 里必须有条目；白名单只有 MOD / NPC / GitHub / 产品名；check.sh 第 9 步）
tools/build-body-sliders-from-edittable.py   pak EditTable 源表 → wwwroot/data/body-sliders.json（v2）；--check 验一致
```

`res/` 与 `src/` **同级**（仓库根），发布时整目录拷到 exe 旁边；它**不在** `wwwroot/` 下、也不嵌进 exe——
所以壳模板和类型库可以只换文件不改程序。路径只经 `AppPaths` 的五个属性算
（`ResDir` / `PathListDir` / `RszDir` / `PfbTemplateDir` / `ProbeDir`），别处手拼被 `A15-asset-roots` 挡住；
目录里只放这四类；不要在 `res/*.json` 放滑块副本（`StylesBuilder.PartFlagFiles()` 的兜底扫描会被它们污染）：

```text
res/
├─ paths/                  dd2.list.gz（路径清单）
├─ pfb-templates/          mesh.pfb skin.pfb chain.pfb clsp.pfb（壳模板，从官方示例 mod 取）
├─ rsz/                    rsz_template.json.gz（REE-Lib 类型库，5.8 MB；PfbBuilder 重打壳用）
└─ probe/                  游戏内 REF 探针 + 工具输入（四个子目录，手册见 docs/probe-manual.md）
   ├─ autorun/             现役、自动加载：dd2_probe.lua（捏人侧全量抓取，F7~F12）
   │                       + dd2_outfit_probe.lua（装备样式表，编辑器唯一数据源）
   ├─ manual/              交互式实测（会改内存、要跑才单独装进 autorun）
   ├─ archive/             历史探针（已被 dd2_probe.lua 取代，只作追根溯源）
   └─ data/                工具输入：body-edittable/（pak EditTable 源表导出，body-sliders.json 的输入）+ body-sliders.json（manual 探针的关节名清单）
```

依赖方向（硬规则）：

```
Program ──▶ Shell ──▶ Core
   │          │
   └────────▶ Web ──▶ Core
```

- **Core 不认识 Web / Shell**（已验证：`grep -r "using DD2OutfitEditor.Web" Core/`、`...Shell` 都为空）。
- **目录只是分组**：`Core/Data`、`Core/Editing` 等没有独立命名空间，`using DD2OutfitEditor.Core` 一行够用；边界靠「Data 只读、Editing 可写」这条约定 + 本文件。
- **Web 不认识 WinForms**：桌面动作走 `/api/open` 之类。
  打开外部网页（设置弹窗「关于 → 项目地址 → 打开」、闸门「缺 REFramework」的 GitHub 按钮）走 `__dd2Post({ type: "open-url", url })` → `MainWindow` 的 `WebMessageReceived` → `OpenExternalUrl`：
  只放行 `MainWindow.AllowedExternalUrls` 白名单里的 URL（精确匹配），其余记 `External url blocked` 直接丢；WebView 自己的外链导航仍被 `NavigationStarting` 拦着（`target="_blank"` 被 `NewWindowRequested` 吞掉，点了没反应——要用浏览器开链接就走这条桥）。
- **JS 不认识 C#**：只经 `/api/*` 与 `window.__dd2Island.*`。

---

## 12. 组合根与依赖注入

`Web/ApiServer.cs` 是唯一注册处，全部 **Singleton**：

| 注册 | 职责 |
|---|---|
| `AppHost`（外部建好传入） | 领域根 |
| `Localizer` | 文案 |
| `StyleFeed` | 列表数据源（快照，只读） |
| `StyleTerms`（`Core/Model/`） | 界面分类 / 部位文案的唯一来源：硬编码原值（`Tops`/`Pants`…、`AM`/`BD`…）不翻译、不加注释（导入包树也用它：`Tops · BD`；语言包里只有 `cat.all`，`part.*` 与 `cat.Tops…` 已删）；`CategoryOrder` = 固定顺序 Tops Pants Helm Facewear Mantle Underwear（其余如 Backpack 补后），`SortCategories` 给所有分类候选框（左栏筛选 / 编辑页字段筛选 / 批量两栏）同一套排序 |
| `ListState` | 列表的筛选/搜索/状态（`EditFilter`）/滚动位置（跨组件重建存活） |
| `BodyPresetStore` | 体型预设（`body-presets.json`）：`BodyPreset` = `Name` / `Gender`（`M` / `F`）/ `Mode`（`sim` / `npc`）/ `Values`（滑块 key → UI 值，只存保存当时的性别 / 模式那一份）；`Presets` / `Find` / `Exists` / `Add`（名字去空白、不分大小写唯一；非有限数值丢弃；立即 `AtomicFile` 落盘）/ `Delete`（同样立即落盘）/ `IsReadOnly` / `Changed`；高版本只读不写（备份 + 拒绝 Add / Delete），坏文件当空表 |
| `FavoritesStore` | 装备 / NPC / 网格 / 动作收藏（`favorites.json`）：装备键 `样式\|性别`、NPC 外观条目键 `npc:<id>#p{N}`（P1/P2 各收各的；旧 `npc:<id>` 整只键载入时丢弃）、组件（网格）键 `mesh:<网格名>`、动作键 `anim:<动作集>#<motion名>`；`IsFavorite` / `IsFavoriteNpcAppearance` / `IsFavoriteAnyAppearance` / `IsFavoriteMesh` / `IsFavoriteAnim` / `Toggle` / `ToggleNpcAppearance` / `ToggleMesh` / `ToggleAnim`（立即原子落盘；**高版本只读时直接拒绝：不改内存、不发 `Changed`**，`IsReadOnly` 可查）/ `Pin` / `PinRows`（按外观条目）/ `PinNpcs`（任一外观已收藏即置顶，给无外观维度的入口）/ `PinMeshes`（收藏置顶，稳定排序；动作列表用通用 `Pin(items, keyOf)`）；`Changed` 驱动左栏重排 + 收藏星/名称刷新、下拉候选重算、动作列表置顶重排 |
| `EditStore` | 落盘 |
| `WorkspaceState` | 编辑态 |
| `MeshLookup` | 网格名 → gid / 分组条数 / 依赖 / 材质候选 / 打开 MME 目录（直连 Core；浏览器仍走 `/api/*`） |
| `MotCatalog` | 动作目录：`Load` / `Amps` / `Compat` 三张缓存键带 `LoadGeneration`，代次变了在 `PruneIfStale` 里一起清（`Clear` 清三张）；读不到字节 / 解析失败不落缓存。`RestPose.Quats` 的缓存同样带代次（换代重读）、不缓存空表 |
| `SceneAssembler` | 场景装配 |
| `MannequinState`（`Web/`） | 假人切片的**薄视图**（Phase 2A）：显隐 / 性别 / 七槽 / 发型 / 两套记录（`_sim` / `_npcPreview`，`AppState` 假人切片持有）全部读 `AppState.Mannequin`；`SetVisible` / `ToggleVisible` / `SetGender` / `Wear` / `SetSlot` / `SetHair` / `ResetSlots` / `ApplyCostume` / `ApplyNpcPreset` / `ClearNpcPreview` 转发 `AppState` 命令（各自一次提交）；`Changed` 由 AppState 提交统一通知（面板模式切到 NPC编辑 时激活记录变化也会通知）。`SetPreviewParts` / `BuildPayload` / `HairOptions` / `SlotStyles` 仍在视图（预览覆盖不进状态机、不发 Changed；装配走 `SceneAssembler`）；静态 `Categories` / `NpcPresetCategories` / `GenderCode` / `SameGender` 留在本类。`MannequinState.Changed` 仍驱动 `MannequinPanel` / `BatchPanel` / `ListPanel`，`ViewerPanel` 已改只订 `Context.Changed`（一次 AppState 提交只推一轮网关）。**旧语义**：男女两套互不共用（切性别换整套）；某性别第一次切过去 = 空槽 + 无发型；`Wear` 先切到该行性别再落槽（隐藏时不自动显示）；模拟不记步；`ApplyNpcPreset` 写 NPC 预览那份、性别未知 null 时两套槽 + 发型清空且不沿用旧性别模型；`ClearNpcPreview` 清两性别槽 + 发型、保留性别；`SetSlot` 认 `Categories` 而不是 `PartsByCategory`（背包能选能存，3D 不画）；**旧接口残留说明见历史**——不再持有任何穿戴 / 显隐字段 |
| `BodyShapeState`（`Web/`） | 体型切片的**薄视图**（Phase 3C）：真值归 `AppState` Body 切片（`AppState.Body.cs`），本类构造只收 `AppState`，`Get/Set/Snapshot/Copy/Reset/SyncNpcSelection/ClearNpcTracking/ApplyNpcBodyDraft/ClearNpc/RequestPreviewRefresh` 全部转发；拖动 `Set` 只改值 + Revision、不提交 / 不发 Changed；切换型改动由 AppState 一次提交 `AppChange.Body` 统一通知 `Changed`。 |
| `CharacterPanelModeState`（`Web/`） | 角色面板模式三态的**薄视图**（值归 `AppState.PanelMode`；`SetSimulate` / `SetNpcEdit` / `SetAction` 委托 `AppState.SetPanelMode`，`Changed` 只在模式真变时由 AppState 提交统一通知）：`Simulate` 默认 / `NpcEdit` / `Action`；`Simulate` / `NpcEdit` 由 `EditorContext.SwitchLeftList`（`AppState` 一次提交）切，`Action` 由角色面板「动作」按钮切（`ToggleActionPanel` 开关：再点一次退出回进动作页之前的模式）；角色面板第一行右侧的 `NPC` 标只是状态显示（亮 = `IsNpcEdit` 时显示，金框金底金字，不可点）；第 3 行四按钮的可用性看 `IsNpcEdit`；`IsAction` 时正文换动作页、底栏显示时间 |
| `AppState`（`Web/State/`） | **界面状态机（Phase 1+2A+2B+3A+3B+3C+批量切片+Ui 切片）**：统一持有 Nav（左栏列表 / 中栏页 / 批量）+ Focus（`MeshTarget` / `NpcEquipTarget`）+ Panel（`PanelMode`）+ **Ui 切片**（`AppState.Ui.cs`：三张列表查询 `StyleListQuery` / `MeshListQuery` / `NpcListQuery`、角色面板页签 `MannequinTab` / `MannequinBodyTab` / `MannequinBodyPreset`（Commit 里规范化：离开 NPC编辑 时 clone 落回 gear）、字段面板筛选 `FieldFilter` / `SubFieldFilter`、动作播放态 `AnimSet` / `AnimMotion` / `AnimRunning` / `AnimLoading`（动作集首次默认取 prefs `AnimName`，mixer 仍跑在 JS）、模态弹窗 `DialogKind`（`OpenDialog` / `CloseDialog`，弹窗内部选区 / 搜索 / 页签留组件本地）） + Man 假人切片（Phase 2A） + StyleDoc 样式会话切片（Phase 2B，值仍归 `WorkspaceState`，经 `Silence` 静默 + 命令提交） + **NpcDoc NPC 会话切片**（Phase 3A，见 `Web/State/AppState.NpcDoc.cs`：源码原 `NpcPresetState` 的选中 NPC/外观/套、按 (NPC,套) 草稿、已应用改动、头发/体型脸部草稿与已应用、步历史、克隆来源、对照、`NpcEditStore` 落盘与 `SaveError` 全部归 AppState；每次写操作走 `PublishNpc()` 一次提交 `AppChange.NpcDoc`，`SyncMannequin` 同步假人时同一次提交带 `Man`） + **MeshDoc 网格会话切片**（Phase 3B，见 `Web/State/AppState.MeshDoc.cs`：原 `FileEditState` 的分组草稿 / 树缓存 / 眼睛 / 步历史 / 几何版本全部归 AppState，落盘事务 `MeshSurgeryTx` 仍是 effects；每次改动 `PublishMesh()` 一次提交 `AppChange.MeshDoc`） + **Batch 批量切片**（第2批，见 `Web/State/AppState.Batch.cs`：原 `BatchSession` 状态 / 扫描 / Apply 全归 AppState；Enter/Exit 提交 `Nav|Batch`，高亮提交 `Batch|Man|StyleDoc`，提交 `Batch` 版本号 `BatchVersion`） + **Body 体型切片**（Phase 3C，见 `Web/State/AppState.Body.cs`：模拟/NPC编辑 × 男女滑块值、NPC 跟踪、Revision；拖动 `BodySet` 只改值 + Revision 不提交，切换型 `BodyCopy/Reset/SyncNpcSelection/ClearNpc/ApplyNpcBodyDraft/RequestPreviewRefresh` 走一次 `Commit(Body)`；NpcDoc 内同步体型走 NoPublish 变体，由 NpcDoc 同一次提交带 Body）；切片版本号 `NavVersion` / `FocusVersion` / `PanelVersion` / `ManVersion` / `StyleVersion` / `NpcVersion` / `MeshVersion` / `BodyVersion` / `BatchVersion`；一次意图 → **一次提交** `Changed(AppChange)`。构造：DI 注入 `AppState(workspace, host, store, body)` 时初始化 NpcDoc（`LoadApplied` + 订 `Npcs.Loaded`），测试 `new AppState(workspace)` 无 NpcDoc。样式命令与假人命令同前；NpcDoc 命令保留原 `NpcPresetState` 方法名（`Select` / `SelectCostume` / `SetSlot` / `SetHair` / `ApplyClone` / `ApplyCurrentNpc` / `RetrySave` 等）由薄视图转发。 |
| `EditorContext`（`Web/`） | 状态机对外**门面**：只读快照 `EditorSnapshot(...)`（`MannequinVisible` 取 AppState 假人切片）+ `StyleDoc` + `Ui`（`AppState.Ui` 快照）+ 单一 `Changed`（无参）+ `AppChanged`（带 `AppChange` 切片位，ViewerPanel 用它在纯 `Ui` 提交时跳过 3D 推送）+ `LastChange` + 意图方法转发 `AppState`（含 Ui 命令 `SetStyleListQuery` / `SetMeshListQuery` / `SetNpcListQuery` / `SetMannequinTab` / `SetMannequinBodyTab` / `SetMannequinBodyPreset` / `SetFieldFilter` / `ResetFieldFilters` / `SetAnimSet` / `SetAnimMotion` / `SetAnimRunning` / `SetAnimLoading` / `OpenDialog` / `CloseDialog`；`SelectStyleRow` / `OpenStyleRow` / `SelectPart` / `ToggleOriginal` / `UndoDraft` / `RedoDraft` / `CommitDraft` / `CancelDraft` / `ResetSelected` / `ResetRows` / `ResetAll` / `SetSlot` / `SetMask` / `SetMaskBits` / `ToggleMaskBit` / `ResetMask` / `UnhidePart` / `HideWholePart` / `SetExtra*` / `ResetExtra` 等）。`ActiveEdit` 优先级：`MeshEdit` > `StyleEdit` > `NpcEdit` > `Simulate`；`Batch` 单独一档；`--headless` 有 `GET /api/debug/context` 返回快照。`MeshEditTarget` 记录住本文件 |
| `LeftListState`（`Web/`） | 左栏列表种类 `LeftListKind`（Style 默认 / Npc / Mesh）的**薄视图**（值归 `AppState.LeftList`；`Set` 委托 `AppState.SetLeftListKind`；`Changed` 只在左栏种类真变时由 AppState 提交统一通知 → `Home` / `LeftListBar`） |
| `LeftSwitchCoordinator` | 已删（纯转发壳）：调用方直接用 `EditorContext.SwitchLeftList` / `EndBatch` / `EditFromMannequin` |
| `ListQueryState`（`Web/`） | 左栏三张列表共用视图基类：只剩**组件本地瞬时态** `ScrollTop`（跨批量进出重建恢复，不进状态机）。筛选/搜索/排序/状态筛选的真值在 `AppState.Ui`（`StyleListQuery` / `MeshListQuery` / `NpcListQuery`，`AppState.Ui.cs`）；`ListState`（样式）· `MeshListState`（+Part）· `NpcListState`（+Species / SortText）是薄视图：getter 读 `AppState.StyleListQuery` 等、setter 转发 `Set*Query`（一次 `AppChange.Ui` 提交）。搜索框**未提交的输入文字**是面板组件本地字段 `_searchDraft`，提交（防抖 / Enter / 失焦）才写进 Ui 切片 |
| `ListPanelGate`（`Web/`） | 三张左栏列表共用的显隐/渲染闸门 + 底座（第4批扩展、第7批二次收口）：`_vlist`（VirtualListState）/ `_listRef` / `ApplyScroll(view, top, height)` / `Px` / `AttachVirtualAsync` / `MeasureVirtualAsync` / `RevealIndexAsync` / `RevealOpenAsync` / `DetachVirtual`（JS 虚拟列表接入与清理只此一份）；搜索框防抖与事件在 `ListSearchBox` 组件；三张面板只保留各自的数据重建与行模板 |
| `ListSearchBox`（`Web/Components/`） | 三张左栏列表共用的搜索框组件：250ms 防抖 + Enter / change / blur 立即提交，`Value` / `ValueChanged` / `OnCommit` / `Placeholder` / `Tip` / `Spellcheck` 参数；防抖状态在组件内部，面板只写 `View.Search` 并在 `CommitSearch` 重建 |
| `ListCountFooter`（`Web/Components/`） | 三张左栏列表共用的底栏计数组件：`Ready` / `ReadyKey` / `SummaryKey` / `SummaryA` / `SummaryB` / `EditedCount` / `EditedKey`（未就绪显示 ReadyKey；已改数 > 0 才显示 EditedKey）+ `Lang`（父列表传 `L.CurrentLanguage`；只有它随语言变，没有它 Blazor 不重画这个子组件、换语言后底栏停旧语言，见 §7「文案」） |
| `StatusHint`（`Web/`） | 顶栏提示文字的唯一持有者：`Key` + `Args` + `Set` / `Clear` / `Changed`；`TopBar` 自己（载入 / 保存 / 重建）与 `LeftActionBar`（导出）都写它，`TopBar` 的 `.tb-hint` 只读渲染 |
| `UpdateState`（`Web/UpdateState.cs`） | 云端版本的共享状态：`Checking` / `Failed` / `HasUpdate` / `Latest` + `EnsureStarted()` / `Changed`；后台调 `Core/Update/ReleaseChecker`（单次 10s 超时、重试 4 次共 ≤5 次）；成功留缓存，失败再 `EnsureStarted` 重开一轮；标题栏 `UpdateBadge` 与 `SettingsDialog`「云端版本」行都读这一份 |
| `MeshListing`（`Core/Data/`） | 网格列表规则（纯逻辑）：`MeshCatalog.SplitName`（网格名 → 分类 / 部位 / 性别）+ `Equipment`（只留解析得出分类的装备网格）+ `Categories` / `Parts(names, category)`（部位跟着所选分类二次筛）候选 + `Filter(names, category, part, gender, search, editedOnly, isEdited)`（空 = 全部；搜索 = 网格名包含不分大小写） |
| `BatchSession`（`Web/`） | **薄视图**（第2批）：状态（激活 / 源目标 / 筛选 / 勾选 / 高亮 / 材料掩码 / 结果）与扫描 / Apply 逻辑全在 `AppState` Batch 切片（`Web/State/AppState.Batch.cs`）；构造只收 `AppState`，公开 API/属性全部转发；无自己的 `Changed`，一次提交走 `AppState.Changed(AppChange.Batch)`（进入/退出带 `Nav`，高亮装备带 `Man`+`StyleDoc`；假人换性别由 `Commit` 在 Man 变化时同步批量切片）。会话戳 = `WorkspaceState.DataVersion`（`Reload` 每跑一次 +1） |
| `NewAssetState`（`Web/`） | 「网格管理」导入库的会话态**薄门面**（第3批 3B 完成拆分）：清单扫描/缓存与旧数据修复在 `Web/State/AssetCatalog.cs`，导入 / 恢复 / 注销 / 上传与启动旧壳修复在 `Web/State/AssetImportService.cs`，导出计划执行（Plan · Execute · Pack · 回滚 · 静态工具）在 `Web/State/ExportExecutor.cs`，网格写盘与导出库派生件（Validate · Capture · Rollback · WriteMesh · RevertReplace · ReplacedNames · IsReplaced · CanRevert）在 `Web/State/MeshWriteStore.cs`（只写导出库 `data/exports/`，导入库原件不改）；本类只转发公开 API/事件/LastError；清单 / 候选 / 名字↔哈希 / 文件索引 / 引用查询与恢复；修改管理用的 `ReplacedNames()` / `RevertAllReplaces()`；`RevertReplace` 成功发 `MeshReverted(name)`；`WriteMesh` 写盘前可 `ValidateMeshWrite`（只读预检）/ `CaptureMeshWriteBackup`（旧 mesh / asset.json / 登记行回滚点）/ `RollbackMeshWrite`，asset.json 走 `AtomicFile`；还原 = 删导出库那件（先挪到 `data/backups/mesh-revert/`，删登记行成功后才删备份、失败原样挪回 `io_error`；同名导入原件还在的，登记行按它恢复 fp）；Core 侧逻辑在 `NewAssetService`，身份登记在 `AssetRegistry` |
| `DialogFeedback`（`Web/`） | 对话框操作反馈小助手（第9批）：`Error` / `Status` / `Set` / `Ok` / `ClearError` / `RunAsync(scope, action)`（异常转 Error + `app.log` 统一 `xxx crashed`）；`NewAssetDialog` 已改用它，弹窗外壳/确认框暂未统一 |
| `MeshSurgeryTx`（`Web/`） | 网格手术落盘事务：`Run(host, assets, workspace, MeshSurgeryTxRequest(Mesh, Part, Sub?, ExistingGids, MeshSurgeryResult), forgetMesh)` 顺序做 ①只读预检 ②拍回滚点后 `WriteMesh` ③新建 gid 的掩码补位 `WorkspaceState.ApplyPartMaskBitsAndSave`（`MaskEditOutcome(Changed, Saved, Revert)`）④成功才调 `ForgetMesh`。任一步失败：`save_failed` → `Revert` 撤内存掩码 + `RollbackMeshWrite`（旧 mesh / asset.json / 登记行原样，新替换件整目录删除）；写盘抛异常 → 同样回滚返回 `io_error`。`FileEditState.Apply` 只调用它 |
| `FileEditState`（`Web/`） | **薄视图**（Phase 3B）：网格分组草稿 / 树缓存 / 眼睛 / 步历史 / 几何版本与 `MeshSurgeryTx.Run` 全在 `AppState` MeshDoc 切片（`AppState.MeshDoc.cs`）；本类构造只收 `AppState`，公开 API 转发（`StepCount/CanUndo/CanRedo` 调 AppState `MeshStepCount/MeshCanUndo/MeshCanRedo` 避与 NpcDoc 同名）；`Changed` 由 AppState 一次提交统一通知（`AppChange.MeshDoc`）；`Apply` 仍走 `MeshSurgeryTx`（预检/提交/失败回滚/成功 ForgetMesh），成功与失效都发一次 MeshDoc 提交。 |
| `NpcPresetState`（`Web/`） | **薄视图**（Phase 3A）：全部会话数据 / 逻辑 / 落盘已在 `AppState` NpcDoc 切片（`AppState.NpcDoc.cs`），本类构造只收 `AppState` 并把公开 API 转发给 AppState；`Changed` 由 AppState 一次提交统一通知（`AppChange.NpcDoc`），`NpcChangesCleared` 由 NpcDoc 经 `NpcPresetView.NotifyChangesCleared()` 转发；NPC 编辑树 / 导出用的 `AppliedEditGroups()` / `DraftEditGroups()` / `EditsFor(NpcLeafRef[])` 与按叶子命令（`RestoreNpcLeaves` / `ApplyNpcDraftLeaves` / `CancelNpcDraftLeaves`）也都转发给 AppState。语义（草稿按 (NPC,套)、已应用 / 头发外观级 / 体型脸部外观级 / 步历史 / 克隆预览 / 对照 / 落盘失败保留草稿 + `RetrySave` 只重试仍报错那份）不变。 |

Razor 用 `@inject`；Minimal API 用参数注入（`(HttpRequest req)`、`(WorkspaceState workspace)`）。
**Singleton 的代价**：事件订阅必须在 `Dispose` 退订（`ListPanel` / `BatchPanel` 都订了 `Mannequin.Changed`）。

`FilterScope` 是纯记录类型，**不注册**：每次渲染按当前上下文算一份（工厂见 §7.1）。

---

## 13. 数据从哪来（「不猜」原则）

```
游戏 .pak ──StylesBuilder──▶ StyleSnapshot（只读）
                                 │
                                 ├─▶ 工作副本 → 编辑 → Diff → FMM zip
NPC 穿法（离线、不用进游戏）：
   游戏 .pak 的 AppSystem/CharaEdit/ch000/EditDataTable_Npc.user.3
        → Core/Data/NpcTable.cs（REE-Lib 读 via.UserData：_CharacterID + _Costumes[]._XxxStyle
          + _Appearances[] 每份：探针名字（按 appearance 下标）/ _HairStyle → 发型网格名 / _BodyEdit 体型原始条目 / _FaceEdit 脸部位置）
        → 名字：探针 names[].records[] 按外观下标 → 没有就退 Enums_Internal.hpp 的 app::CharacterID 枚举名（缺文件就数字 id）
        → NpcCostumeMap.Resolve（样式哈希 → StyleRow）→ MannequinState.ApplyCostume → 六个装备槽
滑块等游戏内真值：
   游戏内 REFramework 探针（res/probe/autorun/dd2_probe.lua，F9 一次抓全五类）
        → reframework/data/dd2_{body,face,pose,skeleton,creator}.json
        → 登记 docs/data-registry.sqlite（文件元数据 / 原始数值 / SQL 现算统计）
        → wwwroot/data/body-sliders.json → BodySliderCatalog → 3D 岛
体型滑块参数（v2：与运行时 dump 逐值相同，另带 gain / range / influence / scale_formula / step；生成器 `tools/build-body-sliders-from-edittable.py`）：
   游戏 .pak 的 natives/STM/AppSystem/CharaEdit/ch000/EditTable/BodyEditTable_{Female,Male}.user.3
       （_EditDatas：key/hash/_Range/_Joints 的 U/L T/R/S/_Children；同目录还有
        EditValueClamp/BodyEditValueClampTable_f|m.user.3 · BodyScaleFormula.user.3 ·
        EditInfluenceMap/BodyEditInfluenceMapTable_f|m.user.3）
        → 离线导出到 res/probe/data/body-edittable/（7 份 json，同一条 REE-Lib 读法：GameFiles.ProbePath + NpcTable.ReadTable）
        → tools/build-body-sliders-from-edittable.py → wwwroot/data/body-sliders.json
        → viewer/body-eval.js（纯求值） → viewer/body.js（落 THREE 骨）
```

铁律：

1. **只登记抓到的**：范围、默认值、缩放语义都要有出处
   （例：身高 `140/180/215` 来自源表 `EditTable` 的 `_Range`（UI 范围同样 140~215），普通滑块 `-100/0/100` 来自 `_Range`；
   源表数值与运行时 `_BodyEditJointDB` dump 逐值一致——旧记录里「合成/脏数据」的说法已作废）。
2. **探针只读**：Lua 只 dump，不写游戏内存。
3. **原始与工作副本分离**：`Snapshot` 永不改，导出只写差异。

---

## 14. 前后端边界

| 方向 | 手段 | 例 |
|---|---|---|
| Blazor 组件 → C# 服务 | `@inject` 直调 | `Workspace.SetSlot(part, slot, value)` |
| C# → 3D 岛 | `JSRuntime.InvokeAsync("__dd2Island.*")` | `showMannequin(payload)` |
| 控件 → JS | `JSRuntime.InvokeVoidAsync("__dd2Drop.*")` | 下拉弹层定位 / 外部点击关闭 |
| JS → 数据 | `fetch('/api/*')` | `/api/mesh?name=…`、`/api/tex?name=…` |
| 桌面动作 | `/api/open`、`/api/game` | 打开目录、切游戏目录 |

`/api/edits` 的 POST 已退役（`edits_api_retired`）：编辑走 Blazor 服务，勿新增前端写接口。

---

## 15. 怎么引用（配方）

```csharp
@inject WorkspaceState Workspace          // 新服务先在 ApiServer 里 AddSingleton
<UiFilterBar ShowCategory ShowGender Equal="false" State="@S" StateChanged="OnFilter" />
<UiSelect Value="@v" Options="@opts" ValueChanged="OnPick" Disabled="@locked" />   // opts: IReadOnlyList<SelectOption>(Value, Label, Disabled)
color: var(--fg); height: var(--h-md); margin: var(--sp-3) 0 0 var(--sp-4);
@L.T("action.reset")                       // 不许中文字面量
JS.InvokeAsync<IslandResult>("__dd2Island.show", payload)
```

数据类新增：探针抓值 → 登记 registry → 生成 `wwwroot/data/*.json` → 读表应用。

---

## 16. 构建 / 检查 / 发布

一条命令跑完「能提交」的全部机器检查（`build` → 断言 → JS 语法 + 模块图 → UI 棘轮 → 架构硬规则 → 文档对账 → ui-audit（可选步），任一失败即非 0）：

```bash
bash tools/check.sh
```

拆开是九步：

```bash
dotnet build src/DD2OutfitEditor/DD2OutfitEditor.csproj -c Debug
dotnet run --project src/DD2OutfitEditor.Tests        # 掩码/可见性/批量计划/打包/落盘/版本迁移/槽位/架构/原子写
# 第 3 步 js-syntax + imports：每个 .js 拷成 .mjs 走 node --check（错一个符号就红），
#   再跑 tools/js-imports.mjs（模块图：相对 import 必须解析到真文件、具名导入必须在目标里真有对应导出）
#   与 tools/body-eval-selftest.mjs（体型求值器自检）；没装 node 会 SKIP
dotnet run --project src/DD2OutfitEditor/DD2OutfitEditor.csproj -- --ui-lint
#   → violations: N, over baseline: 0   （必须 0）
dotnet run --project src/DD2OutfitEditor/DD2OutfitEditor.csproj -- --arch-lint
#   → arch violations: 0                （必须 0）
node tools/ui-clean.mjs
#   第 6 步：死 CSS（wwwroot/ui/*.css）/ 孤儿 .razor / 未用 JS export；over baseline 必须 0
#   基线 tools/ui-clean.baseline 只减不增，清掉存量后 --write-baseline 收紧并同 commit 提交
python tools/doc_lint.py
#   第 7 步
#   → 现役 docs（architecture / README / probe-manual / mesh-gid-split / ui-spec）点名的源文件 / 样式表路径、代码块里的路径、目录树里的目录都必须真实存在（改代码顺手改文档，改漏了就红）
python tools/registry.py verify --allow-missing-dataset
#   第 8 步：data-registry.sqlite 自检（sliders 与生成物一致 / joint_hash / 空名 / 重复 / obs 出处）
./src/DD2OutfitEditor/bin/Debug/net10.0-windows/DD2OutfitEditor.exe --ui-audit
#   第 9 步（可选）：起离屏真 WebView2 窗口跑 tools/ui-audit.js，打印 AUDIT 行（total / textBad / 违规清单），
#   退出码 0=textBad:0、1=有违规、2/3=脚本读/执行失败；先等 .gate 关掉（数据就绪）再审。
#   check.sh 里的门禁口径：没 WebView2 Runtime / 已有 GUI 实例在跑（单实例互斥，进程立刻退出、没有 AUDIT 行）/
#   超时 150s → SKIP 不判红；真跑了就必须 textBad:0，读到 AUDIT 行但不是 0 或 exit 2/3 即红。
```

`src/DD2OutfitEditor.Tests` 是 console 断言工程（`IsPublishable=false`，不进发布包）：
`Check(name, ok)` 失败即打印并让进程返回 1，所以能直接当 CI 用。

**开发期改前端不用重编译**：Debug 构建加 `--web-from-disk`，网页资源就从仓库里的 `wwwroot/` 读
（磁盘上没有的文件回落嵌进 exe 的那份），改一行 CSS / JS 刷新即生效。这段代码在 `#if DEBUG` 里，
Release 与发布产物根本没有这个开关——实测同一份源码：Debug 的 dll 里该字符串命中 2 处、Release 0 处。
`WebAssets.DiskRoot` 是唯一入口（`A17` 那套「一个出口」同样适用于它，别在别处再拼磁盘路径）。`DiskPath` 只收 `DiskRoot` 下的纯相对路径：带 `..` / `.` 段 / 绝对路径 / 盘符一律返回 null（Debug `--web-from-disk` 也不能越界读文件）。

### 16.1 `doc-lint` 的边界：它能拦什么、拦不住什么

**能拦（机器判）**：三类引用必须真实存在，判据都是「文件名 / 目录名 + **从末尾对齐的目录链**」：

1. 反引号里点名的源文件路径（`.cs` / `.razor` / `.css` / `.js` / `.json` / `.sh` / `.md` / `.py`）——目录少写一层就红
   （`MaskView.cs` 实际在 `Core/Model/` 下，只写 `Core/` 会红）；
2. **代码块**里裸写的同类路径——写命令、贴清单时最容易忘了加反引号，那里也照判；
3. **目录树里的目录和文件**——按 `├` / `└` 的列位置还原成完整路径再判，所以「树画错一层」也会红
   （`wwwroot/res/pfb-templates` 其实在 `res/pfb-templates`，就是这么抓到的）。

（早期按「目录名在路径里出现过」判，写错的路径全被放过去了；这条修过一次。）
边界：只扫**本文**（其它 `docs/*.md` 不扫）；`data/` 前缀、单段目录名（`Shell/`、`natives/`）、`Xxx/Foo/Bar` 占位名、
不带 `/` 的裸文件名不判。

**拦不住（必须人工对读）**：

| 类型 | 例子 |
|---|---|
| 同一概念的**口径漂移** | 「掩码一律来自槽位数据、不写 `"U"`」改了正文，速查表还留着「其余 `"U"`」 |
| 签名 / 默认值 / 字段名 | `highlightGid(gid, on)` vs `(gid, on, scroll = false)`；`Mask = "U"` vs `""` |
| 数量类陈述 | 「注册 DI（12 个 Singleton）」实际 13；断言条数、探针个数同理 |
| 行号 | `PartFields.razor:633` 实际 660（上下浮动几行是常态） |
| 描述与实现不符 | 写「只做 X」，代码其实也做了 Y |

**对读配方**（每条 10 秒）：

```bash
grep -c "AddSingleton" src/DD2OutfitEditor/Web/ApiServer.cs      # 数量类
grep -n "preview-island" -e "highlightGid" src/DD2OutfitEditor/wwwroot/js/viewer/*.js   # 签名类
grep -rn "MaskRaw(" src/DD2OutfitEditor/Core/Editing/WorkspaceState.cs                  # 口径类
```

**写文档的规矩**：**行号只当提示、符号名才是锚**（写 `Workspace.IdOf(...)`，别只写 `:633`）；
数量、签名、默认值一律现 grep，不凭记忆抄。

### 16.2 架构硬规则（`--arch-lint`）

这些边界以前只写在本文里，靠人读、靠记，结果同类问题反复出现。现在每条都有编号 + 扫描，
越界 `tools/check.sh` 直接红：

| 规则 | 禁止 | 该去哪 |
|---|---|---|
| `A1-core-no-ui` | `Core/` 引用 `Web` / `Shell` / WinForms / WebView2 | 反过来：Web / Shell → Core |
| `A2-ui-no-write` | 组件里 `File.Write*` / `File.Create` / `Directory.Create*` | `ExportService`、`EditStore` 等 Core 服务 |
| `A3-ui-no-settings` | 组件里 `Settings.Save()` | `AppHost.UpdateSettings(s => s.X = v)` |
| `A4-ui-no-maskbit` | 组件里 `1UL <<` 自己算位 | `WorkspaceState.MaskBit` / `IsMaskBitOn` |
| `A5-ui-no-fs-scan` | 组件里 `Directory.GetFiles/Enumerate*` | `InstallCheck` / `AppHost.ProbeState` 这类 Core 方法 |
| `A6-js-no-storage` | JS 里 `localStorage` / `sessionStorage` | `settings.json` / `prefs.json` |
| `A7-core-js-no-three` | `wwwroot/js/core/*` import `three` 或 `viewer/*` | 只有 `js/viewer` 能碰 THREE |
| `A8-event-funnel` | 别处发 `StylesChanged?.Invoke` / `DataChanged?.Invoke` / `LoadStarted?.Invoke` | 只能 `AppHost`（唯一时序，见 §8） |
| `A9-ui-no-filter-lock` | `*.razor` 里写 `Mannequin.Gender ?? …` 这类筛选锁推导 | 锁只在 `Core/FilterScope` 算（见 §7.1） |
| `A10-js-material-exit` | `wwwroot/js` 里 `viewer/mesh.js` 之外再出现 `applyBareMetal(` / `applyMaskMap(` / `.color.setRGB(` / `m.baseColor` | 材质注入只有 `mesh.js:applyMaterials` 一份；别人只准备入参 |
| `A11-js-visible-exit` | `wwwroot/js` 里 `island/preview-island.js` 之外再写 `mesh.visible =` / `__dd2BaseVisible =` | 可见性只有 `setVisibleFromMask` 一份（掩码表态 → 掩码；不表态 → 装配层基线） |
| `A12-preview-two-policies` | `Core/Preview/` 之外再 `new PreviewSpec(...)` | 「当前装备」只有三条策略工厂（`EditorPreview` / `FileEditPreview` / `BatchPreview`，都在 `Core/Preview/`）；别处再拼一份就是显示规则又写一遍 |
| `A13-atomic-write` | `Core/AtomicFile.cs` 之外再写 `File.Move(...)` 或手写 `".tmp"` | 安全写文件只有 `AtomicFile`（`WriteText` / `WriteJson` / `Commit` / `Discard`），见 §19.2 |
| `A14-ui-subscription` | 组件里订了事件（`X.Changed += h`）却没有同一文件里的 `X.Changed -= h` | `Dispose` 里成对退订：订了不退 = 组件销毁后 handler 还挂在单例上 |
| `A15-asset-roots` | `Core/AppPaths.cs` 之外再手拼 `Path.Combine(..., "res", ...)` | 可替换资源根只有 `AppPaths` 一处（`ResDir` / `PathListDir` / `RszDir` / `PfbTemplateDir` / `ProbeDir`），见 §11 |
| `A16-pak-archive` | `Core/Data/RslibPakArchive.cs` 之外再引用 `PakFile` / `PakEntry` / `PakReader` / `PakUtils` | pak 读取只有一份实现（`IPakArchive` / `IPakArchiveStore`），见 §3；换库时实现换掉、调用方不改 |
| `A17-bundled-gz` | `Core/BundledGz.cs` 之外再 `new GZipStream(...)` | 随包 `.gz` 只有一份读法：`OpenText`（现解现读、不落盘）/ `EnsureExtracted`（解一次落盘并复验），见 §11 |
| `A18-no-ui-workspace-changed` | `Web/` 里再订阅 `Workspace.Changed +=` | 生产 UI 统一订 `Context.Changed`（`AppState` 一次提交单广播）；`WorkspaceState.Changed` 只保留给旧直调路径与测试 |
| `A19-no-web-styles-subscription` | `Web/`（除 `Web/ApiServer.cs` 的 imports 登记外）再订 `StylesChanged +=` / `Npcs.Loaded +=` | 后台数据定稿统一订 `Host.DataChanged`；数据管线内部才订 `StylesChanged` |

新增规则 = `Core/ArchLint.cs` 加一条 + 本表加一行；`tools/check.sh` 和测试已经串好，不用改。
确有必要例外就写 `src/DD2OutfitEditor/ArchLint.allow`（`规则|路径`，按文件豁免，只减不增）。

发布见 §9。

---

### 16.3 发布与版本约定

- **版本号等用户给号，不擅自升**：新功能 + 修复 = minor；破数据 / 要重装 = major。发版：改 `csproj` 的 `<Version>` → 提交 `chore(release): 旧→新` → `git tag -a <新>`（tag 不带 `v`）→ `bash tools/package.sh` → `bash tools/release.sh` → `gh release create`。
- **改数据 / 文件格式前先问「已发布了吗」**：已发布版本不重打同号（要改就 bump 再打）；没发布过就直接改，别为少进一次游戏留脏文件。当前版本看 `csproj <Version>` / `git tag`，文档不写死版本号。
- **不做任何联网更新 / 下载**：`HttpClient` 只允许打 `127.0.0.1` 的 `/api/*`（唯一例外：云端版本检查 `Core/Update/ReleaseChecker` 只 GET GitHub `releases/latest` 读 `tag_name`，不下载任何东西）；路径清单、REE-Lib 类型库、动作兼容表一律随包带 + 本地缓存（`res/paths/`、`res/rsz/`、`res/probe/`），启动阶段没有任何下载。网上那份比工具/游戏新时会直接让 pfb 壳生成出坏件；要换表就手动替换 `res/` 下的内置文件，不许把在线更新器加回来。
- **发布产物**：只换桌面 `DD2OutfitEditor` 目录的 `exe` + `DirectXTex.dll` + `Language/` + `res/` + `LICENSE` + `THIRD-PARTY-NOTICES.md`；`data/`、`logs/`、`settings.json` 原地保留。运行中的窗口不会热更新（关窗重开）。发布脚本先删旧再拷新时，删除前必须确认新内容非空（`Language/` 曾为空目录）。

## 17. 跨块现象速查（单块的坑见各章）

单块内部的坑写在各章 `### 坑`；这张表只留**现象看不出归属**、或者同一处语义会在两块里各写一遍的。
每行都给一条**可量的判据**（读数 / 日志指纹 / 一个具体数值），照着量一遍再决定改哪块 —— 别按现象的措辞直接改。

| 现象 | 落在哪两块 | 正确做法 |
|---|---|---|
| 皮肤 / 布料渲成金属紫 | ③ `applyMaskMap`（把 `metalness` 设 1）× ④ `S.metalEnv` | 皮肤不走 mask 材质；紫色只该出现在裸金属件 |
| 掩码显隐出现两套语义，改一处另一处不对 | ③ C# 的 `MaskView` × JS 里另写的 `parseMask` / `bitOf` | 只有 `Core/Model/MaskView.cs` 一份；JS 只套用 `gidsVisible` |
| 打「一个部位的掩码」，整件装备别的部位整条消失 | ② 掩码挂在 part 上 × ③ 岛按 mask 表显隐 | 掩码只在焦点/目标那一件（`PreviewPart.Mask`），其余部位带**各自**的 `PartsEnable`（不写 "U"） |
| 既展开目标装备行，换材质/勾组后 3D 掉回「空人/单件」 | ② item 级状态 × ③ 类别级覆盖（不要加回 `PreviewComponent` / `PreviewSelectedComponent` 整类覆盖） | item 级操作只改这一行（材质/掩码已进 spec）；**不要**为了绕开重新加回整类覆盖：整类只剩一个网格时假人 payload 覆盖不到整件 → 岛回落浮空 |
| 编辑页开假人还是一小片网格 / 批量里换了开关件数也变 | ② 两条策略 × ③ 岛选入口 | 编辑页一次给整件 + `Focus`；批量只给焦点那一份、没有 `Focus`；读数 `previewMode()` |
| CSS 改分栏宽度时灵时不灵 | ⑤ 声明式 CSS × ⑥ 启动时注入的内联 `gridTemplateColumns` | 改 `__dd2Cols` / settings（内联样式打不过） |
| 主件选「不穿」，子件也跟着没了 | ② `PreviewPart` × ③ `SceneAssembler` 覆盖部位（批量另有一份 `Core/Preview/BatchPreview`） | 空主件只跳过**主件那条**，`Sub` 有照画；两件都空才是「接管但没有件」。判据：payload 里 `source=current` 还有 `sub=true` 那一条 |
| 目标装备行换了主件，子件跟着没了（或执行改的是子件、预览换的是主件） | ② 换法（`BatchReplace.Resolve`）× ③ 参数层翻译 | 换法只有一份：0..3 里等于源组件的槽换掉、其余原样；参数层只翻译不判。判据：payload 里该部位两条（`sub:false` + `sub:true`） |
| 批量里选不到「只当过子件」的网格 / 下拉里分不清主件还是子件 | ② 候选池（`BatchScan.Components`） | 主/子按 id 合并、refs 取并集（`RefsOfId`）；标签复用 `mask.mainShort`/`mask.subShort`。判据：子件型网格候选行带 `· 子件`，选它只换子件格 |
| 批量全选后偶尔少一件，碰一下 UI 又出现 | ③ 岛取数（`fetchMeshData`）× ⑥ `PushAsync` 的 key 记忆 | 取不到就报 `missing[]`、**不记 key** 并重推 ≤5 次。判据：日志 `missing N mesh (名字), retry K` → 下一帧 `missing=0` |
| 批量「目标装备行」选中时不显示，点开下拉才出来 | ② 掩码取哪份 × ③ `ToPayload` 的 gid 门控 | 换来的网格用**组件自己的** `PartsEnable`（`BatchSession.Request.PrimaryMask`）。判据：`key` 里的掩码段 = 该网格在原版里的掩码（805 → 见 `data-registry`「原版掩码示例」） |
| 主件模式下看不到子件的组 | ⑤ 掩码面板 × ② 子掩码（槽位 5） | 只读列出 `_subGids`，勾选读 `MaskRaw("sub")`，不给点击/悬停。判据：`Pants_007` 9 行、只勾 `G33` |
| 换装备 / 勾部件组后镜头自己回位（还以为被「重置」了） | ④ `PreviewFrameState`（C#）× `preview-island.js` 只按 `opt.frame` 执行 | 显示态下编辑数据与相机解耦：只有「显示开关（本体开/关）」「隐藏态内容变化」「第一次有内容」「复位」才取景。判据：显示态调过视角后换装备、勾组 → `inspectCamera()` 逐位相同；关本体 / 隐藏态换件 → `pan` 归零、`dist` 按单件重算、角度不变 |
| 隐藏态下换装备停在假人位置 / 隐藏后单件不在屏中要复位一次 | ④ `preview-island.js` 整场重建顺序 × `scene.show` 的自动 `frameAll` | 可见性先于取景：整场重建先 `applyBodyVisibility(payload)` 再 `showScene('mannequin', groups)`，`scene.show` 不再给假人自动 `frameAll()`；隐藏态可见单件签名变化 → C# 的显示态键变了 → `opt.frame = true` |
| 首次启动 / 点加载样式后假人只剩腿在视口上半、脚在镜头中心；或点「隐藏角色」再「显示角色」模型飞到视口上方 | ④ `clearCaches` 切的空 edit 场景 / `frameAll` 提前归零 × 取景状态记在 JS 里没框成也留旧值 | 显示态键 + 「待框成」都在 C# `PreviewFrameState`：框成（`ok && framed`）才记账，全隐藏框不成继续待框；`clearCaches` / 清屏由 C# `Reset()`；`frameAll` 空包围盒时还原 `root.position`、不清 `pan`（失败无副作用）。错误示范：`framed*` 记在 JS 且只在成功后更新 → 全隐藏时不记账、切回显示不重框。判据：只有假人本体、无当前装备件时点隐藏→显示，`root.position` 居中、`inspectCamera().dist` 与显示态一致 |
| 默认 3D 框里模型偏小 | ④ `scene.js:fitDistance` | 按可见顶点采样投影 + `FILL = 0.8` 算距离（不是包围球半径 + `min(vFov,hFov)`，也不是包围盒空角）；竖长画布下限制维是高度，角色实测占 79.7% 高 |
| 换网格后镜头自己跳 / 复位按钮没反应 | ④ `show` / `clearScene` × ⑤ 复位按钮 | 相机状态只在**换场景类型**时重置（`show(kind)` 里 `sceneKind` 变了才清 `userZoom`/`pan`）；复位 = `resetOrbit()` + `frameAll(true)` |
| 鼠标滑过分组列表，中栏自己乱滚 | ④ `highlight.js` 的 `scrollIntoView` × ⑤ 行悬停入口 | 只有 3D 指着模型那一路 `scroll=true`。判据：行悬停 `scrollTop` 不变；3D 拾取会滚到那一行且 `.ho` 落上 |
| 点了「原始」外观没变 / 换件装备后还停在原件 | ② `WorkspaceState.ShowOriginal` × ③ `EditorPreview.Build` | 切原始 = 整件喂 `OriginalOf(row)` 那行（网格 / 材质 / 掩码 / 子件全取原件槽位，不再有 `maskRaw` 覆盖）；换选装备 / 重载 / 还原后自动收回 false。判据：`inspectPayload()` 里该部位网格名回到槽位 0 的那个名字（不是改后那个） |
| 同名替换类 mod 点「原始」看不出差别 | ① `GameFiles` 的 `natives/` 覆盖 × ② 槽位差异 | 散文件把同名的原版文件顶掉了，「原始外观」读到的还是新版文件。这种件只能靠关掉「加载MOD」再对照，不是按钮坏了 |
| 按 ↑/↓ 列表不动 / 一动把下拉框也翻了 | ⑤ `App.razor` 的 `__dd2Keys` 键委托 × ② `ListNav.Step`（批量再经 `BatchSession.StepItem`） | 键只在焦点**不在**输入类控件上时才转给组件的 `StepRow`。判据：焦点在 body 上按 ↓ 选中行进一格并滚进视口（实测编辑页 `scrollTop` 0→853、选中行在框内；批量左栏 `[001] 钢铁头盔 → [202] 士兵头盔`、勾选数恒为 0，右栏 `[001] → [210]` 只走勾选行、勾选数恒为 2）；焦点在网格下拉上按 ↑ 只动下拉自己（关着按 ↑↓ 直接切值、开层后按 ↑↓ 换高亮、Enter 选中），`.lp-row.sel` 不动（`__dd2Keys` 见 `.ui-select` 就 return） |
| 批量里原组件 / 目标组件不能直接上下切、反而滑到装备列表 | ⑤ 键委托 × ② `BatchSession.StepItem` 的路由 | 键跟着 `Batch.Focus` 走：`Source` / `Target` → `StepComponent` 直接在候选里换（**不展开弹层**），`Item` → 行两栏，弹层开着优先候选；焦点没设到组件框时别指望它。判据：进批量（默认焦点=源框）按 ↓ → 源框从「选择原组件」变 `helm_001_f · 3`、弹层数 0、行高亮 0；点目标框再 ↓ → 目标框 `helm_001_f → helm_002_f`、源框不动、3D 变 `helm_002_f:current`；点行后 ↓ 走行、勾选数不变 |
| 头发糊脸 / 一撮横在脸前 / 辫子朝上，**每次启动或换发型顺序不同结果也不同** | ③ `character.js` 的骨树跨 push 复用 × 换件后同名骨（`Hair_A_0` 等）rest 不同 | 骨树原来只在性别变化时重建，换发型后旧骨留在树里，新件的同名骨被「复用」成旧件的休息姿势 → 顶点跟错骨。现在 `showMannequin` 记上场网格名集合（`lastMeshKey`），集合一变 `character.reset()` 整树重建。判据：连换发型时 `inspectSkeleton().bones` 不再一路涨（修前 394→433、`conflictRest` 8→37；修后 `hair_026` 稳定 424、`conflictRest` 回 8）。链黑匣子（`chain drift`）为空说明不是物理 |
| 选了 NPC 预设之后，左侧「当前装备」不见了 | ⑤ `MannequinPanel.ApplyCostume` × ② `WorkspaceState.Select` | **是设计**：选预设同时 `Workspace.Select(null)` 清掉当前装备的选中态（否则 3D 里当前装备和套装在同一部位上抢，用户报「切预设把当前装备顶掉」）。**只清选中**：工作副本 / 差异 / 导出不变，点左侧任一件就回到编辑。判据：字段面板回空态、payload 里只剩套装那几件 |
| 头盔 / 护甲在 3D 里是紫色裸金属，材质下拉换哪个都不对 | ① 同名 mdf2 的裁决（`GameFiles._byKey` 后写覆盖）× ③ `applyMaterials` 一个材质名都匹配不到 → `applyBareMetal` | 由皮肤壳裁决（`GameFiles.Read/PathOf` 的 `_dupKeys` 分支 → `PartShells.MdfPathInShell`），壳缺失退 `_kit` 优先。判据：`/api/mdf?name=helm_900_m` 给 **8 条** `hl_900_*`/`hl_507_*`（修前 3 条 `hl_502_*`），`/api/materials?mesh=helm_900_f` 首位 `helm_900_m` **hit 8/8**（修前首位 `helm_201_m_00` 3/8）。别去查贴图或掩码 |
| 头发 / 披风「时不时往上一飘」，重启或换件就恢复 | ③ `viewer/chain.js` 的 verlet × 建链时机（`character.js` 绑骨） | 先读仪表不猜：`__dd2Island.chainDrift()` 与 `app.log` 的 `push#N chain drift: group=… dist=… rest=(…)`。`rest` 离谱 → 建链时骨架没摆好（改时机）；`rest` 正常只 `dist` 大 → verlet 推走的（改参数）。headless 测不到（rAF 不推进），别用它的读数收口 |
| 开机一直盖着「正在导入数据表」不动 | ⑥ `StartupPipeline` 的 `2/3 data` × ① `LoadGame` | 这不是卡死判据，先看日志：`[startup] 2/3 waiting for game data` 之后有没有 `data ready: N files`。没有就是载入线程没定稿（300 s 超时后落 `Stage.Failed`，闸门转 `Waiting`/`Bad`）。要读实时状态看 `Host.LoadState` / `Phase`，别去查闸门代码 |
| 提示「程序文件缺失」但 `res/` 看着都在 | ⑥ `Core/InstallCheck` × 文件系统 | 判据只有一条：`InstallCheck.Check()` 返回的那几个 `Key`。常见两种：解压不全（目录在、文件没出来）、杀软把文件删成 **0 字节**（`-` 大小 0 也算缺）。别改闸门文案去绕过它 |

---

## 18. 尚未实现 / 边界

- **捏人预览不可测**：`IsEditModel=False`、`BuildNo=-1`、PartSwapper 对象无 Mesh → 只能在大世界测。
- **Nexus 全站 403**（Cloudflare），外部参考只走 GitHub。
- WebGL 读像素全 0 → 画面断言靠截图。
- 未完成的架构优化（确认框统一、推送状态抽类、Probe 静态工具拆分、存量清理等）统一登记在 `docs/backlog.md`，不在本文重复维护。

---

## 19. 附录：事件表 · 存储表

### 19.1 事件（谁发、谁订、怎么退订）

全部是 `event Action?`，**没有集中总线的**——发布者在自己的 `?.Invoke()` 处，订阅者散在各组件 `OnInitialized`，必须在 `Dispose` 里 `-=`。

| 事件 | 发布者 | 何时发 | 典型订阅者 | 线程 |
|---|---|---|---|---|
| `AppHost.LoadStarted` | `AppHost.LoadGame` / `RebuildProbeData` | 数据即将失效（每次载入一次） | 闸门 / 顶栏 | 载入线程 |
| `AppHost.StylesChanged` | `AppHost.LoadGame` / `RebuildProbeData` | 定稿：Ready 或 Failed，每次载入一次；`Snapshot` 是最终值 | 数据管线内部：`StyleFeed`、`WorkspaceState`、`MeshLookup`、`ApiServer`（imports 登记） | 载入线程 |
| `AppHost.DataChanged` | `AppHost.LoadGame` / `RebuildProbeData`（紧跟 `StylesChanged`） | 后台数据代次定稿：样式快照 + NPC 表 + Workspace 重载都已完成 | UI / AppState 唯一入口：`TopBar` `ListPanel` `MeshListPanel` `NpcListPanel` `MannequinPanel` `FileEditPanel` `EditManagerDialog` `ClonePanel` `GateOverlay` `ViewerPanel` `BatchToggle` `LeftActionBar`；`AppState` Batch / MeshDoc / NpcDoc 切片 | 载入线程 |
| `AppHost.SettingsChanged` | `Settings.Save` 之后 | 设置改了（语言、路径、开关…） | `PartFields` 等字段面板 | 调用线程 |
| `WorkspaceState.Changed` | 直接调 `WorkspaceState` 的旧路径（第5批后无 UI 订阅；`A18-no-ui-workspace-changed` 禁止 UI 再订；`AppState` 所有样式/批量命令均静默它后走 `AppState.Changed` 单广播） | 工作副本变了（旧直调路径 / 兼容） | 无（仅测试验证 `Silence` 的 0 次 / 1 次 / flush 语义；UI 全部改订 `Context.Changed`，后台定稿订 `Host.DataChanged`） | 调用线程（可能是后台） |
| `FavoritesStore.Changed` | `Toggle` / `ToggleNpcAppearance` / `ToggleMesh` / `ToggleAnim` 切换收藏后 | 收藏集合变了 | `ListPanel`（重筛 + 置顶重排 + 收藏星/名称刷新）`EditorPanel`（名称金色刷新）`NpcListPanel` `MeshListPanel`（同 `ListPanel` 重筛 / 置顶重排 / 星刷新） `MannequinPanel` `FileEditPanel` `AnimationPanel`（动作列表置顶重排 + 星/名称刷新） | 调用线程 |
| `BodyPresetStore.Changed` | `Add` / `Delete` 后 | 体型预设集合变了 | `MannequinPanel`（体型预设下拉候选重算 + 选中项已不在则清选择） | 调用线程 |
| `WorkspaceState.SaveStateChanged` | `SaveNow()` 落盘成功/失败 | `SaveError` 变了 | `TopBar`（写 / 收 `tb-hint` 的 `action.saveFailed`） | 调用线程 |
| `MannequinState.Changed` | `AppState` 提交（假人切片变化或切面板模式） | 预览态变了（薄视图事件） | `ListPanel` `BatchPanel` `MannequinPanel` | 调用线程 |
| `AppState.Changed`（`AppChange.Batch`） | 批量切片命令（Enter · Exit · Apply · 筛选 · 勾选 · 高亮 · 组与材质） | 批量会话开始/结束/阶段变 | `BatchPanel` `BatchToggle` `MannequinPanel` `ViewerPanel` `Home`（统一订 `Context.Changed`） | 调用线程 |
| `AppState.Changed(AppChange)` | 任一 `AppState` 意图一次提交 | 界面状态机（Nav / Focus / Panel 切片）变了；参数为本次改动的切片位 | `EditorContext`（转发成无参 `Changed`） | 调用线程 |
| `EditorContext.Changed` | 任一 `EditorContext` 意图（列表切换 / 开页 / 关 NPC 装备行 / 绑定网格 / 假人开关 / 批量进出 / 面板模式） | 界面上下文（哪页 / 谁活动 / 假人开没开 / 绑定网格）变了 | `Home` `ViewerPanel` `ListPanel` `NpcListPanel` `MeshListPanel` `FileEditPanel` | 调用线程 |
| `LeftListState.Changed` | `AppState` 提交（左栏种类真变时） | 左栏列表种类变了（薄视图事件） | `Home` `LeftListBar` | 调用线程 |
| `StatusHint.Changed` | `StatusHint.Set` / `Clear` | 顶栏提示换了 | `TopBar` | 调用线程 |
| `UpdateState.Changed` | `UpdateState.EnsureStarted` 的后台任务 | 云端版本结果定了（成功 / 超时） | `UpdateBadge` `SettingsDialog` | 线程池线程（订阅方 `InvokeAsync(StateHasChanged)`） |
| `FileEditState.Changed` | 拖拽改草稿 / 切眼睛 / 应用成功 | 网格修改页草稿或预览变了 | `FileEditPanel` `ListPanel` `MeshListPanel` | 调用线程 |
| `StyleFeed.Changed` | `AppHost.StylesChanged` 转发 | 快照更新 | `ListPanel` `BatchToggle`（入口可用性）；`AppState` Batch / MeshDoc / NpcDoc 切片订 `AppHost.DataChanged`（`DataVersion` 变了 → 补建 / 重载） | 载入线程 |
| `StartupPipeline.Changed` | 启动阶段推进 | Probe/Data/Compat 进度 | **无人订阅**（闸门用 1 秒定时器自己重算；阶段只当日志指纹） | 启动线程 |
| `Localizer.Changed` | 语言切换 | 换语言 | 各面板组件（`L.Changed +=` / `Dispose` 里 `-=` 成对：`TopBar` `BatchPanel` `BatchToggle` `EditorPanel` `GateOverlay` `ListPanel` `NpcListPanel` `MeshListPanel` `MannequinPanel` `OtherFields` `Home` `NotFound` `PartFields` `TitleBarButtons` `ViewerPanel` `LeftListBar` `LeftActionBar` `ExportDialog`）；**`App.razor` 不订**（静态 SSR，见 §7，换语言只走 JS 侧 `__dd2I18n` / `__dd2SetLanguage`） | 调用线程 |
| `MotlistCompat.Changed`（static） | 兼容表重建 | `motlist-compat.json` 更新 | `AnimationPanel` | 重建线程 |

`SaveStateChanged` 现在只在调用线程（`SaveNow()` 同步写完后）发出，且**只有 `SaveError` 变了才发**（成功且没报错的重复保存不刷顶栏）；订阅方仍照旧 `InvokeAsync` 以防将来有后台写者。
`StartupPipeline.Changed` 理论上也是后台线程，但**没有任何组件订阅它**；真要订就照同样的规矩来。

### 19.2 存储（谁写、什么格式、原子吗）

| 文件 | 写者 | 格式 / 版本 | 原子写 | 失败时 |
|---|---|---|---|---|
| `data/imports/index.json` | `AssetRegistry`（导入/注销/恢复时；写盘走 `AtomicFile`） | JSON，`version` + `assets[]`（id / name / number / **fp=sha256** / material / source） | ✅ `AtomicFile` | 读不了：先备份 `.corrupt-backup-<时间>.json` 再按空表；`version` 更高：备份 `.v<n>-backup-<时间>.json` 并只读（不写回） |
| `data/imports/<名>/` · `data/exports/<名>/` | `ImportCore` / `CrossSlotService` / `MeshWriteStore.WriteMesh` | 每件一个目录：`asset.json`（导出库多 `Kind` / `From`）+ natives / 壳 / prefab | ✅ 临时目录换入（`.tmp-…` → `.bak-…` → 正式名） | 失败回滚本次新建；删导出库那件即还原 |
| `data/edits.json` | `EditStore`（经 `WorkspaceState.SaveNow()`，同步立即整份写；落盘走 `AtomicFile`） | JSON `EditsPayload`，`version` 校验 + 备份（高版本不载入；坏 JSON 先备份成 `.corrupt-backup-*` 再当空表） | ✅ `AtomicFile` | `SaveError` → `tb-hint` 显示 `action.saveFailed`；`EditsWarning` → `action.editsNewer` / `action.editsCorrupt` |
| `data/npc-edits.json` | `NpcEditStore`（经 `NpcPresetState.ApplyCurrentNpc` / `RestoreCurrentNpc`；落盘走 `AtomicFile`） | JSON `NpcEditsPayload`（`version` + `savedAt` + `costumes`（npcId → 套 → 分类 → 样式名，null = 不穿）/ `hair`（npcId → 外观 → 发型，null = 无发型）/ `body`（npcId → 外观 → 滑块 → UI 值）） | ✅ `AtomicFile` | `SaveError` → 顶栏红并可重试；高版本只备份不载入、只读不写 |
| `settings.json` | `AppHost.UpdateSettings(...)`（唯一入口；写盘走 `AtomicFile`） | JSON，无版本号（`GameDir` / `MeshDir` / `LastStyleIndex` / `Lang` / `LoadMods` / `CrossEquipLock` / `FullOnly` / `MinimizeToTray` / `ModsDir` / `ModName`；读到残留字段即清掉） | ✅ `AtomicFile` | 只记日志 |
| `prefs.json` | `ViewerPrefs.Save`（POST `/api/prefs` → `MergeFrom`；JS 改 light 后固定 800ms 防抖 + `pagehide` keepalive；写盘走 `AtomicFile`） | JSON，`Version=1`（`Light` / `AnimName` / `AnimEnabled`；读到残留字段即清掉） | ✅ `AtomicFile` | 只记日志 |
| `favorites.json` | `FavoritesStore.Toggle`（写盘走 `AtomicFile`） | JSON，`Version=1` + `Items`（收藏键列表：`样式\|性别` / `npc:<id>#p{N}` / `mesh:<网格名>` / `anim:<动作集>#<motion名>`） | ✅ `AtomicFile` | 只记日志（读坏 → 空表；高版本 → 备份 + 本次只读不写） |
| `body-presets.json` | `BodyPresetStore.Add` / `Delete`（写盘走 `AtomicFile`） | JSON，`Version=1` + `Presets`（`Name` / `Gender` / `Mode` / `Values`（滑块 key → UI 值）） | ✅ `AtomicFile` | 只记日志（读坏 → 空表；高版本 → 备份 + 本次只读不写） |
| `data/dd2.list`（可选，用户手动放） | 无写入者（只读；`GameFiles` 优先用它） | 明文路径表 | — | 回退游戏目录 → 内置 gz |
| `data/rsz_template.json` | `BundledGz.EnsureExtracted`（`PfbBuilder.TemplatePath` 触发；首次用到时从内置 gz 解出来，之后直接用） | REE-Lib 类型库 JSON（≈49 MB，**离线**，不联网不读 CC 那份） | ✅ `AtomicFile` | 没有内置 gz 就返回 null，调用方报 `pfb_library_missing` |
| `res/paths/dd2.list.gz` | **随包静态资产**（`--dump-paths` 生成） | gzip 路径表 | — | 没有就用 pak 内 MANIFEST |
| `data/material-index.json` / `motlist-compat.json` | `MaterialIndex` / `MotlistCompat` | JSON 缓存（材质索引签名 = 解析规则版本 + mdf 数 + pak 文件名；`Reset()` 只清内存不删缓存） | — | 重建即可（未命中约 3.3s） |
| `data/webview2/**` | WebView2（Chromium） | Chromium 缓存 | — | `PruneIfLarge()` 超 150 MB 清理 |
| `docs/data-registry.sqlite` | 探针脚本 → 生成链路 | SQLite / JSON | — | 生成物，**勿手改**；改完要重新 build |
| `wwwroot/data/body-sliders.json` | `tools/build-body-sliders-from-edittable.py`（输入 `res/probe/data/body-edittable/`） | JSON v2（`source_range`/`drives`/`ui2f`/`inheritBones`/`influence`/`scale_formula`/`gain`/`range`/`step`；**无 `label`**，滑块名在 `Language/*.json` `mq.slider.<key>`） | — | 生成物，**勿手改**；`--check` 验一致；改完要重新 build |

**结论**：三个「用户数据」文件（edits/settings/prefs）都是 C# 独占写 + `AtomicFile` 原子替换，JS 从不直接写文件。
**不保存（仅视图态，重开即丢）**：相机角度、假人六个槽当前穿了哪件、贴图缓存。新增「用户集合数据」（收藏之类）另起 exe 同级 `<name>.json`（不放 `data/` 缓存目录），照 `ViewerPrefs` 的做法：`Version` + 高版本只读 + 坏文件当空表 + `AtomicFile.WriteJson`。
原子写原先在六处各写一遍（edits / settings / prefs / 导出 JSON / 打包 zip / 解类型库），现在收口成 `Core/AtomicFile.cs` 一份，
`A13-atomic-write` 守着；JSON 格式也只有这三档（`JsonStyle.Readable` / `Compact` / `OmitNulls`）。新增存储时照这三条抄。

---

## 21. 架构守则与变更清单（增删改必读）

### 五条不变式

1. **状态只有一个 `AppState`**：UI 只发意图、读快照、只订 `Context.Changed`；旧 State 类只做薄视图，不再持有真值。**界面态的边界**：会漂移的会话判定都进 `AppState.Ui` 切片（三张列表筛选/搜索/排序/状态筛选、角色面板页签 / 体型预设名、字段面板主/子筛选、动作集/曲目/播放中/加载中、模态弹窗 `DialogKind`）；**纯瞬时交互留组件/JS**：滚动像素位置、搜索框未提交文字 `_searchDraft`、展开/折叠、拖拽中状态、悬停、弹窗内部选区/搜索/页签、动作 `_motions/_amps/_snap/_timeText` 缓存、相机手势与渲染循环。数据 / 配置真值（`WorkspaceState` / `NpcEditStore` / `NewAssetState` / `Favorites` / `BodyPresetStore` / `Settings` / `ViewerPrefs`）不进状态机，各自唯一真源、状态机只发命令。
2. **数据代次只有一条时序**：`LoadStarted → StylesChanged（数据管线内部）→ DataChanged（UI / AppState）`；缓存按 `LoadGeneration` / `DataVersion` 失效。
3. **落盘唯一入口**：编辑落盘走 `WorkspaceState.SaveNow()`，文件写入走 `AtomicFile`（`Write*` / `Commit` / `Discard` + `BackupText`）。
4. **业务门面不堆逻辑**：像 `NewAssetState` 一样按职责拆服务（Catalog / Import / Export / MeshWrite）；新文件按这一口径建门面。
5. **能机器查的边界就进 `ArchLint`**；不能机器查的约定写进本节，代码评审照清单走。

### 加功能前检查模板

| 问题 | 落在哪 / 怎么做 |
|---|---|
| 属于七块中的哪一块？是否跨层？ | 按 §2 的「改一个功能该动哪块」总表 |
| 要不要新 UI 状态？ | 新切片用 `AppState` partial：新 `AppChange` 位 + 版本号 + 快照 + `XxxDoc` 读数 + 命令；旧类只做薄视图 |
| 命令如何改值 / 提交？ | `using (_workspace.Silence())` 调 `WorkspaceState`，改完一次 `Commit`；不要一次操作多轮广播 |
| 要不要新事件？ | 优先复用 `Context.Changed` / `Host.DataChanged` / `L.Changed`；确实要新事件必须同时更新 §19.1 事件表，并在 `Dispose` 成对退订（A14） |
| 落盘怎么走？ | `SaveNow()` / `AtomicFile`；失败不能当成功（保留草稿与重试入口） |
| 新 UI 放什么组件？ | 列表类复用 `ListQueryState` / `ListPanelGate` / `ListSearchBox` / `ListCountFooter`；通用控件放 `Web/Components/Ui/` |
| 3D 预览规则放哪？ | 纯判定放 `Web/PreviewSceneBuilder.cs` / `PreviewSceneRules`；组件只留生命周期与 JS 调用 |
| 数据来自哪？ | 不猜：来自 pak / 探针 / `data-registry` / 现有记录，并在 `docs/data-registry` 留出处 |
| 要同步哪些文档？ | `docs/architecture.md`（目录树 / 事件表 / 存储表）、`docs/backlog.md`（完成项删掉）；测试 partial 名单同步 |
| 测试放哪？ | `src/DD2OutfitEditor.Tests/Program.*.cs`；落盘测试用 `AppPaths.UseDataDir` 临时目录；外部环境依赖用 `Skip` |
| 收尾怎么走？ | `bash tools/check.sh` 全绿 → `bash tools/release.sh` → 同提交更新文档 |

### 新增 AppState 切片步骤

1. `AppChange` 分配新位，`AppState` 加 `_xxxVersion` 与公开版本号。
2. 定义 `XxxSnapshot` 与 `XxxDoc` 只读读数；`AppSnapshot` 需要时挂上。
3. 新建 `AppState.Xxx.cs` partial（按职责可再拆），字段与命令都在这里；跨切片改动在同一个 `Commit` 里带多个 `AppChange` 位。
4. 命令内部静默 `WorkspaceState`，一次提交；`Commit` 递增版本、通知薄视图、只广播一次 `Changed`。
5. 旧状态类改薄视图，挂到 `AppState.XxxView`（如仍被旧消费方引用）。
6. `EditorContext` 增加只读读数与转发方法；界面组件只订 `Context.Changed`。
7. 在 `src/DD2OutfitEditor.Tests/Program.Context.cs` 增加断言：`xxx.*` 覆盖 app 事件次数、Workspace 静默、快照字段与边界（空选 / 清除 / 重建）。
8. 同步 `docs/architecture.md` 目录树 / 事件表与 `docs/backlog.md`。

---

## 20. 相关文档

**`docs/` 的现役文档**（索引与规则见 `docs/README.md`）：历史快照（旧任务单 / 审查 / 交接 / 审计 dump / 验收截图）
已清出仓库，需要时 `git log -- docs/archive` 翻，**别照着它们改代码**。

| 文件 | 内容 | 状态 |
|---|---|---|
| `docs/architecture.md` | 本文——唯一现役架构说明 | 现役 |
| `docs/data-registry.md` + `.sqlite` | 数据登记库（数值出处 + 可复算 SQL） | 现役 |
| `docs/THIRD-PARTY-NOTICES.md` | 三方许可（发布合规） | 现役 |
| `docs/ui-spec.md` | UI 规范（字号/间距/控件/气泡/边界） | 现役 |
| `docs/probe-manual.md` | 探针操作手册（装法 / 按键 / 产物 / 入库 / 生成数据） | 现役手册 |
| `docs/mesh-gid-split.md` | 网格分组（gid）拆分 / 合并手册（已实现的功能 + 两次实做读数 + 验收） | 现役手册 |
| `docs/mesh-components-tops_516_wb_f.txt` | `mesh-gid-split.md` §10 的附表（连通块 dump） | 附表 |
| `res/probe/README.md` | 目录说明，指向 `docs/probe-manual.md` | 指针 |
| `docs/README.md` | docs 索引：哪份现役、怎么加新文档 | 现役 |
