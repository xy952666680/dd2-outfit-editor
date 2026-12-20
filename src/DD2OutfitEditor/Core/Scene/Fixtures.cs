using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 3.4 骨架闸门用的固定装配夹具（只读、无副作用）。
/// 只在 --headless 启动时由 <c>GET /api/debug/fixture?case=A|B|C|D|E|F</c> 暴露，
/// 生产启动不注册路由。用例全部走 SceneAssembler 的固定输入，不经过列表/UI 状态，
/// 这样数值和像素都可以跨提交、跨 worktree 复现。
///
/// 数值基线来自 3.1/ref91 的六场景验收：
///   A 主界面·假人关    1 组 · 2798 顶点
///   B 主界面·假人开    36 件 · 37885 顶点
///   C 批量·组件        36 件
///   D 批量·原装备行    36 件
///   E 批量·目标装备行  3 组 · 2904 顶点
///   F 目标行全关组     空
/// </summary>
public static class Fixtures
{
    public static readonly string[] Cases = ["A", "B", "C", "D", "E", "F"];

    /// <summary>期望值：null = 该用例不约束这一项。</summary>
    public sealed record Expect(int? Meshes = null, int? Visible = null, int? Gids = null, int? Vertices = null);

    /// <summary>单件预览（走 island.show()，即 3.1 的 per-group 骨架路径）。</summary>
    public sealed record SingleShow(
        string Name, string? Material, bool Sub, bool Mask, string Mode,
        Dictionary<int, bool>? GidsVisible);

    public sealed record Result(
        string Case, string Kind, MannequinPayload? Payload, SingleShow? Show,
        Expect Expect, string? Error);

    public static Result Build(string? label, WorkspaceState workspace, SceneAssembler assembler)
    {
        var key = (label ?? "").Trim().ToUpperInvariant();
        if (!Cases.Contains(key))
            return Error(key, "unknown_case");

        try
        {
            return key switch
            {
                // 期望值 = 8fa71f6 参考分支用同一夹具实测（与 3.1 六场景基线一致）
                "A" => SingleCase(key, workspace, "facewear_026_f", [20], on: true,
                    expect: new Expect(Meshes: 1, Gids: 1, Vertices: 2798)),
                "E" => SingleCase(key, workspace, "facewear_020_f", [0, 1, 2], on: true,
                    expect: new Expect(Gids: 3, Vertices: 2904)),
                "F" => SingleCase(key, workspace, "facewear_020_f", [0, 1, 2], on: false,
                    expect: new Expect(Visible: 0, Vertices: 0)),
                _ => MannequinCase(key, workspace, assembler),
            };
        }
        catch (Exception e)
        {
            AppPaths.Log($"fixture {key} failed: {e.Message}");
            return Error(key, e.Message);
        }
    }

    /// <summary>
    /// B/C/D：固定女装（body + head + facewear_026）。三者**共用同一个 payload**，
    /// 因此这三条只证明「同一套装配 + 渲染路径」一致（数值 36 件 · 37885 顶点 + 像素），
    /// **不覆盖** BatchSession/ViewerPanel 的批量 UI 分支（Mode=Component/EquipmentSource 的
    /// 状态流转）。3.4 只改骨架/渲染时这够用；以后动批量流转要另加 UI-level smoke。
    /// </summary>
    private static Result MannequinCase(string key, WorkspaceState workspace, SceneAssembler assembler)
    {
        var style = StyleWithMesh(workspace, "Facewear", "F", "one", "facewear_026_f");
        if (style == null) return Error(key, "style_not_found:facewear_026_f");

        var slots = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Facewear"] = style.Style };
        var payload = assembler.Assemble(new SceneAssembler.Request("F", slots, null));
        // 36 件 · 37885 顶点是 3.1 基线；inspect().visible 同为 36
        return new Result(key, "mannequin", payload, null, new Expect(Meshes: 36, Visible: 36, Vertices: 37885), null);
    }

    private static Result SingleCase(string key, WorkspaceState workspace, string meshName, int[] gids, bool on, Expect expect)
    {
        var style = StyleWithMesh(workspace, "Facewear", "F", "one", meshName);
        if (style == null) return Error(key, "style_not_found:" + meshName);

        var material = style.Parts.TryGetValue("one", out var slots) ? workspace.NameOf(slots.SkinId) : null;
        // F 用例要“全关”：掩码里必须显式给每个 gid false；空 map 在 applyVisibility 里等于“没有意见”→ 全开
        var visible = new Dictionary<int, bool>();
        foreach (var gid in gids) visible[gid] = on;

        return new Result(key, "single", null,
            new SingleShow(meshName, material, Sub: false, Mask: true, Mode: "main", GidsVisible: visible),
            expect, null);
    }

    /// <summary>按「该类别/部位解析出的网格名」反查样式，避免把样式名写死在夹具里。</summary>
    private static StyleRow? StyleWithMesh(WorkspaceState workspace, string category, string gender, string part, string meshName) =>
        workspace.WorkingRows.FirstOrDefault(row =>
            string.Equals(row.Category, category, StringComparison.Ordinal) &&
            string.Equals(row.Gender, gender, StringComparison.Ordinal) &&
            row.Parts.TryGetValue(part, out var slots) &&
            string.Equals(workspace.NameOf(slots.MeshId), meshName, StringComparison.Ordinal));

    private static Result Error(string key, string message) =>
        new(key, "error", null, null, new Expect(), message);
}
