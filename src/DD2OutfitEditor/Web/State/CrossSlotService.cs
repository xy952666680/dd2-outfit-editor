using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 保存期跨槽网格引用转资产（由 <see cref="WorkspaceState.CrossSlotResolver"/> / <see cref="WorkspaceState.CrossSlotRollback"/> 注入）：
/// 源是导入库资产就复制它的文件；源是原版网格就从 pak 取网格字节，按手动导入同一条路（材质反查 / 借用 clsp、chain / 造壳 / prefab 登记）建一份目标槽资产。
/// 两种源一个逻辑：都走 <see cref="AssetImportService.ImportCore"/>，都记 <c>origin: auto</c> + <c>from: 源名</c>，
/// 名字按目标槽从 9000 起挑空号；同一（源 → 目标槽）已有 auto 资产直接复用。失败返回 <c>asset_retarget_failed</c>。
/// </summary>
public sealed class CrossSlotService
{
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly AssetCatalog _catalog;
    private readonly AssetImportService _import;

    public CrossSlotService(AppHost host, WorkspaceState workspace, AssetCatalog catalog, AssetImportService import)
    {
        _host = host;
        _workspace = workspace;
        _catalog = catalog;
        _import = import;
    }

    /// <summary>生成 / 回滚了资产：门面转发给 <see cref="NewAssetState.Changed"/>（网格管理弹窗、批量候选跟着刷）。</summary>
    public event Action? Changed;

    /// <summary>
    /// 确保「源网格 → 目标槽（分类 + 部位）」有一件目标槽资产：
    /// 同槽 / 非网格 → <see cref="CrossSlotTarget.None"/>；已有 auto 复用（材质要一致：行里手选材质会打进资产副本）；
    /// 否则新建（<c>Created = true</c>，保存失败要回滚）。
    /// </summary>
    public CrossSlotTarget Resolve(string sourceName, string targetCategory, string? targetPart, string? materialName = null)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) return CrossSlotTarget.None;
        var chosenMaterial = string.IsNullOrWhiteSpace(materialName) ? null : materialName!.Trim();
        var manifests = _catalog.Assets;
        // 源取「有效那件」：同名时导出库（改过的导入件）盖过导入库原件
        var source = manifests.FirstOrDefault(m => m.IsDerived && !m.Missing && string.Equals(m.Name, sourceName, StringComparison.Ordinal))
            ?? manifests.FirstOrDefault(m => m.IsImport && !m.Missing && string.Equals(m.Name, sourceName, StringComparison.Ordinal));

        string? sourceCategory;
        string? sourcePart;
        if (source != null)
        {
            sourceCategory = source.Category;
            sourcePart = source.Part;
        }
        else if (NewAssetService.TryParse(sourceName, out var category, out _, out var part, out _, out _))
        {
            sourceCategory = category;
            sourcePart = part;
        }
        else
        {
            return CrossSlotTarget.None;   // 既不是导入资产也不是能解析的网格名：不归这里管
        }

        if (NewAssetService.SameSlot(sourceCategory, sourcePart, targetCategory, targetPart)) return CrossSlotTarget.None;
        if (NewAssetService.CatalogKeyOf(targetCategory, targetPart) == null)
        {
            AppPaths.Log($"cross-slot unsupported target slot: {sourceName} -> {targetCategory}|{targetPart ?? "-"}");
            return CrossSlotTarget.Fail("asset_retarget_failed");
        }

        // 复用：同一（源 → 目标槽 + 材质）的跨槽件只有一份，不一路 9001 / 9002…；
        // 手选材质不同的不能复用（材质打进资产副本，换了材质就是另一份资产）
        var existing = manifests.FirstOrDefault(m => !m.Missing && m.IsCrossSlot
            && string.Equals(m.From, sourceName, StringComparison.Ordinal)
            && string.Equals(m.Category, targetCategory, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m.Part ?? "", targetPart ?? "", StringComparison.OrdinalIgnoreCase)
            && (chosenMaterial == null || string.Equals(m.Material ?? "", chosenMaterial, StringComparison.OrdinalIgnoreCase)));
        if (existing != null) return new CrossSlotTarget(existing.Name, existing.Id, null, false);

        // 新名字：目标槽分类 + 部位，编号从 9000 起挑空号
        var taken = new HashSet<string>(_host.Files.MeshNames, StringComparer.OrdinalIgnoreCase);
        foreach (var m in manifests) taken.Add(m.Name);
        foreach (var row in _host.Assets.Rows) taken.Add(row.Name);
        var newName = NewAssetService.RetargetName(sourceName, targetCategory, targetPart, taken);
        if (newName == null) return CrossSlotTarget.Fail("asset_retarget_failed");

        string? meshPath, mdfPath = null, chainPath = null, clspPath = null;
        string? tempDir = null;
        try
        {
            if (source != null)
            {
                var dir = Path.Combine(source.RootDir, source.Name);
                string? Find(string ext)
                {
                    var rel = source.Files.FirstOrDefault(f => f.Contains(ext, StringComparison.OrdinalIgnoreCase));
                    if (rel == null) return null;
                    var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                    return File.Exists(path) ? path : null;
                }
                meshPath = Find(".mesh");
                mdfPath = Find(".mdf2");
                chainPath = Find(".chain");
                clspPath = Find(".clsp");
                if (meshPath == null)
                {
                    AppPaths.Log($"cross-slot source mesh missing: {source.Name}");
                    return CrossSlotTarget.Fail("asset_retarget_failed");
                }
            }
            else
            {
                var bytes = _host.Files.Read(sourceName, "mesh");
                if (bytes == null)
                {
                    AppPaths.Log($"cross-slot original mesh unreadable: {sourceName}");
                    return CrossSlotTarget.Fail("asset_retarget_failed");
                }
                tempDir = Path.Combine(AppPaths.DataDir, "imports-incoming", "cross-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                // 文件名保留原网格名 + 原文件的版本后缀（`pants_018_wl_f.mesh.260421070`）：
                // SourceName 取文件名首段；VersionOf 靠这个后缀，缺了会写出 `x.mesh` 无后缀文件 → 散文件索引（只认 `.数字`）收不到 → 3D/游戏取不到网格
                var version = CrossSlotRefs.MeshVersionSuffix(_host.Files.PathOf(sourceName, "mesh"));
                meshPath = Path.Combine(tempDir, sourceName + ".mesh" + version);
                File.WriteAllBytes(meshPath, bytes);
            }

            var result = _import.ImportCore(meshPath, mdfPath, chainPath, clspPath, newName, sourceName,
                AssetCatalog.KindCrossSlot, sourceName, notify: false, materialName: chosenMaterial);
            if (result.Error != null || result.Name != newName)
            {
                AppPaths.Log($"cross-slot create failed: {sourceName} -> {targetCategory}|{targetPart ?? "-"}: {result.Error}");
                return CrossSlotTarget.Fail("asset_retarget_failed");
            }
            AppPaths.Log($"cross-slot asset: {result.Name} (id {result.Id}) from {sourceName} for slot {targetCategory}|{targetPart ?? "-"} material {result.Material ?? "-"}");
            Changed?.Invoke();
            return new CrossSlotTarget(result.Name, result.Id, null, true);
        }
        catch (Exception e)
        {
            AppPaths.Log($"cross-slot create crashed: {sourceName}: {e.GetType().Name}: {e.Message}");
            return CrossSlotTarget.Fail("asset_retarget_failed");
        }
        finally
        {
            if (tempDir != null)
            {
                try { Directory.Delete(tempDir, true); } catch { /* 尽力清理 */ }
            }
        }
    }

    /// <summary>回滚本次保存里新建的跨槽件（导出库）：删目录 + 撤登记行 + 撤名字登记 + 刷索引（复用的已有资产不在名单里）。</summary>
    public void Rollback(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        lock (_catalog.Gate)
        {
            foreach (var name in names)
            {
                var dir = Path.Combine(AssetCatalog.ExportRootDir, name);
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception e) { AppPaths.Log($"cross-slot rollback delete failed {name}: {e.Message}"); }
                try { _host.Assets.Remove(name); }
                catch (Exception e) { AppPaths.Log($"cross-slot rollback registry failed {name}: {e.Message}"); }
            }
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();
        }
        foreach (var name in names) _workspace.UnregisterExtraName(name);
        AppPaths.Log($"cross-slot rollback: removed {names.Count} newly generated asset(s) [{string.Join(",", names)}]");
        Changed?.Invoke();
    }
}
