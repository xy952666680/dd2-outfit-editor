# docs 索引

改代码只信这四份现役（`architecture` / `data-registry` / `THIRD-PARTY-NOTICES` / `ui-spec`）；另有两份**操作手册**
（`probe-manual` 探针、`mesh-gid-split` gid 拆组）、一份附表，以及待办清单 `backlog.md`（只列未收尾/可优化项，完成即删）。历史快照（旧任务单 / 审查 / 交接 / 审计 dump / 验收截图）
已清出仓库：要翻的话 `git log -- docs/archive`，别再把这类一次性文件放回来。

**操作是操作，数据是数据**：数值 / 结论 / 映射全仓只存一份，住 `data-registry.sqlite`（`observations` 每条带可复算 SQL / 说明）或生成链产物；手册与架构文档**只写怎么做 + 指针**，不抄数值、不再新增口径（引用写成「见 `data-registry` 的 xxx 表/条目」）。

**冲突一律查现行代码**：文档 / 数据与代码不一致时，以现行代码为准，把文档与 `data-registry` 改到与代码一致（工具迭代了数据就要跟着迭代，不能拿旧数据当依据）。**每次迭代同一提交同步改文档和库**：改代码 → 同提交改 `architecture.md` / `ui-spec.md`；改数据或生成链 → 重跑 `registry.py import*` / `sync-docs`（`check.sh` 第 8 步 `registry.py verify` 拦陈旧）。

## 现役（要同步维护）

| 文件 | 作用 | 维护方式 |
|---|---|---|
| `architecture.md` | 唯一现役架构说明：七块边界、规则表（A1–A19）、架构守则与变更清单（§21） | **改代码同一个提交里改它**；`tools/doc_lint.py` 会拦「点名的路径不存在」 |
| `data-registry.md` + `data-registry.sqlite` | 数据登记库：每个数值 / 滑块的出处、探针记录、可复算的 SQL | 探针产出新数据时 `python tools/registry.py import <json>` 入库；滑块表由 `python tools/registry.py import-sliders` 从 `wwwroot/data/body-sliders.json`（生成器 `tools/build-body-sliders-from-edittable.py`）重建；`verify` 已进 `check.sh` 第 8 步；**md 是生成物**（`sync-docs`）别手改 |
| `THIRD-PARTY-NOTICES.md` | 第三方组件与数据来源（发布合规） | 加依赖时补一行 |
| `ui-spec.md` | UI 规范：字号 / 间距 / 控件 / 悬停气泡 / 布局边界 | 改样式规范时同步 |
| `probe-manual.md` | 探针操作手册：装探针、按键、抓什么、产物在哪、**怎么入库**（`tools/registry.py`）、生成编辑器数据 | 改探针 / 入库流程时同步；**数值和结论不进手册**，一律入库 |
| `mesh-gid-split.md` | 网格分组（gid）拆分 / 合并手册：概念、`.mesh` 数据事实、四种改法 + 参考代码、两次实做读数、验收、善后；功能已实现于 `MeshGroupSurgery` / `MeshGroupDraft` / `FileEditPanel` | 改 gid 手术时照它实现并同步 |
| `mesh-components-tops_516_wb_f.txt` | `mesh-gid-split.md` §10 的附表：`tops_516_wb_f` 全量连通块 dump | 档案附表，不维护 |
| `backlog.md` | 架构优化待办唯一清单（P1/P2/P3 + 明确不做）；完成项直接删 | 做架构优化时同步勾选/删除；结构与规则正文仍以 `architecture.md` 为准 |

## 往 docs 里加新文件时

1. **改代码要同步维护、`doc_lint` 会扫的** → 放顶层，并加进上面这张表。
2. **一次性任务单 / 审查 / 交接 / 数据 dump** → 不进仓库（留在本地或你的个人笔记里）；确实要留就写在提交信息里。
3. **结论有长期价值** → 先把结论写进 `architecture.md`（或 `data-registry` / 手册），别让「唯一记着某条事实」的文档躺在没人读的目录里。
