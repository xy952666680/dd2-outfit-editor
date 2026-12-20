# docs 索引

改代码只信这四份现役（`architecture` / `data-registry` / `THIRD-PARTY-NOTICES` / `ui-spec`）；另有两份**操作手册**
（`probe-manual` 探针、`mesh-gid-split` gid 拆组）和一份附表。历史快照（旧任务单 / 审查 / 交接 / 审计 dump / 验收截图）
2026-12-21 已清出仓库：要翻的话 `git log -- docs/archive`，别再把这类一次性文件放回来。

**操作是操作，数据是数据**：手册只写「怎么做」；结论 / 数值 / 映射只进 `data-registry.sqlite`
（`observations` 每条带可复算 SQL），不写进手册。

## 现役（要同步维护）

| 文件 | 作用 | 维护方式 |
|---|---|---|
| `architecture.md` | 唯一现役架构说明：七块边界、契约、坑、A1–A17 规则表 | **改代码同一个提交里改它**；`tools/doc_lint.py` 会拦「点名的路径不存在」 |
| `data-registry.md` + `data-registry.sqlite` | 数据登记库：每个数值 / 滑块的出处、探针记录、可复算的 SQL | 探针产出新数据时 `python tools/registry.py import <json>` 入库；**md 是生成物**（`sync-docs`）别手改；`wwwroot/data/*-sliders.json` 也是生成物 |
| `THIRD-PARTY-NOTICES.md` | 第三方组件与数据来源（发布合规） | 加依赖时补一行 |
| `ui-spec.md` | UI 规范：字号 / 间距 / 控件 / 悬停气泡 / 布局边界 | 改样式规范时同步 |
| `probe-manual.md` | 探针操作手册：装探针、按键、抓什么、产物在哪、**怎么入库**（`tools/registry.py`）、生成编辑器数据 | 改探针 / 入库流程时同步；**数值和结论不进手册**，一律入库 |
| `mesh-gid-split.md` | 网格分组（gid）拆分 / 合并手册：概念、`.mesh` 数据事实、四种改法 + 参考代码、两次实做读数、验收、善后、待做功能的落点 | 做「拆组功能」时照它实现并同步 |
| `mesh-components-tops_516_wb_f.txt` | `mesh-gid-split.md` §10 的附表：`tops_516_wb_f` 全量连通块 dump | 档案附表，不维护 |

## 往 docs 里加新文件时

1. **改代码要同步维护、`doc_lint` 会扫的** → 放顶层，并加进上面这张表。
2. **一次性任务单 / 审查 / 交接 / 数据 dump** → 不进仓库（留在本地或你的个人笔记里）；确实要留就写在提交信息里。
3. **结论有长期价值** → 先把结论写进 `architecture.md`（或 `data-registry` / 手册），别让「唯一记着某条事实」的文档躺在没人读的目录里。
