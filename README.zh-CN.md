# DD2 Outfit Editor

[English](README.md) | **简体中文**

本项目为纯AI项目，可能有很多BUG。作者啥也不懂，纯瞎几把搞。😛

《龙之信条 2》（Dragon's Dogma 2）的**装备 / 外观编辑器**：不用进游戏改内存，直接读你本机的游戏数据——在 3D 假人上预览、换网格和材质、改部件掩码、套 NPC 套装，最后导出成一个 Fluffy Mod Manager 能装的 zip。

让制作模组变得简单快乐，希望更多人能从制作模组中获得乐趣。💕

## 功能

- **样式列表**：全游戏 1813 条装备样式，按分类 / 部位 / 性别筛选，支持搜索。
- **3D 预览**：假人实时预览（左键旋转 · 滚轮缩放 · 右键平移），支持贴图开关、灯光、挂件物理。
- **改装备**：每件装备 6 个部位（上衣 / 下装 / 头盔 / 披风 / 面饰 / 内衣），可换网格、子网格、材质表、掩码分组。
- **材质**：候选按「与这块网格的配对次数」排序；可只看全命中（不会缺贴图）。
- **批量替换**：把所有引用 A 的样式批量换成 B（主件 / 子件都支持）。
- **NPC 套装**：按 NPC 一键套上他的整套穿着 + 发型。
- **新增网格**：导入自己的 `.mesh`（+ 材质 / 链 / 碰撞），随导出包自动带上资产与壳文件。
- **文件修改（网格分组）**：顶栏切到「文件修改」，中栏变成树：装备 → 部位网格 → 组（gid）→ submesh → 连通块。可折叠 / 展开（带展开线）；每行一颗眼睛只看预览显隐（不写文件、不改掩码）；悬停行在 3D 里高亮对应部位；拖拽先落草稿（组→组合并、submesh / 连通块→组换组、拖进新组自动建 submesh、拖空的 submesh 自动删），点顶栏「应用」才写盘（导入资产原地改、原版网格写替换件，新开的组自动补掩码位）。「组管理」按部位固定组表开 / 关组（新开的组按组号排进列表，空组也会落盘）；支持多选（点 = 切换、Shift = 范围），高亮的项可以一次拖走，拖动时全组折叠、贴近顶 / 底边自动滚动；底栏「修改 X 步」+ 撤销 / 重做。
- **导出**：只导出改动过的项目，打成 FMM 直装 zip。导出弹窗底部填「包名」（默认 `DD2OE`，= zip 文件名、也写进每个条目的 `NameAsBundle`）并选「目录」→ 存成 `<包名>.zip`。
- **语言**：English / 日本語 / 简体中文（设置里可选；其余语言未翻译）。不保证中文以外的翻译准确性。😛
- **字体**：全局等宽（内置 Sarasa Mono SC，中文/英文/假名齐全，不依赖系统装字体）。
- **体型 / 姿势**（半成品）：默认关闭，设置里可打开。

## 系统要求

| 项 | 要求 |
|---|---|
| 系统 | Windows 10 / 11 64 位 |
| 运行时 | .NET 10 已内置（单文件自包含）；需要 **Microsoft Edge WebView2 Runtime**（Win11 自带，Win10 一般也有） |
| 游戏 | 《龙之信条 2》Steam 版，**测试于游戏版本 4.2.0.0**（其它版本未验证） |
| 前置 | 游戏目录里已装 **REFramework**（`reframework/` 文件夹存在） |
| MOD 生效 | 游戏内已装 **MeshModEnabler**（REFramework 插件）；导出包用 **Fluffy Mod Manager (FMM)** 安装 |

## 安装

1. 把发布包解压到任意目录。
2. 双击 `DD2OutfitEditor.exe`。
   - 本程序目前**未做代码签名**，Windows 可能弹「已保护你的电脑」→ 点「更多信息 → 仍要运行」。

## 首次使用

1. 程序会自动找 Steam 里的游戏目录；找不到就点「选择 DD2.exe」选游戏根目录的 `DD2.exe`。
2. 程序会把探针脚本装进 `reframework/autorun/dd2_outfit_probe.lua`。
3. 进游戏一次抓取装备样式表和NPC姓名，回到程序点「重新检测」，读完自动进主界面。
4. 左侧列表选一件装备 → 中间字段面板改网格 / 材质 / 掩码 → 右侧 3D 实时预览（悬停部件行会高亮对应网格）。顶栏切到「文件修改」可以改这张网格的分组结构。
5. 底栏「导出」→ 勾选要导出的改动 → 弹窗底部填「包名」（只许英文/数字/空格/`_ - .`，默认 `DD2OE`）、点「目录」旁的「选择」挑保存文件夹 → 导出，得到 `<包名>.zip`。
6. 把 zip 丢给 FMM 启用，进游戏即可看到效果（需要 MeshModEnabler ）。

## 文件说明

```
DD2OutfitEditor.exe         主程序
DirectXTex.dll              贴图解码（原生库，必须和 exe 同目录）
Language/                   界面语言包（可自行修改或新增）
res/                        随包资源：路径清单、探针脚本、壳模板、RSZ 类型库
LICENSE                     本项目的许可证（MIT）
THIRD-PARTY-NOTICES.md      第三方组件与许可
```

首次运行后会在同目录生成：`settings.json`（设置）、`prefs.json`（3D 视图偏好）、`data/`（你的改动 `edits.json` 等）、`logs/`（日志 `app.log`）。**升级时保留不会丢改动**。

## 数据与隐私

- **不联网**：路径清单、类型库、探针都随包携带；程序只访问本机和 `127.0.0.1` 的本机服务。
- 只读你自己的游戏 `.pak` / 散文件；改动只写在本程序目录的 `data/edits.json`。
- 探针是只读 dump（Lua 脚本，不写游戏内存）；导出时只写你自己选择的导出目录（`<包名>.zip`）。

## 已知问题

- 体型 / 姿势功能是坏的，很难修，不会修。😛
- 部分动作异常。
- 程序未签名；不提供自动更新。
- 游戏版本更新后数据表格式可能变化，可能需要等适配或重新跑一次探针。
- 样式数据表与NPC名称语言同游戏安装语言。
- 预览效果为近似游戏效果，未能还原。
- 文件修改页只改分组结构（哪个连通块在哪个组），不改几何形状。
- 不会写教程，多点点就会了。😛

## 第三方组件

本程序使用了以下开源组件（版权与许可全文见 `THIRD-PARTY-NOTICES.md`）：

| 组件 | 版本 | 许可证 | 版权 |
|---|---|---|---|
| REE-Lib | 0.8.2 | MIT | Copyright (c) 2025 shadowcookie |
| ZstdSharp | 0.8.5 | MIT | Copyright (c) 2021 Oleg Stepanischev |
| Hexa.NET.DirectXTex | 2.0.4 | MIT | Copyright (c) 2022 Juna Meinhold |
| DirectXTex | 2.0.5 | MIT | Copyright (c) Microsoft Corporation |
| Microsoft.Web.WebView2 SDK | 1.0.4370.26 | BSD-3-Clause | Copyright (C) Microsoft Corporation. All rights reserved. |
| Three.js | r160 | MIT | Copyright (c) 2010-2023 Three.js Authors |
| .NET 10 / ASP.NET Core | 10.0 | MIT | Copyright (c) .NET Foundation and Contributors |
| Sarasa Mono SC（界面字体） | 1.0.44 | SIL OFL 1.1 | Copyright (c) 2015-2025 Renzhi Li (Belleve Invis) |
| DD2 路径清单 | — | MIT | Copyright (c) 2025 shadowcookie |

## 免责声明

- 本项目为非官方粉丝工具，与 Capcom 及任何游戏厂商无关，未获其授权或认可。
- 本程序不包含游戏本体或游戏资源；使用需自备游戏。
- 修改游戏文件有风险，使用前请自行备份存档；由此产生的任何问题由使用者自行承担。

## 许可

本项目以 **MIT** 许可发布，见 `LICENSE`。

## 其他

非英文用户建议安装[REF-IME](https://github.com/Monkeysama/REF-IME)，以用于支持REF调用输入法输入其他语言。

## 后续计划

- 修复优化功能。
- 材质替换。（可能）
- 打包pak。
- 修复体型、姿态。（极难，几乎放弃）😛
