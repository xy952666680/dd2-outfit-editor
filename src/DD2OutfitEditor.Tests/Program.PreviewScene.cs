using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 预览场景纯规则（第10批从 ViewerPanel 抽出）：部位兜底 / key / 重试判定 / 场景构建 ----
    private static void PreviewSceneTests()
    {
        var row = new StyleRow { Style = "tops_1", Category = "Tops", Gender = "M" };
        row.Parts["am"] = new PartSlots { MeshId = "m_am" };

        // 部位兜底：有效部位直接用；"other" / 未知部位 / null → 第一个有网格的部位；空行 → ""
        Eq("pscene.part.valid", "am", PreviewSceneRules.ResolvePart(row, "am"));
        Eq("pscene.part.other", "am", PreviewSceneRules.ResolvePart(row, "other"));
        Eq("pscene.part.unknown", "am", PreviewSceneRules.ResolvePart(row, "zz"));
        Eq("pscene.part.null", "am", PreviewSceneRules.ResolvePart(row, null));
        Eq("pscene.part.emptyRow", "", PreviewSceneRules.ResolvePart(new StyleRow { Style = "x" }, "am"));

        // SpecKey / PushKey 拼接口径
        var spec = new PreviewSpec("tops_1",
            [new PreviewPart("m1", "mat1") { Part = "am", Mask = "1" }],
            "style", "badge", "am");
        Eq("pscene.speckey", "tops_1\u001fmat1\u001fstyle\u001fam\u001fm1:mat1:::am:1:main",
            PreviewSceneRules.SpecKey(spec));
        Eq("pscene.pushkey",
            "7\u001f3\u001f" + PreviewSceneRules.SpecKey(spec) + "\u001f{payload}\u001f{body}",
            PreviewSceneRules.PushKey(spec, "{payload}", "{body}", 7, 3));
        Eq("pscene.pushkey.nullSpec", "7\u001f3\u001f\u001f{payload}\u001f{body}",
            PreviewSceneRules.PushKey(null, "{payload}", "{body}", 7, 3));

        // 重试判定：空构建不记 key + 重试（上限 5）；缺件同理；正常成功记 key 清零；错误不动计数
        var empty = PreviewSceneRules.Decide(true, true, 2, 0, 0, 0, 0);
        Eq("pscene.decide.empty.outcome", PreviewSceneRules.PreviewShowOutcome.EmptyRetry, empty.Outcome);
        Eq("pscene.decide.empty.retry", 1, empty.EmptyRetries);
        Check("pscene.decide.empty.noRemember", !empty.RememberKey);
        Check("pscene.decide.empty.schedule", empty.ScheduleRetry);

        var missing = PreviewSceneRules.Decide(true, true, 2, 1, 1, 3, 0);
        Eq("pscene.decide.missing.outcome", PreviewSceneRules.PreviewShowOutcome.Missing, missing.Outcome);
        Eq("pscene.decide.missing.emptyReset", 0, missing.EmptyRetries);
        Eq("pscene.decide.missing.retry", 1, missing.MeshRetries);
        Check("pscene.decide.missing.schedule", missing.ScheduleRetry);

        var missingCap = PreviewSceneRules.Decide(true, true, 2, 1, 1, 0, PreviewSceneRules.MaxRetries);
        Eq("pscene.decide.missingCap.outcome", PreviewSceneRules.PreviewShowOutcome.Missing, missingCap.Outcome);
        Eq("pscene.decide.missingCap.retry", PreviewSceneRules.MaxRetries, missingCap.MeshRetries);
        Check("pscene.decide.missingCap.noSchedule", !missingCap.ScheduleRetry);

        var ok = PreviewSceneRules.Decide(true, true, 2, 2, 0, 4, 3);
        Eq("pscene.decide.ok.outcome", PreviewSceneRules.PreviewShowOutcome.Ok, ok.Outcome);
        Eq("pscene.decide.ok.emptyReset", 0, ok.EmptyRetries);
        Eq("pscene.decide.ok.meshReset", 0, ok.MeshRetries);
        Check("pscene.decide.ok.remember", ok.RememberKey);

        var err = PreviewSceneRules.Decide(true, false, 2, 0, 0, 2, 1);
        Eq("pscene.decide.err.outcome", PreviewSceneRules.PreviewShowOutcome.Error, err.Outcome);
        Eq("pscene.decide.err.emptyKept", 2, err.EmptyRetries);
        Eq("pscene.decide.err.meshKept", 1, err.MeshRetries);
        Check("pscene.decide.err.noRemember", !err.RememberKey);

        var nul = PreviewSceneRules.Decide(false, false, 2, 0, 0, 2, 1);
        Eq("pscene.decide.null.outcome", PreviewSceneRules.PreviewShowOutcome.Null, nul.Outcome);
        Check("pscene.decide.null.noSchedule", !nul.ScheduleRetry);

        // 场景构建优先级：批量 → 网格编辑（无目标 null）→ NPC编辑 null → 样式编辑
        StyleRow? NoRow(string s, string g) => null;
        string? NoMesh(MeshEditTarget t) => null;
        StyleRow? NoOriginal(StyleRow r) => null;
        string? NameOf(string s) => s;

        var batchSpec = new PreviewSpec("batch", [], "batch", "b");
        var batchInput = new PreviewSceneInput(EditLayer.NpcEdit, null, null, null,
            true, batchSpec, false, NoRow, NoMesh, NoOriginal, NameOf);
        Check("pscene.build.batchWins", ReferenceEquals(batchSpec, PreviewSceneBuilder.Build(batchInput)));

        var npcInput = new PreviewSceneInput(EditLayer.NpcEdit, row, "am", null,
            false, null, false, NoRow, NoMesh, NoOriginal, NameOf);
        Check("pscene.build.npcNull", PreviewSceneBuilder.Build(npcInput) == null);

        var meshNoTarget = new PreviewSceneInput(EditLayer.MeshEdit, row, "am", null,
            false, null, false, NoRow, NoMesh, NoOriginal, NameOf);
        Check("pscene.build.meshNoTargetNull", PreviewSceneBuilder.Build(meshNoTarget) == null);

        var styleInput = new PreviewSceneInput(EditLayer.StyleEdit, row, "am", null,
            false, null, false, NoRow, NoMesh, NoOriginal, NameOf);
        var built = PreviewSceneBuilder.Build(styleInput);
        Check("pscene.build.style", built != null && built.Name == "m_am");
        Eq("pscene.build.style.parts", 1, built?.Parts.Count ?? 0);

        var nullStyle = new PreviewSceneInput(EditLayer.StyleEdit, null, "am", null,
            false, null, false, NoRow, NoMesh, NoOriginal, NameOf);
        Check("pscene.build.noRowNull", PreviewSceneBuilder.Build(nullStyle) == null);
    }
}
