using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 3D 取景状态机（PreviewFrameState）：显示态键变了才要求框；岛回报框成才算数 ----
    private static void PreviewFrameTests()
    {
        static MannequinMeshPayload Mesh(string name, string part, bool sub, bool visible, string source = "current") =>
            new(name, name + "_mdf", "Tops", null, part, sub, visible, [], null, source);

        static MannequinPayload Payload(bool bodyVisible, string? focus, params MannequinMeshPayload[] meshes) =>
            new("F", null, bodyVisible, [], focus, meshes);

        // 隐藏态键 = focus + 可见 current 网格（名:部位:主子，按名排序）；不可见 / mannequin 槽件不算
        var hidden = Payload(false, "bd",
            Mesh("tops_b_am_f", "bd", true, true),
            Mesh("tops_a_am_f", "bd", false, true),
            Mesh("tops_hidden_am_f", "bd", false, false),
            Mesh("slots_only_am_f", "am", false, true, "mannequin"));
        Eq("frame.key.hidden", "bd#tops_a_am_f:bd:0|tops_b_am_f:bd:1", PreviewDisplayKey.FromPayload(hidden).HiddenContentKey);
        Eq("frame.key.hidden.body", false, PreviewDisplayKey.FromPayload(hidden).BodyVisible);
        var shown = Payload(true, "bd", Mesh("tops_a_am_f", "bd", false, true));
        Check("frame.key.shown.body", PreviewDisplayKey.FromPayload(shown) is { BodyVisible: true, HiddenContentKey: "" });

        var keyShow = PreviewDisplayKey.FromPayload(shown);
        var keyHide = PreviewDisplayKey.FromPayload(Payload(false, "bd"));
        var keyHideOther = PreviewDisplayKey.FromPayload(hidden);
        var st = new PreviewFrameState();

        // 首次：必须要求框；框成后同键不再要求（显示态编辑数据不动镜头）
        Check("frame.first", st.ShouldFrame(keyShow));
        Check("frame.first.pending", st.Pending);
        st.OnResult(true);
        Check("frame.first.done", !st.Pending);
        Check("frame.sameKey.noFrame", !st.ShouldFrame(keyShow));

        // 隐藏 → 全隐藏框不成（空包围盒）：待框成保留，下一次推送继续要求框
        Check("frame.hide.request", st.ShouldFrame(keyHide));
        st.OnResult(false);
        Check("frame.hide.failedKeepsPending", st.Pending);
        Check("frame.hide.retry", st.ShouldFrame(keyHide));

        // 还没框成就切回显示（复现 bug 路径）：照样要求框 → 框成后 model 才归位
        Check("frame.show.request", st.ShouldFrame(keyShow));
        st.OnResult(true);
        Check("frame.show.framed", !st.Pending);
        Check("frame.show.sameKey.noFrame", !st.ShouldFrame(keyShow));

        // 隐藏态内容变化（换焦点件 / 换当前装备）→ 键变了 → 重新要求框
        Check("frame.hide.content.request", st.ShouldFrame(keyHideOther));
        st.OnResult(true);
        Check("frame.hide.content.same", !st.ShouldFrame(keyHideOther));

        // 清缓存 / 清屏（C# 调 Reset）：之前框成的不算数，下一次同键也要重新框
        st.Reset();
        Check("frame.reset.request", st.ShouldFrame(keyHideOther));
        st.OnResult(true);
        Check("frame.reset.same", !st.ShouldFrame(keyHideOther));
    }
}
