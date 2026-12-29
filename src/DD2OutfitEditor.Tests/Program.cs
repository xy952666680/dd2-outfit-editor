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

    private static int Main()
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
        PackRetargetFailure();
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
        NpcDraftHistoryTests();
        Favorites();
        BodySliders();
        VirtualWindowTests();
        PreviewGatewayTests();
        BodyShapeTests();

        Console.WriteLine($"{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>壳模板：res/ 随 Content 拷到输出目录，所以直接按 AppPaths 取，不再自己往上找目录。</summary>
    private static byte[]? FindTemplate(string kind)
    {
        var file = Path.Combine(AppPaths.PfbTemplateDir, kind + ".pfb");
        return File.Exists(file) ? File.ReadAllBytes(file) : null;
    }
}