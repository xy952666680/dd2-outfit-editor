using System.Text.Json;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 网格写盘与导出库派生件生命周期（两库版）：
/// 「文件修改」页分组手术只写<b>导出库</b>（<c>data/exports/&lt;名&gt;/</c>），导入库原件永不改：
/// <list type="bullet">
/// <item>原版网格 → <c>Kind: replace</c>（原名 + 原版条目路径的松散覆盖，只有 mesh 一个文件）；</item>
/// <item>导入库原件 → <c>Kind: edited</c>（复制导入库那件的全部文件到导出库、只换 mesh 字节，同名同 id 覆盖导入库那份）；</item>
/// <item>已有派生件（含 cross-slot 跨槽件）→ 原地更新它的 mesh + Gids。</item>
/// </list>
/// 还原 / 删除 = 删导出库那一件（原版回 pak、导入件回导入库原件），不再需要 <c>backups/mesh-group</c> 备份。
/// </summary>
public sealed class MeshWriteStore
{
    private const int ShapeVersion = AssetCatalog.ShapeVersion;
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly AssetCatalog _catalog;
    private readonly Action<string?> _setError;

    public MeshWriteStore(AppHost host, WorkspaceState workspace, AssetCatalog catalog, Action<string?> setError)
    {
        _host = host;
        _workspace = workspace;
        _catalog = catalog;
        _setError = setError;
    }

    public event Action? Changed;
    public event Action<string>? MeshReverted;

    /// <summary>这张网格有没有「已修改」（导出库里有同名件：replace / edited / cross-slot；目录没了的登记行不算）。</summary>
    public bool IsReplaced(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        lock (_catalog.Gate)
        {
            foreach (var m in _catalog.LoadLocked())
                if (m.IsDerived && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(Path.Combine(AssetCatalog.ExportRootDir, m.Name)))
                    return true;
            return false;
        }
    }

    /// <summary>能不能「还原」（删导出库那件回源）：只有原版覆盖件 / 导入件改组副本；跨槽件不能一键还原（会断引用）。</summary>
    public bool CanRevert(string? name) => FindDerived(name) is { } m && (m.IsReplace || m.IsEdited);

    /// <summary>导出库全部派生件名（replace + edited + cross-slot；目录在的；按名字排序）——修改管理「已修改」页网格栏的数据源。</summary>
    public IReadOnlyList<string> ReplacedNames()
    {
        lock (_catalog.Gate)
            return _catalog.LoadLocked()
                .Where(m => m.IsDerived && Directory.Exists(Path.Combine(AssetCatalog.ExportRootDir, m.Name)))
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
    }

    /// <summary>全部派生件还原（修改管理的「全部恢复」；有样式槽位引用的那些会被拒）；返回还原成功的件数。</summary>
    public int RevertAllReplaces()
    {
        var count = 0;
        foreach (var name in ReplacedNames())
            if (RevertReplace(name) == null) count++;
        return count;
    }

    private NewAssetManifest? FindDerived(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_catalog.Gate)
            return _catalog.LoadLocked().FirstOrDefault(m =>
                m.IsDerived && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(Path.Combine(AssetCatalog.ExportRootDir, m.Name)));
    }

    /// <summary>
    /// 还原 / 删除导出库那件：删掉 <c>data/exports/&lt;名&gt;/</c>（原版回 pak、导入件回导入库原件）；
    /// 样式槽位一个字节不用动（replace / edited 的 id / 名字本来就是源那个）。有样式槽位引用一律拒（跨槽件尤其）。
    /// 返回 null = 成功；否则错误码。
    /// </summary>
    public string? RevertReplace(string name)
    {
        if (!AssetCatalog.IsSafeAssetName(name)) return "bad_name";
        var manifest = FindDerived(name);
        if (manifest == null) return "not_replacement";
        var refs = _workspace.Referrers(manifest.Id);
        if (refs.Count > 0)
        {
            AppPaths.Log($"derive revert refused: {name} (kind {manifest.Kind}) still referenced by {refs.Count} slot(s)");
            _setError("asset_in_use");
            return "asset_in_use";
        }

        lock (_catalog.Gate)
        {
            var dir = Path.Combine(AssetCatalog.ExportRootDir, manifest.Name);
            var hadDir = Directory.Exists(dir);
            // 先把目录挪到导入库 / 导出库之外的备份区：删登记失败可原样挪回，成功后再删
            var backupRoot = Path.Combine(AppPaths.DataDir, "backups", "mesh-revert");
            var backup = Path.Combine(backupRoot, manifest.Name + "-" + Guid.NewGuid().ToString("N"));
            if (hadDir)
            {
                try
                {
                    Directory.CreateDirectory(backupRoot);
                    Directory.Move(dir, backup);
                }
                catch (Exception e)
                {
                    AppPaths.Log($"Derive revert failed {manifest.Name}: move dir: {e.Message}");
                    _setError("io_error");
                    return "io_error";
                }
            }

            _host.Assets.Remove(manifest.Name);
            _catalog.InvalidateLocked();
            var back = _catalog.LoadLocked().FirstOrDefault(m => m.IsImport && !m.Missing &&
                string.Equals(m.Name, manifest.Name, StringComparison.OrdinalIgnoreCase));
            if (back != null)
            {
                var meshRel = back.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
                var meshPath = meshRel == null ? null : Path.Combine(AssetCatalog.RootDir, back.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
                _host.Assets.Upsert(new AssetRecord(
                    back.Id, back.Name, back.Number, back.Category ?? "", back.Part, back.Gender,
                    meshPath != null && File.Exists(meshPath) ? AssetRegistry.FingerprintOf(meshPath) : "",
                    back.Material, back.Source,
                    DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
            }

            try
            {
                if (hadDir && Directory.Exists(backup)) Directory.Delete(backup, true);
            }
            catch (Exception e)
            {
                // 备份区不在两库扫描范围：删不掉只留垃圾，不影响还原结果
                AppPaths.Log($"Derive revert backup cleanup failed {backup}: {e.Message}");
            }
            _catalog.ApplyToHost();
        }
        AppPaths.Log($"Derived asset reverted: {manifest.Name} (kind {manifest.Kind}; exports entry removed, source applies again)");
        MeshReverted?.Invoke(manifest.Name);
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// 网格手术写盘前预检（只读）：名字安全 / 目标网格相对路径可解析
    /// （导出库已有件 → 它的；导入库原件 → 沿用它的相对路径建 edited 覆盖；原版 → 游戏条目路径）。返回 null = 可以写。
    /// </summary>
    public string? ValidateMeshWrite(string meshName)
    {
        if (!AssetCatalog.IsSafeAssetName(meshName)) return "bad_name";
        _catalog.Refresh();
        lock (_catalog.Gate)
        {
            var tail = ResolveWriteTargetLocked(meshName);
            return tail.Error;
        }
    }

    /// <summary>网格写盘前的回滚点：原 mesh 字节 / asset.json 原文 / 登记行 / 目录是否原本存在。</summary>
    public sealed record MeshWriteBackup(
        bool DirExisted, string Dir, string MeshPath, byte[]? MeshBytes,
        string ManifestPath, string? ManifestJson, AssetRecord? RegistryRow, string AssetName);

    /// <summary>写盘前拍一份回滚点（只读；解析失败返回 null）。</summary>
    public MeshWriteBackup? CaptureMeshWriteBackup(string meshName)
    {
        if (!AssetCatalog.IsSafeAssetName(meshName)) return null;
        _catalog.Refresh();
        lock (_catalog.Gate)
        {
            var target = ResolveWriteTargetLocked(meshName);
            if (target.Error != null) return null;
            var meshPath = Path.Combine(target.Dir, target.Rel.Replace('/', Path.DirectorySeparatorChar));
            var manifestPath = Path.Combine(target.Dir, "asset.json");
            return new MeshWriteBackup(
                Directory.Exists(target.Dir),
                target.Dir,
                meshPath,
                File.Exists(meshPath) ? File.ReadAllBytes(meshPath) : null,
                manifestPath,
                File.Exists(manifestPath) ? File.ReadAllText(manifestPath) : null,
                _host.Assets.FindByName(target.Manifest?.Name ?? meshName),
                target.Manifest?.Name ?? meshName);
        }
    }

    /// <summary>回滚 <see cref="WriteMesh"/>：恢复旧 mesh / asset.json / 登记行（新建的导出件则整目录删掉），刷索引。</summary>
    public void RollbackMeshWrite(MeshWriteBackup backup)
    {
        lock (_catalog.Gate)
        {
            try
            {
                if (!backup.DirExisted)
                {
                    if (Directory.Exists(backup.Dir)) Directory.Delete(backup.Dir, true);
                }
                else
                {
                    if (backup.MeshBytes != null) AtomicFile.WriteBytes(backup.MeshPath, backup.MeshBytes);
                    else if (File.Exists(backup.MeshPath)) File.Delete(backup.MeshPath);
                    if (backup.ManifestJson != null) AtomicFile.WriteText(backup.ManifestPath, backup.ManifestJson);
                    else if (File.Exists(backup.ManifestPath)) File.Delete(backup.ManifestPath);
                }
            }
            catch (Exception e)
            {
                AppPaths.Log($"mesh write rollback files failed {backup.AssetName}: {e.Message}");
            }
            try
            {
                if (backup.RegistryRow != null) _host.Assets.Upsert(backup.RegistryRow);
                else _host.Assets.Remove(backup.AssetName);
            }
            catch (Exception e)
            {
                AppPaths.Log($"mesh write rollback registry failed {backup.AssetName}: {e.Message}");
            }
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();
        }
        AppPaths.Log($"mesh write rollback: {backup.AssetName}");
    }

    /// <summary>解析一件网格的写入目标（导出库目标目录 / 网格相对路径 / 已有导出件清单 / 错误码）；只读，不建目录。</summary>
    private (string Dir, string Rel, NewAssetManifest? Manifest, NewAssetManifest? Import, string? Error) ResolveWriteTargetLocked(string meshName)
    {
        var list = _catalog.LoadLocked();
        var derived = list.FirstOrDefault(m => m.IsDerived &&
            string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase));
        var dir = Path.Combine(AssetCatalog.ExportRootDir, derived?.Name ?? meshName);
        if (derived != null)
        {
            var meshRel = derived.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (meshRel == null) return (dir, "", derived, null, "mesh_file_missing");
            return (dir, meshRel, derived, null, null);
        }
        var import = list.FirstOrDefault(m => m.IsImport && !m.Missing &&
            string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase));
        if (import != null)
        {
            var meshRel = import.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (meshRel == null) return (dir, "", null, import, "mesh_file_missing");
            return (dir, meshRel, null, import, null);
        }
        // 原版：沿用它在游戏里的条目路径（带版本后缀）当松散覆盖路径
        var entryPath = _host.Files.PathOf(meshName, "mesh");
        if (string.IsNullOrWhiteSpace(entryPath)) return (dir, "", null, null, "mesh_not_found");
        var rel = entryPath.Replace('\\', '/');
        if (rel.StartsWith("natives/", StringComparison.OrdinalIgnoreCase) == false)
        {
            AppPaths.Log($"mesh write refused {meshName}: entry path not under natives/ ({rel})");
            return (dir, rel, null, null, "mesh_path_unsupported");
        }
        return (dir, rel, null, null, null);
    }

    /// <summary>
    /// 「文件修改」页分组手术的落盘（只写导出库）：把改后的网格字节写进导出库并写清单 / 登记行。
    /// 返回 null = 成功；否则错误码。调用方负责给新 gid 补掩码位。
    /// </summary>
    public string? WriteMesh(string meshName, byte[] bytes, int[] gids)
    {
        if (!AssetCatalog.IsSafeAssetName(meshName)) return "bad_name";
        if (bytes == null || bytes.Length == 0) return "empty_mesh";
        _catalog.Refresh();

        lock (_catalog.Gate)
        {
            var target = ResolveWriteTargetLocked(meshName);
            if (target.Error != null) return target.Error;
            var dir = target.Dir;
            var rel = target.Rel;
            var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            NewAssetManifest next;
            if (target.Manifest != null)
            {
                // 导出库已有件（改组件 / 跨槽件）：原地更新 mesh + Gids
                AtomicFile.WriteBytes(path, bytes);
                var files = target.Manifest.Files.Contains(rel, StringComparer.Ordinal)
                    ? target.Manifest.Files
                    : [.. target.Manifest.Files, rel];
                next = target.Manifest with { Gids = gids, Files = files };
            }
            else if (target.Import != null)
            {
                // 导入库原件 → 导出库复制一份全部文件、只换 mesh 字节（同名同 id 覆盖导入库那份），Kind = edited
                var srcDir = Path.Combine(AssetCatalog.RootDir, target.Import.Name);
                var files = new HashSet<string>(target.Import.Files, StringComparer.Ordinal);
                if (Directory.Exists(srcDir))
                {
                    foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
                    {
                        var r = Path.GetRelativePath(srcDir, file).Replace('\\', '/');
                        if (string.Equals(r, "asset.json", StringComparison.OrdinalIgnoreCase)) continue;
                        var dst = Path.Combine(dir, r.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Copy(file, dst, overwrite: true);
                        files.Add(r);
                    }
                }
                AtomicFile.WriteBytes(path, bytes);
                files.Add(rel);
                next = target.Import with
                {
                    Gids = gids,
                    Files = files.OrderBy(f => f, StringComparer.Ordinal).ToList(),
                    Kind = AssetCatalog.KindEdited,
                    From = target.Import.Name,
                };
            }
            else
            {
                // 原版网格 → 导出库替换件（原名 + 原版条目路径的松散覆盖，只有 mesh 一个文件；不造壳 / 不写 prefab 登记）
                AtomicFile.WriteBytes(path, bytes);
                var parsed = NewAssetService.TryParse(meshName, out var category, out var number, out var part, out var gender);
                if (!parsed)
                {
                    category = "";
                    number = 0;
                    part = null;
                    gender = "F";
                }
                next = new NewAssetManifest(
                    meshName, StylesBuilder.HashName(meshName), category, part, gender, number,
                    null, "replace", [rel], gids, ShapeVersion, meshName,
                    AssetCatalog.KindReplace, meshName);
            }

            AtomicFile.WriteText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(next, NewAssetManifest.Json));

            var fp = AssetRegistry.FingerprintOf(path);
            _host.Assets.Upsert(new AssetRecord(
                next.Id, next.Name, next.Number, next.Category ?? "", next.Part, next.Gender,
                fp, next.Material, next.Source,
                DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();
        }
        _workspace.RegisterExtraName(meshName);
        AppPaths.Log($"Mesh written to exports: {meshName} ({bytes.Length} bytes)");
        Changed?.Invoke();
        return null;
    }
}
