using System.Text.Json;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 网格写盘与替换件生命周期（第3批 3B）：原 NewAssetState 的 ValidateMeshWrite / CaptureMeshWriteBackup /
/// RollbackMeshWrite / WriteMesh / ResolveWriteTargetLocked 与 RevertReplace / ReplacedNames / IsReplaced。
/// 落盘失败由调用方按回滚点恢复；Changed / MeshReverted 由门面转发。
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

    /// <summary>这张网格是不是「网格修改」落盘出来的替换件（网格已改；目录没了的登记行不算）。</summary>
    public bool IsReplaced(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        lock (_catalog.Gate)
        {
            foreach (var m in _catalog.LoadLocked())
                if (m.Replace && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(Path.Combine(AssetCatalog.RootDir, m.Name)))
                    return true;
            return false;
        }
    }

    /// <summary>网格修改落盘出来的替换件名（目录在的；按名字排序）——修改管理左栏的数据源。</summary>
    public IReadOnlyList<string> ReplacedNames()
    {
        lock (_catalog.Gate)
            return _catalog.LoadLocked()
                .Where(m => m.Replace && Directory.Exists(Path.Combine(AssetCatalog.RootDir, m.Name)))
                .Select(m => m.Name)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
    }

    /// <summary>全部替换件还原回原版（修改管理的「全部恢复」）；返回还原成功的件数。</summary>
    public int RevertAllReplaces()
    {
        var count = 0;
        foreach (var name in ReplacedNames())
            if (RevertReplace(name) == null) count++;
        return count;
    }

    /// <summary>
    /// 把「网格修改」页改组落盘出来的替换件还原回原版：删掉导入库里的这一件（目录 + 登记行）。
    /// 替换件就是原名 + 原版条目路径的松散覆盖，删掉目录后网格自动回落到 pak 里那份原版；
    /// 样式行一个字节不用动（槽位里的 id / 名字本来就是原版那个）。原件备份
    /// <c>data/backups/mesh-group/&lt;名&gt;.mesh.orig</c> 保留不删（下次再改组不再重备，仍是真正那份原版）。
    /// 返回 null = 成功；否则错误码。
    /// </summary>
    public string? RevertReplace(string name)
    {
        if (!AssetCatalog.IsSafeAssetName(name)) return "bad_name";
        NewAssetManifest? manifest;
        lock (_catalog.Gate)
            manifest = _catalog.LoadLocked().FirstOrDefault(m =>
                m.Replace && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        if (manifest == null) return "not_replacement";

        lock (_catalog.Gate)
        {
            var dir = Path.Combine(AssetCatalog.RootDir, manifest.Name);
            var hadDir = Directory.Exists(dir);
            // 先把目录挪到导入库外（备份区不归 LoadLocked 扫描）：删登记失败可原样挪回，成功后再删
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
                    AppPaths.Log($"Mesh replacement revert failed {manifest.Name}: move dir: {e.Message}");
                    _setError("io_error");
                    return "io_error";
                }
            }

            var hadRow = _host.Assets.FindByName(manifest.Name) != null;
            var removed = !hadRow || _host.Assets.Remove(manifest.Name);
            if (!removed)
            {
                if (hadDir && Directory.Exists(backup) && !Directory.Exists(dir))
                {
                    try { Directory.Move(backup, dir); }
                    catch (Exception e) { AppPaths.Log($"Mesh replacement revert rollback move failed {manifest.Name}: {e.Message}"); }
                }
                AppPaths.Log($"Mesh replacement revert failed {manifest.Name}: registry remove");
                _setError("io_error");
                return "io_error";
            }

            try
            {
                if (hadDir && Directory.Exists(backup)) Directory.Delete(backup, true);
            }
            catch (Exception e)
            {
                // 备份区不在导入库扫描范围：删不掉只留垃圾，不影响还原结果
                AppPaths.Log($"Mesh replacement revert backup cleanup failed {backup}: {e.Message}");
            }
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();   // 索引里别留着已删掉的网格
        }
        AppPaths.Log($"Mesh replacement reverted: {manifest.Name} (import dir removed; original mesh applies again)");
        MeshReverted?.Invoke(manifest.Name);
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// 网格手术写盘前预检（只读）：名字安全 / 网格为空 / 已有清单的网格相对路径 / 原版条目路径可解析且落在 natives/。
    /// 返回 null = 可以写；否则错误码（与 <see cref="WriteMesh"/> 一致）。
    /// </summary>
    public string? ValidateMeshWrite(string meshName)
    {
        if (!AssetCatalog.IsSafeAssetName(meshName)) return "bad_name";
        _catalog.Refresh();
        lock (_catalog.Gate)
        {
            var tail = ResolveWriteTargetLocked(meshName, requireEmptyBytes: false);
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
            var target = ResolveWriteTargetLocked(meshName, requireEmptyBytes: false);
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

    /// <summary>回滚 <see cref="WriteMesh"/>：恢复旧 mesh / asset.json / 登记行（新替换件则整目录删掉），刷索引。</summary>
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

    /// <summary>解析一件网格的写入目标（目录 / 相对路径 / 已有清单 / 错误码）；只读，不建目录。</summary>
    private (string Dir, string Rel, NewAssetManifest? Manifest, string? Error) ResolveWriteTargetLocked(
        string meshName, bool requireEmptyBytes)
    {
        var list = _catalog.LoadLocked();
        var manifest = list.FirstOrDefault(m => !m.Missing &&
            string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase));
        var dir = Path.Combine(AssetCatalog.RootDir, manifest?.Name ?? meshName);
        string rel;
        if (manifest != null)
        {
            var meshRel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (meshRel == null) return (dir, "", manifest, "mesh_file_missing");
            rel = meshRel;
        }
        else
        {
            // 原版：沿用它在游戏里的条目路径（带版本后缀）当松散覆盖路径
            var entryPath = _host.Files.PathOf(meshName, "mesh");
            if (string.IsNullOrWhiteSpace(entryPath)) return (dir, "", null, "mesh_not_found");
            rel = entryPath.Replace('\\', '/');
            if (rel.StartsWith("natives/", StringComparison.OrdinalIgnoreCase) == false)
            {
                AppPaths.Log($"mesh write refused {meshName}: entry path not under natives/ ({rel})");
                return (dir, rel, null, "mesh_path_unsupported");
            }
        }
        return (dir, rel, manifest, null);
    }

    /// <summary>
    /// 「文件修改」页分组手术的落盘：把改后的网格字节写进导入库。
    /// <list type="bullet">
    /// <item>已是导入资产（含已有替换件）：原地覆盖它的网格文件 + 同步 asset.json 的 Gids / 登记表 fp；</item>
    /// <item>原版网格（pak 里只读）：建一件<b>替换件</b>——名字 / id 都不变，只写一条原名 + 原版条目路径的松散覆盖
    /// （不造壳、不写 prefab 登记、样式行 id 不动），首次改前把原件备份到 data/backups/mesh-group/。</item>
    /// </list>
    /// 返回 null = 成功；否则错误码（语言包翻译）。调用方负责给新 gid 补掩码位。
    /// </summary>
    public string? WriteMesh(string meshName, byte[] bytes, int[] gids)
    {
        if (!AssetCatalog.IsSafeAssetName(meshName)) return "bad_name";
        if (bytes == null || bytes.Length == 0) return "empty_mesh";
        _catalog.Refresh();

        lock (_catalog.Gate)
        {
            var list = _catalog.LoadLocked();
            var manifest = list.FirstOrDefault(m => !m.Missing && string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase));
            var dir = Path.Combine(AssetCatalog.RootDir, manifest?.Name ?? meshName);
            string rel;
            NewAssetManifest next;
            var original = manifest;

            if (manifest != null)
            {
                var meshRel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
                if (meshRel == null) return "mesh_file_missing";
                rel = meshRel;
            }
            else
            {
                // 原版：沿用它在游戏里的条目路径（带版本后缀）当松散覆盖路径
                var entryPath = _host.Files.PathOf(meshName, "mesh");
                if (string.IsNullOrWhiteSpace(entryPath)) return "mesh_not_found";
                rel = entryPath.Replace('\\', '/');
                if (rel.StartsWith("natives/", StringComparison.OrdinalIgnoreCase) == false)
                {
                    AppPaths.Log($"mesh write refused {meshName}: entry path not under natives/ ({rel})");
                    return "mesh_path_unsupported";
                }
            }

            var target = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            if (manifest == null)
            {
                // 首次把原版网格改成替换件：备份原件（只备一次，保留最初那份）
                var backupDir = Path.Combine(AppPaths.DataDir, "backups", "mesh-group");
                var backupFile = Path.Combine(backupDir, meshName + ".mesh.orig");
                if (!File.Exists(backupFile))
                {
                    var originalBytes = _host.Files.Read(meshName, "mesh");
                    if (originalBytes != null)
                    {
                        Directory.CreateDirectory(backupDir);
                        AtomicFile.WriteBytes(backupFile, originalBytes);
                        AppPaths.Log($"mesh backup: {backupFile}");
                    }
                }
            }

            AtomicFile.WriteBytes(target, bytes);

            if (original != null)
            {
                // 只更新 Gids —— Files 绝不能截成 [rel]：资产条目靠 Files 决定进包哪些文件，
                // 少了 pfb 壳 / prefab 登记 / mdf2 / clsp → 游戏里这个 mesh id 查不到（整部位不渲染）。
                var files = original.Files.Contains(rel, StringComparer.Ordinal)
                    ? original.Files
                    : [.. original.Files, rel];
                next = original with { Gids = gids, Files = files };
            }
            else
            {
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
                    null, "replace", [rel], gids, ShapeVersion, meshName, null, null, Replace: true);
            }
            AtomicFile.WriteText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(next, NewAssetManifest.Json));

            var fp = AssetRegistry.FingerprintOf(target);
            _host.Assets.Upsert(new AssetRecord(
                next.Id, next.Name, next.Number, next.Category ?? "", next.Part, next.Gender,
                fp, next.Material, next.Source,
                DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();
        }
        _workspace.RegisterExtraName(meshName);
        AppPaths.Log($"Mesh written: {meshName} ({bytes.Length} bytes)");
        Changed?.Invoke();
        return null;
    }
}
