# DD2 Outfit Editor — UI 基准规则（现役；其中具体刻度/布局是**过渡期现状规格**，随下一轮 UI 大改整节重写）

本文把散在代码里的 UI 基准**汇总成一份可读的规则表**，每条都指回它的唯一出处。
**它不是取值来源**：取值仍然只有 `wwwroot/ui/tokens.css` 与 `wwwroot/ui/*.css`，
本文改错只是文档错，改代码不会跟着变。分工是：

- `docs/architecture.md` §7：**为什么**这么排（交互语义、跟随规则、坑）。
- 本文：**刻度是多少**（数字、档位、允许的例外、谁在守）。
- `Core/UiLint.cs` / `tools/ui-audit.js` / `Core/ArchLint.cs`：机器判据。

标注「尚未」的是写作时确认还没做的；标注「例外」的是**故意不套规则**、不算违规。

---

## 1. 版式基准

| 项 | 基准值 | 出处 |
|---|---|---|
| CSS 视口基准 | **1500 × 900 CSS px**，最小与默认都是它 | `Shell/MainWindow.cs` `MinCssW/MinCssH`、`DefaultCssW/DefaultCssH` |
| 尺寸单位 | 一律按 **DIP（96 DPI 逻辑像素）** 写死，句柄建好后 `Dip()` × DPI 换成物理像素 | 同上 `ApplyDpiLayout()` |
| 换算恒等式 | **CSS 视口 ≡ DIP 数值**（150% 缩放下 1500 CSS = 2250 物理） | 同上注释 |
| 窗口尺寸不记忆 | 每次打开都是 **1500×900 居中**（不恢复上次位置/尺寸/最大化，`settings.json` 不存窗口矩形） | `ApplyDpiLayout()`；`Core/Settings.cs` |
| 四栏默认比例 | `300fr 300fr 300fr 600fr`（1500 下 = 300 / 300 / 300 / 600；栏3 = 角色面板、栏4 = 3D） | `Web/Components/Pages/Home.razor` `.p1shell` |
| 四栏下限 | 栏1 **300** / 栏2 **300** / 栏3 **300** / 栏4（3D）**600** | `Web/Components/App.razor` `__dd2Cols` 的 `MIN` |
| 分隔条行为 | 三条；往右拖 = 左边那栏变宽（先吃右邻余量，右邻到下限继续向右吃，最后吃 3D 栏——3D 是余量池）；往左拖 = 左边变窄给右邻；窗口正好 1500 时都贴下限、拖不动；只点不拖不存宽度 | 同上 + `architecture.md` §7 |
| 分界条热区 | 宽 **7**，`right: -3`（跨在边框上，左右各 3 可抓） | `Home.razor` `.sp` |
| 标题栏 | 内容 **48** + 底部 1px 线 = 占位 **49**；`padding: 0 12`、`gap: 12` | `App.razor` `.titlebar` |
| 窗口键 | **48 × 48**（= 12 + 24 + 12，「顶天立地」），三颗贴成一组、右侧溢出到窗口边 | `App.razor` `.wbtn` |
| 品牌到按钮 | 12（gap）+ 12（`.brand` 的 `margin-right`）= **24** | `App.razor` `.brand` |
| 小屏兜底 | 工作区装不下 1500×900 → 最小尺寸降级并写 log，**基准只能让步**；页面侧四栏下限同比例降 | `ApplyDpiLayout()` + `__dd2Cols` `mins()` |
| 自证方式 | 落地后打日志 `Viewport: {w,h,dpr}` + `Columns: gridTemplateColumns` | `MainWindow.cs` `NavigationCompleted` |

> **唯一基准是 1500×900**。`MainWindow.cs` 里写明：WebView2 的 CSS px = 物理 px ÷ 缩放比，
> 任何按别的尺寸（如 1600×900）推出来的版式都要重算。

---

## 2. 高度档（控件尺寸）

| 档 | 值 | 用处 |
|---|---|---|
| `--h-sm` | **20** | 小号控件：`data-size="sm"` 的按钮 / 下拉 / 输入 |
| `--h-md` | **24** | 默认一切：按钮 / 下拉 / 输入 / 分段 / 行 / 字段行 |
| 无档 | 其他高度 | **不允许**。需要更高就用上下 padding 撑，不声明 `height` |

**「文字按钮」统一规格**（`tools/ui-audit.js` 的判据之一，按按钮属于哪种控件分别量）：

```
.ui-btn                高 24 / 左右内边距 6 / 上下 0（字垂直居中）/ 字号 12 / 圆角 5
.ui-btn[data-size=sm]  高 20（其余同上）
.ui-seg > button       高 24 / 左右 6 / 上下 0 / 字号 12（圆角归外框，不查）
.ui-seg--fill > button min-height 24 / 左右 6 / 上下 3 / 字号 12（单行，超宽省略 + 气泡全文）
.gatebox button        高 32 / 左右 6 / 上下 0 / 字号 12 / 圆角 6（闸门卡自己的规格）
.lp-fgrid 格子里的 button  高 24 / 左右 6 / 上下 0 / 字号 12 / 圆角 0（左栏筛选 3×2 满铺格子：直角、不留缝）
其它 button            按 .ui-btn 规格量（.tb-btn / .mq-npc-pick 等历史类名）；类名统一归 UiLint 管
```

例外清单（脚本 `EXCEPTIONS`，别当违规）：`wbtn`（窗口键 48×48）、`arrow`（列表展开箭头）、`ui-x`（纯图标关闭键）；
另加两条自动豁免：**无文字的图标键**不套文字按钮规格；**不可见的按钮**（浮层关着、`getBoundingClientRect()` 宽或高 0）不量。

**按钮 / 标题只许单行：不折行、不越界、超宽省略 + 气泡给全文**（`.ui-btn` / `.ui-seg > button` / `.ui-seg--fill > button` / `.ui-seg--grid3 > button` / `.bp-btn` / `.tb-btn` / `.fe-viewseg-btn` / `.gatebox button` / `.lp-title` / `.ui-select-label`）：`white-space:nowrap; overflow:hidden; text-overflow:ellipsis; max-width:100%`（grid/flex 子项补 `min-width:0`）。`text-overflow` 在 `inline-flex` 上不生效（实测）→ 这些一律 `display:block` + `line-height` 居中。被裁掉的元素悬停自动弹气泡给全文（`App.razor` 气泡脚本判 `scrollWidth > clientWidth`，不用另写 `data-tip`；宿主自带 `data-tip` 的另起一行附全文）。

> 已进门槛：`tools/check.sh` **第 9 步**跑 `--ui-audit`（起离屏真窗口读 `getComputedStyle`）；没装 WebView2 / 已有 GUI 实例在跑时那步标 SKIP 不判红。
> 只覆盖 `button`，不覆盖 `select` / `input` / 行。行高与对齐在脚本注释里写明「暂不固化」（用户决定）。

---

## 3. 控件规格表

全部条目在 `wwwroot/ui/controls.css`（唯一实体），面板 `<style>` 不许复制。

| 控件 | 高 | 左右内边 | 圆角 | 字号 | 备注 |
|---|---|---|---|---|---|
| `.ui-select-btn` / `.ui-input` | 24 | 6 | 5 | 12 | 边框 1px `--line`，底 `--bg-2`；下拉 `padding-right: 18`（12+6）给自绘箭头；框宽按最宽候选撑住（`.ui-select-size`） |
| `.ui-select-pop`（下拉弹层） | 行盒 24、行距 6 | 上下左右 6 | 5 | 12 | 固定定位贴触发框下方 6（放不下翻上方 6）、与触发框等宽、左边对齐（靠边向内收）；列表 `max-height: calc(24×10 + 6×9)` = 294 → 弹层 **306**；>10 条候选首行固定搜索框（24+6 → **336**）；悬停 `--bg-hover`、当前项 `--accent-bg` + `--accent` 内描边；滚动走全局浮层滚动条（宽 12、不占布局）；`select.search` / `select.noMatch` 两条文案 |
| `.ui-btn` | 24 | 6 | 5 | 12 | 框用 `inset box-shadow` 1px，不占布局 |
| `.ui-btn[data-size=sm]` | 20 | 6 | 5 | 12 | — |
| `.ui-seg > button` | 24 | 6 | — | 12 | 外框圆角 5，段间 1px 用 `inset` 阴影分隔 |
| `.ui-seg--fill > button` | `min-height: 24` | 6 / 上下 3 | — | 12 | 单行不折行，超宽省略号，悬停气泡给全文 |
| `.ui-row` | `min-height: 24` | 3（上下 1） | 3 | 12 | 列表项 / 可选组件；`gap: 6` |
| `.ui-range`（滑块） | 面板定（`--h-range` 22） | — | — | — | 基础外观只有强调色 / 光标 / `box-sizing`；`margin` / 宽高 / `flex` 由面板按行布局写（`.vp-light-range` / `.mq-light` / `.mq-body .ui-range`）。`.ui-range--band`（体型页，UiSlider 传了 BandMin/BandMax）：轨道厚 `--h-track` 4、圆点 `--h-thumb` 12，轨道按 `--band-l`/`--band-r` 百分比分绿段 `--range-in`（游戏 UI 能拖的范围）与白段 `--range-out`（超出 UI 限值的可调段） |
| `.ui-field` | `min-height: 24` | 0 | — | 12 | 「标签 + 控件」一行；行距 `--sp-1` = **3**（**已知漂移**：CSS 注释写「行距 4 → 28」，代码是 3 → 27） |
| `.ui-q`（问号） | 14 × 14 | — | 50%（圆） | 12 | 提示气泡宽 260、`top: 18` |
| `.ui-badge` | 16 | 5 | 3 | 12 | — |
| `.ui-pane` | — | 12（四周） | 8 | 12 | `tight` = 6，`flat` = 0 |
| `.ui-modal` | — | — | 5 | 12 | 宽 `min(460, 100vw-40)`，高 ≤ 76vh |
| `.ui-modal-head` | 40 | 12 | — | 12 | 底部 1px 线 |
| `.ui-modal-foot` | — | 上 6 / 左右 12 | — | 12 | 顶部 1px 线；按钮间 12 |
| `.ui-x` | 24 × 24 | **0** | 5 | 12 | 纯图标键，不吃默认内边距 |
| `.lp-fgrid` 格内控件（`ui/filter-grid.css`） | 24 | 6 | **0** | 12 | 左栏三张列表的筛选区 3×2 满铺格子（第一行三格；第二行 搜索跨前两格 + 状态一格）：直角、不留缝，1px 线由栅格底色透出（1px padding 画外框 + 1px gap 画内线）；`.ui-select-btn` / `.ui-input` 在格内清零圆角与自带描边，悬停 / 打开 / 聚焦用 `--bg-hover` 底色反馈 |
| 滚动条 | 浮层 thumb 宽 **12** | — | — | — | 原生滚动条全站隐藏、不占布局；thumb 浮在 `.ovsb-layer` 上（fixed，离容器右边界 6），悬停热区 6px 带（离边界 3~9），最短高 44；口径以 `architecture.md` 统一浮层滚动条一节为准 |

---

## 4. 间距：五档 + 叠加算法

```
--sp-1  3    --sp-2  6    --sp-3  12    --sp-4  18    --sp-5  24
```

**只允许这五档。** 没有 4 / 8 / 16 / 20 / 32，也没有 7 / 14 之类的奇数档——想要 16 只能取 12 或 18。

**读法：本文与注释里说的「某处 12」，绝大多数是相邻两层相加，不是某一个属性写 12。**

| 现象写法 | 实际构成 |
|---|---|
| 「字到字 18」 | 行 `margin-bottom 6` + 行内 `padding 0 6` + 行内 `padding 0 6`，且 `line-height: 1`（字盒正好 12） |
| 「列边到内容 12」 | 列边距 12 → 内容 0；或 列边 12 → 行盒内 6 → 内层 6 |
| 「控件到编号 54」 | 行边距 12 + 行内 6 + 控件列 24 + 栅格 `gap 12` = 54（按钮 24×24，符号本体仍 14 居中） |
| 「标题落 18」 | 块 `padding-left 12` + 标题 `padding-left 6` |
| 「块间距 24」 | 栅格 `gap 12` + 元素 `margin-left 12` |

**上下不设内边距、由外层 padding 撑高度**（`.lp-count` 就是 `padding: 18` 撑出 24+36 的底栏，不声明 height）。
这条是为了让「看起来 12」和「量出来 12」一致——历史上写死 48 靠 padding 凑，量出来是 27/12 两种说法。

---

## 5. 行度量（同类行只有一处定义）

| 行 | 高 | 横排 | 竖向 | 唯一实体 |
|---|---|---|---|---|
| 列表行 `.lp-row`（编辑页左栏 + 批量两列共用） | 24 | 栅格 `var(--w-col-num) 1fr auto auto auto`（编号 40 固定 ｜ 名称 ｜ 徽标 ｜ 性别 ｜ 收藏星）、`gap 12`；`margin: 0 6 6 12`；`padding: 0 6`；圆角 5 | 行间 **6**，末行 0 | `ui/lists.css` |
| 批量行变体 `.lp-row.has-ctl` | 24 | 前插一列 **24**（复选框/箭头按钮盒 24，符号本体 14 居中），起点 18，编号落 **54**（模板被它覆盖成 `24px auto 1fr auto auto`） | 同上，只多这一列 | 同上 |
| 展开组件行 `.lp-drow`（样式列表展开区；`.lp-acc.open` = 装备行 + 网格行 同一个大框） | 24 | 与 `.lp-row` 同一栅格 / `gap 12` / `padding: 0 6`：`[AM]`/`[BD]`… 落编号列、网格名（`tops_003_am_f`…）落名称列、主/子（灰字，`.lp-drole`）落性别列、星落收藏列、徽标列放网格自己的「已改」（`.lp-edited`，同装备行）；大框 = `--bg-raise` 底 + `.lp-acc.open::after` 覆盖层 `inset --warn` 1px 金框（当前行 / 焦点框，同批量焦点框）+ 圆角（照 `.bp-cands` 候选框，不占布局）；组件区自己无框，框内装备行不叠 `.sel` 描边；收起时当前行 `.lp-acc > .lp-row.sel` 也是金框 | **行间 0**（无行距），悬停整行 `--bg-hover`、**不加描边**；整行可点（`cursor: pointer`，点 = 网格修改页绑定这张网格）；框内高亮行跟着当前项走：`.lp-row.sel`（装备行）或 `.lp-drow.sel`（网格行），同一个 `--accent-bg` 底色 | `ui/lists.css` |
| NPC 列表展开区装备行 `.np-eq`（`NpcItem`；套头 `.np-cost-head` 同一条 18 线） | 24 | 栅格 `auto minmax(0, 1fr) auto auto`：分类 ｜ 物品名（1fr） ｜ 徽标列（`编辑中` `.lp-draft` / `已修改` `.lp-edited`，在收藏星左边）｜ 收藏星 `.lp-star`；`gap 12`、`padding: 0 6`；**没有性别列、没有树状连接线**；收藏后名称金色 `.np-eq.fav .np-eq-name` | **行间 0**，悬停整行 `--bg-hover`；当前编辑行 `.np-eq.sel` = `--accent-bg` 底 | `ui/npc-preset.css` |
| 体型预设行 `.mq-presetbar`（角色面板体型页，四部位页签下） | 24 | 一个分段控件（外框 `inset 0 0 0 1px --line` + `--r-2` 圆角 + `--bg-1` 底，段间 1px `--line` 分隔线，无 gap）：栅格 `2fr 1fr 1fr` = 选择框（`UiSelect`，框内透明无自带描边）2fr + `新建` 1fr + `删除` 1fr 满铺 | 到四部位页签 6、到滑块 12；左右同页签块 12 | `MannequinPanel.razor` 内联 |
| 体型滑块行 `.mq-f`（角色面板 体型页） | 随内容 | 名字 + 数值框一行（`.mq-fhead`：字左 18、框右 12；`.mq-num` 高 20），下一行滑条 `.ui-range` 满宽；该性别没有的滑块（`body-sliders.json` 的 `genders` 不含该性别）整行加 `.off`：名字 / 数值框 `--fg-off`、数值框底 `--bg-0` + opacity .55、滑条 opacity .4，输入与滑条 `disabled` | 行间 12 | `MannequinPanel.razor` 内联 |
| 部位件行 `.pf-gitem`（字段面板 + 批量部件组共用） | 24 | `gap 6`、`padding: 0 6`；悬停 = 通用描边 `box-shadow: inset 0 0 0 1px var(--accent)`（不占位） | `margin-bottom 6`，末行 0 | `ui/parts.css` |
| 批量展开区 `.bp-acc` | 随内容 | 左右各让 12（右由 `.bp-list` 的 `margin-right` 给）；内层行/组让 6 | 行→材质 6、材质→组 6、组间 6；组列表最多 5 行（`calc(5*30px-6px)` = 144） | `ui/batch.css` |
| 组件候选弹层 `.bp-cand` | 24 | `gap 8`、`padding: 0 8`；弹层 `max-height: min(520px, 62vh)` | 行间以 `border-bottom 1px` 分隔 | 同上（**例外**：仍是裸 px，见 §9） |
| NPC 列表 `.mq-npc-row` | 24 | `padding: 0 6`、`gap 6`，ID 左 / 元信息右 | 浮层最多 10 行（`calc(24*10 + 6)`），内边 3 | `ui/controls.css` |
| NPC 编辑树 `.np-tree-row`（修改管理 NPC 栏 + 导出弹窗 NPC 列共用 `NpcEditTree`） | 24 | 父行 `编号 1fr ｜ 性别 auto`、`gap 12`、`padding: 0 6`、`margin: 0 12`；子行 `文字 1fr ｜ 收藏星 auto`、**缩进 12**（`padding-left: 6 + 12`）、灰字 `--fg-dim`、文字格式 `- 外观 · 科洛维丝` / `- 外观 · p2` / `- 防具 · 套装 N`；父行选中 = 底色 `--accent-bg`（修改管理 `.lp-list` 内另加 1px `--accent` 内描边）、部分选中 `.part` 只底色 | **父行与子行 0、子行之间 0、NPC 组之间 6**（`--sp-2`）；组末 0 | `ui/npc-edit-tree.css` |

**滚动条策略：全站浮层、一律不预留布局宽度。** 原生滚动条隐藏（`*::-webkit-scrollbar` 0 + `scrollbar-width: none`），
越界时内容**不挤压**；thumb 宽 `--w-sb: 12`，浮在容器右边界内侧 6px（占 6~18 带），
所以行内容右缘 18 正好贴 thumb 左缘。旧的「让出 6 + 10 槽 / `--w-dlg-sb 14` 占位 / `margin-right: 6` 挤压」
口径全部作废（详见 `architecture.md`「统一浮层滚动条」）。

**不许另造行度量**：批量两列不是新行，是 `.lp-row` 加 `.has-ctl`；批量部件组不是新行，是 `.pf-gitem`。
历史上另造过一次，结果两栏只差几个 px、永远对不齐。

---

## 6. 字号与颜色

字号**三档定死**（用户拍板，不加中间档）：

| 变量 | 值 | 语义 |
|---|---|---|
| `--fs-sm` | 12 | 次要（提示 / 计数 / 徽标） |
| `--fs-body` | 12 | 正文（**现在与 sm 同值，只保留语义名**） |
| `--fs-md` | 18 | 面板标题 / 分组标题 |
| `--fs-title` | 24 | 软件名，全项目只有标题栏用 |

字体：**全局等宽**。字族只住 `tokens.css` 的 `--font-ui` / `--font-mono`（都指向内置的 **Sarasa Mono SC** = 思源黑体中文 + Iosevka 英文；两份 woff2 在 `wwwroot/fonts/`，随 exe 嵌入，`@font-face` 在 `tokens.css`）；面板 `<style>` 里不许再写死字体栈（`Consolas, …` 一律 `var(--font-mono)`）。字重只用两档：**400 常规 + 700 粗体**（没有 500 / 600 档；`h3`/`b` 的默认 700 直接用 Bold 那份 woff2）。窗口三键的 `Segoe MDL2 Assets` 是图标字体，不算在内。

颜色按**语义层次**命名，不按色值命名；**UI 一律引用变量**——`#hex` / `rgba()` 只允许出现在 `tokens.css`（其余 `wwwroot/ui/*.css` 与面板 `<style>` 已清零，`UiLint` 的 `hardcoded-color` 基线已删）：

| 组 | 变量 | 规则 |
|---|---|---|
| 背景 | `--bg-0` 页底 / `--bg-1` 面板卡片 / `--bg-2` 输入控件 / `--bg-panel` 左右栏底（含栏3 角色面板）/ `--bg-panel-head` 面板头 / `--bg-raise` 浮层 | **全部 `#111513`**（用户拍板：非 3D 区域统一底色，不再分层——层次靠描边 / 阴影 / 文字；语义名保留）；`--bg-hover` `rgba(22,36,27,.5)` 是悬停反馈（= 高亮色 `#16241b` 的 50% 透明度，用户拍板），不算位置底色 |
| 3D | `--bg-3d` **`#000000`** | 3D 岛画布纯黑，`viewer/scene.js` 读这个变量（取不到退回 `#000`）；WinForms 壳 `MainWindow.BackColor` 同为 `#111513` |
| 遮罩 | `--scrim` `rgba(0,0,0,.55)` / `--scrim-strong` `rgba(10,12,16,.82)` / `--shadow-ink` `rgba(0,0,0,.55)`（投影里的黑）/ `--sel-bg` `#2f4a6b` | 弹窗 / 遮罩 / 投影 / 选区 |
| 线条 | `--line` / `--line-hi`（悬停）/ `--line-soft`（行间发丝线，比 `--line` 更弱） | — |
| 文字 | `--fg` **`#83c092`**（正文，用户拍板；前几轮改绿的字保持绿）/ `--fg-soft` / `--fg-dim` / `--fg-mute` / `--fg-off` / `--fg-icon` 全部 `#808080`（rgb(128,128,128)：原先没改绿的次级字统一） |
| 强调 | `--accent` **`#305c32`**（描边：focus / 选中边 / outline）/ `--accent-bg` **`#16241b`**（高亮：选中底）/ `--accent-bg-hi` `#3c4f31`（主按钮悬停底）/ `--accent-fg` `#83c092`（= 正文色） / `--link` `#808080`（链接 / 目标文字，统一字色） | 交互三件套（用户拍板）：描边 `#305c32` · 高亮 `#16241b` · 悬停 `--bg-hover` = `#16241b` 50% 透明度 |
| 状态 | `--warn` / `--warn-bg` / `--warn-line`（改动 / 提示）· `--danger` / `--danger-bg`（危险）· `--ok` / `--ok-bg` / `--ok-line`（已保存） | 危险项用**字色**不用底色 |
| 性别 | `--gender-f-fg/bg` / `--gender-m-fg/bg` | 列表行男女标记 |
| 杂项 | `--brand` / `--brand-glow`（标题栏圆点）· `--win-close-bg` / `--win-close-fg`（关闭键）· `--sb-thumb` / `--sb-thumb-hi`（全局滚动条） | — |

圆角三档：`--r-1` **3**（小控件 / 行内小块）、`--r-2` **5**（默认：按钮、下拉、行）、`--r-3` **8**（卡片 / 面板）。
禁用态统一 `--op-off: .5`。

---

## 7. 对话框尺寸链

| 弹窗 | 宽 | 结构 | 出处 |
|---|---|---|---|
| `UiModal`（确认弹窗，默认） | `min(460, 100vw - 40)` | 头 40（标题 + ✕）+ 体（滚动，padding 12）+ 底（上 6 / 左右 12） | `ui/controls.css` |
| 设置弹窗（`UiModal` `Size="sm"` + `CloseText`，无底栏） | `--w-dlg-sm` **300**（最高 600 / 76vh） | 标题行 `12|行盒24|12|1px` = 49，右上是 `.ui-btn`「关闭」代替 ✕；体 顶 18 / 底 12 / 左 12 + `margin-right 6` 让滚动槽；分类间 18、分类字盒 12、行间 6、行盒 24 | `tokens.css` + `ui/controls.css` + `SettingsDialog.razor` |
| 导出弹窗 | 两列 = `--w-dlg` × 2 = **600**（最高 600） | 头 `--h-dlg-head` 40 + 两列（各带 40 高列头：列名 / 计数 / 全选 / 全部·女·男）+ 列表 `--h-dlg-list` **306**（固定 10 行，不满也留位；左 = 装备行、右 = NPC 编辑树 `NpcEditTree`：编号父行 + 有改动的叶子，组间 6）+ 底部选项两行（包名 / 目录，行盒间隔 12、左 18 右 12）+ 底行（已选 N 项 + 三键） | `tokens.css` + `architecture.md` §9 |
| NPC 套装页 | 四栏同主界面 | 左栏 `NpcListPanel`（`.lp` 骨架：筛选行三段均分间距 12、底部 NPC 统计 + 修改计数）；中栏空着（`NpcPresetPanel` 已删），点展开区装备行才换成 `EditorPanel`；样式在 `wwwroot/ui/npc-preset.css`（`.np` 骨架 / 头三行已删，只剩左栏筛选行与角色面板克隆页签那套 `.np-row` / `.np-cfilters` / `.np-pick` / `.np-label`） | `npc-preset.css` + `architecture.md` §7 |
| 新增网格弹窗 | `--w-dlg-wide` **450** | 最高 600 | `tokens.css` |
| 网格修改·分组管理弹窗 | `--w-dlg-group` **300** | 最高 600 | `tokens.css` |
| 修改管理确认卡片 | `--w-dlg-wide` **450** | 纯文字，内容居中 | `EditManagerDialog.razor` |
| 批量替换确认 | `--w-dlg-batch` **600** | 最高 600 | `ui/batch.css` |
| 顶栏确认 | `--w-tb-modal` **450** | 纯文字，内容居中 | `TopBar.razor` |
| 启动闸门 | `--w-gate` **450** | 内容居中；最高 600 | `GateOverlay.razor` |

**导出弹窗右侧内容链**（现行口径，见 `architecture.md`「统一浮层滚动条」）：

```
行内容右缘 ─18─ 弹窗边界（其中 6~18 带是浮层 thumb 的可占据区，不占布局）
```

做法：不预留滚动条槽、不设 `margin-right` / `scrollbar-gutter`；原生滚动条隐藏，thumb 由 `ui/scrollbar.css` 的
`__dd2Scroll` 统一画在 `.ovsb-layer` 上（宽 12、离容器右边界 6）。旧的 `--w-dlg-sb` 14 占位方案已删。

---

## 8. 面板与命名

| 前缀 | 归属 | 文件 |
|---|---|---|
| `ui-` | 控件本体（只由 `Web/Components/Ui/*.razor` 使用） | `ui/controls.css` |
| `lp-` | 左栏 / 批量两列的**行** | `ui/lists.css` |
| `pf-` | 部位件行 | `ui/parts.css` |
| `bp-` | 批量两列 / 底栏 / 展开区 | `ui/batch.css` |
| `mq-` | 栏3 角色面板（假人卡片） | `MannequinPanel.razor`（组件内联）+ `ui/controls.css`（`.ui-seg.mq-gender` 等） |
| `tb-` / `wbtn` / `rsz` | 标题栏 / 窗口键 / 缩放热区 | `App.razor` |

状态词固定这几个，不新造：`.on`（选中）、`.sel`（列表选中）、`.hl`（当前焦点，描边）、`.ho`（点亮，悬停/3D 指向）、
`.chg`（有改动，琥珀字）、`.off`（禁用 / 淡化）、`.locked`（锁定）。
**选中用底色，焦点用描边，两者不混** —— 叠一起就分不清「选中」和「当前焦点」。

可选中按钮（页签 / 分段 / 开关，标 `ui-tog`，规则在 `ui/controls.css`）：**未选中灰字 `--fg-dim`，选中绿字 `--accent-fg`**
（选中仍是 `.on` 那套 `--accent-bg` 底 + `--accent` 描边）。`.ui-btn` 同理只给可选中那几颗标 `ui-tog`
（设置开关 / 角色行「编辑」）；纯动作按钮（全开 / 全关 / 默认 / 导出 / 还原 / 复位）不标，保持 `--fg`。
例外：导出弹窗的男/女分段保持性别色；样式列表标题行右侧的批量开关 `.ui-btn.batch-toggle`（只有样式列表显示 + 批量源面板保留退出入口，文案固定「批量替换」开关不改名）进入/退出同一金态 = 金框 `--warn` + 金字 `--warn` + 金底 `--warn-bg`；顶栏 MOD 分段 `.ui-seg.mme-seg`：未加载绿框绿底绿字，加载后（`.on`）金框金底金字，左 `MOD {n} 件`、右 `加载`/`卸载`；
NPC 候选行 `.mq-npc-row.on` 不变；
编辑页标题行收藏星 `.ui-star`（`controls.css`）：装备编辑 / 网格修改 / NPC 套装标题行名称右边，**按钮盒 24×24（`--h-md`）**，mask 图标 18（`--sp-4`）居中，金色 `--warn` + mask 图标（`star-off.svg` 空心 = 未收藏 / `star-on.svg` 实心 = 已收藏），贴右（`margin-left:auto` + 右 6 → 距面板边 18），点它切收藏（`Favorites.Toggle` / `ToggleMesh` / `ToggleNpc`），收藏后名称金色；
样式列表行收藏星 `.lp-star`（`ui/lists.css`）：性别列之后一列，金色 `--warn` + mask 图标（`star-off.svg` 空心 = 未收藏 / `star-on.svg` 实心 = 已收藏），点它只切收藏不选中行；样式行展开区里每个网格行末尾也有同一颗星（`mesh:<网格名>` 键）：收藏后网格名金色（`.lp-drow.fav .lp-name`），编辑页网格 / 子网格下拉候选置顶 + 金色（`Favorites.PinMeshes` + `SelectOption.Favorite`）；
收藏行名称金 `--warn`（编辑页/网格修改页/NPC 套装标题/左栏/NPC 候选中 `.fav`；无名称行保持斜体）；
`UiSelect` 收藏项：候选行 `.ui-select-row.fav` 与框里当前值 `.ui-select-label.fav` 金色 `--warn`（置顶由调用方 `FavoritesStore.Pin` 排好）；
字段面板布料开关的琥珀「改过」色已去掉（同未选中灰字 / 选中绿字）。

`<link>` 顺序固定，`tokens.css` 必须第一：`tokens → controls → parts → batch → lists → new-asset → npc`
（`Web/Components/App.razor`）。

---

## 9. 例外清单（故意不套规则，不算违规）

| 项 | 为什么 |
|---|---|
| `.wbtn` 48×48、`.arrow`、`.ui-x` | 窗口键 / 展开箭头 / 纯图标关闭键，尺寸由功能定 |
| 无文字的图标键 | 不套「文字按钮」规格（`ui-audit.js` 自动豁免） |
| 行高与对齐 | 脚本注释写明「暂不固化」（用户决定），逐屏定 |
| `wwwroot/ui/*.css` 里的裸 px | 跨面板共用样式不受 `UiLint` 棘轮约束（只扫 `Web/Components/**/*.razor` 的 `<style>`） |
| `--h-dlg-list` 306 | 实测值，不是档位；改了行数/行高要**重量**再改（滚动条宽度不再是变量，统一走 `ui/scrollbar.css` 的 12px 浮层口径） |

**已知存量（尚未迁移，别当新写法抄）**：`ui/batch.css` 的候选弹层还有裸 px
（`height: 24px`、`padding: 0 8px`、`border-radius: 6px`）；
`ui/controls.css` 还有徽标 `16px / 0 5px`、thumb `min-height: 44px`、`.ui-float-tip` 最大宽 `var(--w-tip)` = 260（宽按内容、高自动）、`.ui-q` 14×14（滚动条已统一为浮层 12px，见 `ui/scrollbar.css`）。
颜色字面量已清零：`tokens.css` 之外不再出现 `#hex` / `rgba()`。
**`UiLint` 基线已清零（0 条）**：`bare-*` / `px-size` / `px-font` / `px-spacing` / `hardcoded-color` 全为 0（`UiLint.allow` 只剩注释头）。

**token 角色由 ui-lint 守**：`stroke-color-in-text`（文字色里不许出现描边绿 `--accent` / `--line*` / `--ok-line` / `--sb-thumb*`，`.arrow` 箭头除外）与 `text-color-in-frame`（框线里不许出现文字绿 `--fg` / `--accent-fg` / `--ok`；灰 `--fg-dim` 不算）——扫 `wwwroot/ui/*.css` + 面板 `<style>`。口径：**字色只有一个绿 `--fg`；描边绿只上框线，绝不进 `color`**。
原先 18 条超五档的 `px-spacing` 已归并到五档：`2/4/5 → 3 或 6`、`8/10/14 → 6 或 12`、`16 → 18`、`26/28 → 24`、`-2 → -3`（`calc(-1 * var(--sp-1))`）。
`bare-*` 只查 Razor 标记区：`<style>` 里的 CSS 选择器（`input[type="range"]`）与 `<script>` 里 JS 拼的 HTML 不算违规。

**面板级尺寸 token**（`tokens.css` 的「面板级尺寸」段，实测值不是档位）：
`--h-range` 22（滑块）· `--w-split` 7（四栏分界热区）· `--w-grip` 6（窗口缩放热区）·
`--w-titlebtn` 48（窗口键 48×48）· `--w-drag-min` 80（标题栏拖动热区最小宽）· `--w-cask` 380（关闭询问卡片）·
`--w-tb-hint` 220 · `--w-tb-modal` 450 · `--w-gate` 450（闸门卡）· `--h-gate-btn` 32 · `--w-gate-btn-min` 100 · `--h-dlg-max` 600（所有弹窗最高）·
`--w-vp-gap` 40（弹窗离视口边）· `--w-vp-gap-gate` 32（闸门离视口边）· `--w-val` 48（角色面板数值框，可填数字）·
`--h-track` 4（体型滑块轨道厚）· `--h-thumb` 12（体型滑块圆点）·
`--w-mq-lab` 46（角色面板标签列）· `--h-xf-list` 258（字段分组列表最大高）· `--min-h-ab-hint` 16（底栏提示最小高）。

---

## 10. 谁在守这些规则

| 判据 | 守什么 | 门槛 |
|---|---|---|
| `Core/UiLint.cs`（12 条）+ `UiLint.allow` | 面板 `<style>` 里的裸 `<select>`/`<option>`/`range`/`checkbox`（只看 Razor 标记区）、`#RRGGBB`、px 间距 / 字号 / 尺寸、死样式、未定义类 | ✅ `check.sh` 第 4 步，**`over baseline` 必须 0**，基线只减不增；当前 0 条（`UiLint.allow` 只剩注释头），新增任何一条即红 |
| `tools/ui-audit.js` + `--ui-audit` | 文字按钮规格（§2 按 `.ui-btn` / `.ui-seg` / `.ui-seg--fill` / `.gatebox` 分类量），只在真程序里读 `getComputedStyle`；先等闸门关掉再审 | ✅ `check.sh` 第 9 步（可选步：没 WebView2 / 已有 GUI 实例在跑 / 超时 → SKIP 不判红；跑了就 `textBad:0`）；只覆盖 `button` |
| `Core/ArchLint.cs`（A1–A17） | 样式与判定的**归属**（不越层、不复制出口） | ✅ `check.sh` 第 5 步，必须 0 |
| `tools/ui-clean.mjs` + `tools/ui-clean.baseline` | UI 清理：`wwwroot/ui/*.css` 的死样式（补 `UiLint` 只查面板 `<style>` 的盲区）、没人引用的 `.razor` 组件、没人 import 的 JS `export`（含 `window.__dd2Island` 挂出去的） | ✅ `check.sh` 第 6 步，**`over baseline` 必须 0**，基线只减不增；初始存量 `dead-css` 8（`controls.css` 旧类）+ `unused-export` 23；迁 UI 时每批清一点、再 `--write-baseline` 收紧 |
| `MainWindow.cs` 的视口日志 + `ui-audit` 的离屏窗口 | 版式基准真成立（不靠截图） | 人工看 `logs/app.log` |
| `tools/doc_lint.py` | 现役文档点名的路径存在（architecture / README / probe-manual / mesh-gid-split / ui-spec；生成物不扫） | ✅ `check.sh` 第 7 步 |
| `tools/registry.py verify` | `data-registry.sqlite` 自检（sliders 与生成物一致、joint_hash、空名、重复、obs 出处） | ✅ `check.sh` 第 8 步（`--allow-missing-dataset`） |

`UiLint` 扫不到的东西（口径漂移、签名/默认值、数量类陈述）按 `architecture.md` §16.1 的办法人工对读。

**怎么量**：一律 `getBoundingClientRect()` 相对栏左边量，**不看截图**判断。
WebView2 的 CSS px = 物理 px ÷ 缩放比，缩放 125% 时目测必然偏。

---

## 11. 改一条基准的流程

1. 改 `wwwroot/ui/tokens.css`（值）或 `wwwroot/ui/*.css`（唯一实体），**不在面板 `<style>` 里写第二份**。
2. `bash tools/check.sh` → 9 步全绿（ui-lint `over baseline: 0`、arch `0`、ui-clean `over baseline: 0`、doc-lint 过、registry verify 过、ui-audit `textBad:0` 或标注 SKIP）。
3. 动了版式 / 行度量 / 交互语义 → 同步 `architecture.md` §7（那里是「为什么」）。
4. 动了刻度 / 档位 / 例外 → 同步本文。
5. 新增一条机器规则：`Core/UiLint.cs` 加规则 + 本文 §10 加一行；新增架构边界：`Core/ArchLint.cs` + `architecture.md` §16.2。

---

## 12. 尚未（写在这里，避免误以为已覆盖）

- **第 9 步是会跳过的门槛**：`--ui-audit` 要真 WebView2 离屏窗口（约 10s）；没 WebView2、已有 GUI 实例在跑、或没有交互桌面时会标 SKIP——CI 上等于没跑。
- **没有覆盖的控件**：`ui-audit` 不测 `select` / `input` / `.ui-row` 行（`.ui-seg` 的按钮已覆盖）；`UiLint` 不扫 `wwwroot/ui/*.css`。
- **没有固化的量**：面板头高、页签高、部位件行的跳转位移、中栏各分组的竖向节奏——仍按「逐屏定」处理。
- **没有本文的自检**：`doc_lint` 只扫 `architecture.md`；本文的路径靠人工。
