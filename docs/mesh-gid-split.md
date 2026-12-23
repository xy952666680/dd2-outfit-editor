# 网格分组（gid）拆分 / 合并 —— 手册

> 状态：**手工验证已通过 2 次（2026-12-15 / 12-16）**；手术核心已实现为 `Core/Editing/MeshGroupSurgery.cs`
> （`ReadTree` / `ValidatePlan` / `Apply`：整段缓冲重排，多 LOD 同规则，写后读回验三角形签名；离线对着
> `tops_007_am_f` 验过：拆 submesh + 跨组搬 submesh + 删空组，`12` 组、两 LOD 同步）。界面入口在「文件修改」页。
> 本文是这条线的唯一现役手册：概念、`.mesh` 数据事实、REE-Lib 写能力、两种改法 + 参考代码、两次实做读数、
> 验收手法、写回后的编辑器侧善后、以及做成功能时的落点与门禁。
> 现役结论的真身在 `docs/architecture.md` §8（网格 / 新增网格）；本文是它的展开。

## 1. 三个概念别混

```
gid（组号）      ← 文件里 MeshGroup.groupId，0–63，就是掩码位号（1UL << gid）；拆组的「目标单位」
 └─ submesh      ← 文件里一个绘制批次：自己的顶点段 + 索引段 + 1 个材质
     └─ 连通块   ← 算出来的：三角形沿「共用顶点」连起来的一团；不在文件里存
```

- **gid** = `.mesh` 里 `MeshGroup.groupId`（byte，0–63）= 样式掩码位号（`WorkspaceState.MaskBit` = `1UL << gid`）。
  gid 越界或超过 63 无意义。一个 gid 挂 1..N 个 submesh。
- **submesh** = 绘制批次：自己的顶点段 / 索引段 / 一个材质。不同 submesh 顶点不共享
  （索引是相对自己 submesh 起点的局部号，0..vertCount-1）。
- **连通块** = 按三角形共用顶点 union-find 算出的几何团，与文件结构无关：一个 submesh 可含很多块，**连通块不跨 submesh**。
  数法：对 `/api/mesh` 的每个 group（`v`/`i`，一 group = 一 submesh）在前端做 union-find；或临时代码用 `MeshReader.Export`。
- **submesh ≠ 连通块**：看到「Group 0 → Submesh 0,1,2」是「G0 挂了 3 个 submesh（3 种材质）」，不是「3 个连通块」。
  实例：`tops_516_wb_f` 的 G0 有 3 个 submesh（Cloth_7 / Cloth_1 / Cloth_2）但 **11 个连通块**（4 / 6 / 1），见 §8。
- 连通块天然是拆 submesh 的切法（按块归组，不用平面切）；要按坐标平面切也行（先看直方图有没有空带，跨线的三角形要 `throw`）。

## 2. 为什么会有这件事

「新增网格」流程（`NewAssetService.Build`）是把外部 `.mesh` **原样**收成四件套；`MeshReader.GroupIds` 只读文件里
已有的 gid（写进 `asset.json` 的 `Gids`），**一个字都不改文件**。要把一个分组拆成两个（或把几个合成一个），必须动
`.mesh` 里的 `MeshGroup` 表。两次需求：

1. `pants_9000_wl_f`：3 个 gid（0 腰、11 腿、20 零件）→ 5 个（腿、零件各按 x 正负左右拆开）。**只挪 submesh，不改几何**。
2. `tops_9004_wb_f`：gid 0 是一整块（上衣+下摆同一个 submesh）→ 拆成 上衣保持 0、下衣新号 30。**要拆几何**。

## 3. 数据事实（REE-Lib 0.8.2.0 实测 + 源码 `REE-Lib/OtherFiles/MeshFile.cs`）

- `.mesh`（DD2_V3，当前版本后缀 `.mesh.260421070`）是 `MeshData → LODs[] → MeshGroups[] → Submeshes[]`。
- `MeshGroup`：`groupId(byte)`、`submeshCount(byte)`、6 填充、`vertexCount(int)`、`indicesCount(int)`、然后逐个 submesh。
- `Submesh`（DD2_V3）：`materialIndex(ushort)`、`bufferIndex`、`uknByte`、`ukn1`、`indicesCount`、
  `facesIndexOffset`、`vertsIndexOffset`、`streamingOffset`、`streamingOffset2`、`ukn2`。
  **不存 `vertCount`**：读文件时按「下一个 submesh 的 `vertsIndexOffset`」差值算（组内最后一个 = `group.vertexCount` 推）。
  → 同一个组里 submesh 的顶点段必须**按列出顺序首尾相接**；跨组可以不相接。
- **索引是相对自己 submesh 起点的局部编号**（`0..vertCount-1`，实测 `main.Indices` 最大 = 2644）。
- **索引块按偶数长度对齐**：`PaddedIndexCount = indicesCount + (indicesCount % 2)`；下一个 submesh 的
  `facesIndexOffset` = 上一个 `facesIndexOffset + PaddedIndexCount`（实测 18 + 13479 + 1 = 13498 ✓）。
- 顶点缓冲是整份共享的逐顶点数组：`Positions`、`NormalsTangents`、`UV0`、`UV1`、`Weights`、`ExtraWeights`、
  `ShapeKeyWeights`（长度 = 全网格顶点数；`UV2/Colors/BlendShapeData` 可为空、`IntegerFaces` 可为 null）。
  索引缓冲是 `Faces`（`ushort[]`，null 时才是 `IntegerFaces`）。`MeshLOD` 有 `MeshGroups`、`VertexFormat` 等。
- 组顺序：原生文件按「首 submesh 的 `vertsIndexOffset`」升序排列（`pants_9000`：0→40→11→20→41 的 vOff 0/760/1945/3130/3353）。

## 4. REE-Lib 0.8.2 的写能力

- 旧笔记说 `MeshFile.SaveAs()` 是「字节回声」——**错的**。0.8.2.0 `BaseFile.SaveAs(path)` 走 `DoWrite`，是
  **真重序列化**。未改动的文件存出来逐字节相同只说明「写器是确定性的」。
- 判据必须用「改内存对象 → 存 → 读回看变化」：改 `MeshGroup.groupId` 11→40 → 文件**只差 1 字节**，读回 `0,40,20` ✓。
- 因此可以**增删 `MeshGroup`**（长文件、改偏移），不需要自己做二进制补丁：
  `new MeshGroup(lod.Buffer)` + 反射补 `internal Version` / `meshVertexOffset`；把 `Submesh` 挪进新组用
  `Submeshes.Clear()/AddRange()`（只读 `List` 的 getter）。
- 新增 submesh：`new Submesh(buf)` + 反射补 `internal Version`，其余 public 字段逐项抄/改。
- 写回前把 `MeshGroup` 按首 submesh 的 `vertsIndexOffset` 排序。
- 内存对象上的 `Submesh.vertCount` 是读入时算出来的字段，新建/修改后**要顺手补上**（写盘不靠它，但诊断/取 span 用）。
- 本仓库 `libs/REE-Lib.dll` 即 0.8.2.0（2296832 字节）。

## 5. 拆之前先取的读数

- `/api/mesh?name=<网格>` 或 `MeshReader.Export`：`materials`、`groups`（每条 = (gid, mat, verts, tris, bbox, 左右顶点数)）、`lodCount`。
- `lodCount > 1` 的网格（如 `tops_516_wb_f` 是 2）每个 LOD 的同名 gid 都要按同规则拆，否则近处新分组、远处旧分组。
- 新 gid：0–63 里没被本网格占用的号；优先挑该部位 `PartFlags.ALL` 本来就置位的（30/40/41 常见），
  这样 `-1` / `ALL` 掩码的样式行拆完直接可见。

## 6. 四种改法

| 拆法 | 什么时候用 | 动什么 |
|---|---|---|
| A. 搬 submesh 进别的组 | 左右/零件本来就是独立 submesh（`pants_9000` 3→5） | 只改 `MeshGroup` 结构，不碰缓冲（§7.1） |
| B. 按连通块拆 submesh | 同一 submesh 里有多块（`tops_9004` 上/下、`tops_516` 的 G0 任意分） | 顶点/索引重排（§7.2），**块是天然切法，不用平面** |
| C. 按坐标平面拆 | 一整块连通几何要在中间断开 | 同 B，但要断言三角形不跨平面（`y >= 1.20` 那次） |
| D. 合并组 | 把若干 submesh 归到同一 gid | 只改组结构（与 A 反向） |

「点连通块选择」= 在 3D 里对命中面做并查集，选中那一团；如果选中的块来自同一个 submesh → 走 B；
来自不同 submesh 各自整条 → 走 A。两者可以混在一次提交里。都经 `MeshFile.SaveAs` 写回。

- **A 只挪 submesh**：`new MeshGroup(lod.Buffer)`（反射抄 `internal Version` / `meshVertexOffset`）→ 把选中的
  `Submesh` 移进去 → `vertexCount = last.vertsIndexOffset − first.vertsIndexOffset + last.vertCount`、
  `indicesCount = Σ sub.indicesCount` → 组按首 submesh 的 `vertsIndexOffset` 排序。几何缓冲逐字节不动。
- **B 拆一个 submesh**：顶点段内按 `order = A ++ B` 重排 7 个逐顶点数组（`Positions/NormalsTangents/UV0/UV1/Weights/ExtraWeights/ShapeKeyWeights`，
  长度 0 的跳过），索引块内 `A 面 ++ pad ++ B 面` 并把索引重映射为各自局部号（`newLocal[old] - baseLocal`），新建 submesh（抄字段 + 反射 `Version`）。
  **索引块按偶数对齐**：`pad = ic % 2`，第二块起点 `fOff + ic1 + pad`；pad 写错会静默错位（结构合法、三角形错乱）。

### 6.1 参考实现要点

```csharp
// 读：var mf = new MeshFile(new FileHandler(path)); mf.Read();
// lod = mf.MeshData.LODs[0]; groups = lod.MeshGroups; buf = mf.MeshBuffer;
// 写：mf.SaveAs(outPath);   // 真重序列化
// 反射补内部字段：
var f = typeof(MeshGroup).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
    .Where(x => x.Name is "Version" or "meshVertexOffset");
foreach (var x in f) x.SetValue(newGroup, x.GetValue(donor));
```

- 拆顶点段：`for n: copy[vOff+n] = arr[vOff + order[n]]`（7 个数组同一 `order`）；
- 索引重排：先收集 `upTris`/`loTris`（旧局部号），再写回 `newLocal[old] − baseLocal`，**别忘 pad**：
  `loStart = fOff + upCount + (upCount % 2)`，`faces[fOff + upCount] = 0`；
- 只挪组（§7.1 那种）：把 `Submeshes` 整条挪进新 `MeshGroup`，按上面的公式算 `vertexCount/indicesCount`，不用动缓冲；
- 改完读回：用 §7.3 的四条验收。

## 7. 两次实做记录（可照抄的读数）

备份目录：`data\backups\mesh-split\`（程序目录下；`*_*.orig` 是拆前原件）。

### 7.1 `pants_9000_wl_f`（3 → 5 组，只挪 submesh，不改几何）

- 原：`gid {0,11,20}`；`gid 0`=7 个 submesh（6 个 4v/2t 占位片 + 736v/926t 主件，y 0.85–1.07）；
  `gid 11`=4 个子网格（+X 腿 Cloth 824v/1539t + Leather 361v/377t；−X 腿同）；
  `gid 20`=2 个（±X 零件 223v/232t）。合计 5234 三角、3576 顶点、6 材质、203 骨、`lodCount=1`。
- 做法：`gid 11` 的 +X 两条 submesh 挪到新组 40；`gid 20` 的 +X 一条挪到新组 41；
  `vertexCount = last.vertsIndexOffset − first.vertsIndexOffset + last.vertCount`（= 1185 / 1185 / 223 / 223），
  `indicesCount = Σ sub.indicesCount`（= 5748 / 5748 / 696 / 696）；`gid 0` 不变；组按 vOff 排序。
- 结果：`gid {0,11,20,40,41}`：0=938t、40=+X 腿 1916t、11=−X 腿 1916t、20=−X 零件 232t、41=+X 零件 232t。
  文件 353104 → 353152 B（+48）；前 8 字节相同、**尾部 303274 字节逐字节相同**（几何缓冲没动）。
- 同步：`asset.json` 的 `Gids → [0,11,20,40,41]`；`index.json` 的 `fp` fe8a533e…→51582c4f…。

### 7.2 `tops_9004_wb_f`（G0 拆 上衣 0 / 下衣 30，需要拆几何）

- 原：`gid {0,11,13,21,23}`；`gid 0` = 3 个占位片（4v/2t，材质 0/1/2，x≈0，y≈1.055）+ **主件 2645v/4493t**
  （材质 2 `wb_012_0_0_Leather_mat`，x ±0.149，y 0.845–1.544，覆盖整件）。主件按连通块分成 15 块：
  下半 4 块（y 0.845–1.165，2620t），上半 11 块（y 1.271–1.544，1873t）——y 1.165→1.271 是天然空带，
  **切在 y = 1.20 不切穿任何连通块**（程序里逐三角形断言三顶点同侧，跨线就抛）。
- 做法（同一次写盘内完成）：
  1. 顶点按 `y >= 1.20` 分两段，`order = upper ++ lower`，`newLocal[old] = 新局部号`；
  2. 顶点段内 7 个逐顶点数组按 `order` 重排（同一 span 内，长度不变）；
  3. 索引块内重排：上衣 5619 个索引在 `fOff`、**1 个 0 填充位**、下衣 7860 个索引在 `fOff + 5619 + 1`；
     索引值重映射：上衣 `newLocal[old]`，下衣 `newLocal[old] − 1161`（各以自己的顶点段为 0）；
  4. 主件 `indicesCount` 改 5619；新 submesh（抄主件各字段）`vertsIndexOffset = vOff + 1161`、
     `facesIndexOffset = fOff + 5619 + 1`、`indicesCount = 7860`；新组 `gid 30`、`vertexCount = 1484`；
     `gid 0` 的 `vertexCount = 12 + 1161 = 1173`、`indicesCount = 6×3 + 5619 = 5637`；
  5. 组插在 `gid 0` 后面。
- 结果：`gid {0,11,13,21,23,30}`：0 = 3 占位片 + 上衣 1161v/1873t（y 1.271–1.544）；30 = 下衣 1484v/2620t
  （y 0.845–1.165）；11/13/21/23 不变。总 8038 三角、4878 顶点、3 材质。文件 470400 → 470448 B。
- 同步：`asset.json` `Gids` 加 30；`index.json` `fp` 89187172…→9337e3a7…。

### 7.3 不变的验收手法（两次都靠它抓住错）

- **三角形位置签名多重集**：每条三角形三个顶点坐标排序后拼串，`Dictionary<string,int>` 计数，对比原件 vs 新件；
  `diffKeys=0` 才算几何零改动。（第一次漏 pad 错位就是它抓出来的：4866 条差 → 修 → 0 条。）
- 顶点位置多重集对比（原主件 span vs 新两段）：`diffKeys=0`。
- 用编辑器自己的 `MeshReader`（`/api/mesh` 同一份）读回：`gids`、每组 `verts/tris/材质/x-y 范围`。
- 用 `MeshFile` 再读回一遍：组数、`indicesCount/3`、`matNames` 数、`lodCount`、总三角。

## 8. 写回后的编辑器侧善后（每件都要做，否则用户看不到或打包失败）

1. 备份原件到 `data/backups/mesh-split/`（别放回 `natives/` 里，打包会捡进去）。
2. `.mesh` 本体（`data/imports/<name>/natives/...`）。
3. `data/imports/<name>/asset.json` 的 `Gids` 加上新 gid（`NewAssetService` 导入时记的；用于清单/UI）。
   目前是「导入时算一次」，外部改网格后它不会自己变 → 手工同步，或后面由拆组功能写。
4. `data/imports/index.json` 里该资产行的 `fp` = 新网格 sha256（`AssetRegistry.FingerprintOf`）。
   **不改 → `NewAssetState.Pack` 回 `asset_stale`（"content changed since import"）**。
5. 掩码位：`-1` / `ALL` 掩码一般已含 30/40/41（`PantsWlPartFlags.ALL = 3462176331720048639` 含 40/41/30 位）；
   手工掩码要补 `1<<newGid`，否则新组默认不显示。**做成功能时必须自动把新 gid 的位补进当前样式的掩码**。
6. 让用户**关掉重开编辑器**（单实例 + 会话/页面缓存旧网格；第二个实例会被挡回、只把老窗口提到前面）。
7. 用户在 mod 导出的 JSON 里自带 `_XxxPartsEnable` 时，那串也同理要补位。

## 9. 做成软件功能的既定方案（待做）

用户口径（2026-12-16）：「手选、选组、自动写、自动分」。可行性已验证（§7）。推荐交互不是「刷顶点」，而是：

1. **点连通块**（主）：3D 岛里 `Raycaster` 命中面 → `faceIndex` → union-find 连通块（用 `/api/mesh` 的
   `v`/`i` 前端算）→ 整块选中高亮；Shift 加选、Esc 取消。
2. **按坐标平面切**（备）：弹窗填阈值（如 `y ≥ 1.20`），后端用两次的做法切（跨块/跨面即报错，不静默切坏）。

落点：

| 层 | 工作 |
|---|---|
| `Core/Editing/MeshGroupSplit.cs`（新，纯函数） | 输入 `mesh bytes + path + 规则（每块→目标 gid 或平面切）` → 输出 `new bytes + 新 Gids + 读数`；含拆分、合并（把若干 submesh 归到同一组）两个操作。配方照 §7.2。 |
| `ApiServer` | `POST /api/mesh/split`：写前备份、写后回 `Gids/vertexCount/indicesCount/tris`；顺手改 `asset.json`+`index.json` fp。 |
| `island/preview-island.js` | 「拆组选择模式」：选连通块、高亮、选区摘要（顶点/三角/y-x 范围）→ 回调给面板。 |
| `PartFields` 分组区 | 「拆分组…」按钮 + 小弹窗（选区摘要、目标 gid：现有空号/新建号自动取未用最小号、平面切开关）；完成后刷新 gid 列表；**自动置新 gid 掩码位**。 |
| 门禁 | Core 纯函数测试：合成网格 round-trip（拆→合还原几何签名一致）；`docs/architecture.md` 补条目。 |

边界：**多 LOD / shadow**（`lodCount>1` 时每个 LOD 的同名 gid 都要同样规则各做一遍；LODk 的 submesh **不能按下标配 LOD0**：
实测 `tops_621_bd_f` LOD0 14 条 / LOD1 13 条（Group 20 的扣子小件粗模删掉了，Group 0 两条顺序还反了），抽样 162 张双 LOD 装备网格里
46 张条数不同、28 张条数相同但组内顺序不同、1 张（`tops_042_bd_f`）同一 submesh 的 materialIndex 在两个 LOD 不同（材质名表相同）——
所以按 `MatchLodSubmeshes` 在**同 gid 内按几何**（包围盒中心 + 对角线长）配对，粗模没有的那条在本 LOD 不给几何，
粗模比 LOD0 多或出现 LOD0 没有的组号才拒写 `lod_submesh_unmatched`）；同一个 submesh 内跨平面连通块 → 报错而不是切；
合并组顺手做；游戏内还没实测（REE-Lib 读写 + 编辑器读回通过）。

工作量：约 1–2 天（Core 半天 + API/选区交互 + 弹窗/掩码）；可分两期：先「连通块点击」+ 新 gid，后加平面切与合并。

## 10. 实例：`tops_516_wb_f`（vanilla，`lodCount=2`，885520 B，12 材质，9 组 15 个 submesh 共 59 个连通块）

全量 dump（每块 verts/tris/y-x 范围）：`docs/mesh-components-tops_516_wb_f.txt`（用 `MeshReader.Export` 同一份数据算的）。汇总：

| gid | submesh（材质） | 顶点/三角 | 连通块 | 备注（最大块） |
|---|---|---|---|---|
| 0 | mat0 Cloth_7 | 132 / 180 | 4 | 36v/50t 等 4 小片（y≈1.28 领口小块） |
| 0 | mat1 Cloth_1 | 1344 / 2334 | 6 | 623v/1126t、528v/965t 两主片；另有 89/36/36/32 |
| 0 | mat2 Cloth_2 | 137 / 222 | 1 | 137v/222t |
| 1 | mat3 Cloth_3 | 574 / 1036 | 2 | 515v/959t + 59v/77t |
| 30 | mat4 Cloth_5 | 2257 / 4320 | 1 | 整条下摆（y 0.128–1.209） |
| 40 | mat5 Cloth_9 | 384 / 630 | 1 | |
| 40 | mat6 Cloth_6 | 448 / 756 | 1 | |
| 50 | mat7 Embroidery_01 | 208 / 220 | 9 | 66/64/57 tris 绣片 + 6 个 1–2 三角碎点 |
| 51 | mat8 Cloth | 336 / 504 | 6 | 77/77/63/42/42/35 六片（y 1.304–1.410，左右成对） |
| 51 | mat9 Fur | 735 / 1202 | 2 | 435v/734t + 300v/468t |
| 60 | mat10 Cloth_4 | 730 / 1142 | 7 | 320v/566t 等 |
| 61 | mat0 Cloth_7 | 773 / 1150 | 15 | 126v/204t …… 碎带（腰侧） |
| 61 | mat11 Cloth_8 | 58 / 64 | 2 | 29v/32t ×2（左右各一） |
| 61 | mat1 Cloth_1 | 1564 / 2979 | 1 | 整片（y 0.459–1.208） |
| 62 | mat7 Embroidery_01 | 169 / 173 | 1 | |

→ G0 = 4+6+1 = **11 个连通块**（不是 3 个）。`lodCount=2`：**拆这件必须把 LOD1 的同名 gid 也按同一规则拆**，
否则近看新组、远看回旧组。

## 11. 一次性 console 验算与 API 小坑（踩过的）

- 临时工程输出目录指到 `src/DD2OutfitEditor/bin/Debug/net10.0-windows/` 最省事；
  引用 `DD2OutfitEditor.dll` / `REE-Lib.dll` 时**不要设 `<Private>false</Private>`**——那样写不进 `*.deps.json`，
  运行时报 `Could not load file or assembly ...`。
- `dotnet` 缺 SDK：`export DOTNET_ROOT="$HOME/.dotnet"; export PATH="$DOTNET_ROOT:$PATH"`。
- Debug bin 的 `settings.json` 可能被改名/删掉 → `GameDir` 改从正式版程序目录（桌面那份）的 `settings.json` 取。
- `/api/tex` 的 `info`/`mips` 是 `bool?`/`int?`：`info` 传 `true`，传 `1` 会被绑定拒成 `400` 空 body（不是找不到贴图）。
- 用完把 `meshdump.*` / `meshcomp.*` 等散件从 bin 里删掉，别留在工作区。
