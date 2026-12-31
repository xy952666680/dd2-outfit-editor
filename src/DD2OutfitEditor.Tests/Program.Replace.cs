using System.Text.Json;
using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 网格修改（改组）落盘的替换件：网格管理第三段 + 还原回原版 ----
    // 判据：还原只删导入库那一件（目录 + 登记行），原版名 / id 不动（样式行本来指的就是它）；
    // 手动导入的（Replace=false）一律拒；还原过的不能再还原。
    private static void ReplaceRevert()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var state = new NewAssetState(host, workspace);

        const string keep = "pants_9001_wl_f";
        const string drop = "pants_9002_wl_f";
        var root = NewAssetState.RootDir;
        var keepDir = Path.Combine(root, keep);
        var dropDir = Path.Combine(root, drop);
        try
        {
            Directory.CreateDirectory(keepDir);
            Directory.CreateDirectory(dropDir);

            // 手动导入的（Replace 默认 false）：不是替换件，还原必须拒
            var manual = new NewAssetManifest(keep, StylesBuilder.HashName(keep), "pants", "wl", "F", 9001,
                null, null, ["natives/STM/pants/900/keep.mesh.1"], null, 0);
            File.WriteAllText(Path.Combine(keepDir, "asset.json"),
                JsonSerializer.Serialize(manual, NewAssetManifest.Json));

            // 改组的替换件：原名 + 原版条目路径的松散覆盖
            var replace = new NewAssetManifest(drop, StylesBuilder.HashName(drop), "pants", "wl", "F", 9002,
                null, null, ["natives/STM/Character/_kit/_equipment/pants/900/drop.mesh.1"], [0, 30], 0,
                null, null, null, Replace: true);
            File.WriteAllText(Path.Combine(dropDir, "asset.json"),
                JsonSerializer.Serialize(replace, NewAssetManifest.Json));

            Check("replace.listed", state.Assets.Any(a => a.Replace && a.Name == drop), "替换件没进清单");
            Eq("replace.manual-not-replace", true, state.Assets.Any(a => !a.Replace && a.Name == keep));

            Eq("replace.revert.refuse-manual", "not_replacement", state.RevertReplace(keep) ?? "(null)");
            Check("replace.revert.keep-dir", Directory.Exists(keepDir), "拒了还删了目录");

            Eq("replace.revert.ok", "(null)", state.RevertReplace(drop) ?? "(null)");
            Check("replace.revert.dir-gone", !Directory.Exists(dropDir), "导入库那一件没删掉");
            Check("replace.revert.gone-from-list", state.Assets.All(a => a.Name != drop), "还原后还在清单里");
            Eq("replace.revert.registry-gone", null, host.Assets.FindByName(drop));
            // 还原先挪到导入库外备份区、成功后才删：备份区不留残留、也不会被当成一件资产再扫回来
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

    // ---- 修改管理左栏的两个 Core 入口：列替换件名（只要目录在的 Replace 件）、全部还原 ----
    private static void ReplaceListAndRevertAll()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var state = new NewAssetState(host, workspace);

        const string manual = "pants_9011_wl_f";
        const string repA = "pants_9012_wl_f";
        const string repB = "pants_9013_wl_f";
        var root = NewAssetState.RootDir;
        var dirs = new[] { manual, repA, repB }.Select(n => Path.Combine(root, n)).ToArray();
        try
        {
            foreach (var dir in dirs) Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dirs[0], "asset.json"), JsonSerializer.Serialize(
                new NewAssetManifest(manual, StylesBuilder.HashName(manual), "pants", "wl", "F", 9011, null, null, ["x"], null, 0),
                NewAssetManifest.Json));
            foreach (var (name, number, dir) in new[] { (repA, 9012, dirs[1]), (repB, 9013, dirs[2]) })
            {
                File.WriteAllText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(
                    new NewAssetManifest(name, StylesBuilder.HashName(name), "pants", "wl", "F", number, null, null, ["x"], null, 0,
                        null, null, null, Replace: true),
                    NewAssetManifest.Json));
            }

            var names = state.ReplacedNames();
            Eq("replace.list.count", 2, names.Count);
            Check("replace.list.noManual", names.All(n => n != manual));
            Eq("replace.list.sorted", repA, names[0]);

            Eq("replace.revertAll.count", 2, state.RevertAllReplaces());
            Check("replace.revertAll.dirsGone", !Directory.Exists(dirs[1]) && !Directory.Exists(dirs[2]));
            Check("replace.revertAll.manualKept", Directory.Exists(dirs[0]));
            Eq("replace.revertAll.nowEmpty", 0, state.ReplacedNames().Count);
        }
        finally
        {
            foreach (var dir in dirs)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 尽力清理 */ }
            }
        }
    }
}
