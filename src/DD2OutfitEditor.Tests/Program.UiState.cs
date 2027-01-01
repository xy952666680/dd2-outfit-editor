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
        npc.Gender = "Female";
        npc.Species = "Human";
        npc.SortText = "Name";
        npc.Search = "npc";
        npc.EditFilter = EditFilter.Edited;
        Eq("ui.npc.query", new NpcListQuery("Female", "Human", "Name", "npc", EditFilter.Edited), app.Ui.NpcList);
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

        // 体型二级页签：只认目录里的 Id；同值不提交
        app.SetMannequinBodyTab("head");
        Eq("ui.bodyTab.head", "head", app.Ui.MannequinBodyTab);
        app.SetMannequinBodyTab("nope");
        Eq("ui.bodyTab.invalidIgnored", "head", app.Ui.MannequinBodyTab);
        var b2 = events;
        app.SetMannequinBodyTab("head");
        Eq("ui.bodyTab.same.noEvent", b2, events);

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

        ctx.Dispose();
        workspace.Dispose();
    }
}
