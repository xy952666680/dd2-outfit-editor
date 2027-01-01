using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- Ui 切片：左栏三张列表查询 / 角色面板页签 / 字段面板筛选（真值在 AppState，旧 State 只是薄视图） ----
    private static void UiStateTests()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var app = new AppState(workspace);
        var ctx = new EditorContext(app);
        var list = new ListState(app);
        var mesh = new MeshListState(app);
        var npc = new NpcListState(app);
        var events = 0; var last = AppChange.None; var appChanged = 0; AppChange lastBits = AppChange.None;
        app.Changed += c => { events++; last = c; };
        ctx.AppChanged += c => { appChanged++; lastBits = c; };

        // 样式列表：属性写入 = 一次 Ui 提交；同值不提交；值读回状态机；薄视图重建仍读到同一份
        list.Category = "Tops";
        Eq("ui.style.category.events", 1, events);
        Check("ui.style.category.slice", last == AppChange.Ui, last.ToString());
        Eq("ui.style.category.appChanged", 1, appChanged);
        Check("ui.style.category.bits", lastBits == AppChange.Ui, lastBits.ToString());
        Eq("ui.style.category.snapshot", "Tops", app.Ui.StyleList.Category);
        Eq("ui.style.category.view", "Tops", new ListState(app).Category);
        list.Category = "Tops";
        Eq("ui.style.same.noEvent", 1, events);
        list.Gender = "M";
        list.Search = "tops";
        list.EditFilter = EditFilter.Edited;
        Eq("ui.style.all", new StyleListQuery("Tops", "M", "tops", EditFilter.Edited), app.Ui.StyleList);
        Eq("ui.style.events", 4, events);

        // 网格列表 / NPC 列表各一份、互不串
        mesh.Category = "Pants";
        mesh.Part = "lg";
        mesh.Gender = "F";
        mesh.Search = "pants";
        mesh.EditFilter = EditFilter.Editing;
        Eq("ui.mesh.query", new MeshListQuery("Pants", "lg", "F", "pants", EditFilter.Editing), app.Ui.MeshList);
        Eq("ui.mesh.view", "Pants", new MeshListState(app).Category);
        Eq("ui.style.view", "Tops", new ListState(app).Category);
        npc.Gender = "Female";
        npc.Species = "Human";
        npc.SortText = "Name";
        npc.Search = "npc";
        npc.EditFilter = EditFilter.Edited;
        Eq("ui.npc.query", new NpcListQuery("Female", "Human", "Name", "npc", EditFilter.Edited), app.Ui.NpcList);
        Eq("ui.npc.view", "Female", new NpcListState(app).Gender);
        Eq("ui.style.untouched", "Tops", app.Ui.StyleList.Category);

        // 角色面板页签：clone 只在 NPC编辑 可用；离开 NPC编辑 时状态机自动落回 gear 并同一次提交带 Ui
        Eq("ui.tab.initial", "gear", app.Ui.MannequinTab);
        app.SetMannequinTab("clone");
        Eq("ui.tab.cloneRejectedInSim", "gear", app.Ui.MannequinTab);
        app.SetMannequinTab("body");
        Eq("ui.tab.body", "body", app.Ui.MannequinTab);
        var before = events;
        app.SetPanelMode(CharacterPanelMode.NpcEdit);
        app.SetMannequinTab("clone");
        Eq("ui.tab.cloneInNpcEdit", "clone", app.Ui.MannequinTab);
        Eq("ui.tab.cloneEvents", before + 2, events);
        app.SetPanelMode(CharacterPanelMode.Simulate);
        Eq("ui.tab.fallbackGear", "gear", app.Ui.MannequinTab);
        Check("ui.tab.fallbackSlice", (last & AppChange.Ui) != 0 && (last & AppChange.Panel) != 0, last.ToString());

        // 切左栏离开 NPC编辑（SwitchLeftList）同样把克隆页签落回 gear
        app.SetPanelMode(CharacterPanelMode.NpcEdit);
        app.SetMannequinTab("clone");
        Eq("ui.tab.cloneAgain", "clone", app.Ui.MannequinTab);
        ctx.SwitchLeftList(LeftListKind.Style);
        Eq("ui.tab.switchLeft.fallback", "gear", app.Ui.MannequinTab);
        Check("ui.tab.switchLeft.slice", (last & AppChange.Ui) != 0 && (last & AppChange.Nav) != 0, last.ToString());
        Check("ui.lastChange", ctx.LastChange == last, ctx.LastChange + " vs " + last);

        // 体型二级页签：只认目录里的 Id；同值不提交
        app.SetMannequinBodyTab("head");
        Eq("ui.bodyTab.head", "head", app.Ui.MannequinBodyTab);
        app.SetMannequinBodyTab("nope");
        Eq("ui.bodyTab.invalidIgnored", "head", app.Ui.MannequinBodyTab);
        var b2 = events;
        app.SetMannequinBodyTab("head");
        Eq("ui.bodyTab.same.noEvent", b2, events);

        // 体型预设名选择：同值 / 去空白不提交
        Eq("ui.bodyPreset.default", "", app.Ui.MannequinBodyPreset);
        app.SetMannequinBodyPreset("  高挑  ");
        Eq("ui.bodyPreset.set", "高挑", app.Ui.MannequinBodyPreset);
        var b3 = events;
        app.SetMannequinBodyPreset("高挑");
        Eq("ui.bodyPreset.same.noEvent", b3, events);
        app.SetMannequinBodyPreset("");
        Eq("ui.bodyPreset.cleared", "", app.Ui.MannequinBodyPreset);

        // 字段面板主/子两行筛选各一份；换分类部位归 null；ResetFieldFilters 两行一起清
        app.SetFieldFilter(new FieldFilterQuery("Tops", "am"), sub: false);
        app.SetFieldFilter(new FieldFilterQuery("Pants", "lg"), sub: true);
        Eq("ui.field.main", new FieldFilterQuery("Tops", "am"), app.Ui.FieldFilter);
        Eq("ui.field.sub", new FieldFilterQuery("Pants", "lg"), app.Ui.SubFieldFilter);
        var f2 = events;
        app.SetFieldFilter(new FieldFilterQuery("Tops", "am"), sub: false);
        Eq("ui.field.same.noEvent", f2, events);
        app.ResetFieldFilters();
        Check("ui.field.reset", app.Ui.FieldFilter == new FieldFilterQuery(null, null) &&
                                app.Ui.SubFieldFilter == new FieldFilterQuery(null, null));
        Eq("ui.field.reset.events", f2 + 1, events);

        // 动作播放态：动作集 / 曲目 / 播放中 / 加载中都在 Ui 切片；空集、负曲目、同值不提交
        var a0 = events;
        app.SetAnimSet("ch00_010_com");
        Eq("ui.anim.set", "ch00_010_com", app.Ui.AnimSet);
        app.SetAnimSet("  ");
        Eq("ui.anim.set.emptyIgnored", "ch00_010_com", app.Ui.AnimSet);
        app.SetAnimMotion(3);
        app.SetAnimRunning(true);
        app.SetAnimLoading(true);
        Check("ui.anim.state", app.Ui.AnimMotion == 3 && app.Ui.AnimRunning && app.Ui.AnimLoading);
        var a1 = events;
        app.SetAnimMotion(3);
        app.SetAnimRunning(true);
        app.SetAnimSet("ch00_010_com");
        Eq("ui.anim.same.noEvent", a1, events);
        app.SetAnimMotion(-1);
        Eq("ui.anim.motion.negativeIgnored", 3, app.Ui.AnimMotion);
        Eq("ui.anim.events", a0 + 4, events);

        // 弹窗：同一时刻一个；同值不提交；关闭 = None
        Eq("ui.dialog.initial", DialogKind.None, app.Ui.Dialog);
        app.OpenDialog(DialogKind.Export);
        Eq("ui.dialog.export", DialogKind.Export, app.Ui.Dialog);
        var d1 = events;
        app.OpenDialog(DialogKind.Export);
        Eq("ui.dialog.same.noEvent", d1, events);
        app.OpenDialog(DialogKind.EditManager);
        Eq("ui.dialog.manager", DialogKind.EditManager, app.Ui.Dialog);
        app.CloseDialog();
        Eq("ui.dialog.closed", DialogKind.None, app.Ui.Dialog);
        Eq("ui.dialog.events", d1 + 2, events);

        // 体型一步快照归 Body 切片：拖动中重复拍只记第一次；收尾清掉；模拟模式不记步
        app.BodyBeginStep(false, "F");
        app.BodyBeginStep(false, "F");
        app.BodySet(false, "F", BodySliderCatalog.Sliders[0].Key, BodySliderCatalog.Sliders[0].Neutral + 5);
        app.BodyEndStep(false, "F");
        var bSnapshotEvents = events;
        app.BodyEndStep(false, "F");   // 快照已被收尾清掉：空收尾不做事
        Eq("ui.bodyStep.empty.noEvent", bSnapshotEvents, events);
        app.BodyCancelStep();

        // 动作按钮 = 进出开关：进动作页再点一次退出，回进动作页之前的模式（模拟 / NPC编辑）
        {
            var ah2 = new AppHost();
            var aw2 = new WorkspaceState(ah2, new EditStore());
            var a2 = new AppState(aw2);
            var c2 = new EditorContext(a2);
            Eq("panel.initial", CharacterPanelMode.Simulate, a2.PanelMode);
            c2.ToggleActionPanel();
            Eq("panel.action.on", CharacterPanelMode.Action, a2.PanelMode);
            c2.ToggleActionPanel();
            Eq("panel.action.off", CharacterPanelMode.Simulate, a2.PanelMode);
            a2.SetPanelMode(CharacterPanelMode.NpcEdit);
            c2.ToggleActionPanel();
            Eq("panel.npc.action", CharacterPanelMode.Action, a2.PanelMode);
            c2.ToggleActionPanel();
            Eq("panel.npc.back", CharacterPanelMode.NpcEdit, a2.PanelMode);
            a2.SetPanelMode(CharacterPanelMode.Simulate);
            a2.SetPanelMode(CharacterPanelMode.Action);
            c2.ToggleActionPanel();
            Eq("panel.set.action.toggleBack", CharacterPanelMode.Simulate, a2.PanelMode);
            c2.Dispose();
            aw2.Dispose();
        }

        ctx.Dispose();
        workspace.Dispose();
    }
}
