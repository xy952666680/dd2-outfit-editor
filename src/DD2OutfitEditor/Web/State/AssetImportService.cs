using System.Text.Json;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 导入 / 恢复 / 删除 / 上传落盘（第3批 3A；两库版）：原 NewAssetState 的 Import/ImportCore/Restore/Remove/SaveUploadAsync
/// 与启动旧壳修复；共享 <see cref="AssetCatalog.Gate"/>，清单缓存与修复动作走 AssetCatalog。
/// 写入目标库按 <c>kind</c>：null = 导入库（手动导入原件），非空 = 导出库（replace / edited / cross-slot 派生件）。
/// </summary>
public sealed class AssetImportService
{
    private const int ShapeVersion = AssetCatalog.ShapeVersion;

    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly AssetCatalog _catalog;
    private readonly Action<string?> _setError;

    public AssetImportService(AppHost host, WorkspaceState workspace, AssetCatalog catalog, Action<string?> setError)
    {
        _host = host;
        _workspace = workspace;
        _catalog = catalog;
        _setError = setError;
    }

    public event Action? Changed;

    /// <summary>导入一件资产（手动导入 → 导入库）：算好四件套 → 按名字落盘 → 登记进候选列表。</summary>
    public NewAssetResult Import(string meshPath, string? mdfPath, string? chainPath, string? clspPath, string? name,
        string? sourceHint = null) =>
        ImportCore(meshPath, mdfPath, chainPath, clspPath, name, sourceHint, null, null, notify: true);

    /// <summary>
    /// 落盘的唯一实现（手动导入与导出库派生件共用）：算四件套 → 写入目标库 → 登记 → 候选。
    /// <paramref name="kind"/> = null 写导入库；= replace / edited / cross-slot 写导出库（<paramref name="from"/> = 源网格名）。
    /// </summary>
    internal NewAssetResult ImportCore(string meshPath, string? mdfPath, string? chainPath, string? clspPath, string? name,
        string? sourceHint, string? kind, string? from, bool notify, string? expectedMeshFp = null,
        string? materialName = null)
    {
        // 先把散文件索引刷成磁盘现状：否则重导同名资产时，索引里还留着上一版的路径，
        // 挑材质表会挑到自己的旧副本（文件已被删 → 读一半就炸）。
        _catalog.Refresh();
        NewAssetResult result;
        try
        {
            result = NewAssetService.Build(_host, new NewAssetInput(meshPath, mdfPath, chainPath, clspPath, name, sourceHint, materialName));
        }
        catch (Exception e)
        {
            // Build 里的解析/建包可能抛（损坏的源文件之类）：当导入失败处理，不让异常穿出到 UI / 导出流程
            AppPaths.Log($"import build failed: {e.GetType().Name}: {e.Message}");
            if (notify) _setError("build_failed");
            return NewAssetResult.Fail("build_failed");
        }
        if (notify) _setError(result.Error);
        if (result.Error != null || result.Name == null) return result;

        var root = AssetCatalog.RootFor(kind);
        var dir = Path.Combine(root, result.Name);
        var tmp = Path.Combine(root, ".tmp-" + result.Name + "-" + Guid.NewGuid().ToString("N"));
        string? bak = null;
        var committed = false;
        try
        {
            lock (_catalog.Gate)
            {
                Directory.CreateDirectory(root);
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);

                var wrote = new List<string>(result.Files.Count);
                foreach (var file in result.Files)
                {
                    var target = Path.Combine(tmp, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, file.Bytes);
                    wrote.Add(file.Path);
                }

                // 登记内容特征（先算临时目录里那份）。出包比对、恢复校验、编号占用都靠它。
                var meshRel = result.Files.FirstOrDefault(f => f.Path.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
                var fp = meshRel == null
                    ? ""
                    : AssetRegistry.FingerprintOf(Path.Combine(tmp, meshRel.Path.Replace('/', Path.DirectorySeparatorChar)));
                if (expectedMeshFp != null && !string.Equals(fp, expectedMeshFp, StringComparison.OrdinalIgnoreCase))
                {
                    // 恢复校验失败：临时目录撤掉；旧目录 / 登记行 / 清单一个字节不动
                    try { Directory.Delete(tmp, true); } catch { /* 尽力清理 */ }
                    AppPaths.Log($"import aborted {result.Name}: rebuilt content does not match expected fp");
                    if (notify) _setError("restore_fp_mismatch");
                    return NewAssetResult.Fail("restore_fp_mismatch");
                }

                // 清单最后写：临时目录里没有 asset.json 就不会被 LoadLocked 当成一件资产
                var manifest = new NewAssetManifest(
                    result.Name, result.Id, result.Category ?? "", result.Part, result.Gender,
                    result.Number, result.Material, result.Note, wrote, result.Gids, ShapeVersion, result.Source,
                    kind, from);
                File.WriteAllText(Path.Combine(tmp, "asset.json"),
                    JsonSerializer.Serialize(manifest, NewAssetManifest.Json));

                // 原子换入：旧目录先挪成 .bak，再把临时目录换到正式名，成功后才删 .bak / 写登记
                if (Directory.Exists(dir))
                {
                    bak = dir + ".bak-" + Guid.NewGuid().ToString("N");
                    Directory.Move(dir, bak);
                }
                try
                {
                    Directory.Move(tmp, dir);
                }
                catch
                {
                    if (bak != null && Directory.Exists(bak) && !Directory.Exists(dir)) Directory.Move(bak, dir);
                    bak = null;
                    throw;
                }
                committed = true;
                _catalog.InvalidateLocked(); // 下次访问重新扫盘

                _host.Assets.Upsert(new AssetRecord(
                    result.Id, result.Name, result.Number, result.Category ?? "", result.Part, result.Gender,
                    fp, result.Material, result.Source,
                    DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

                if (bak != null)
                {
                    try { Directory.Delete(bak, true); } catch (Exception e) { AppPaths.Log($"import backup cleanup failed {bak}: {e.Message}"); }
                    bak = null;
                }
            }
        }
        catch (Exception e)
        {
            AppPaths.Log($"import failed {result.Name}: {e.GetType().Name}: {e.Message}");
            if (!committed)
            {
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { /* 尽力清理 */ }
                if (bak != null && Directory.Exists(bak) && !Directory.Exists(dir))
                {
                    try { Directory.Move(bak, dir); } catch (Exception me) { AppPaths.Log($"import rollback failed {bak}: {me.Message}"); }
                }
            }
            if (notify) _setError("io_error");
            return NewAssetResult.Fail("io_error");
        }

        _catalog.ApplyToHost();
        _workspace.RegisterExtraName(result.Name);   // 名字 ↔ 哈希双向登记，字段面板才选得中
        AppPaths.Log(kind == AssetCatalog.KindCrossSlot
            ? $"New asset auto-generated for cross-slot: {result.Name} (id {result.Id}, from {from}, {result.Files.Count} files)"
            : kind is AssetCatalog.KindReplace or AssetCatalog.KindEdited
                ? $"New derived asset ({kind}): {result.Name} (id {result.Id}, {result.Files.Count} files)"
                : $"New asset imported: {result.Name} (id {result.Id}, {result.Files.Count} files)");
        if (notify) Changed?.Invoke();
        return result;
    }

    /// <summary>
    /// 改一件资产自带的材质副本（材质下拉在资产网格的行上选了别的 mdf2）：把选中的 mdf2 字节写到那份副本、
    /// 清单 Material 记成选中的名字。壳里写的是副本路径、文件名/路径不变（游戏按壳读这份副本），
    /// 所以改材质只换字节、不重做壳。返回 null = 成功；否则错误码。
    /// </summary>
    public string? SetAssetMaterial(string name, string mdfName)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(mdfName)) return "not_found";
        var mdf = mdfName.Trim();
        var manifest = _catalog.Assets.FirstOrDefault(m => !m.Missing
            && !string.Equals(m.Kind, AssetCatalog.KindReplace, StringComparison.Ordinal)
            && string.Equals(m.Name, name, StringComparison.Ordinal));
        if (manifest == null) return "not_found";
        var bytes = _host.Files.Read(mdf, "mdf2");
        if (bytes == null) return "material_unreadable";
        var rel = manifest.Files.FirstOrDefault(f => f.Contains(".mdf2", StringComparison.OrdinalIgnoreCase));
        if (rel == null) return "material_copy_missing";
        try
        {
            lock (_catalog.Gate)
            {
                var dir = Path.Combine(manifest.RootDir, manifest.Name);
                var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) return "material_copy_missing";
                AtomicFile.WriteBytes(path, bytes);
                var next = manifest with { Material = mdf };
                AtomicFile.WriteText(Path.Combine(dir, "asset.json"),
                    JsonSerializer.Serialize(next, NewAssetManifest.Json));
                _catalog.InvalidateLocked();
            }
            var row = _host.Assets.FindByName(name);
            if (row != null) _host.Assets.Upsert(row with { Material = mdf });
            MeshMaterials.Clear();
        }
        catch (Exception e)
        {
            AppPaths.Log($"asset material rewrite failed {name} -> {mdf}: {e.Message}");
            return "io_error";
        }
        AppPaths.Log($"asset material changed: {name} -> {mdf}");
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// 删除导入库的一件原件：<b>先看引用</b> —— 样式槽位引用 + 由它派生的导出库件（改组件 / 跨槽件）都算，有引用一律拒绝。
    /// </summary>
    public RemoveResult RemoveImport(string name)
    {
        if (!AssetCatalog.IsSafeAssetName(name)) return new RemoveResult(false, "bad_name", 0);
        _catalog.Refresh();
        var manifest = _catalog.Assets.FirstOrDefault(m => m.IsImport && !m.Missing &&
            string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        var id = manifest?.Id ?? _host.Assets.FindByName(name)?.Id ?? StylesBuilder.HashName(name);
        var refs = _workspace.Referrers(id).Count + _catalog.DerivedChildrenOf(name).Count;
        if (refs > 0)
        {
            AppPaths.Log($"asset remove refused: {name} (id {id}) still referenced by {refs} ref(s) including derived");
            _setError("asset_in_use");
            return new RemoveResult(false, "asset_in_use", refs);
        }

        lock (_catalog.Gate)
        {
            var dir = Path.Combine(AssetCatalog.RootDir, manifest?.Name ?? name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            _host.Assets.Remove(name);
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();
        }
        AppPaths.Log($"Import asset removed: {name} (id {id})");
        _workspace.UnregisterExtraName(name);
        Changed?.Invoke();
        return new RemoveResult(true, null, 0);
    }

    /// <summary>
    /// 删除导出库的一件派生件（replace / edited / cross-slot）：有样式槽位引用就拒绝。
    /// 同名导入原件还在的话，登记行按导入原件恢复（fp 重算）；否则删掉登记行。
    /// </summary>
    public RemoveResult RemoveDerived(string name)
    {
        if (!AssetCatalog.IsSafeAssetName(name)) return new RemoveResult(false, "bad_name", 0);
        _catalog.Refresh();
        var manifest = _catalog.Assets.FirstOrDefault(m => m.IsDerived &&
            string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        if (manifest == null) return new RemoveResult(false, "not_derived", 0);
        var refs = _workspace.Referrers(manifest.Id).Count;
        if (refs > 0)
        {
            AppPaths.Log($"derived asset remove refused: {name} (kind {manifest.Kind}) still referenced by {refs} slot(s)");
            _setError("asset_in_use");
            return new RemoveResult(false, "asset_in_use", refs);
        }

        lock (_catalog.Gate)
        {
            var dir = Path.Combine(AssetCatalog.ExportRootDir, manifest.Name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            _host.Assets.Remove(manifest.Name);
            _catalog.InvalidateLocked();
            var back = _catalog.LoadLocked().FirstOrDefault(m => m.IsImport && !m.Missing &&
                string.Equals(m.Name, manifest.Name, StringComparison.OrdinalIgnoreCase));
            if (back != null) RestoreRegistryFromManifestLocked(back);
            _catalog.ApplyToHost();
        }
        AppPaths.Log($"Derived asset removed: {name} (kind {manifest.Kind}, id {manifest.Id})");
        _workspace.UnregisterExtraName(name);
        Changed?.Invoke();
        return new RemoveResult(true, null, 0);
    }

    /// <summary>登记行按清单恢复（删掉同名派生件后把导入原件重新登记：fp 从磁盘那份重算）。</summary>
    private void RestoreRegistryFromManifestLocked(NewAssetManifest manifest)
    {
        var meshRel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
        var path = meshRel == null ? null : Path.Combine(manifest.RootDir, manifest.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
        var fp = path != null && File.Exists(path) ? AssetRegistry.FingerprintOf(path) : "";
        _host.Assets.Upsert(new AssetRecord(
            manifest.Id, manifest.Name, manifest.Number, manifest.Category ?? "", manifest.Part, manifest.Gender,
            fp, manifest.Material, manifest.Source,
            DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// 恢复一件「目录被外面删掉」的资产：<b>用户自己选文件，软件只校验特征</b>。
    /// 特征对得上 → 用**原来的名字**重建（id = HashName(名字) 因此不变，旧引用重新有着落；派生件写回导出库）；
    /// 对不上 → 直接拒，一个字节都不落盘。
    /// </summary>
    public NewAssetResult Restore(string name, string meshPath)
    {
        if (!AssetCatalog.IsSafeAssetName(name)) return NewAssetResult.Fail("bad_name");
        var row = _host.Assets.FindByName(name);
        if (row == null) return NewAssetResult.Fail("asset_not_registered");
        if (!File.Exists(meshPath)) return NewAssetResult.Fail("file_missing");
        if (string.IsNullOrEmpty(row.Fp)) return NewAssetResult.Fail("asset_no_fingerprint");
        var existing = _catalog.Assets.FirstOrDefault(m => !m.Missing && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

        var fp = AssetRegistry.FingerprintOf(meshPath);
        if (!string.Equals(fp, row.Fp, StringComparison.OrdinalIgnoreCase))
        {
            AppPaths.Log($"restore rejected {name}: fp {fp[..Math.Min(12, fp.Length)]}… != {row.Fp[..Math.Min(12, row.Fp.Length)]}…");
            _setError("restore_fp_mismatch");
            return NewAssetResult.Fail("restore_fp_mismatch");
        }

        // 名字必须固定成原来那个：换名字 = 换 id = 旧引用全断，恢复就白做了。
        var result = ImportCore(meshPath, null, null, null, name, row.Source, existing?.Kind, existing?.From,
            notify: false, expectedMeshFp: row.Fp);
        if (result.Error != null)
        {
            _setError(result.Error);
            if (result.Error != "restore_fp_mismatch")
                AppPaths.Log($"restore failed {name}: {result.Error}");
            return result;
        }

        AppPaths.Log($"New asset restored: {name} (id {row.Id})");
        Changed?.Invoke();
        return result;
    }

    /// <summary>把用户选的文件落到临时目录，返回磁盘路径（真正的落盘在 <see cref="Import"/> 里按名字分文件夹）。</summary>
    public async Task<string> SaveUploadAsync(string fileName, Stream stream)
    {
        var dir = Path.Combine(AppPaths.DataDir, "imports-incoming");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileName(fileName));
        await using (var fs = File.Create(target))
            await stream.CopyToAsync(fs);
        return target;
    }

    /// <summary>启动后把落盘的资产登记进候选目录 + 文件索引（幂等）。</summary>
    public void RegisterImported()
    {
        FixLegacyShells();
        _catalog.HealTruncatedFiles();
        _catalog.BackfillRegistry();
        _catalog.ApplyToHost();
    }

    /// <summary>
    /// 旧版把 <c>skin_id</c> 写成网格名哈希，游戏里皮肤目录查不到 → 整件棋盘格（材质丢失）。
    /// 这里按「skin_id == mesh_id」认出这种壳，用落盘的网格重做一遍（材质仍按网格里的材质名反查）。
    /// </summary>
    private void FixLegacyShells()
    {
        try { FixLegacyShellsCore(); }
        catch (Exception e) { AppPaths.Log("asset rebuild crashed: " + e.Message); }
    }

    private void FixLegacyShellsCore()
    {
        var fixedCount = 0;
        foreach (var manifest in _catalog.Assets.ToList())
        {
            // 每条独立兜底：一件坏（读不到 / 重做失败）不打断后面那些
            try
            {
                var dir = Path.Combine(manifest.RootDir, manifest.Name);
                if (!Directory.Exists(dir)) continue;
                var prefab = Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
                    .FirstOrDefault(f => f.Contains($"{Path.DirectorySeparatorChar}prefabs{Path.DirectorySeparatorChar}"));
                if (prefab == null) continue;
                // 壳形状版本落后就重做（规则一改 +1，比「按文件猜」可靠）
                if (manifest.Shape >= ShapeVersion) continue;

                var mesh = Directory.EnumerateFiles(dir, "*.mesh*", SearchOption.AllDirectories).FirstOrDefault();
                if (mesh == null) continue;
                var mdf = Directory.EnumerateFiles(dir, "*.mdf2*", SearchOption.AllDirectories).FirstOrDefault();
                var chain = Directory.EnumerateFiles(dir, "*.chain*", SearchOption.AllDirectories).FirstOrDefault();
                var clsp = Directory.EnumerateFiles(dir, "*.clsp*", SearchOption.AllDirectories).FirstOrDefault();
                var result = ImportCore(mesh, mdf, chain, clsp, manifest.Name, manifest.Source,
                    manifest.Kind, manifest.From, notify: true);
                if (result.Error == null) fixedCount++;
                else AppPaths.Log($"asset rebuild failed {manifest.Name}: {result.Error}");
            }
            catch (Exception e)
            {
                AppPaths.Log($"asset rebuild failed {manifest.Name}: {e.GetType().Name}: {e.Message}");
            }
        }
        if (fixedCount > 0) AppPaths.Log($"assets rebuilt (legacy skin_id): {fixedCount}");
    }
}
