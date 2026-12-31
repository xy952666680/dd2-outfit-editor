using System.Text.Json;
using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 两库：导入库只放原件、导出库放派生件（replace / edited / cross-slot）；还原 = 删导出库那件 ----
    private static void ReplaceRevert()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var state = new NewAssetState(host, workspace);

        const string keep = "pants_9001_wl_f";
        const string drop = "pants_9002_wl_f";
        var keepDir = Path.Combine(NewAssetState.RootDir, keep);          // 导入库原件
        var dropDir = Path.Combine(NewAssetState.ExportRootDir, drop);    // 导出库替换件（原版改组覆盖）
        try
        {
            Directory.CreateDirectory(keepDir);
            Directory.CreateDirectory(dropDir);

            // 导入库原件（Kind 空）：不是派生件，还原 / 删派生必须拒
            var manual = new NewAssetManifest(keep, StylesBuilder.HashName(keep), "pants", "wl", "F", 9001,
                null, null, ["natives/STM/pants/900/keep.mesh.1"], null, 0);
            File.WriteAllText(Path.Combine(keepDir, "asset.json"),
                JsonSerializer.Serialize(manual, NewAssetManifest.Json));

            // 导出库：原版网格改组的覆盖件（Kind replace，原名 + 原版条目路径的松散覆盖）
            var replace = new NewAssetManifest(drop, StylesBuilder.HashName(drop), "pants", "wl", "F", 9002,
                null, "replace", ["natives/STM/Character/_kit/_equipment/pants/900/drop.mesh.1"], [0, 30], 0,
                drop, AssetCatalog.KindReplace, drop);
            File.WriteAllText(Path.Combine(dropDir, "asset.json"),
                JsonSerializer.Serialize(replace, NewAssetManifest.Json));

            Check("replace.listed", state.Assets.Any(a => a.IsReplace && a.Name == drop), "派生件没进清单");
            Eq("replace.manual-not-derived", true, state.Assets.Any(a => a.IsImport && a.Name == keep));
            Check("replace.isReplaced", state.IsReplaced(drop) && !state.IsReplaced(keep));
            Check("replace.canRevert", state.CanRevert(drop) && !state.CanRevert(keep));

            Eq("replace.revert.refuse-manual", "not_replacement", state.RevertReplace(keep) ?? "(null)");
            Check("replace.revert.keep-dir", Directory.Exists(keepDir), "拒了还删了导入库目录");

            Eq("replace.revert.ok", "(null)", state.RevertReplace(drop) ?? "(null)");
            Check("replace.revert.dir-gone", !Directory.Exists(dropDir), "导出库那一件没删掉");
            Check("replace.revert.gone-from-list", state.Assets.All(a => a.Name != drop), "还原后还在清单里");
            Eq("replace.revert.registry-gone", null, host.Assets.FindByName(drop));
            // 还原先挪到两库外备份区、成功后才删：备份区不留残留、也不会被当成一件资产再扫回来
            var revertBackups = Path.Combine(AppPaths.DataDir, "backups", "mesh-revert");
            Check("replace.revert.backup-cleaned",
                !Directory.Exists(revertBackups) ||
                Directory.GetDirectories(revertBackups).All(d => !Path.GetFileName(d).StartsWith(drop, StringComparison.Ordinal)));

            Eq("replace.revert.again", "not_replacement", state.RevertReplace(drop) ?? "(null)");
            Eq("replace.revert.bad-name", "bad_name", state.RevertReplace("../pants_9002_wl_f") ?? "(null)");
        }
        finally
        {
            try { if (Directory.Exists(keepDir)) Directory.Delete(keepDir, true); } catch { /* 尽力清理 */ }
            try { if (Directory.Exists(dropDir)) Directory.Delete(dropDir, true); } catch { /* 尽力清理 */ }
        }
    }

    // ---- 导出只导不生成：资产文件不在 → 打包报 import_file_missing 且不新建任何资产 + 恢复特征不符不动旧目录 ----
    private static void PackRetargetFailure()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var state = new NewAssetState(host, workspace);
        const string name = "pants_9099_wl_f";
        var dir = Path.Combine(NewAssetState.RootDir, name);
        var outDir = Path.Combine(Path.GetTempPath(), "dd2oe-pack-fail-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(outDir);
            var manifest = new NewAssetManifest(name, StylesBuilder.HashName(name), "pants", "wl", "F", 9099,
                null, null, ["natives/STM/Character/_kit/_equipment/pants/9099/pants_9099_wl_f.mesh.1"], null, 0);
            File.WriteAllText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(manifest, NewAssetManifest.Json));

            // 资产目录里没有实际网格文件：导出只打包（不生成副本）→ 读文件时 import_file_missing
            workspace.RegisterExtraName(name);   // 名字认得（悬空检查过），才轮到打包阶段
            var row = new StyleRow { Style = "tops_001", Category = "Tops", Gender = "F", Number = 1 };
            var entry = new ExportEntry(row, new Dictionary<string, object?> { ["_WbMeshID"] = name });
            var rowsBefore = host.Assets.Rows.Count;
            var dirCountBefore = Directory.GetDirectories(NewAssetState.RootDir).Length;
            var packed = state.Pack(outDir, [entry], "PackFail");
            Eq("pack.missingAssetFile", "import_file_missing", packed.error ?? "(null)");
            Check("pack.missingAssetFile.noZip", Directory.Exists(outDir) && Directory.GetFiles(outDir).Length == 0);
            // 导出不生成任何资产：目录数 / 登记表都不变
            Eq("pack.noNewDir", dirCountBefore, Directory.GetDirectories(NewAssetState.RootDir).Length);
            Eq("pack.registryUnchanged", rowsBefore, host.Assets.Rows.Count);

            // 恢复：登记指纹与实际文件不符 → 拒、旧目录原样（不先删后建）
            var rowRec = new AssetRecord(manifest.Id, name, 9099, "pants", "wl", "F", "deadbeef", null, null, "now");
            host.Assets.Upsert(rowRec);
            var marker = Path.Combine(dir, "keep.txt");
            File.WriteAllText(marker, "keep");
            var junk = Path.Combine(outDir, "junk.mesh");
            File.WriteAllText(junk, "junk");
            var restored = state.Restore(name, junk);
            Eq("restore.mismatch.refused", "restore_fp_mismatch", restored.Error ?? "(null)");
            Check("restore.mismatch.oldDirKept", File.Exists(marker) && Directory.Exists(dir));
            Eq("restore.mismatch.registryKept", "deadbeef", host.Assets.FindByName(name)?.Fp ?? "(null)");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 尽力清理 */ }
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); } catch { /* 尽力清理 */ }
        }
    }

    // ---- 修改管理左栏的数据源：导出库全部派生件（目录在的），全部恢复只删导出库、导入库原件不动 ----
    private static void ReplaceListAndRevertAll()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var state = new NewAssetState(host, workspace);

        const string manual = "pants_9011_wl_f";
        const string repA = "pants_9012_wl_f";
        const string repB = "pants_9013_wl_f";
        var importDir = Path.Combine(NewAssetState.RootDir, manual);
        var dirs = new[] { repA, repB }.Select(n => Path.Combine(NewAssetState.ExportRootDir, n)).ToArray();
        try
        {
            Directory.CreateDirectory(importDir);
            File.WriteAllText(Path.Combine(importDir, "asset.json"), JsonSerializer.Serialize(
                new NewAssetManifest(manual, StylesBuilder.HashName(manual), "pants", "wl", "F", 9011, null, null, ["x"], null, 0),
                NewAssetManifest.Json));
            foreach (var (name, number, dir) in new[] { (repA, 9012, dirs[0]), (repB, 9013, dirs[1]) })
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(
                    new NewAssetManifest(name, StylesBuilder.HashName(name), "pants", "wl", "F", number, null, null, ["x"], null, 0,
                        name, AssetCatalog.KindReplace, name),
                    NewAssetManifest.Json));
            }

            var names = state.ReplacedNames();
            Eq("replace.list.count", 2, names.Count);
            Eq("replace.list.noImport", false, names.Contains(manual));
            Eq("replace.list.sorted", repA, names[0]);

            Eq("replace.revertAll.count", 2, state.RevertAllReplaces());
            Check("replace.revertAll.dirsGone", !Directory.Exists(dirs[0]) && !Directory.Exists(dirs[1]));
            Check("replace.revertAll.importKept", Directory.Exists(importDir));
            Eq("replace.revertAll.nowEmpty", 0, state.ReplacedNames().Count);
        }
        finally
        {
            try { if (Directory.Exists(importDir)) Directory.Delete(importDir, true); } catch { /* 尽力清理 */ }
            foreach (var dir in dirs)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 尽力清理 */ }
            }
        }
    }

    // ---- 两库关系：导入件改组 → 导出库多一件同名 edited，导入库原件不动；导入原件引用数含派生件、有派生件不可删 ----
    private static void TwoLibraryEdited()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var state = new NewAssetState(host, workspace);
        const string name = "pants_9020_wl_f";
        const string rel = "natives/STM/Character/_kit/_equipment/pants/9020/pants_9020_wl_f.mesh.1";
        const string shellRel = "natives/STM/AppSystem/CharaEdit/ch000/Parts/pants/wl/mesh/pants_9020_wl_f.pfb.18";
        var importDir = Path.Combine(NewAssetState.RootDir, name);
        var exportDir = Path.Combine(NewAssetState.ExportRootDir, name);
        var importMesh = Path.Combine(importDir, rel.Replace('/', Path.DirectorySeparatorChar));
        var importShell = Path.Combine(importDir, shellRel.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(importMesh)!);
            Directory.CreateDirectory(Path.GetDirectoryName(importShell)!);
            var orig = new byte[] { 1, 2, 3, 4 };
            File.WriteAllBytes(importMesh, orig);
            File.WriteAllBytes(importShell, [9, 9]);
            var manifest = new NewAssetManifest(name, StylesBuilder.HashName(name), "pants", "wl", "F", 9020,
                null, null, [rel, shellRel], [0], 9, name);
            File.WriteAllText(Path.Combine(importDir, "asset.json"), JsonSerializer.Serialize(manifest, NewAssetManifest.Json));
            host.Assets.Upsert(new AssetRecord(manifest.Id, name, 9020, "pants", "wl", "F",
                AssetRegistry.FingerprintOf(importMesh), null, name, "now"));

            var edited = state.WriteMesh(name, new byte[] { 5, 6, 7, 8 }, [0, 3]);
            Eq("twoLib.edited.write", "(null)", edited ?? "(null)");
            // 导入库原件一字节不动
            Check("twoLib.import.untouched", File.ReadAllBytes(importMesh).AsSpan().SequenceEqual(orig) && File.Exists(importShell));
            // 导出库多一件同名 edited（继承导入件文件 + 新 mesh 字节）
            Check("twoLib.export.exists", Directory.Exists(exportDir) && File.Exists(Path.Combine(exportDir, "asset.json")));
            var entry = state.Assets.Single(a => a.IsEdited && a.Name == name);
            Eq("twoLib.edited.kind", AssetCatalog.KindEdited, entry.Kind ?? "(null)");
            Eq("twoLib.edited.from", name, entry.From ?? "(null)");
            Check("twoLib.edited.filesInherited", entry.Files.Contains(shellRel) && entry.Files.Contains(rel));
            var exportMesh = Path.Combine(exportDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Check("twoLib.edited.mesh", File.Exists(exportMesh) &&
                File.ReadAllBytes(exportMesh).AsSpan().SequenceEqual(new byte[] { 5, 6, 7, 8 }));
            Check("twoLib.edited.shellCopied", File.Exists(Path.Combine(exportDir, shellRel.Replace('/', Path.DirectorySeparatorChar))));
            Check("twoLib.isReplaced", state.IsReplaced(name) && state.CanRevert(name));

            // 导入原件的引用数把派生件算进去 → 不可删
            var importEntry = state.Assets.Single(a => a.IsImport && a.Name == name);
            Eq("twoLib.import.refCount", 1, state.RefCount(importEntry));
            Check("twoLib.import.children", state.ChildNames(name).Contains(name));
            Eq("twoLib.import.removeRefused", "asset_in_use", state.RemoveImport(name).Error ?? "(null)");
            Check("twoLib.import.keptAfterRefuse", Directory.Exists(importDir));

            // 删派生件 → 导出库那件没了，导入库原件重新生效（登记行按导入原件恢复 fp）
            Eq("twoLib.derived.remove", "(null)", state.RemoveDerived(name).Error ?? "(null)");
            Check("twoLib.derived.gone", !Directory.Exists(exportDir));
            Check("twoLib.import.stillThere", File.Exists(importMesh));
            Eq("twoLib.import.fpRestored", AssetRegistry.FingerprintOf(importMesh), host.Assets.FindByName(name)?.Fp ?? "(null)");
        }
        finally
        {
            try { if (Directory.Exists(importDir)) Directory.Delete(importDir, true); } catch { /* 尽力清理 */ }
            try { if (Directory.Exists(exportDir)) Directory.Delete(exportDir, true); } catch { /* 尽力清理 */ }
            try { host.Assets.Remove(name); } catch { /* 尽力清理 */ }
        }
    }
}
