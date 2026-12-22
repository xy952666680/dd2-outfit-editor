# DD2 Outfit Editor

**English** | [简体中文](README.zh-CN.md)

This is a pure-AI project and may have plenty of bugs. The author knows nothing and just messes around. 😛

An **outfit / appearance editor** for *Dragon's Dogma 2*: edit without touching game memory — it reads your own local game data, previews on a 3D mannequin, swaps meshes and materials, edits part masks, applies NPC costumes, and exports a zip that installs with Fluffy Mod Manager.

Making mods should be simple and fun — hope more people find joy in modding. 💕

## Features

- **Style list**: all 1,813 gear styles in the game, filter by category / part / gender, with search.
- **3D preview**: live mannequin preview (LMB rotate · wheel zoom · RMB pan), with texture toggle, lighting and accessory physics.
- **Edit gear**: six parts per style (tops / pants / helm / cloak / facewear / underwear) — mesh, submesh, material table and mask group.
- **Materials**: candidates sorted by how often they pair with this mesh; option to show only full-hit matches (nothing missing).
- **Batch replace**: swap every style referencing A over to B in one go (main parts and sub-parts).
- **NPC costumes**: one click to put on an NPC's full outfit + hair.
- **New meshes**: import your own `.mesh` (plus materials / chains / collision); assets and shell files ride along in the export.
- **File Edit (mesh groups)**: switch the top bar to "File Edit" and the middle column becomes a tree: item → part meshes → groups (gid) → submeshes → connected components. Fold / unfold with guide lines; an eye toggle on every row for preview visibility only (writes nothing, doesn't touch masks); hovering a row highlights the matching part in 3D; drag & drop edits go to a draft first (group → group merges, submesh / component → group moves, dropping into a new group auto-creates a submesh, emptied submeshes are removed automatically), and nothing is written until you press "Apply" (in place for imported assets, a loose replacement for vanilla meshes; newly created gids get their mask bit enabled). "Manage groups" lists the part's own fixed group table to turn groups on / off (new groups are inserted in group-number order; empty groups are saved too); multi-select rows (click toggles, Shift = range) and drag the whole selection at once, all groups fold while dragging, auto-scroll at the top / bottom edge; footer shows "N step(s)" with Undo / Redo.
- **Export**: only what you changed, as an FMM-ready zip. In the export dialog fill "Mod name" at the bottom (default `DD2OE` — the zip file name and the `NameAsBundle` written into every entry) and pick "Folder" → saved as `<name>.zip`.
- **Languages**: English / 日本語 / 简体中文 (selectable in settings; the others are untranslated). Translations other than Chinese are not guaranteed accurate. 😛
- **Font**: one global monospace face (bundled Sarasa Mono SC, covers Latin / CJK / kana; no system fonts needed).
- **Body / Pose** (half-finished): off by default, enable in settings.

## Requirements

| Item | Requirement |
|---|---|
| OS | Windows 10 / 11 x64 |
| Runtime | .NET 10 is bundled (single-file, self-contained); needs **Microsoft Edge WebView2 Runtime** (included in Win11, usually present on Win10) |
| Game | *Dragon's Dogma 2* Steam version, **tested on game version 4.2.0.0** (other versions unverified) |
| Prerequisite | **REFramework** installed in the game folder (`reframework/` folder exists) |
| For mods to work | **MeshModEnabler** (REFramework plugin) installed in game; export zip installed with **Fluffy Mod Manager (FMM)** |

## Installation

1. Extract the release package to any folder.
2. Run `DD2OutfitEditor.exe`.
   - The exe is currently **not code-signed**; Windows may show "Windows protected your PC" → click "More info → Run anyway".

## First run

1. The app finds the Steam game folder automatically; if not, click "Choose DD2.exe" and pick `DD2.exe` in the game root.
2. It installs the probe script to `reframework/autorun/dd2_outfit_probe.lua`.
3. Enter the game once so it captures the gear style table and NPC names, then back in the app press "Recheck" — it enters the main UI when done.
4. Pick a style in the left list → edit mesh / materials / masks in the middle panel → live 3D preview on the right (hovering a part row highlights the matching mesh). Switch the top bar to "File Edit" to change this mesh's group structure.
5. Bottom bar "Export" → tick the changes to export → in the dialog fill "Mod name" (letters / digits / spaces / `_ - .` only, default `DD2OE`) and click "Browse…" next to "Folder" to pick a destination folder → Export → you get `<name>.zip`.
6. Drop the zip into FMM and enable it; the change shows up in game (MeshModEnabler required).

## Files

```
DD2OutfitEditor.exe         main program
DirectXTex.dll              texture decoding (native library, must sit next to the exe)
Language/                   UI language packs (feel free to edit or add)
res/                        bundled resources: path list, probe scripts, shell templates, RSZ type library
LICENSE                     project license (MIT)
THIRD-PARTY-NOTICES.md      third-party components and licenses
```

On first run the app creates these next to the exe: `settings.json` (settings), `prefs.json` (3D view preferences), `data/` (your edits, `edits.json` …) and `logs/` (`app.log`). **Keeping them across upgrades preserves your edits**.

## Data & privacy

- **Offline**: the path list, type library and probes ship with the package; the app only accesses local files and the local `127.0.0.1` service.
- Only reads your own game `.pak` / loose files; edits are written only to `data/edits.json` in the app folder.
- Probes are read-only dumps (Lua scripts, they do not write game memory); export writes only to the folder you picked (`<name>.zip`).

## Known issues

- Body / Pose features are broken, hard to fix, won't fix. 😛
- Some animations look wrong.
- The binary is not signed; no auto-update.
- Data table formats may change with game updates; an adaptation or a probe re-run may be needed.
- Style data and NPC names use the game's install language.
- The preview is an approximation of the in-game look, not exact.
- File Edit changes group structure only (which connected component belongs to which group), not geometry.
- No tutorial — just click around. 😛

## Third-party components

This program uses the following open-source components (full copyright and license texts in `THIRD-PARTY-NOTICES.md`):

| Component | Version | License | Copyright |
|---|---|---|---|
| REE-Lib | 0.8.2 | MIT | Copyright (c) 2025 shadowcookie |
| ZstdSharp | 0.8.5 | MIT | Copyright (c) 2021 Oleg Stepanischev |
| Hexa.NET.DirectXTex | 2.0.4 | MIT | Copyright (c) 2022 Juna Meinhold |
| DirectXTex | 2.0.5 | MIT | Copyright (c) Microsoft Corporation |
| Microsoft.Web.WebView2 SDK | 1.0.4370.26 | BSD-3-Clause | Copyright (C) Microsoft Corporation. All rights reserved. |
| Three.js | r160 | MIT | Copyright (c) 2010-2023 Three.js Authors |
| .NET 10 / ASP.NET Core | 10.0 | MIT | Copyright (c) .NET Foundation and Contributors |
| Sarasa Mono SC (UI font) | 1.0.44 | SIL OFL 1.1 | Copyright (c) 2015-2025 Renzhi Li (Belleve Invis) |
| DD2 path list | — | MIT | Copyright (c) 2025 shadowcookie |

## Disclaimer

- This is an unofficial fan-made tool, not affiliated with, authorized by or endorsed by Capcom or any game company.
- It does not contain the game itself or any game assets; you need your own copy of the game.
- Modifying game files carries risk — back up your saves; you accept full responsibility for any consequences.

## License

Released under the **MIT** license; see `LICENSE`.

## Other

Non-English users are advised to install [REF-IME](https://github.com/Monkeysama/REF-IME) so REF can accept input in other languages through an IME.

## Future plans

- Fixes and improvements.
- Material replacement. (maybe)
- Pak packaging.
- Fix body / pose. (very hard, almost given up) 😛
