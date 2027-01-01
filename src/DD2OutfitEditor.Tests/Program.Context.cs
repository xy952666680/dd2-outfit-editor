using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 状态检查器（EditorContext）：替代旧的 EditorModeState / NpcEquipEditState / MeshEditBinding ----
    private static void EditorContextTests()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var app = new AppState(workspace);
        var left = new LeftListState(app);
        var panel = new CharacterPanelModeState(app);
        var assembler = new SceneAssembler(host, workspace);
        var mannequin = new MannequinState(app, host, workspace, assembler);
        var ctx = new EditorContext(app);

        var initial = ctx.Snapshot;
        Eq("ctx.initial.center", CenterPage.StyleEditor, initial.Center);
        Eq("ctx.initial.active", EditLayer.StyleEdit, initial.ActiveEdit);
        Eq("ctx.initial.left", LeftListKind.Style, initial.LeftList);
        Check("ctx.initial.mannequinVisible", initial.MannequinVisible);

        var row = new StyleRow { Style = "tops_2140", Category = "Tops", Gender = "M" };

        // 网格列表：中栏 = 网格编辑页，3D = 模拟
        ctx.SwitchLeftList(LeftListKind.Mesh);
        Eq("ctx.meshList.center", CenterPage.MeshEditor, ctx.Center);
        Eq("ctx.meshList.panel", CharacterPanelMode.Simulate, ctx.PanelMode);

        // NPC 列表：中栏空，3D = NPC编辑
        ctx.SwitchLeftList(LeftListKind.Npc);
        Eq("ctx.npcList.center", CenterPage.None, ctx.Center);
        Eq("ctx.npcList.active", EditLayer.NpcEdit, ctx.ActiveEdit);
        Eq("ctx.npcList.panel", CharacterPanelMode.NpcEdit, ctx.PanelMode);

        // NPC 列表点装备行：中栏样式编辑；仍算样式编辑层（优先于 NPC编辑）
        ctx.OpenNpcEquip(row);
        Eq("ctx.npcEquip.center", CenterPage.StyleEditor, ctx.Center);
        Eq("ctx.npcEquip.active", EditLayer.StyleEdit, ctx.ActiveEdit);
        Check("ctx.npcEquip.isTarget", ctx.IsNpcEquip(row));
        Check("ctx.npcEquip.isTarget.gender（同样式异性不算）", !ctx.IsNpcEquip(new StyleRow { Style = "tops_2140", Category = "Tops", Gender = "F" }));

        // 点部位「编辑」→ 网格编辑（显式关掉 NPC 装备页，不靠模式变化事件）
        var target = new MeshEditTarget("tops_2145_am_m", "am", false, "M", "tops_2140");
        ctx.OpenMeshEdit(target);
        Eq("ctx.openMesh.center", CenterPage.MeshEditor, ctx.Center);
        Eq("ctx.openMesh.active", EditLayer.MeshEdit, ctx.ActiveEdit);
        Eq("ctx.openMesh.target", target, ctx.MeshTarget);
        Check("ctx.openMesh.closesNpcEquip", !ctx.IsNpcEquipOpen);

        // 复现「再点 Tops_2140 回样式编辑，再点编辑无效」：回装备行再 OpenMeshEdit 必须再次进入网格编辑
        ctx.OpenNpcEquip(row);
        Eq("ctx.repro.backToEquip.center", CenterPage.StyleEditor, ctx.Center);
        Eq("ctx.repro.backToEquip.active", EditLayer.StyleEdit, ctx.ActiveEdit);
        ctx.OpenMeshEdit(target);
        Eq("ctx.repro.reenter.center", CenterPage.MeshEditor, ctx.Center);
        Eq("ctx.repro.reenter.active", EditLayer.MeshEdit, ctx.ActiveEdit);
        Check("ctx.repro.reenter.closesNpcEquip", !ctx.IsNpcEquipOpen);

        // 点 NPC 行 → 中栏置空 + 回 NPC编辑
        ctx.OpenNpcEquip(row);
        ctx.CloseNpcEquip();
        Eq("ctx.closeNpcEquip.center", CenterPage.None, ctx.Center);
        Eq("ctx.closeNpcEquip.active", EditLayer.NpcEdit, ctx.ActiveEdit);

        // 假人显示隐藏进快照（3D 矩阵另一半输入）
        var beforeVisible = ctx.Snapshot.MannequinVisible;
        ctx.ToggleMannequin();
        Eq("ctx.toggleMannequin", !beforeVisible, ctx.Snapshot.MannequinVisible);
        ctx.ToggleMannequin();
        Eq("ctx.toggleMannequin.back", beforeVisible, ctx.Snapshot.MannequinVisible);

        // 样式列表点装备行 → 样式编辑层（模拟）
        ctx.SwitchLeftList(LeftListKind.Style);
        workspace.Select(row);
        ctx.OpenStyleEdit(row);
        Eq("ctx.styleEdit.center", CenterPage.StyleEditor, ctx.Center);
        Eq("ctx.styleEdit.active", EditLayer.StyleEdit, ctx.ActiveEdit);
        Eq("ctx.styleEdit.panel", CharacterPanelMode.Simulate, ctx.PanelMode);

        // 批量：盖住中栏但底层模式留着；退出按左栏恢复
        ctx.SwitchLeftList(LeftListKind.Mesh);
        ctx.SetBatchActive(true);
        Eq("ctx.batch.center", CenterPage.BatchPanel, ctx.Center);
        Eq("ctx.batch.active", EditLayer.Batch, ctx.ActiveEdit);
        ctx.EndBatch();
        Eq("ctx.batch.restore.center", CenterPage.MeshEditor, ctx.Center);
        Eq("ctx.batch.restore.active", EditLayer.MeshEdit, ctx.ActiveEdit);

        // 角色面板「编辑」：NPC编辑 → 装备行开在 NPC 列表；模拟 → 切回样式列表
        ctx.SwitchLeftList(LeftListKind.Npc);
        ctx.EditFromMannequin(row);
        Eq("ctx.editFromMannequin.npc.left", LeftListKind.Npc, ctx.LeftList);
        Eq("ctx.editFromMannequin.npc.center", CenterPage.StyleEditor, ctx.Center);
        ctx.SwitchLeftList(LeftListKind.Style);
        ctx.EditFromMannequin(row);
        Eq("ctx.editFromMannequin.sim.left", LeftListKind.Style, ctx.LeftList);
        Eq("ctx.editFromMannequin.sim.center", CenterPage.StyleEditor, ctx.Center);
        Eq("ctx.editFromMannequin.sim.panel", CharacterPanelMode.Simulate, ctx.PanelMode);

        // 状态机一次提交：AppState.Changed 只发一次、带切片位；薄视图只在其切片真变了才通知
        {
            ctx.SwitchLeftList(LeftListKind.Style);
            var appEvents = 0; var listEvents = 0; var modeEvents = 0;
            var last = AppChange.None;
            app.Changed += c => { appEvents++; last = c; };
            left.Changed += () => listEvents++;
            panel.Changed += () => modeEvents++;

            ctx.SwitchLeftList(LeftListKind.Style);      // 同值：仍提交一次 Nav/Focus/Panel，但左栏 / 模式没变 → 薄视图不响
            Eq("ctx.broadcast.same.app", 1, appEvents);
            Check("ctx.broadcast.same.slice", last == AppChange.All, last.ToString());
            Eq("ctx.broadcast.same.list", 0, listEvents);
            Eq("ctx.broadcast.same.panel", 0, modeEvents);

            ctx.SwitchLeftList(LeftListKind.Npc);        // 左栏 + 模式都变：AppState 仍只 1 次
            Eq("ctx.broadcast.npc.app", 2, appEvents);
            Eq("ctx.broadcast.npc.list", 1, listEvents);
            Eq("ctx.broadcast.npc.panel", 1, modeEvents);

            ctx.OpenStyleEdit(row);                      // 只改焦点
            Eq("ctx.broadcast.focus.app", 3, appEvents);
            Check("ctx.broadcast.focus.slice", last == AppChange.Focus, last.ToString());
            Eq("ctx.broadcast.focus.list", 1, listEvents);
            Eq("ctx.broadcast.focus.panel", 1, modeEvents);

            // 一步开 NPC 装备页：Workspace.Select + 焦点一次提交，Context.Changed 只发一次
            var ctxEvents = 0;
            ctx.Changed += () => ctxEvents++;
            ctx.OpenNpcEquipFor(row);
            Eq("ctx.openNpcEquipFor.app", 4, appEvents);
            Eq("ctx.openNpcEquipFor.ctx", 1, ctxEvents);
            Check("ctx.openNpcEquipFor.selected",
                workspace.Selected is { } sel && sel.Style == row.Style && sel.Gender == row.Gender);
            ctx.CloseNpcEquipAndClear();
            Eq("ctx.closeNpcEquipAndClear.ctx", 2, ctxEvents);
            Check("ctx.closeNpcEquipAndClear.selected", workspace.Selected == null);
        }

        // 并发装配隔离（M1 回归）：同一 SceneAssembler 并发调 Assemble，各请求的 OverrideParts 不得串
        {
            var ch = new AppHost();
            var cw = new WorkspaceState(ch, new EditStore());
            var casm = new SceneAssembler(ch, cw);
            var results = new MannequinPayload?[8];
            Parallel.For(0, 8, i =>
            {
                var over = new Dictionary<string, SceneAssembler.OverridePart>
                {
                    ["Tops"] = new($"overlap_mesh_{i}"),
                };
                results[i] = casm.Assemble(new SceneAssembler.Request(
                    "F", new Dictionary<string, string?>(), null, OverrideParts: over));
            });
            var isolated = true;
            for (var i = 0; i < results.Length; i++)
            {
                var names = results[i]!.Meshes.Select(m => m.Name).ToList();
                if (!names.Contains($"overlap_mesh_{i}")) isolated = false;
                if (names.Any(n => n.StartsWith("overlap_mesh_", StringComparison.Ordinal) && n != $"overlap_mesh_{i}")) isolated = false;
            }
            Check("ctx.assembler.concurrent.overrideIsolation", isolated);
            cw.Dispose();
        }

        // 假人切片（Phase 2A）：显隐 / 模式切换 / 两套记录各在一次提交里广播、互不覆盖
        {
            var ah = new AppHost();
            var aw = new WorkspaceState(ah, new EditStore());
            var a = new AppState(aw);
            var asm = new SceneAssembler(ah, aw);
            var m = new MannequinState(a, ah, aw, asm);
            var manEvents = 0; var appEvents = 0; var last = AppChange.None;
            m.Changed += () => manEvents++;
            a.Changed += c => { appEvents++; last = c; };

            a.ToggleMannequin();
            Eq("man.slice.toggle.app", 1, appEvents);
            Eq("man.slice.toggle.man", 1, manEvents);
            Check("man.slice.toggle.slice", last == AppChange.Man, last.ToString());
            Check("man.slice.toggle.visible", !m.Visible);

            a.SetPanelMode(CharacterPanelMode.NpcEdit);
            Eq("man.slice.mode.app", 2, appEvents);
            Eq("man.slice.mode.man", 2, manEvents);
            Check("man.slice.mode.slice", last == (AppChange.Panel | AppChange.Man), last.ToString());

            // NPC预览 与 模拟 各一套，切模式互不覆盖
            m.SetGender("M");
            m.SetHair("hair_001");
            a.SetPanelMode(CharacterPanelMode.Simulate);
            m.SetHair("hair_002");
            a.SetPanelMode(CharacterPanelMode.NpcEdit);
            Eq("man.slice.npc.gender", "M", m.Gender ?? "(null)");
            Eq("man.slice.npc.hair", "hair_001", m.Hair ?? "(null)");
            a.SetPanelMode(CharacterPanelMode.Simulate);
            Eq("man.slice.sim.gender", "F", m.Gender ?? "(null)");
            Eq("man.slice.sim.hair", "hair_002", m.Hair ?? "(null)");
            aw.Dispose();
        }

        // StyleDoc 切片（Phase 2B）：样式会话命令静默 WorkspaceState → AppState 一次提交；直接 Workspace 调用仍发自己的事件
        {
            var sh = new AppHost();
            var sw = new WorkspaceState(sh, new EditStore());
            var sa = new AppState(sw);
            var sasm = new SceneAssembler(sh, sw);
            var sm = new MannequinState(sa, sh, sw, sasm);
            var wsEvents = 0; var appEvents = 0; var last = AppChange.None;
            sw.Changed += () => wsEvents++;
            sa.Changed += c => { appEvents++; last = c; };
            var srow = new StyleRow { Style = "tops_9001", Category = "Tops", Gender = "F", Number = 1 };
            srow.Parts["am"] = new PartSlots { MeshId = "1", SkinId = "2" };

            sa.SelectStyleRow(srow);   // 选中 + 穿假人 = 一次提交
            Eq("style.select.app", 1, appEvents);
            Eq("style.select.ws", 0, wsEvents);
            Check("style.select.slice", last == (AppChange.StyleDoc | AppChange.Man), last.ToString());
            Eq("style.select.selected", "tops_9001", sw.Selected?.Style ?? "(null)");
            Eq("style.select.worn", "tops_9001", sm.Slots["Tops"] ?? "(null)");

            Eq("style.slot.ok", true, sa.SetStyleSlot("am", 0, "999"));
            Eq("style.slot.app", 2, appEvents);
            Eq("style.slot.ws", 0, wsEvents);
            sa.SelectStylePart("am");
            Eq("style.part.app", 3, appEvents);
            Eq("style.part.ws", 0, wsEvents);

            sa.OpenStyleRow(srow);     // 选中 + 穿 + 打开编辑页 = 一次提交
            Eq("style.open.app", 4, appEvents);
            Eq("style.open.ws", 0, wsEvents);
            Check("style.open.slice",
                last == (AppChange.StyleDoc | AppChange.Man | AppChange.Focus), last.ToString());
            Eq("style.open.center", CenterPage.StyleEditor, sa.Center);

            // 直接调 Workspace 仍是旧行为（单事件）；Silence(flush) 合并一次补发，Silence(false) 不发
            // ResetAll 走 AppState StyleDoc：Workspace 发 0 次 Changed，AppState 一次 StyleDoc 提交
            var resetAppBefore = appEvents;
            var resetWsBefore = wsEvents;
            sa.ResetStyleAll();
            Eq("style.resetAll.app", resetAppBefore + 1, appEvents);
            Eq("style.resetAll.ws", resetWsBefore, wsEvents);
            Check("style.resetAll.slice", last == AppChange.StyleDoc, last.ToString());
            Eq("style.resetAll.edited", 0, sw.EditedCount);

            sw.Select(null);
            Eq("style.direct.ws", 1, wsEvents);
            using (sw.Silence(flushOnDispose: true))
            {
                sw.Select(srow);
                sw.SelectPart("am");
            }
            Eq("style.silence.flush", 2, wsEvents);
            using (sw.Silence(flushOnDispose: false))
            {
                sw.Select(null);
            }
            Eq("style.silence.suppressed", 2, wsEvents);
            sw.Dispose();
        }

        // NpcDoc 切片（Phase 3A）：NpcPresetState 改薄视图，命令经 AppState 一次提交 NpcDoc，视图 Changed 同步通知
        {
            var nh = new AppHost();
            var nw = new WorkspaceState(nh, new EditStore());
            var napp = new AppState(nw, nh, new NpcEditStore(), null, null, null);
            var preset = new NpcPresetState(napp);
            var appEvents = 0; var viewEvents = 0; var last = AppChange.None;
            napp.Changed += c => { appEvents++; last = c; };
            preset.Changed += () => viewEvents++;

            preset.Select(123);
            Eq("npcDoc.select.app", 1, appEvents);
            Eq("npcDoc.select.view", 1, viewEvents);
            Check("npcDoc.select.slice", (last & AppChange.NpcDoc) != 0, last.ToString());
            Eq("npcDoc.select.id", (uint)123, napp.NpcDoc.SelectedId);
            Eq("npcDoc.select.presetId", (uint)123, preset.SelectedId);
            Check("npcDoc.saveError.null", preset.SaveError == null);

            preset.Select(0);
            Eq("npcDoc.clear.app", 2, appEvents);
            Eq("npcDoc.clear.view", 2, viewEvents);
            Eq("npcDoc.clear.id", (uint)0, napp.NpcDoc.SelectedId);
            nw.Dispose();
            preset.Dispose();
        }

        // MeshDoc 切片（Phase 3B）：FileEditState 改薄视图，改动经 AppState 一次提交 MeshDoc，视图 Changed 同步通知
        {
            var mh = new AppHost();
            var mw = new WorkspaceState(mh, new EditStore());
            var assets = new NewAssetState(mh, mw);
            var asm = new SceneAssembler(mh, mw);
            var lookup = new MeshLookup(mh);
            var mapp = new AppState(mw, mh, null, assets, asm, lookup);
            var fe = new FileEditState(mapp);
            var appEvents = 0; var viewEvents = 0; var last = AppChange.None;
            mapp.Changed += c => { appEvents++; last = c; };
            fe.Changed += () => viewEvents++;

            fe.SetHidden("tops_1_am_f", [(0, 0)], true);
            Eq("meshDoc.hide.app", 1, appEvents);
            Eq("meshDoc.hide.view", 1, viewEvents);
            Check("meshDoc.hide.slice", last == AppChange.MeshDoc, last.ToString());
            Check("meshDoc.hide.isHidden", fe.IsHidden("tops_1_am_f", 0, 0));
            Eq("meshDoc.hide.snapshot", 1, mapp.MeshDoc.HiddenMeshCount);

            fe.SetHidden("tops_1_am_f", [(0, 0)], false);
            Eq("meshDoc.show.app", 2, appEvents);
            Eq("meshDoc.show.view", 2, viewEvents);
            Check("meshDoc.show.isShown", !fe.IsHidden("tops_1_am_f", 0, 0));
            Eq("meshDoc.show.snapshot", 0, mapp.MeshDoc.HiddenMeshCount);
            fe.Dispose();
            mw.Dispose();
        }

        // Batch 切片（第2批）：AppState 持有批量会话，独立 Batch.Changed 删掉，一次提交带 Batch 切片
        {
            var bh = new AppHost();
            var bw = new WorkspaceState(bh, new EditStore());
            var assets = new NewAssetState(bh, bw);
            var asm = new SceneAssembler(bh, bw);
            var lookup = new MeshLookup(bh);
            var loc = new Localizer(bh);
            var bapp = new AppState(bw, bh, null, assets, asm, lookup, loc);
            var batch = new BatchSession(bapp);
            bapp.SetBatchActive(true);
            var events = 0; var last = AppChange.None;
            bapp.Changed += c => { events++; last = c; };
            var v0 = bapp.BatchVersion;

            batch.HighlightComponent(false);
            Eq("batch.highlight.events", 1, events);
            Check("batch.highlight.slice", last == AppChange.Batch, last.ToString());
            Check("batch.highlight.version", bapp.BatchVersion > v0);
            Check("batch.active", batch.Active);

            batch.Exit();
            Eq("batch.exit.events", 2, events);
            Check("batch.exit.slice", last == (AppChange.Nav | AppChange.Batch), last.ToString());
            Check("batch.exit.inactive", !batch.Active);
            Check("batch.exit.center", bapp.Center != CenterPage.BatchPanel);
            bw.Dispose();
        }

        // Body 切片（Phase 3C）：拖动只改值 + Revision 不广播；切换型改动一次提交 Body；视图同步通知
        {
            var bh = new AppHost();
            var bw = new WorkspaceState(bh, new EditStore());
            var bapp = new AppState(bw);
            var bstate = new BodyShapeState(bapp);
            var appEvents = 0; var viewEvents = 0; var last = AppChange.None;
            bapp.Changed += c => { appEvents++; last = c; };
            bstate.Changed += () => viewEvents++;
            var slider = BodySliderCatalog.Sliders[0];
            var rev0 = bstate.Revision;

            bstate.Set(false, "F", slider.Key, slider.Neutral + 1);
            Check("body.set.revision", bstate.Revision > rev0);
            Eq("body.set.appEvents", 0, appEvents);
            Eq("body.set.viewEvents", 0, viewEvents);
            Eq("body.set.value", slider.Neutral + 1, bstate.Get(false, "F", slider));

            bstate.Copy(false, "F", new Dictionary<string, double> { [slider.Key] = slider.Neutral + 2 });
            Eq("body.copy.appEvents", 1, appEvents);
            Eq("body.copy.viewEvents", 1, viewEvents);
            Check("body.copy.slice", last == AppChange.Body, last.ToString());
            Eq("body.copy.snapshotRevision", bstate.Revision, bapp.BodyDoc.Revision);

            bstate.RequestPreviewRefresh();
            Eq("body.refresh.appEvents", 2, appEvents);
            Eq("body.refresh.viewEvents", 2, viewEvents);
            Check("body.refresh.slice", last == AppChange.Body, last.ToString());
            bw.Dispose();
        }

        // 假人 NPC 预览：未知性别不能沿用上一性别模型；空选清空预览；清预览不动性别
        {
            var mh = new AppHost();
            var mw = new WorkspaceState(mh, new EditStore());
            var mapp = new AppState(mw);
            var mpanel = new CharacterPanelModeState(mapp);
            var masm = new SceneAssembler(mh, mw);
            var mq = new MannequinState(mapp, mh, mw, masm);
            mpanel.SetNpcEdit();   // 读的是 NPC 预览那份
            var empty = new Dictionary<string, string?>();

            Eq("mannequinPreview.initialGender", "F", mq.Gender ?? "");
            Check("mannequinPreview.setHair", mq.ApplyNpcPreset("F", "hair_028", empty));
            Eq("mannequinPreview.hair", "hair_028", mq.Hair ?? "");

            // 性别未知（null）：预览性别置 null（3D 不画身体），两套槽 / 发型都清空
            Check("mannequinPreview.nullGender.changed", mq.ApplyNpcPreset(null, "hair_028", empty));
            Check("mannequinPreview.nullGender.genderNull", mq.Gender == null);
            Check("mannequinPreview.nullGender.hairCleared", mq.Hair == null);

            // 再回到已知性别：正常生效
            Check("mannequinPreview.male", mq.ApplyNpcPreset("M", "hair_028", empty));
            Eq("mannequinPreview.male.gender", "M", mq.Gender ?? "");
            Eq("mannequinPreview.male.hair", "hair_028", mq.Hair ?? "");

            // 清空预览：槽 / 发型清掉，性别保留（身体照常画）
            mq.ClearNpcPreview();
            Check("mannequinPreview.clear.hairNull", mq.Hair == null);
            Eq("mannequinPreview.clear.genderKept", "M", mq.Gender ?? "");
            Check("mannequinPreview.clear.noop", !mq.ApplyNpcPreset("M", null, empty));
            mw.Dispose();
        }

        // 状态机统一控制假人性别：看当前编辑目标（网格绑定 / 样式行 / 批量穿着行），各命令不自己设性别
        {
            var gh = new AppHost();
            var gw = new WorkspaceState(gh, new EditStore());
            var gapp = new AppState(gw);
            var gasm = new SceneAssembler(gh, gw);
            var gm = new MannequinState(gapp, gh, gw, gasm);
            var gctx = new EditorContext(gapp);
            var appEvents = 0; var last = AppChange.None;
            gapp.Changed += c => { appEvents++; last = c; };

            Eq("genderSync.initial", "F", gm.Gender ?? "");

            // 网格修改页：目标没带 Gender → 用网格名尾缀；同一次提交带 Man
            gctx.OpenMeshEdit(new MeshEditTarget("tops_003_am_m", "am", false, null, null));
            Eq("genderSync.mesh.gender", "M", gm.Gender ?? "");
            Eq("genderSync.mesh.events", 1, appEvents);
            Check("genderSync.mesh.slice", last == (AppChange.Focus | AppChange.Man), last.ToString());

            // target.Gender 优先（哪怕和网格名尾缀不一致也认 target）
            gctx.OpenMeshEdit(new MeshEditTarget("tops_003_am_m", "am", false, "F", "tops_003"));
            Eq("genderSync.mesh.targetWins", "F", gm.Gender ?? "");

            // 无性别网格（头发）：只绑定、不切性别，提交不带 Man
            gctx.OpenMeshEdit(new MeshEditTarget("hair_001", "", false, null, null));
            Eq("genderSync.mesh.keep", "F", gm.Gender ?? "");
            Check("genderSync.mesh.keep.slice", last == AppChange.Focus, last.ToString());

            // 手工切性别后再绑同一张无性别网格（目标没变，不再提交）→ 保持人为选的性别
            gm.SetGender("M");
            var before = appEvents;
            gctx.OpenMeshEdit(new MeshEditTarget("hair_001", "", false, null, null));
            Eq("genderSync.mesh.sameTargetNoEvent", before, appEvents);
            Eq("genderSync.mesh.manualKept", "M", gm.Gender ?? "");

            // 样式行：打开行即跟随行性别
            gctx.OpenStyleRow(new StyleRow { Style = "tops_007", Category = "Tops", Gender = "F" });
            Eq("genderSync.styleRow.gender", "F", gm.Gender ?? "");
            gctx.SelectStyleRow(new StyleRow { Style = "tops_008", Category = "Tops", Gender = "M" });
            Eq("genderSync.styleRow.select", "M", gm.Gender ?? "");

            // 打开 NPC 装备页（面板 NpcEdit）：切的是 NPC 预览那套，模拟那套不动
            gapp.SetPanelMode(CharacterPanelMode.NpcEdit);
            gctx.OpenNpcEquipFor(new StyleRow { Style = "tops_009", Category = "Tops", Gender = "F" });
            Eq("genderSync.npcEquip.preview", "F", gm.Gender ?? "");
            gctx.SwitchLeftList(LeftListKind.Style);
            Eq("genderSync.npcEquip.simUntouched", "M", gm.Gender ?? "");

            // 关掉编辑目标（切左栏清选中 / 清绑定）后性别保留，不会被状态机改回去
            gctx.SwitchLeftList(LeftListKind.Mesh);
            Eq("genderSync.noTarget.kept", "M", gm.Gender ?? "");
            gw.Dispose();
        }

        // 隐藏外观（NPC编辑 装备页）：纯视图开关，只改假人切片；装配时七槽与当前装备覆盖都不画，头身发照常
        {
            var ah = new AppHost();
            var aw = new WorkspaceState(ah, new EditStore());
            var aapp = new AppState(aw);
            var aasm = new SceneAssembler(ah, aw);
            var am = new MannequinState(aapp, ah, aw, aasm);
            var appEvents = 0; var last = AppChange.None;
            aapp.Changed += c => { appEvents++; last = c; };

            Check("gearHidden.initial", !am.GearHidden);
            am.ToggleGearHidden();
            Check("gearHidden.on", am.GearHidden);
            Check("gearHidden.snapshot", aapp.Mannequin.GearHidden);
            Eq("gearHidden.events", 1, appEvents);
            Check("gearHidden.slice", last == AppChange.Man, last.ToString());
            am.ToggleGearHidden();
            Check("gearHidden.off", !am.GearHidden);
            Eq("gearHidden.off.events", 2, appEvents);

            // 装配：HideGear 时当前装备覆盖不进 payload；body / head / hair 照常；装备大类部位表全 ×
            var over = new Dictionary<string, SceneAssembler.OverridePart>
            {
                ["Tops"] = new("tops_over_am_f"),
            };
            var noSlots = new Dictionary<string, string?>();
            var shown = aasm.Assemble(new SceneAssembler.Request(
                "F", noSlots, "hair_001", OverrideParts: over));
            var hidden = aasm.Assemble(new SceneAssembler.Request(
                "F", noSlots, "hair_001", OverrideParts: over, HideGear: true));
            Check("gearHidden.shown.hasOverride", shown.Meshes.Any(m => m.Name == "tops_over_am_f"));
            Check("gearHidden.hidden.noOverride", hidden.Meshes.All(m => m.Name != "tops_over_am_f"));
            Check("gearHidden.hidden.keepsBodyHeadHair",
                hidden.Meshes.Any(m => m.Name == "body_000_f") &&
                hidden.Meshes.Any(m => m.Name == "head_000_f") &&
                hidden.Meshes.Any(m => m.Name == "hair_001"));
            Check("gearHidden.hidden.partTable",
                hidden.Parts.Where(p => p.Category is "body" or "head" or "hair").All(p => p.Visible) &&
                hidden.Parts.Where(p => p.Category is not ("body" or "head" or "hair")).All(p => !p.Visible));
            aw.Dispose();
        }

        // 重置装备：只清假人额外穿着的槽；当前装备（选中样式行）占的那一格保留，清掉选中后恢复全清
        {
            var rh = new AppHost();
            var rw = new WorkspaceState(rh, new EditStore());
            var rapp = new AppState(rw);
            var rasm = new SceneAssembler(rh, rw);
            var rm = new MannequinState(rapp, rh, rw, rasm);
            var rctx = new EditorContext(rapp);
            var rEvents = 0; rapp.Changed += _ => rEvents++;

            var facewear = new StyleRow { Style = "Facewear_306", Category = "Facewear", Gender = "F" };
            var tops = new StyleRow { Style = "Tops_023", Category = "Tops", Gender = "F" };
            rctx.SelectStyleRow(facewear);   // 假人穿上额外一件（Facewear 槽）
            rctx.SelectStyleRow(tops);       // 当前装备 = Tops_023（Tops 槽）
            Eq("reset.keep.before.facewear", "Facewear_306", rm.Slots["Facewear"] ?? "");
            Eq("reset.keep.before.tops", "Tops_023", rm.Slots["Tops"] ?? "");
            var beforeReset = rEvents;
            rm.ResetSlots();
            Eq("reset.keep.tops", "Tops_023", rm.Slots["Tops"] ?? "");
            Eq("reset.keep.otherCleared", "", rm.Slots["Facewear"] ?? "");
            Eq("reset.keep.events", beforeReset + 1, rEvents);
            rm.ResetSlots();                 // 只剩当前装备那一格：无变化不再提交
            Eq("reset.keep.noop.events", beforeReset + 1, rEvents);
            Eq("reset.keep.noop.tops", "Tops_023", rm.Slots["Tops"] ?? "");

            rctx.ClearStyleSelection();      // 没选当前装备 → 全清
            rm.ResetSlots();
            Eq("reset.cleared.tops", "", rm.Slots["Tops"] ?? "");
            rctx.Dispose();
            rw.Dispose();
        }

        ctx.Dispose();
    }

    // ---- 网格修改页「当前装备」：只画绑定的那一张网格（FileEditPreview） ----
    private static void FileEditPreviewTests()
    {
        static string? NameOf(string id) => string.IsNullOrEmpty(id) ? null : id;

        var row = new StyleRow
        {
            Style = "tops_001", Category = "Tops", Gender = "F",
            Parts = new Dictionary<string, PartSlots>
            {
                ["am"] = new() { MeshId = "tops_001_am_f", SkinId = "tops_001_am_f_mat", PartsEnable = "0x3", SubPartsEnable = "0x80" },
                ["bd"] = new()
                {
                    MeshId = "tops_001_bd_f", SkinId = "tops_001_bd_f_mat",
                    SubMeshId = "tops_001_bd_f_sub", SubSkinId = "tops_001_bd_f_sub_mat",
                    PartsEnable = "5", SubPartsEnable = "0x40",
                },
            },
        };

        var main = FileEditPreview.Build("tops_001_bd_f", "bd", false, row, "fallback_mdf", NameOf)!;
        Eq("fileEditPreview.parts（只一张网格）", 1, main.Parts.Count);
        Eq("fileEditPreview.mesh", "tops_001_bd_f", main.Parts[0].Mesh);
        Eq("fileEditPreview.material（槽 1）", "tops_001_bd_f_mat", main.Parts[0].Material);
        Eq("fileEditPreview.mask（恒留空，不被样式槽 4 锁）", "", main.Parts[0].Mask);
        Eq("fileEditPreview.part", "bd", main.Parts[0].Part);
        Eq("fileEditPreview.category", "Tops", main.Parts[0].Category);
        Eq("fileEditPreview.focus", "bd", main.Focus);
        Check("fileEditPreview.noSubPair（不带子件，另一侧是单独一块）", main.Parts[0].SubMesh == null);

        var sub = FileEditPreview.Build("tops_001_bd_f_sub", "bd", true, row, null, NameOf)!;
        Eq("fileEditPreview.sub.mesh", "tops_001_bd_f_sub", sub.Parts[0].Mesh);
        Eq("fileEditPreview.sub.material（槽 3）", "tops_001_bd_f_sub_mat", sub.Parts[0].Material);
        Eq("fileEditPreview.sub.mask（恒留空，不被样式槽 5 锁）", "", sub.Parts[0].Mask);

        // 网格列表直接点进来：没有样式上下文 → 材质用兜底、掩码留空（全 gid 可见）
        var noRow = FileEditPreview.Build("facewear_020_f", "", false, null, "facewear_020_mat", NameOf)!;
        Eq("fileEditPreview.noRow.mesh", "facewear_020_f", noRow.Parts[0].Mesh);
        Eq("fileEditPreview.noRow.material（兜底 BestMdf2）", "facewear_020_mat", noRow.Parts[0].Material);
        Eq("fileEditPreview.noRow.mask（空 = 全 gid）", "", noRow.Parts[0].Mask);
        Eq("fileEditPreview.noRow.part（无部位段 → one）", "one", noRow.Parts[0].Part);
        Eq("fileEditPreview.noRow.category", "Facewear", noRow.Parts[0].Category);
        Eq("fileEditPreview.noRow.focus", "one", noRow.Focus);

        // 部位不在行里 → 用网格名解析的部位兜底；无网格 → null
        var fallbackPart = FileEditPreview.Build("tops_001_am_f", "zz", false, row, null, NameOf)!;
        Eq("fileEditPreview.partFallback", "am", fallbackPart.Parts[0].Part);
        Eq("fileEditPreview.partFallback.material（行内槽 1）", "tops_001_am_f_mat", fallbackPart.Parts[0].Material);
        Check("fileEditPreview.emptyMesh.null", FileEditPreview.Build("", "am", false, row, null, NameOf) == null);
    }
}
