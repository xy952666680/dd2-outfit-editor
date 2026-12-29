using System.Text.Json;
using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 网格手术事务：SaveNow 失败 → 撤内存掩码 + 回滚网格/清单/登记行；新替换件回滚整目录删掉 ----
    private static void MeshSurgeryTxTests()
    {
        var host = new AppHost();
        var workspace = new WorkspaceState(host, new EditStore());
        var assets = new NewAssetState(host, workspace);
        const string mesh = "pants_9201_wl_f";
        const string rel = "natives/STM/test/mesh_tx.mesh.1";
        var dir = Path.Combine(NewAssetState.RootDir, mesh);
        var meshPath = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        var manifestPath = Path.Combine(dir, "asset.json");
        var editsPath = Path.Combine(AppPaths.DataDir, "edits.json");
        byte[]? prevEdits = File.Exists(editsPath) ? File.ReadAllBytes(editsPath) : null;
        try
        {
            var oldBytes = new byte[] { 1, 2, 3, 4 };
            var newBytes = new byte[] { 9, 8, 7, 6, 5 };
            Directory.CreateDirectory(Path.GetDirectoryName(meshPath)!);
            File.WriteAllBytes(meshPath, oldBytes);
            var manifest = new NewAssetManifest(mesh, StylesBuilder.HashName(mesh), "pants", "wl", "F", 9201,
                null, "replace", [rel], [0], 0, mesh, null, null, Replace: true);
            var manifestJson = JsonSerializer.Serialize(manifest, NewAssetManifest.Json);
            File.WriteAllText(manifestPath, manifestJson);
            var oldFp = AssetRegistry.FingerprintOf(meshPath);
            host.Assets.Upsert(new AssetRecord(manifest.Id, mesh, 9201, "pants", "wl", "F", oldFp, null, mesh, "now"));

            var row = new StyleRow { Style = "pants_001", Category = "Pants", Gender = "F", Number = 1 };
            row.Parts["wl"] = new PartSlots { MeshId = "0", PartsEnable = "0", SubPartsEnable = "0" };
            workspace.Select(row);
            var prevMask = workspace.Selected?.Parts["wl"][5] ?? "";

            // 让 edits.json 不可写（路径上是目录）：SaveNow 必失败
            if (File.Exists(editsPath)) File.Delete(editsPath);
            Directory.CreateDirectory(editsPath);

            var forgot = 0;
            var surgery = new MeshSurgeryResult(newBytes, null, [0, 55], []);
            var err = MeshSurgeryTx.Run(host, assets, workspace,
                new MeshSurgeryTxRequest(mesh, "wl", true, [0], surgery), _ => forgot++);
            Eq("meshTx.saveFailed.code", "save_failed", err ?? "(null)");
            Eq("meshTx.saveFailed.draftKept", 0, forgot);
            Check("meshTx.saveFailed.meshRestored",
                File.Exists(meshPath) && File.ReadAllBytes(meshPath).AsSpan().SequenceEqual(oldBytes));
            Eq("meshTx.saveFailed.manifestRestored", manifestJson, File.ReadAllText(manifestPath));
            Eq("meshTx.saveFailed.registryRestored", oldFp, host.Assets.FindByName(mesh)?.Fp ?? "(null)");
            Eq("meshTx.saveFailed.maskRestored", prevMask, workspace.Selected?.Parts["wl"][5] ?? "(null)");

            // 恢复 edits.json 可写：正常路径写盘、掩码补位、ForgetMesh 回调发生
            Directory.Delete(editsPath, true);
            if (prevEdits != null) File.WriteAllBytes(editsPath, prevEdits);
            var forgotOk = 0;
            var err2 = MeshSurgeryTx.Run(host, assets, workspace,
                new MeshSurgeryTxRequest(mesh, "wl", true, [0], surgery), _ => forgotOk++);
            Eq("meshTx.ok.code", "(null)", err2 ?? "(null)");
            Eq("meshTx.ok.forgot", 1, forgotOk);
            Check("meshTx.ok.meshWritten", File.ReadAllBytes(meshPath).AsSpan().SequenceEqual(newBytes));
            Check("meshTx.ok.maskChanged", (workspace.Selected?.Parts["wl"][5] ?? "0") != "0");
            Check("meshTx.ok.editsSaved", File.Exists(editsPath));

            // 拆掉本次测试资产 + 恢复 edits.json，别影响后面的用例
            try { Directory.Delete(dir, true); } catch { /* 尽力清理 */ }
            try { host.Assets.Remove(mesh); } catch { /* 尽力清理 */ }
        }
        finally
        {
            try { if (Directory.Exists(editsPath)) Directory.Delete(editsPath, true); } catch { /* 尽力清理 */ }
            if (prevEdits != null)
            {
                try { File.WriteAllBytes(editsPath, prevEdits); } catch { /* 尽力清理 */ }
            }
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* 尽力清理 */ }
        }
    }
}
