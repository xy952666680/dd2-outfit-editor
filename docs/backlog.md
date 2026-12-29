# 架构优化待办（Backlog）

> 现役待办唯一清单：结构正文与规则见 `docs/architecture.md`；这里只列「还没收完 / 还能优化」的项，完成即删，不在别处重复记。

## P1 低风险收尾

- [ ] `NpcTable` 增加载入版本号；`AppState.NpcDoc.OnTableLoaded` 在 `DataChanged` 下比对版本，表读取失败/旧表未变时跳过清理草稿与历史。
- [ ] 清理无人订阅的 `StartupPipeline.Changed`（或明确接给 `GateOverlay` 替换 1 秒轮询的一部分）。
- [ ] 清 `ui-clean` 存量：`dead-css=8` / `unused-export=22` 逐个确认后删除或收紧 `tools/ui-clean.baseline`。

## P2 结构优化

- [ ] 确认框统一：新增 `UiConfirm`（基于现有 `UiModal` 口径），先迁 `BatchPanel` 两处确认与 `EditManagerDialog` 一处确认；`NewAssetDialog` / `FileEditPanel` / `ExportDialog` 大弹窗不硬并 `UiModal`，保留各自布局壳。
- [ ] `ViewerPanel` 推送状态抽纯类 `PreviewPushState`（`_emptyRetries` / `_meshRetries` / `_builtKey` / `_cacheGeneration` / `_feGeometryVersion` 与状态流转），组件只留生命周期与 JS 调用；完成后可加 `ArchLint` 规则禁止组件再手写这些字段。
- [ ] `AppHost` 的 Probe 静态工具（`ProbeState` / `PrepareProbe` / `EnsureProbe` / `FreezeProbe` / `ClearProbeData` / `ReadProbeReport` 等）抽到独立 `ProbeSetup` 类型，领域根只留状态与管线。
- [ ] 补领域测试：`AssetCatalog` / `AssetImportService` / `ExportExecutor` / `MeshWriteStore` / `DialogFeedback` / `DataChanged` 时序（定稿在 `StylesChanged` 之后发）。

## P3 高风险 / 按需

- [ ] UI 大组件按子块拆分：`PartFields`、`App`、`FileEditPanel`、`MannequinPanel`（需浏览器回归，单批验）。
- [ ] `MotlistCompat` 静态事件/缓存生命周期并入 `AppHost` / 数据代次体系（目前 `AnimationPanel` 直接订阅 `MotlistCompat.Changed`）。
- [ ] 三张左栏列表是否继续抽公共行壳：当前只共享查询状态/虚拟列表/搜索/底栏，行模板与重建逻辑保持各自实现，不强行合并。

## 明确不做

- 不删 `WorkspaceState.Changed`：只保留给旧直调路径与测试验证 `Silence` 语义，`A18` 守 UI 不再订阅。
- 不为统一而把三种列表行模板合成一个组件。
