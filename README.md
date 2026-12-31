# DD2 Outfit Editor

**English** | [简体中文](README.zh-CN.md)

This is a pure-AI project and may have plenty of bugs. The author knows nothing and just messes around. 😛

An **outfit / appearance editor** for *Dragon's Dogma 2*

Replace and edit meshes, styles and NPCs, with real-time preview of the final result. Export a zip package supported by **Fluffy Mod Manager**.

Making mods should be simple and fun — hope more people find joy in modding. 💕

**After the 2.0 update the core features are basically settled; there will be no more major changes, and future updates will mainly be fixes and patches.**

## Languages

The program itself supports the 14 languages the game itself supports; currently only Chinese, Japanese and English are adapted. Translations other than Chinese are not guaranteed accurate. 😛

**NPC names and gear names** follow the **game's install language** — this is not something the app can change. Please set the game language option on the relevant Steam page yourself.

## Features

- **Preview installed mods**: preview all gear-replacement mods installed in the game.
- **Mesh manager**: import custom `.mesh` (+ material / chain / collision); manage imported, modified and auto-generated meshes.
- **Mesh Edit**: reassign mesh groups.
- **Style editing**: edit armor mesh, materials, mask groups and occlusion relations.
- **Batch replace**: batch-replace all styles referencing mesh A with styles referencing mesh B.
- **Change NPC outfits / body**: view and edit the equipment presets and body presets of all NPCs.

## Requirements

| Item | Requirement |
|---|---|
| OS | Windows 10 / 11 64-bit |
| Runtime | **.NET 10** (self-contained); **Microsoft Edge WebView2 Runtime** (included with Win11, usually present on Win10) |
| Game | *Dragon's Dogma 2* Steam version, **tested on game version 4.2.0.0** (other versions unverified) |
| Prerequisite | **REFramework** |
| For mods to work | **MeshModEnabler** (REFramework plugin) |
| Mod install | **Fluffy Mod Manager** (optional) |

## Installation

**Download:** [latest release](https://github.com/xy952666680/dd2-outfit-editor/releases/latest) (`DD2OutfitEditor-<version>-win-x64.zip`).

1. Extract the files to any folder.
2. Run `DD2OutfitEditor.exe`.
   - The program is currently **not code-signed**; a warning may pop up when running it.

## First run

1. On first launch, the tool automatically detects the system language and matches it; if matching fails, the UI defaults to English, and it can be changed later in settings.
2. After launch, the tool automatically searches the Steam library for the game folder; if that fails, click **"Choose DD2.exe"** to pick `DD2.exe` in the game root folder.
3. After locating the game it checks for **REFramework**; if not detected, you need to install it manually.
4. After REFramework is detected, the program automatically installs a Lua script into the game folder to capture the style data table and NPC names.
5. Enter the game and load a save, then wait a moment to capture the gear style table and NPC names. Go back to the tool and click **"Recheck"**; after loading the data, the program removes the installed script and unlocks the UI.

## UI

The tool UI uses a three-column + preview layout. The title bar holds the **Mod preview** and **Settings** buttons.

- **Mod preview**: loads all gear-replacement mods installed in the game for viewing. Script-based runtime mods cannot be previewed. When external mods are loaded, the related styles are locked and cannot be edited until the mod is uninstalled. **To edit an external mod's styles, get the author's permission first, then import the mesh into the tool through Mesh manager and edit it there. On export that mesh is exported along as an asset.**

The left column is the list column; the top tabs switch between the Mesh / Style / NPC lists.

- **Mesh list**, **Style list**, **NPC list** are the three table switch buttons.
- **Export**: exports modified meshes and NPC info as an **FMM**-format zip package. Package name is the generated zip's file name and also the mod name shown in the FMM list. Folder is the export directory.
- **Mesh manager**: handles importing custom meshes and the statistics and management of imported, modified and auto-generated meshes. Imported meshes are externally loaded meshes, modified meshes are any mesh that has been edited, auto-generated meshes are meshes applied across parts.
- **Edit manager**: manages finished or in-progress edits. Finished edits can be batch-deleted; in-progress edits can be batch-saved or deleted. Switch between them with the Modified / Editing tabs at the top.

The middle column is the edit page, where styles and meshes are edited.

- **Style editing**: switch mesh slots with the top tabs and edit that slot's mesh, e.g. replace mesh materials, add / remove mesh materials, toggle part group switches. Click the edit button above the group list to enter the Mesh edit page of that mesh. Use the other top tabs to open occlusion settings and adjust how this style occludes other styles.
- **Mesh editing**: the mesh hierarchy is mesh → group → submesh → connected component. Add groups via **Manage groups** on the right of the mesh and drag the connected components to hide or split into the new group. Then in style editing you can toggle the new groups to hide part of the mesh or change its look.

The right column is the preview / NPC edit page, controlling preview styles and NPC outfit and body adjustments.

- **Hide**: hides the mannequin; when hidden, styles are shown as single pieces.
- **Action**: opens the action tab to preview action poses while wearing the outfit.
- **Preview mode**: in this mode only that style / mesh being worn is previewed. When the mannequin is hidden, only that style or mesh is previewed.
- **NPC edit**: shows the NPC's appearance and outfits in real time. Edit preset combinations directly in the Gear / Body tabs, or clone the appearance in the Clone tab to switch to another NPC's outfit combination or body.
- **Body sliders: the body sliders have two segments, one white and one green. The green segment is the in-game UI slider max limit, the white segment is the game's real underlying range. Also the body feature can only approximate the in-game look, not match it exactly. Check the actual result in game yourself.**

## Save logic

The tool has an **editing state** and a **saved state**, corresponding to the **Modified** and **Editing** tabs. While editing, operations can be undone and redone and are **not saved**. Only clicking **Save** in the corresponding column, or **Save** in the **Editing** tab of **Edit manager**, writes to disk; unsaved operations are discarded when the tool is closed. Export only exports saved changes.

## Guide (legacy, for reference only)

- **Gear style editing**

  Gear style editing is mainly about editing the style of a single piece of gear. Here we take **Fur Legmail** (`pants_006`) as an example for a sexy-mod showcase.

  1. Filter/search for the gear to edit in the left list, click to select it.
  2. Switch the part to edit on the first row of tabs in the middle column body, and make the corresponding edits there. Pants are split into three parts: **LG** / **WL** / **Other**.
  3. **LG** is the leg part; the mesh is `pants_006_lg_f`. In Part groups, turn off groups and leave only `G32`/`G33` as decoration. Pick `pants_901_lg_f` as the Sub mesh to swap in the boot style. Below Part groups, switch to **Sub** to toggle groups for the sub part just added: turn off `G0`/`G1`, leaving only the boots.
  4. **WL** is the waist part; replace `pants_001_wl_f` with `pants_018_wl_f` to complete the key sexy edit. Choose material `pants_908_wl_f_01` to match the style. Pick `pants_004_wl_f` as the Sub mesh, switch to the **Sub** mask and leave only `G13` on. The **Fur Legmail** edit is now complete.
  5. **Other** is currently occlusion settings, used to change this gear's show / hide control over parts of other gear. This is mainly used for mantles, tops, helms, etc. For example, **Preacher's Robe** (`tops_003`) occludes the **LG** and **WL** of pants separately: while this gear is worn, the related groups of that pants component are force-disabled and cannot be shown, so when editing gear you need to adjust the occlusion settings. For example, if you turn the robe into underwear, you have to turn off all the occlusion settings against pants.
  6. In the 3D preview: while editing styles, hiding the mannequin previews only the **current component** (e.g. **LG**, **WL**); showing the mannequin previews the **current outfit**.
  7. All edits need a click on **"Save"** (third row of the edit-page header) to be saved to disk. Exporting does not save edit traces.

- **Batch style replace**

  This function is mainly for batch-replacing a specific mesh on multiple gear pieces. Here we batch-replace `pants_001_wl_f` with `pants_011_wl_f` on some gear.

  1. Click **Batch replace** in the upper right corner of the app to enter the batch edit page.
  2. In the source component, double-click the box or click the dropdown button to pick `pants_001_wl_f`; all gear referencing this component is listed below. A single click previews that component.
  3. In the left list, pick the gear to replace; clicking previews that gear. Here only **225**/**255**/**273** (item numbers) are replaced: tick the checkbox to the left of each item and the right list shows all ticked items in sync.
  4. Pick `pants_011_wl_f` in the target component the same way as the source.
  5. In the target component's list you can click to preview the replaced look, and toggle groups and swap materials for the replaced component individually.
  6. When everything is set, click **Run** to start the batch replace job.
  7. After exiting batch replace, all operations are reflected in the style list.
  8. In batch replace, regardless of the 3D preset's mannequin visibility, only the current outfit is shown; only the source component and target component show components.

- **Mesh regrouping**

  This function is mainly for splitting meshes inside the same group, or merging several groups. Here we take `tops_621_bd_f` as an example and split the **long hem** / **short hem** / **front hem** of its `G30` into three groups so they can be hidden separately.

  1. Click **Mesh list** in the left column's top bar and pick the mesh row in the left list to open the mesh edit page (or click **Edit** at the right end of a part block on the style edit page).
  2. Pick the mesh `tops_621_bd_f` in the left list.
  3. Locate `tops_621_bd_f` in the middle column; you can hide and fold other parts.
  4. Open **Groups** on the right side of the `tops_621_bd_f` row and turn on two groups inside — here **G31** / **G32**.
  5. In group G30 there is only `submesh 6`, with 7 connected components under it; you can see **1** / **2** / **4** form the long hem. Select these three so they are highlighted, hold the mouse and drag them to the **G31** group. 5 / 6 form the front hem; select both and drag them to the **G32** group. That splits **G30** into 3 groups.
  6. If you slip up during the operation, the bottom status bar has Undo and Redo.
  7. When done, click the **Save** button (third row of the edit-page header) to write the change.
  8. Go back to the style edit page (**Style list** in the left column's top bar) and you can see **G31** and **G32** appear in that component's group list — the edit is complete.

- **NPC outfit changes**

  Directly edit the default gear of in-game NPCs.

  1. Click **NPC list** in the left column's top bar to open the NPC list.
  2. Pick the NPC to edit in the left list (selecting it expands that NPC's outfits).
  3. Selecting an NPC switches the character panel into NPC edit mode automatically; use the Gear / Body / Clone tabs to change the NPC's slots / hair / body / face.
  4. Click **Save** in the character panel to write `data/npc-edits.json` immediately (Cancel writes nothing, Restore reverts to the table);

- **Mesh manager**

  You can import `.mesh` files you made or other authors made (importing another author's MOD and publishing it requires their permission). Supports single-file import and MOD package batch import. This is also where **imported meshes**, **modified meshes** and **auto-generated meshes** are managed (auto-generated meshes are the files created automatically during **cross-outfit replacement**).

- **Export**

  There are currently two kinds of export: current-outfit export, which exports a single json file; and global gear export, which exports a zip package suitable for installing with **Fluffy Mod Manager**, or you can extract and install manually.

  1. Click the **Export** button in the left column's top bar.
  2. Current-outfit export directly exports the current outfit's json config.
  3. Global gear export enters the export settings.
  4. The export settings list all modified gear; tick the outfit styles to export as needed, or export all.
  5. Mod name is the name of the exported zip and also the MOD name shown in **Fluffy Mod Manager**.
  6. Folder is the export directory.

## Files

```
DD2OutfitEditor.exe         main program
DirectXTex.dll              texture decoding (native library, must sit next to the exe)
Language/                   UI language packs (feel free to edit or add)
res/                        bundled resources: path list, probe scripts, shell templates, RSZ type library
LICENSE                     project license (MIT)
THIRD-PARTY-NOTICES.md      third-party components and licenses
```

## Data & privacy

- **Fully offline**: no network activity.
- **Does not modify external files**: the tool's output is only a single zip package. It does not modify any other external files.

## Known issues

- Some animations look wrong.
- The program is not signed.
- Data table formats may change after game updates; only the current version is supported.
- The preview is an approximation of the in-game look, not exact.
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
| Sarasa Mono SC | 1.0.44 | SIL OFL 1.1 | Copyright (c) 2015-2025 Renzhi Li (Belleve Invis) |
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
- Face adjustment. (maybe)
- Connected-component splitting. (maybe)
- Material replacement. (maybe)
- Pak packaging. (maybe)
