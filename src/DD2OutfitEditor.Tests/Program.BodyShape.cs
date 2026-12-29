using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 体型真值（Web/BodyShapeState）：模拟/NPC编辑 × 男女 分开存；拖动不发事件；切换型发 Changed ----
    private static void BodyShapeTests()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var app = new AppState(workspace);
        var state = new BodyShapeState(app);
        var sliders = BodySliderCatalog.Sliders;
        var first = sliders[0];
        var second = sliders[1];

        // 初始：每套都是完整中性快照
        var snap = state.Snapshot(npcMode: false, "F");
        Eq("bodyshape.snapshot.count", sliders.Count, snap.Count);
        Check("bodyshape.snapshot.neutral", sliders.All(s => snap[s.Key] == s.Neutral));
        Eq("bodyshape.get.neutral", first.Neutral, state.Get(false, "F", first));

        // 拖动：只改值 + 递增 Revision，不发 Changed
        var changed = 0;
        state.Changed += () => changed++;
        var rev0 = state.Revision;
        state.Set(false, "F", first.Key, first.Neutral + 1);
        Eq("bodyshape.get.simF", first.Neutral + 1, state.Get(false, "F", first));
        Eq("bodyshape.get.otherGender", first.Neutral, state.Get(false, "M", first));
        Eq("bodyshape.get.npcMode", first.Neutral, state.Get(true, "F", first));
        Check("bodyshape.set.revision", state.Revision > rev0);
        Eq("bodyshape.set.no-event", 0, changed);

        // 还原（Copy）：写整份值并发 Changed
        var next = sliders.ToDictionary(s => s.Key, s => s.Neutral + 2);
        state.Copy(false, "F", next);
        Eq("bodyshape.copy", first.Neutral + 2, state.Get(false, "F", first));
        Eq("bodyshape.copy.event", 1, changed);
        state.Copy(true, "M", next);   // NPC 那套互不影响
        Eq("bodyshape.copy.npcM", first.Neutral + 2, state.Get(true, "M", first));
        Eq("bodyshape.copy.simM", first.Neutral, state.Get(false, "M", first));

        // 重置：回到中性，发 Changed
        state.Reset(false, "F");
        Eq("bodyshape.reset", first.Neutral, state.Get(false, "F", first));
        Check("bodyshape.reset.event", changed >= 3);

        // NPC 身形载入：同 NPC 同外观不重复；换了载入并发 Changed；性别空只记账不载入
        var ui = sliders.ToDictionary(s => s.Key, s => s.Neutral + 3);
        var before = changed;
        Check("bodyshape.npc.load", state.SyncNpcSelection(7, 1, "M", ui));
        Eq("bodyshape.npc.loaded", first.Neutral + 3, state.Get(true, "M", first));
        Eq("bodyshape.npc.event", before + 1, changed);
        Check("bodyshape.npc.same", !state.SyncNpcSelection(7, 1, "M", ui));
        Check("bodyshape.npc.new", state.SyncNpcSelection(8, 0, "M", ui));
        state.ClearNpcTracking();
        Check("bodyshape.npc.after-clear", state.SyncNpcSelection(8, 0, "M", ui));
        // ClearNpc：NPC 体型回中性 + 清跟踪（没选 NPC / 表重载移除当前 NPC 时用）
        var npcEvBefore = changed;
        state.ClearNpc();
        Eq("bodyshape.clearNpc.neutral", first.Neutral, state.Get(true, "M", first));
        Check("bodyshape.clearNpc.event", changed > npcEvBefore);
        Check("bodyshape.clearNpc.reload", state.SyncNpcSelection(8, 0, "M", ui));
        var evBefore = changed;
        Check("bodyshape.npc.no-gender", !state.SyncNpcSelection(9, 0, null, ui));
        Eq("bodyshape.npc.no-gender.event", evBefore, changed);

        // 覆盖快照（NPC「对照」原表身形）：整份用传入的映射，不写回状态
        var overlay = sliders.ToDictionary(s => s.Key, s => s.Neutral + 5);
        var ov = state.Snapshot(true, "M", overlay);
        Eq("bodyshape.overlay", first.Neutral + 5, ov[first.Key]);
        Eq("bodyshape.overlay.state-untouched", first.Neutral + 3, state.Get(true, "M", first));
        Check("bodyshape.overlay.count", sliders.All(s => ov[s.Key] == s.Neutral + 5));

        // 对照开关等非数值变化：Revision 递增 + Changed
        var r1 = state.Revision;
        var e1 = changed;
        state.RequestPreviewRefresh();
        Check("bodyshape.refresh.revision", state.Revision > r1);
        Eq("bodyshape.refresh.event", e1 + 1, changed);
        _ = second;
    }
}
