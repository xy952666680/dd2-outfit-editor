using System.Text.Json;
using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 保存期跨槽网格引用：目标槽解析 / 槽位改写口径 / CrossSlotService 复用与拒绝（不联网、不读 pak）----
    private static void CrossSlotRules()
    {
        // 目标槽：行分类 + 部件键 → (小写分类, 部位)；one = 整件（部位 null）；不认识的分类不转
        static string Fmt((string Category, string? Part)? t) =>
            t == null ? "(null)" : $"{t.Value.Category}|{t.Value.Part ?? ""}";
        Eq("crossSlot.target.tops-wb", "tops|wb", Fmt(CrossSlotRefs.TargetSlot("Tops", "wb")));
        Eq("crossSlot.target.pants-wl", "pants|wl", Fmt(CrossSlotRefs.TargetSlot("Pants", "wl")));
        Eq("crossSlot.target.helm-one", "helm|", Fmt(CrossSlotRefs.TargetSlot("Helm", "one")));
        Check("crossSlot.target.unknown", CrossSlotRefs.TargetSlot("Weapon", "wl") == null);

        // 原版源临时网格的版本后缀：从原路径取 `.数字`，取不到回默认（无后缀散文件导入索引收不到 → 3D 缺网格）
        Eq("crossSlot.version.fromPath", ".260421070",
            CrossSlotRefs.MeshVersionSuffix("natives/STM/Character/_kit/_equipment/pants/018/pants_018_wl_f.mesh.260421070"));
        Eq("crossSlot.version.otherDigits", ".123456", CrossSlotRefs.MeshVersionSuffix("a/b.mesh.123456"));
        Eq("crossSlot.version.bareMeshFallback", ".260421070", CrossSlotRefs.MeshVersionSuffix("a/b/tops_9000_wb_f.mesh"));
        Eq("crossSlot.version.nullFallback", ".260421070", CrossSlotRefs.MeshVersionSuffix(null));
        Eq("crossSlot.version.nonDigitsFallback", ".260421070", CrossSlotRefs.MeshVersionSuffix("a/b.mesh.abc"));

        // 材质名：跨槽改写前先记下行里手选的材质（网格槽 + 1；空 / 0 / U / 解析不到 = null）
        static string? NameOfId(string id) => id == "222" ? "pants_018_wl_m" : null;
        var matSlots = new PartSlots { MeshId = "111", SkinId = "222", SubMeshId = "333", SubSkinId = "222" };
        Eq("crossSlot.material.main", "pants_018_wl_m", CrossSlotRefs.MaterialNameOf(matSlots, 0, NameOfId) ?? "(null)");
        Eq("crossSlot.material.sub", "pants_018_wl_m", CrossSlotRefs.MaterialNameOf(matSlots, 2, NameOfId) ?? "(null)");
        matSlots.SkinId = "0";
        Check("crossSlot.material.zero", CrossSlotRefs.MaterialNameOf(matSlots, 0, NameOfId) == null);
        matSlots.SkinId = "U";
        Check("crossSlot.material.u", CrossSlotRefs.MaterialNameOf(matSlots, 0, NameOfId) == null);
        matSlots.SkinId = "";
        Check("crossSlot.material.empty", CrossSlotRefs.MaterialNameOf(matSlots, 0, NameOfId) == null);
        matSlots.SkinId = "999";
        Check("crossSlot.material.unresolved", CrossSlotRefs.MaterialNameOf(matSlots, 0, NameOfId) == null);

        // 主件槽：Mesh 槽 + Skin 槽写目标 id，UseChain/UseGpuCloth 关掉，掩码 / 子件位不动
        var main = new PartSlots
        {
            MeshId = "111", SkinId = "222", SubMeshId = "333", SubSkinId = "444",
            PartsEnable = "5", SubPartsEnable = "6",
            UseChain = "1", UseGpuCloth = "1", UseShellFur = "1",
            SubUseChain = "1", SubUseGpuCloth = "1", SubUseShellFur = "1",
        };
        CrossSlotRefs.RewriteSlots(main, 0, 987654321u);
        Eq("crossSlot.rewrite.main.mesh", "987654321", main.MeshId);
        Eq("crossSlot.rewrite.main.skin", "987654321", main.SkinId);
        Eq("crossSlot.rewrite.main.chain", "0", main.UseChain);
        Eq("crossSlot.rewrite.main.gpu", "0", main.UseGpuCloth);
        Eq("crossSlot.rewrite.main.shellFur", "1", main.UseShellFur);
        Eq("crossSlot.rewrite.main.maskKept", "5", main.PartsEnable);
        Eq("crossSlot.rewrite.main.subKept", "333", main.SubMeshId);
        Eq("crossSlot.rewrite.main.subChainKept", "1", main.SubUseChain);

        // 子件槽：Mesh2 槽 + Skin2 槽写目标 id，SubUseChain/SubUseGpuCloth 关掉，主件位不动
        var sub = new PartSlots
        {
            MeshId = "111", SkinId = "222", SubMeshId = "333", SubSkinId = "444",
            UseChain = "1", UseGpuCloth = "1", SubUseChain = "1", SubUseGpuCloth = "1",
        };
        CrossSlotRefs.RewriteSlots(sub, 2, 123456789u);
        Eq("crossSlot.rewrite.sub.mesh", "123456789", sub.SubMeshId);
        Eq("crossSlot.rewrite.sub.skin", "123456789", sub.SubSkinId);
        Eq("crossSlot.rewrite.sub.chain", "0", sub.SubUseChain);
        Eq("crossSlot.rewrite.sub.gpu", "0", sub.SubUseGpuCloth);
        Eq("crossSlot.rewrite.sub.mainKept", "111", sub.MeshId);
        Eq("crossSlot.rewrite.sub.mainChainKept", "1", sub.UseChain);

        // CrossSlotService：已有同（源 → 目标槽）的 auto 资产 → 复用，不新建
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var catalog = new AssetCatalog(host);
        var import = new AssetImportService(host, workspace, catalog, _ => { });
        var svc = new CrossSlotService(host, workspace, catalog, import);

        const string src = "tops_9001_wb_f";
        const string auto = "pants_9010_wl_f";
        const string autoMat = "pants_9011_wl_f";
        var dir = Path.Combine(AssetCatalog.ExportRootDir, auto);
        var dirMat = Path.Combine(AssetCatalog.ExportRootDir, autoMat);
        try
        {
            Directory.CreateDirectory(dir);
            var manifest = new NewAssetManifest(auto, StylesBuilder.HashName(auto), "pants", "wl", "F", 9010,
                null, null, ["x"], null, 0, null, AssetCatalog.KindCrossSlot, src);
            File.WriteAllText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(manifest, NewAssetManifest.Json));

            var reuse = svc.Resolve(src, "pants", "wl");
            Eq("crossSlot.reuse.name", auto, reuse.Name ?? "(null)");
            Eq("crossSlot.reuse.id", StylesBuilder.HashName(auto), reuse.Id);
            Check("crossSlot.reuse.notCreated", !reuse.Created);
            Eq("crossSlot.reuse.error", "(null)", reuse.Error ?? "(null)");

            // 手选材质一致才复用；空材质（行里没选材质）照旧复用
            Directory.CreateDirectory(dirMat);
            var manifestMat = new NewAssetManifest(autoMat, StylesBuilder.HashName(autoMat), "pants", "wl", "F", 9011,
                "m_chosen", null, ["x"], null, 0, null, AssetCatalog.KindCrossSlot, src);
            File.WriteAllText(Path.Combine(dirMat, "asset.json"), JsonSerializer.Serialize(manifestMat, NewAssetManifest.Json));
            catalog.Refresh();
            var reuseMat = svc.Resolve(src, "pants", "wl", "m_chosen");
            Eq("crossSlot.reuse.material.name", autoMat, reuseMat.Name ?? "(null)");
            var mismatch = svc.Resolve(src, "pants", "wl", "m_other");
            Check("crossSlot.materialMismatch.notReused", mismatch.Name == null && !mismatch.Created,
                $"{mismatch.Name}|{mismatch.Created}");

            // 同槽：原版/导入资产本来就属于这个槽（pants wl → pants wl）不转
            var same = svc.Resolve("pants_9002_wl_f", "pants", "wl");
            Check("crossSlot.same.none", same.Name == null && same.Error == null);

            // 认不出的名字（非网格）不管
            var unknown = svc.Resolve("not_a_mesh_name", "pants", "wl");
            Check("crossSlot.unknown.none", unknown.Name == null && unknown.Error == null);

            // 目标槽不支持（weapon 这种分类）→ asset_retarget_failed
            var bad = svc.Resolve("pants_9002_wl_f", "weapon", "wl");
            Eq("crossSlot.badSlot.error", "asset_retarget_failed", bad.Error ?? "(null)");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 尽力清理 */ }
            try { if (Directory.Exists(dirMat)) Directory.Delete(dirMat, true); } catch { /* 尽力清理 */ }
        }
    }
}
