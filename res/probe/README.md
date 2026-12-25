# res/probe —— 游戏内 REF 探针

**使用说明、探针清单、按键、采样口径、入库流程都在 `docs/probe-manual.md`（手册）**，这里不再重复一份。

四个子目录（按用途分，别再往 `autorun/` 里堆文件）：

- `autorun/` —— 现役、自动加载的探针（`dd2_probe.lua` + `dd2_outfit_probe.lua`）
- `manual/` —— 交互式实测工具（会改内存；要跑才单独装进 `autorun/`）
- `archive/` —— 历史探针（一问一个，已被 `dd2_probe.lua` 取代；只作追根溯源，不装游戏）
- `data/` —— 工具输入（`body-edittable/` = pak `EditTable` 源表导出，`body-sliders.json` v2 的输入；`body-sliders.json` 给 manual 探针当关节名清单）
