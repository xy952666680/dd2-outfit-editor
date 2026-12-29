using System.Text.Json;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 导出计划执行（第3批 3B）：原 NewAssetState 的 PlanExport / ExecuteExport / Pack / RollbackCreatedRetargets
/// 与导出静态工具（MaskOf / AlignSkinIds / ReferencedByExport / SelectUsed）。只读计划失败零写盘；
/// 执行失败只回滚本次新建的转槽资产；Changed 由门面转发。
/// </summary>
public sealed class ExportExecutor
{
    private const string OriginAuto = AssetCatalog.OriginAuto;
    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly AssetCatalog _catalog;
    private readonly AssetImportService _import;
    private readonly Action<string?> _setError;

    public ExportExecutor(AppHost host, WorkspaceState workspace, AssetCatalog catalog, AssetImportService import,
        Action<string?> setError)
    {
        _host = host;
        _workspace = workspace;
        _catalog = catalog;
        _import = import;
        _setError = setError;
    }

    public event Action? Changed;

    /// <summary>导出准备结果：计划（改写后的条目 + 待生成转槽资产 + 入包资产名）或错误码；本阶段零写盘。</summary>
    public sealed record ExportPrepared(IReadOnlyList<ExportEntry> Entries, IReadOnlyList<ExportRetargetPlan> Retargets, IReadOnlyList<string> PickedNames);

    /// <summary>
    /// 导出第 1 步（只读）：按磁盘现状对账、算跨槽转槽计划、查悬空引用、选入包资产（含替换件）、校验指纹未过期。
    /// 失败直接返回错误码，<b>不创建任何自动资产、不写登记表</b>。
    /// </summary>
    public ExportPrepared? PlanExport(IEnumerable<ExportEntry> scripts, out string? error)
    {
        error = null;
        // 打包前先按磁盘现状对一次账：外部删掉/换过的资产必须在这一刻被发现，
        // 否则候选名单和索引还停在旧状态（悬空检测也会漏）。
        _catalog.Refresh();

        List<NewAssetManifest> list;
        lock (_catalog.Gate) list = _catalog.LoadLocked().ToList();
        var entryList = scripts.ToList();
        var usable = list.Where(m => !m.Missing).ToList();
        var refs = usable.Select(m => new ExportAssetRef(m.Name, m.Id, m.Category, m.Part, m.Auto, m.From)).ToList();

        var taken = new HashSet<string>(_host.Files.MeshNames, StringComparer.OrdinalIgnoreCase);
        foreach (var m in list) taken.Add(m.Name);
        foreach (var row in _host.Assets.Rows) taken.Add(row.Name);

        bool HasSourceMesh(ExportAssetRef asset)
        {
            var manifest = usable.FirstOrDefault(m => m.Name == asset.Name);
            if (manifest == null) return false;
            var rel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (rel == null) return false;
            var path = Path.Combine(AssetCatalog.RootDir, manifest.Name, rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path);
        }

        var plan = ExportPlanner.Build(entryList, refs, taken, _workspace.IsKnownAssetValue, HasSourceMesh, AppPaths.Log);
        if (plan.Error != null)
        {
            if (plan.Error == "asset_retarget_failed") AppPaths.Log("pack blocked: asset_retarget_failed (cross-slot retarget failed)");
            else AppPaths.Log($"pack blocked: {plan.Error}");
            _setError(plan.Error);
            error = plan.Error;
            return null;
        }
        entryList = plan.Entries.ToList();

        var usedIds = ExportService.UsedIds(entryList);
        var picked = SelectUsed(list, usedIds);
        var pickedNames = picked.Select(m => m.Name).ToList();

        // 计划里的转槽目标还没落盘：按跨槽计划顺序补进入包清单（与原先 CreateRetarget 后 list.Add 的顺序一致）
        foreach (var retarget in plan.Retargets)
            if (!pickedNames.Contains(retarget.NewName, StringComparer.Ordinal)) pickedNames.Add(retarget.NewName);

        // 替换件（原版网格被「文件修改」页改过）：被本次导出的样式行用到就随包带上——
        // 差异里只有掩码之类的改动时不会点名这个网格，但它必须进包，否则游戏里还是原版网格。
        foreach (var manifest in list)
        {
            if (!manifest.Replace || pickedNames.Contains(manifest.Name, StringComparer.Ordinal)) continue;
            if (!ReferencedByExport(manifest, entryList)) continue;
            pickedNames.Add(manifest.Name);
            AppPaths.Log($"pack: replacement {manifest.Name} included (mesh used by exported row)");
        }

        // 内容被换过：登记表记的 fp 和磁盘上现在这份不一致 → 这个 id 已经不是当初选的那件东西。
        // 只在有登记行时判（本次改动前导入的老资产没有 fp，交给 BackfillRegistry 补）。
        foreach (var name in pickedNames)
        {
            var manifest = list.FirstOrDefault(m => m.Name == name);
            if (manifest == null) continue;   // 待生成的转槽资产：写盘后由 Build/ImportCore 生成
            var row = _host.Assets.FindById(manifest.Id);
            if (row == null || string.IsNullOrEmpty(row.Fp)) continue;
            var meshRel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (meshRel == null) continue;
            var meshPath = Path.Combine(AssetCatalog.RootDir, manifest.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(meshPath)) continue;   // 缺文件由打包阶段统一报 import_file_missing
            if (string.Equals(AssetRegistry.FingerprintOf(meshPath), row.Fp, StringComparison.OrdinalIgnoreCase)) continue;
            AppPaths.Log($"pack blocked: {manifest.Name} content changed since import (id {manifest.Id})");
            _setError("asset_stale");
            error = "asset_stale";
            return null;
        }

        AppPaths.Log($"pack: entries {entryList.Count} used={string.Join(",", usedIds.Take(12))} " +
                     $"assets {pickedNames.Count}/{list.Count} [{string.Join(",", pickedNames)}]");
        return new ExportPrepared(entryList, plan.Retargets, pickedNames);
    }

    /// <summary>
    /// 导出第 2 步（写盘）：提交计划里的转槽资产（只建本次新建的）→ 拼包写 zip。
    /// 任一转槽失败或 zip 写失败：回滚<b>本次新建</b>的自动资产（删目录 + 撤销登记行 + 刷新索引），已存在的复用资产不动。
    /// </summary>
    public PackResult ExecuteExport(ExportPrepared plan, string modsDir, string modName, byte[]? npcTable = null)
    {
        var created = new List<string>();
        void Fail(string error)
        {
            RollbackCreatedRetargets(created);
        }

        if (plan.Retargets.Count > 0)
        {
            lock (_catalog.Gate)
            {
                foreach (var spec in plan.Retargets)
                {
                    var source = _catalog.LoadLocked().FirstOrDefault(m => m.Name == spec.SourceName && !m.Missing);
                    if (source == null)
                    {
                        AppPaths.Log($"export retarget failed: source {spec.SourceName} missing for {spec.NewName}");
                        Fail("asset_retarget_failed");
                        _setError("asset_retarget_failed");
                        return new PackResult(null, "asset_retarget_failed", 0, 0);
                    }
                    var dir = Path.Combine(AssetCatalog.RootDir, source.Name);
                    string? Find(string ext)
                    {
                        var rel = source.Files.FirstOrDefault(f => f.Contains(ext, StringComparison.OrdinalIgnoreCase));
                        if (rel == null) return null;
                        var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                        return File.Exists(path) ? path : null;
                    }
                    var mesh = Find(".mesh");
                    if (mesh == null)
                    {
                        AppPaths.Log($"export retarget skipped: {source.Name} mesh file missing");
                        Fail("asset_retarget_failed");
                        _setError("asset_retarget_failed");
                        return new PackResult(null, "asset_retarget_failed", 0, 0);
                    }
                    var result = _import.ImportCore(mesh, Find(".mdf2"), Find(".chain"), Find(".clsp"), spec.NewName, source.Source,
                        OriginAuto, spec.SourceName, notify: false);
                    if (result.Error != null || result.Name == null || result.Name != spec.NewName)
                    {
                        AppPaths.Log($"export retarget failed: {source.Name} -> {spec.Category}|{spec.Part ?? "-"}: {result.Error}");
                        Fail("asset_retarget_failed");
                        _setError("asset_retarget_failed");
                        return new PackResult(null, "asset_retarget_failed", 0, 0);
                    }
                    created.Add(result.Name);
                    AppPaths.Log($"export retarget asset: {result.Name} (id {result.Id}) from {spec.SourceName} for slot {spec.Category}|{spec.Part ?? "-"}");
                }
            }
        }

        List<NewAssetManifest> all;
        lock (_catalog.Gate) all = _catalog.LoadLocked().ToList();
        var byName = new Dictionary<string, NewAssetManifest>(StringComparer.Ordinal);
        foreach (var m in all) if (!m.Missing) byName[m.Name] = m;
        var picked = new List<NewAssetManifest>(plan.PickedNames.Count);
        foreach (var name in plan.PickedNames)
        {
            if (!byName.TryGetValue(name, out var manifest))
            {
                Fail("import_file_missing");
                _setError("import_file_missing");
                return new PackResult(null, "import_file_missing", 0, 0);
            }
            picked.Add(manifest);
        }

        var scriptItems = new List<FmmBundle.BundleItem>();
        var importedById = picked.ToDictionary(m => m.Name, m => m, StringComparer.Ordinal);
        foreach (var entry in plan.Entries)
        {
            var diff = AlignSkinIds(entry.Diff, importedById);
            var json = ExportService.JsonTextOf(new ExportEntry(entry.Row, diff));
            scriptItems.Add(new FmmBundle.BundleItem(
                entry.Row.Number,
                ExportService.FolderOf(entry.Row),
                $"[{entry.Row.Number:000}] {entry.Row.Style.ToLowerInvariant()} {entry.Row.Gender}",
                $"{entry.Diff.Count} field(s) changed",
                [(ExportService.JsonPathOf(entry.Row), System.Text.Encoding.UTF8.GetBytes(json))]));
        }

        if (picked.Count == 0 && scriptItems.Count == 0 && npcTable is not { Length: > 0 })
        {
            Fail("nothing_to_pack");
            return new PackResult(null, "nothing_to_pack", 0, 0);
        }

        var items = new List<FmmBundle.BundleItem>(picked.Count);
        foreach (var manifest in picked)
        {
            var dir = Path.Combine(AssetCatalog.RootDir, manifest.Name);
            var files = new List<(string, byte[])>(manifest.Files.Count);
            foreach (var rel in manifest.Files)
            {
                var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path))
                {
                    Fail("import_file_missing");
                    _setError("import_file_missing");
                    return new PackResult(null, "import_file_missing", 0, 0);
                }
                files.Add((rel, File.ReadAllBytes(path)));
            }
            items.Add(new FmmBundle.BundleItem(
                manifest.Number,
                manifest.Name,
                $"[{manifest.Number:000}] {manifest.Name}",
                $"{manifest.Category} {manifest.Number:000}" +
                (manifest.Part == null ? "" : " " + manifest.Part) +
                $" {manifest.Gender} - id {manifest.Id}" +
                (manifest.Material == null ? "" : $" - material {manifest.Material}"),
                files));
        }

        var result2 = Packer.PackBinary(modsDir, modName, FmmBundle.Build(scriptItems, items, modName, npcTable));
        if (result2.error != null) Fail(result2.error!);
        return result2;
    }

    /// <summary>
    /// 打成一个 FMM 包（薄壳）：校验名 → <see cref="PlanExport"/>（只读计划）→ <see cref="ExecuteExport"/>（提交 + 写 zip，失败回滚）。
    /// 包名 = MOD 名（<paramref name="modName"/>，写进每条 modinfo.ini 的 NameAsBundle + zip 文件名），
    /// 顶层开关项——先是<b>脚本</b>（本次改动的样式差异 JSON，按样式编号排）+ 后是<b>模型</b>（新增网格，按资产编号排）。
    /// 资产文件从磁盘读（data/imports/&lt;名字&gt;/），脚本来自 <see cref="WorkspaceState.ExportEntries"/>。
    /// </summary>
    public PackResult Pack(string modsDir, IEnumerable<ExportEntry> scripts, string? modName = null, byte[]? npcTable = null)
    {
        modName = FmmBundle.NormalizeName(modName);
        // 包名不合法就直接拦（非 ASCII 会进 NameAsBundle / zip 名 → 游戏与 FMM 都读不了）；不替用户改
        if (!FmmBundle.IsValidName(modName)) return new PackResult(null, "bad_mod_name", 0, 0);

        var plan = PlanExport(scripts, out var planError);
        if (plan == null) return new PackResult(null, planError ?? "pack_failed", 0, 0);
        if (plan.PickedNames.Count == 0 && plan.Entries.Count == 0 && npcTable is not { Length: > 0 })
            return new PackResult(null, "nothing_to_pack", 0, 0);
        return ExecuteExport(plan, modsDir, modName, npcTable);
    }

    /// <summary>回滚本次导出发中新建的转槽资产：删目录 + 撤登记行 + 刷索引（复用已有资产不在名单里）。</summary>
    private void RollbackCreatedRetargets(List<string> names)
    {
        if (names.Count == 0) return;
        lock (_catalog.Gate)
        {
            foreach (var name in names)
            {
                var dir = Path.Combine(AssetCatalog.RootDir, name);
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception e) { AppPaths.Log($"export rollback delete failed {name}: {e.Message}"); }
                try { _host.Assets.Remove(name); }
                catch (Exception e) { AppPaths.Log($"export rollback registry failed {name}: {e.Message}"); }
            }
            _catalog.InvalidateLocked();
            _catalog.ApplyToHost();
        }
        AppPaths.Log($"export rollback: removed {names.Count} newly generated retarget asset(s) [{string.Join(",", names)}]");
        Changed?.Invoke();
    }

    /// <summary>gid 列表 → PartsEnable 位图（与 <c>MaskView</c> 同一套语义，写成 long 让 JSON 出数字）。</summary>
    public static long MaskOf(IEnumerable<int> gids)
    {
        ulong mask = 0;
        foreach (var gid in gids)
            if (gid is >= 0 and < 64) mask |= 1UL << gid;
        return unchecked((long)mask);
    }

    /// <summary>
    /// 新网格的 SkinID 必须等于 MeshID（官方示例 Add New Mesh Example 的做法）：
    /// 游戏按 skin id 找皮肤壳，壳里自带材质表路径；写成材质名哈希就找不到壳 → 整件棋盘格。
    /// 只改指向「导入资产」的那些槽位，原版网格不动。
    /// </summary>
    public static Dictionary<string, object?> AlignSkinIds(
        IReadOnlyDictionary<string, object?> diff, IReadOnlyDictionary<string, NewAssetManifest> imported)
    {
        var copy = new Dictionary<string, object?>(diff, StringComparer.Ordinal);
        foreach (var key in diff.Keys.ToList())
        {
            if (!key.EndsWith("MeshID", StringComparison.Ordinal)) continue;
            if (diff[key] is not { } value) continue;
            var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
            if (text == null) continue;
            var asset = imported.TryGetValue(text, out var byName)
                ? byName
                : imported.Values.FirstOrDefault(a =>
                    a.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == text);
            if (asset == null) continue;
            var prefix = key[..^"MeshID".Length];
            // 必须写**数字**。MME 的 apply_json_data（MeshModEnabler.lua:112）对枚举字段做
            // `data = enum[data] or data; if not tonumber(data) then goto continue end` ——
            // 新造的名字不在游戏的枚举表里，写名字会被整条跳过，症状就是「跟没装一样」。
            copy[key] = asset.Id;
            copy[prefix + "SkinID"] = asset.Id;
            // 我们写进 prefab 的 chain / gpuc 是 "nil"（不发壳），样式行对应的两个开关必须一起关：
            // 不然游戏会拿一个不存在的链条/布料资源去建这个件，整件直接不渲染。
            // 判据同掩码——用户动过就不覆盖。
            foreach (var flag in new[] { "UseChain", "UseGpuCloth" })
                if (!diff.ContainsKey(prefix + flag)) copy[prefix + flag] = false;
            // 掩码：只在用户动过这一槽的组时原样导出（diff 里本来就有 PartsEnable）。
            // 没动过就**不写** —— 实测写 `1`（= 只有 gid0）会让整件不显示；不写时游戏沿用样式原有掩码，
            // 反而能正常渲染。`MeshReader.GroupIds` 读出来的组号不全（只到第一档 viscon），不足以拼位图。
        }
        return copy;
    }

    /// <summary>
    /// 替换件是否被本次导出的条目用到：样式行槽位（主/子网格 id）指向它，或差异值写了它的名字 / id。
    /// </summary>
    public static bool ReferencedByExport(NewAssetManifest manifest, IEnumerable<ExportEntry> entries)
    {
        var id = manifest.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var entry in entries)
        {
            if (entry.Row?.Parts != null)
            {
                foreach (var slots in entry.Row.Parts.Values)
                {
                    if (slots == null) continue;
                    if (string.Equals(slots[0]?.Trim(), id, StringComparison.Ordinal)) return true;
                    if (string.Equals(slots[2]?.Trim(), id, StringComparison.Ordinal)) return true;
                }
            }
            if (entry.Diff == null) continue;
            foreach (var value in entry.Diff.Values)
            {
                var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
                if (text == id || string.Equals(text, manifest.Name, StringComparison.Ordinal)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 挑出「这次差异真用到」的资产：只认网格名 / 网格 id。
    /// 材质不参与判定 —— 所有资产带的都是同一张原版表的副本，按材质挑会把整批一起拖进包。
    /// </summary>
    public static List<NewAssetManifest> SelectUsed(IEnumerable<NewAssetManifest> assets, IReadOnlySet<string> used)
    {
        var picked = new List<NewAssetManifest>();
        foreach (var asset in assets)
        {
            var meshId = asset.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (used.Contains(asset.Name) || used.Contains(meshId)) picked.Add(asset);
        }
        return picked;
    }
}
