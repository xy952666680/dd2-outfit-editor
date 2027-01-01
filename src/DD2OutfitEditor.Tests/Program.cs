using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;
using System.IO.Compression;
using System.Text;

namespace DD2OutfitEditor.Tests;

/// <summary>
/// 纯逻辑护栏：掩码解析/可见性、样式显示名、批量计划的槽位替换。
/// 跑法：dotnet run --project src/DD2OutfitEditor.Tests
/// </summary>
internal static partial class Program
{
    private static int _failed;
    private static int _passed;
    private static int _skipped;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            _passed++;
            return;
        }
        _failed++;
        Console.WriteLine($"FAIL {name}{(detail == null ? "" : " — " + detail)}");
    }

    private static void Eq<T>(string name, T expected, T actual) =>
        Check(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected={expected} actual={actual}");

    /// <summary>跳过一条依赖外部环境的断言（比如本机没装游戏）：必须打印出来并计数，不许静默变绿。</summary>
    private static void Skip(string name, string reason)
    {
        _skipped++;
        Console.WriteLine($"SKIP {name} — {reason}");
    }

    private static int Main()
    {
        // 测试数据一律写临时目录，不碰测试 bin 下的 data/（跨轮残留 / 并发 / 影响后续用例）
        var dataDir = Path.Combine(Path.GetTempPath(), "dd2-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDir);
        AppPaths.UseDataDir(dataDir);
        try
        {
            return RunAll();
        }
        finally
        {
            AppPaths.UseDataDir(null);
            try { Directory.Delete(dataDir, true); } catch { /* 清理失败不算用例失败 */ }
        }
    }

    private static int RunAll()
    {
        Masks();
        Visibility();
        DisplayNames();
        BatchPlanChanges();
        BatchSwapPairs();
        BatchPlanGuards();
        Chains();
        Packing();
        ExportRows();
        Persistence();
        AtomicWrites();
        EditsVersion();
        ModIndexCaching();
        SettingsAndWebAssets();
        AssetRegistryGuards();
        NpcEditsPersistence();
        SlotTable();
        ListNavSteps();
        SelectNavSteps();
        BatchNavSpaces();
        Arch();
        MaskBits();
        ExportJson();
        UiLint();
        FilterScopes();
        MeshMaterialCandidates();
        PreviewPolicies();
        BatchPreviewPolicies();
        FileEditPreviewTests();
        EditorContextTests();
        NewAssets();
        AssetFingerprints();
        ReplaceRevert();
        ReplaceListAndRevertAll();
        TwoLibraryEdited();
        PackRetargetFailure();
        ExportPlannerPlan();
        CrossSlotRules();
        MeshSurgeryTxTests();
        AssetRoots();
        BundledGzTool();
        WebAssetsDiskMode();
        ShellBuilderSeam();
        PakArchiveSeam();
        BatchComponents();
        BatchComponentKinds();
        NpcCostumeSlots();
        UnderwearVisibility();
        StartupGate();
        ProbeSwitchStrings();
        MeshGroupSurgeryPure();
        NpcPresets();
        NpcEditTreeTests();
        NpcDraftHistoryTests();
        NpcSetSwitchTests();
        Favorites();
        BodyPresets();
        ReleaseCheck();
        BodySliders();
        VirtualWindowTests();
        PreviewGatewayTests();
        PreviewSceneTests();
        PreviewFrameTests();
        UiStateTests();
        BodyShapeTests();

        Console.WriteLine($"{_passed} passed, {_failed} failed, {_skipped} skipped");
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>壳模板：res/ 随 Content 拷到输出目录，所以直接按 AppPaths 取，不再自己往上找目录。</summary>
    private static byte[]? FindTemplate(string kind)
    {
        var file = Path.Combine(AppPaths.PfbTemplateDir, kind + ".pfb");
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }
}