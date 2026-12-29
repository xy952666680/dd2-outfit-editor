using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 预览「要画什么」的纯输入：把 ViewerPanel 对 Context / Workspace / Host / Batch 的读数摊平成委托，
/// 判定逻辑本身可以脱离 Blazor 单测。
/// </summary>
public sealed record PreviewSceneInput(
    EditLayer ActiveEdit,
    StyleRow? StyleRow,
    string? Part,
    MeshEditTarget? MeshTarget,
    bool BatchActive,
    PreviewSpec? BatchPreview,
    bool ShowOriginal,
    Func<string, string, StyleRow?> RowOf,
    Func<MeshEditTarget, string?> MeshFallbackMaterial,
    Func<StyleRow, StyleRow?> OriginalOf,
    Func<string, string?> NameOf);

/// <summary>
/// 第10批从 ViewerPanel 抽出的场景构建：批量 → 批量预览；网格编辑 → FileEditPreview（带行材质 / 兜底 BestMdf2）；
/// NPC编辑 → null（假人槽位自己画）；样式/模拟 → EditorPreview（整行 + 焦点部位）。判定顺序与原 BuildDesired 一致。
/// </summary>
public static class PreviewSceneBuilder
{
    public static PreviewSpec? Build(PreviewSceneInput input)
    {
        if (input.BatchActive) return input.BatchPreview;

        if (input.ActiveEdit == EditLayer.MeshEdit)
        {
            if (input.MeshTarget is not { } target) return null;
            var row = (target.Style != null && target.Gender != null
                          ? input.RowOf(target.Style, target.Gender)
                          : null)
                      ?? input.StyleRow;
            var fallbackMaterial = row == null ? input.MeshFallbackMaterial(target) : null;
            return FileEditPreview.Build(target.Mesh, target.Part, target.Sub == true,
                row, fallbackMaterial, input.NameOf);
        }

        if (input.ActiveEdit == EditLayer.NpcEdit) return null;

        var styleRow = input.StyleRow;
        if (styleRow == null) return null;
        var original = input.ShowOriginal ? input.OriginalOf(styleRow) : null;
        var part = PreviewSceneRules.ResolvePart(styleRow, input.Part);
        return EditorPreview.Build(styleRow, original, input.ShowOriginal, part, input.NameOf);
    }
}

/// <summary>
/// ViewerPanel 里可单测的纯规则：部位兜底、预览 key、重试判定。原逻辑内联在组件里，第10批原样搬出。
/// </summary>
public static class PreviewSceneRules
{
    public const int MaxRetries = 5;

    /// <summary>编辑中的部位不在行里（或 "other"）→ 取第一个有主/子网格的部位；空行返回 ""。</summary>
    public static string ResolvePart(StyleRow row, string? part)
    {
        if (!string.IsNullOrEmpty(part) && part != "other" && row.Parts.ContainsKey(part)) return part!;
        foreach (var (key, slots) in row.Parts)
        {
            if (!PartSlots.IsEmpty(slots[0]) || !PartSlots.IsEmpty(slots[2])) return key;
        }
        return row.Parts.Keys.FirstOrDefault() ?? "";
    }

    /// <summary>push 的 key 前半段：整份 spec（含每件掩码 / 焦点）拼成一行，日志里直接能看出网格和材质取自哪里。</summary>
    public static string SpecKey(PreviewSpec desired) =>
        string.Join('\u001f', desired.Name, desired.Material ?? "", desired.Mode, desired.Focus ?? "",
            string.Join(',', desired.Parts.Select(part =>
                part.Mesh + ":" + (part.Material ?? "") + ":" + (part.SubMesh ?? "") + ":" +
                (part.SubMaterial ?? "") + ":" + (part.Part ?? "") + ":" + part.Mask + ":" + part.Mode)));

    /// <summary>完整 push key：数据代次 + 文件编辑几何版本 + spec + payload JSON + 体型 JSON。</summary>
    public static string PushKey(PreviewSpec? desired, string payloadJson, string bodyJson,
        long generation, long feGeometry)
    {
        var key = (desired == null ? "" : SpecKey(desired)) + '\u001f' + payloadJson + '\u001f' + bodyJson;
        return generation.ToString() + '\u001f' + feGeometry + '\u001f' + key;
    }

    public enum PreviewShowOutcome
    {
        /// <summary>岛返回 null。</summary>
        Null,
        /// <summary>岛 ok 但 0 网格（换 MOD 清缓存抢跑）：不记 key，继续重试（上限 MaxRetries）。</summary>
        EmptyRetry,
        /// <summary>岛少建了网格（/api/mesh 取不到）：不记 key，继续重试（上限 MaxRetries）。</summary>
        Missing,
        /// <summary>正常成功：记 key、清零重试计数。</summary>
        Ok,
        /// <summary>岛报错（Ok=false）：不记 key，清统计。</summary>
        Error,
    }

    public readonly record struct PreviewShowDecision(
        PreviewShowOutcome Outcome,
        int EmptyRetries,
        int MeshRetries,
        bool RememberKey,
        bool ScheduleRetry);

    /// <summary>
    /// 岛 show 返回后的状态判定（原 ViewerPanel 的 if/else 链原样抽出）：
    /// 空构建 / 缺件都不记 key 并重试到上限；正常成功记 key 并清零；错误保持现有重试计数。
    /// </summary>
    public static PreviewShowDecision Decide(bool hasResult, bool ok, int payloadMeshCount,
        int resultMeshes, int missingCount, int emptyRetries, int meshRetries)
    {
        if (!hasResult) return new(PreviewShowOutcome.Null, emptyRetries, meshRetries, false, false);

        if (ok && payloadMeshCount > 0 && resultMeshes == 0 && missingCount == 0 && emptyRetries < MaxRetries)
            return new(PreviewShowOutcome.EmptyRetry, emptyRetries + 1, meshRetries, false, true);

        if (ok && missingCount > 0)
        {
            var next = meshRetries;
            var retry = next < MaxRetries;
            if (retry) next++;
            return new(PreviewShowOutcome.Missing, 0, next, false, retry);
        }

        if (ok) return new(PreviewShowOutcome.Ok, 0, 0, true, false);
        return new(PreviewShowOutcome.Error, emptyRetries, meshRetries, false, false);
    }
}
