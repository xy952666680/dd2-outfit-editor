using System.Text.Json;
using System.Text.Json.Serialization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>一条已导入资产的落盘清单（<c>data/imports/&lt;名字&gt;/asset.json</c>）。</summary>
public sealed record NewAssetManifest(
    string Name,
    uint Id,
    string Category,
    string? Part,
    string Gender,
    int Number,
    string? Material,
    string? Note,
    IReadOnlyList<string> Files,
    int[]? Gids = null,
    int Shape = 0,
    string? Source = null,
    // "auto" = 导出时跨槽自动生成的副本（不是用户手动导入的）；手动导入没有这两个字段
    string? Origin = null,
    string? From = null,
    // 「文件修改」页的分组手术把原版网格改成了替换件（松散覆盖、不造壳 / 不写 prefab 登记）时为 true
    bool Replace = false)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [JsonIgnore]
    public string Title => $"{Category} {Number:000}{(Part == null ? "" : " " + Part)} {Gender}";

    /// <summary>导出时自动生成的（目标槽位转出的副本）——新增网格弹窗靠它分区显示：手动导入在上、自动生成在下。</summary>
    [JsonIgnore]
    public bool Auto => string.Equals(Origin, NewAssetState.OriginAuto, StringComparison.Ordinal);

    /// <summary>
    /// 目录已经不在了（被外面删掉），但登记行还在：不能进候选、不能注销，只能「恢复」或在清空引用后注销。
    /// 不写进 asset.json（它是磁盘事实，不算清单的一部分）。
    /// </summary>
    [JsonIgnore]
    public bool Missing { get; init; }
}

/// <summary>注销/删除的结果。<see cref="Referrers"/> &gt; 0 时 <see cref="Error"/> = <c>asset_in_use</c>。</summary>
public sealed record RemoveResult(bool Ok, string? Error, int Referrers);

/// <summary>
/// 「新增网格」的会话态 + 落盘缓存。
///
/// 导进来的东西按**名字**分文件夹存在 <c>data/imports/&lt;名字&gt;/</c>：
/// <code>
/// data/imports/pants_931_wl_f/
///     asset.json                              清单（名字 / 编号 / 分类 / 部位 / 性别 / 材质 / 文件表）
///     natives/STM/Character/_kit/_equipment/pants/931/pants_931_wl_f.mesh.260421070
///     natives/STM/AppSystem/CharaEdit/ch000/Parts/pants/wl/mesh/pants_931_wl_f.pfb.17
///     reframework/data/MeshModEnabler/prefabs/PantsWl/pants_931_wl_f.json
/// </code>
/// 落盘的意义：今天导入 9001、明天导入 9002，都在，关掉程序也不丢；
/// 启动时再把每个名字登记进候选列表（<see cref="AppHost.AddImportedMesh"/>），与「加载MOD」开关无关。
/// </summary>
public sealed class NewAssetState
{
    /// <summary>导入资产的壳的形状版本：skin_id 规则、mdf2 副本、clsp/chain 借用规则一改就 +1，启动时按它重做旧资产。</summary>
    private const int ShapeVersion = 9;

    /// <summary>manifest 的 <c>Origin</c>：导出时跨槽自动生成的副本用这个值（手动导入留空）。</summary>
    public const string OriginAuto = "auto";

    private readonly AppHost _host;
    private readonly WorkspaceState _workspace;
    private readonly object _gate = new();
    private List<NewAssetManifest>? _manifests;
    private bool _registered;

    public NewAssetState(AppHost host, WorkspaceState workspace)
    {
        _host = host;
        _workspace = workspace;
    }

    public static string RootDir => Path.Combine(AppPaths.DataDir, "imports");

    /// <summary>资产名就是 data/imports/ 下的目录名：只许单段名字（不许分隔符 / 盘符 / .. —— Remove 会照它递归删目录）。</summary>
    private static bool IsSafeAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['/', '\\']) < 0
        && name.Contains("..") == false
        && name != ".";

    public IReadOnlyList<NewAssetManifest> Assets
    {
        get
        {
            lock (_gate)
            {
                var list = LoadLocked();
                // 目录可能在这一秒被外面删掉：每次取列表都按磁盘现状纠正一遍
                // （每行一次 Directory.Exists，几十行，可忽略；不纠正就会「自己消失了还看不出来」）
                return list.Select(m => m.Missing || Directory.Exists(Path.Combine(RootDir, m.Name))
                        ? m
                        : m with { Missing = true, Files = [] })
                    .ToList();
            }
        }
    }

    /// <summary>
    /// 按磁盘现状重建「候选名单 + 文件索引」。外部删了目录之后，导入/打包前必须先走这一下，
    /// 否则缺失的资产还挂在候选里（下拉能选到、选了却取不到网格）。
    /// </summary>
    public void Refresh()
    {
        lock (_gate) _manifests = null;
        ApplyToHost();
    }

    public string? LastError { get; private set; }

    /// <summary>导入/删除资产后触发：批量面板靠它刷新源/目标候选（导入的网格没有任何样式引用）。</summary>
    public event Action? Changed;

    /// <summary>一件「网格修改」替换件被还原回原版（<see cref="RevertReplace"/> 成功）：网格缓存 / 3D 几何由订阅方（`FileEditState`）作废。</summary>
    public event Action<string>? MeshReverted;

    /// <summary>导入一件资产：算好四件套 → 按名字落盘 → 登记进候选列表。</summary>
    public NewAssetResult Import(string meshPath, string? mdfPath, string? chainPath, string? clspPath, string? name,
        string? sourceHint = null) =>
        ImportCore(meshPath, mdfPath, chainPath, clspPath, name, sourceHint, null, null, notify: true);

    /// <summary>
    /// 导入的唯一实现（手动导入与导出时自动生成共用这一份）：算四件套 → 落盘 → 登记 → 候选。
    /// <paramref name="origin"/> = <see cref="OriginAuto"/> 时是导出期跨槽生成的副本（<paramref name="from"/> = 原资产名）。
    /// </summary>
    private NewAssetResult ImportCore(string meshPath, string? mdfPath, string? chainPath, string? clspPath, string? name,
        string? sourceHint, string? origin, string? from, bool notify, string? expectedMeshFp = null)
    {
        // 先把散文件索引刷成磁盘现状：否则重导同名资产时，索引里还留着上一版的路径，
        // 挑材质表会挑到自己的旧副本（文件已被删 → 读一半就炸）。
        Refresh();
        NewAssetResult result;
        try
        {
            result = NewAssetService.Build(_host, new NewAssetInput(meshPath, mdfPath, chainPath, clspPath, name, sourceHint));
        }
        catch (Exception e)
        {
            // Build 里的解析/建包可能抛（损坏的源文件之类）：当导入失败处理，不让异常穿出到 UI / 导出流程
            AppPaths.Log($"import build failed: {e.GetType().Name}: {e.Message}");
            if (notify) LastError = "build_failed";
            return NewAssetResult.Fail("build_failed");
        }
        if (notify) LastError = result.Error;
        if (result.Error != null || result.Name == null) return result;

        var dir = Path.Combine(RootDir, result.Name);
        var tmp = Path.Combine(RootDir, ".tmp-" + result.Name + "-" + Guid.NewGuid().ToString("N"));
        string? bak = null;
        var committed = false;
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(RootDir);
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
                    if (notify) LastError = "restore_fp_mismatch";
                    return NewAssetResult.Fail("restore_fp_mismatch");
                }

                // 清单最后写：临时目录里没有 asset.json 就不会被 LoadLocked 当成一件资产
                var manifest = new NewAssetManifest(
                    result.Name, result.Id, result.Category ?? "", result.Part, result.Gender,
                    result.Number, result.Material, result.Note, wrote, result.Gids, ShapeVersion, result.Source,
                    origin, from);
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
                _manifests = null; // 下次访问重新扫盘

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
            if (notify) LastError = "io_error";
            return NewAssetResult.Fail("io_error");
        }

        ApplyToHost();
        _workspace.RegisterExtraName(result.Name);   // 名字 ↔ 哈希双向登记，字段面板才选得中
        AppPaths.Log(origin == OriginAuto
            ? $"New asset auto-generated on export: {result.Name} (id {result.Id}, from {from}, {result.Files.Count} files)"
            : $"New asset imported: {result.Name} (id {result.Id}, {result.Files.Count} files)");
        if (notify) Changed?.Invoke();
        return result;
    }

    /// <summary>这个 id 被哪些样式槽位引用（只算会进包的），界面用它显示数字与明细。</summary>
    public IReadOnlyList<WorkspaceState.AssetRef> Referrers(uint id) => _workspace.Referrers(id);

    /// <summary>
    /// 注销一件资产：<b>先看引用</b>，有引用一律拒绝（删了就必然导出坏件）。
    /// 没有引用才删目录 + 删登记行，编号随即可以复用 —— 复用安全的前提正是「已经没人指向它」。
    /// </summary>
    public RemoveResult Remove(string name)
    {
        if (!IsSafeAssetName(name)) return new RemoveResult(false, "bad_name", 0);
        var row = _host.Assets.FindByName(name);
        var id = row?.Id ?? StylesBuilder.HashName(name);
        var refs = _workspace.Referrers(id);
        if (refs.Count > 0)
        {
            AppPaths.Log($"asset remove refused: {name} (id {id}) still referenced by {refs.Count} slot(s)");
            LastError = "asset_in_use";
            return new RemoveResult(false, "asset_in_use", refs.Count);
        }

        lock (_gate)
        {
            var dir = Path.Combine(RootDir, name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            _host.Assets.Remove(name);
            _manifests = null;
            ApplyToHost();   // 索引里别留着已删掉的网格
        }
        AppPaths.Log($"New asset removed: {name} (id {id})");
        _workspace.UnregisterExtraName(name);   // 名字↔哈希也撤掉：否则该名字仍被当成「已知资产」，悬空引用检查会漏
        Changed?.Invoke();
        return new RemoveResult(true, null, 0);
    }

    /// <summary>这张网格是不是「网格修改」落盘出来的替换件（网格已改；目录没了的登记行不算）。</summary>
    public bool IsReplaced(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        lock (_gate)
        {
            foreach (var m in LoadLocked())
                if (m.Replace && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    Directory.Exists(Path.Combine(RootDir, m.Name)))
                    return true;
            return false;
        }
    }

    /// <summary>网格修改落盘出来的替换件名（目录在的；按名字排序）——修改管理左栏的数据源。</summary>
    public IReadOnlyList<string> ReplacedNames()
    {
        lock (_gate)
            return LoadLocked()
                .Where(m => m.Replace && Directory.Exists(Path.Combine(RootDir, m.Name)))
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
        if (!IsSafeAssetName(name)) return "bad_name";
        NewAssetManifest? manifest;
        lock (_gate)
            manifest = LoadLocked().FirstOrDefault(m =>
                m.Replace && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        if (manifest == null) return "not_replacement";

        lock (_gate)
        {
            var dir = Path.Combine(RootDir, manifest.Name);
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
                    LastError = "io_error";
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
                LastError = "io_error";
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
            _manifests = null;
            ApplyToHost();   // 索引里别留着已删掉的网格
        }
        AppPaths.Log($"Mesh replacement reverted: {manifest.Name} (import dir removed; original mesh applies again)");
        MeshReverted?.Invoke(manifest.Name);
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// 恢复一件「目录被外面删掉」的资产：<b>用户自己选文件，软件只校验特征</b>。
    ///
    /// 特征对得上 → 用**原来的名字**重建四件套（id = HashName(名字) 因此不变，旧引用重新有着落）；
    /// 对不上 → 直接拒，一个字节都不落盘。落地后再算一次，兜住「重建过程改了字节」这种情况。
    /// </summary>
    public NewAssetResult Restore(string name, string meshPath)
    {
        if (!IsSafeAssetName(name)) return NewAssetResult.Fail("bad_name");
        var row = _host.Assets.FindByName(name);
        if (row == null) return NewAssetResult.Fail("asset_not_registered");
        if (!File.Exists(meshPath)) return NewAssetResult.Fail("file_missing");
        if (string.IsNullOrEmpty(row.Fp)) return NewAssetResult.Fail("asset_no_fingerprint");

        var fp = AssetRegistry.FingerprintOf(meshPath);
        if (!string.Equals(fp, row.Fp, StringComparison.OrdinalIgnoreCase))
        {
            AppPaths.Log($"restore rejected {name}: fp {fp[..Math.Min(12, fp.Length)]}… != {row.Fp[..Math.Min(12, row.Fp.Length)]}…");
            LastError = "restore_fp_mismatch";
            return NewAssetResult.Fail("restore_fp_mismatch");
        }

        // 名字必须固定成原来那个：换名字 = 换 id = 旧引用全断，恢复就白做了。
        // 预期 fp 交给 ImportCore 在换入前校验：不符就根本不换入、不改登记行（旧资产原样还在）。
        var result = ImportCore(meshPath, null, null, null, name, row.Source, null, null, notify: false, expectedMeshFp: row.Fp);
        if (result.Error != null)
        {
            LastError = result.Error;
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

    /// <summary>
    /// 打成一个 FMM 包：包名 = MOD 名（<paramref name="modName"/>，写进每条 modinfo.ini 的 NameAsBundle + zip 文件名），
    /// 顶层开关项——先是<b>脚本</b>（本次改动的样式差异 JSON，按样式编号排）+ 后是<b>模型</b>（新增网格，按资产编号排）。
    /// 资产文件从磁盘读（data/imports/&lt;名字&gt;/），脚本来自 <see cref="WorkspaceState.ExportEntries"/>。
    /// </summary>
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
        Refresh();

        List<NewAssetManifest> list;
        lock (_gate) list = LoadLocked().ToList();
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
            var path = Path.Combine(RootDir, manifest.Name, rel.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path);
        }

        var plan = ExportPlanner.Build(entryList, refs, taken, _workspace.IsKnownAssetValue, HasSourceMesh, AppPaths.Log);
        if (plan.Error != null)
        {
            if (plan.Error == "asset_retarget_failed") AppPaths.Log("pack blocked: asset_retarget_failed (cross-slot retarget failed)");
            else AppPaths.Log($"pack blocked: {plan.Error}");
            LastError = plan.Error;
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
            var meshPath = Path.Combine(RootDir, manifest.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(meshPath)) continue;   // 缺文件由打包阶段统一报 import_file_missing
            if (string.Equals(AssetRegistry.FingerprintOf(meshPath), row.Fp, StringComparison.OrdinalIgnoreCase)) continue;
            AppPaths.Log($"pack blocked: {manifest.Name} content changed since import (id {manifest.Id})");
            LastError = "asset_stale";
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
            lock (_gate)
            {
                foreach (var spec in plan.Retargets)
                {
                    var source = LoadLocked().FirstOrDefault(m => m.Name == spec.SourceName && !m.Missing);
                    if (source == null)
                    {
                        AppPaths.Log($"export retarget failed: source {spec.SourceName} missing for {spec.NewName}");
                        Fail("asset_retarget_failed");
                        LastError = "asset_retarget_failed";
                        return new PackResult(null, "asset_retarget_failed", 0, 0);
                    }
                    var dir = Path.Combine(RootDir, source.Name);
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
                        LastError = "asset_retarget_failed";
                        return new PackResult(null, "asset_retarget_failed", 0, 0);
                    }
                    var result = ImportCore(mesh, Find(".mdf2"), Find(".chain"), Find(".clsp"), spec.NewName, source.Source,
                        OriginAuto, spec.SourceName, notify: false);
                    if (result.Error != null || result.Name == null || result.Name != spec.NewName)
                    {
                        AppPaths.Log($"export retarget failed: {source.Name} -> {spec.Category}|{spec.Part ?? "-"}: {result.Error}");
                        Fail("asset_retarget_failed");
                        LastError = "asset_retarget_failed";
                        return new PackResult(null, "asset_retarget_failed", 0, 0);
                    }
                    created.Add(result.Name);
                    AppPaths.Log($"export retarget asset: {result.Name} (id {result.Id}) from {spec.SourceName} for slot {spec.Category}|{spec.Part ?? "-"}");
                }
            }
        }

        List<NewAssetManifest> all;
        lock (_gate) all = LoadLocked().ToList();
        var byName = new Dictionary<string, NewAssetManifest>(StringComparer.Ordinal);
        foreach (var m in all) if (!m.Missing) byName[m.Name] = m;
        var picked = new List<NewAssetManifest>(plan.PickedNames.Count);
        foreach (var name in plan.PickedNames)
        {
            if (!byName.TryGetValue(name, out var manifest))
            {
                Fail("import_file_missing");
                LastError = "import_file_missing";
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
            var dir = Path.Combine(RootDir, manifest.Name);
            var files = new List<(string, byte[])>(manifest.Files.Count);
            foreach (var rel in manifest.Files)
            {
                var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path))
                {
                    Fail("import_file_missing");
                    LastError = "import_file_missing";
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
        lock (_gate)
        {
            foreach (var name in names)
            {
                var dir = Path.Combine(RootDir, name);
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception e) { AppPaths.Log($"export rollback delete failed {name}: {e.Message}"); }
                try { _host.Assets.Remove(name); }
                catch (Exception e) { AppPaths.Log($"export rollback registry failed {name}: {e.Message}"); }
            }
            _manifests = null;
            ApplyToHost();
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
    /// 挑出「这次差异真用到」的资产。差异里的槽位值是**名字**（<c>pants_9004_wl_f</c>），
    /// 不是哈希——所以名字、网格 id、材质名/材质 id 四种写法都要认。
    /// </summary>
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
    /// 网格手术写盘前预检（只读）：名字安全 / 网格为空 / 已有清单的网格相对路径 / 原版条目路径可解析且落在 natives/。
    /// 返回 null = 可以写；否则错误码（与 <see cref="WriteMesh"/> 一致）。
    /// </summary>
    public string? ValidateMeshWrite(string meshName)
    {
        if (!IsSafeAssetName(meshName)) return "bad_name";
        Refresh();
        lock (_gate)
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
        if (!IsSafeAssetName(meshName)) return null;
        Refresh();
        lock (_gate)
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
        lock (_gate)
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
            _manifests = null;
            ApplyToHost();
        }
        AppPaths.Log($"mesh write rollback: {backup.AssetName}");
    }

    /// <summary>解析一件网格的写入目标（目录 / 相对路径 / 已有清单 / 错误码）；只读，不建目录。</summary>
    private (string Dir, string Rel, NewAssetManifest? Manifest, string? Error) ResolveWriteTargetLocked(
        string meshName, bool requireEmptyBytes)
    {
        var list = LoadLocked();
        var manifest = list.FirstOrDefault(m => !m.Missing &&
            string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase));
        var dir = Path.Combine(RootDir, manifest?.Name ?? meshName);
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
        if (!IsSafeAssetName(meshName)) return "bad_name";
        if (bytes == null || bytes.Length == 0) return "empty_mesh";
        Refresh();

        lock (_gate)
        {
            var list = LoadLocked();
            var manifest = list.FirstOrDefault(m => !m.Missing && string.Equals(m.Name, meshName, StringComparison.OrdinalIgnoreCase));
            var dir = Path.Combine(RootDir, manifest?.Name ?? meshName);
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
            _manifests = null;
            ApplyToHost();
        }
        _workspace.RegisterExtraName(meshName);
        AppPaths.Log($"Mesh written: {meshName} ({bytes.Length} bytes)");
        Changed?.Invoke();
        return null;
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

    /// <summary>启动后把落盘的资产登记进候选目录 + 文件索引（幂等）。</summary>
    public void RegisterImported()
    {
        _registered = true;
        FixLegacyShells();
        HealTruncatedFiles();
        BackfillRegistry();
        ApplyToHost();
    }

    /// <summary>
    /// 修被截断的 <c>asset.json</c> 的 <c>Files</c>：旧版 <see cref="WriteMesh"/> 把 Files 写成了只有网格一条
    /// （原版 7 个文件的资产 → 打包只带 .mesh，缺 pfb 壳 / prefab 登记 / mdf2 / clsp → 游戏里整部位不渲染）。
    /// 磁盘上还在的文件补回 Files（asset.json 自身不算）；幂等。
    /// </summary>
    private void HealTruncatedFiles()
    {
        List<NewAssetManifest> list;
        lock (_gate) list = LoadLocked().ToList();
        var healed = 0;
        foreach (var manifest in list)
        {
            if (manifest.Missing) continue;
            var dir = Path.Combine(RootDir, manifest.Name);
            if (!Directory.Exists(dir)) continue;
            var have = new HashSet<string>(manifest.Files, StringComparer.Ordinal);
            var missing = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
                .Where(rel => !string.Equals(rel, "asset.json", StringComparison.OrdinalIgnoreCase))
                .Where(rel => !have.Contains(rel))
                .Order(StringComparer.Ordinal)
                .ToList();
            if (missing.Count == 0) continue;
            var next = manifest with { Files = [.. manifest.Files, .. missing] };
            try
            {
                AtomicFile.WriteText(Path.Combine(dir, "asset.json"), JsonSerializer.Serialize(next, NewAssetManifest.Json));
                healed++;
                AppPaths.Log($"asset manifest files healed: {manifest.Name} +{missing.Count} [{string.Join(", ", missing)}]");
            }
            catch (Exception e)
            {
                AppPaths.Log($"asset manifest heal failed {manifest.Name}: {e.Message}");
            }
        }
        if (healed > 0) _manifests = null;
    }

    /// <summary>
    /// 给「本次改动之前导入」的老资产补登记行（它们有 asset.json 但没有 fp）。
    /// 不补的话出包比对对它们永远放行 —— 等于这批资产没有保护。幂等，只算一次。
    /// </summary>
    private void BackfillRegistry()
    {
        foreach (var manifest in Assets)
        {
            if (manifest.Missing) continue;
            if (_host.Assets.FindById(manifest.Id) != null) continue;
            var meshRel = manifest.Files.FirstOrDefault(f => f.Contains(".mesh", StringComparison.OrdinalIgnoreCase));
            if (meshRel == null) continue;
            var path = Path.Combine(RootDir, manifest.Name, meshRel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) continue;
            try
            {
                _host.Assets.Upsert(new AssetRecord(
                    manifest.Id, manifest.Name, manifest.Number, manifest.Category ?? "", manifest.Part, manifest.Gender,
                    AssetRegistry.FingerprintOf(path), manifest.Material, manifest.Source,
                    DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));
                AppPaths.Log($"asset registry backfilled: {manifest.Name} (id {manifest.Id})");
            }
            catch (Exception e)
            {
                AppPaths.Log($"asset registry backfill failed {manifest.Name}: {e.Message}");
            }
        }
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
        foreach (var manifest in Assets.ToList())
        {
            // 每条独立兜底：一件坏（读不到 / 重做失败）不打断后面那些
            try
            {
                var dir = Path.Combine(RootDir, manifest.Name);
                if (!Directory.Exists(dir)) continue;
                var prefab = Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
                    .FirstOrDefault(f => f.Contains($"{Path.DirectorySeparatorChar}prefabs{Path.DirectorySeparatorChar}"));
                if (prefab == null) continue;
                var text = File.ReadAllText(prefab);
                // 壳形状版本落后就重做（规则一改 +1，比「按文件猜」可靠）
                if (manifest.Shape >= ShapeVersion) continue;

                var mesh = Directory.EnumerateFiles(dir, "*.mesh*", SearchOption.AllDirectories).FirstOrDefault();
                if (mesh == null) continue;
                var mdf = Directory.EnumerateFiles(dir, "*.mdf2*", SearchOption.AllDirectories).FirstOrDefault();
                var chain = Directory.EnumerateFiles(dir, "*.chain*", SearchOption.AllDirectories).FirstOrDefault();
                var clsp = Directory.EnumerateFiles(dir, "*.clsp*", SearchOption.AllDirectories).FirstOrDefault();
                var result = ImportCore(mesh, mdf, chain, clsp, manifest.Name, manifest.Source,
                    manifest.Origin, manifest.From, notify: true);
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

    /// <summary>
    /// 名字进候选、目录进文件索引。索引这一步不能省：
    /// 不进 <see cref="GameFiles"/> 的 loose 表，/api/mesh 取不到网格字节 →
    /// 3D 不显示、材质反查不到、掩码算不出来，用户看到的就是「导入进去没效果」。
    /// </summary>
    private void ApplyToHost()
    {
        // 只登记真实存在的：缺失的资产不能进候选列表（否则下拉里会出现一个选不中的幽灵），
        // 它的名字也就在 NameTable 里查不到 → 出包时被悬空检测抓住。
        var manifests = Assets.Where(m => !m.Missing).ToList();
        _host.SetImportedMeshes(manifests.Select(m => m.Name));
        _host.Files.SetImportRoots(manifests.Select(m => Path.Combine(RootDir, m.Name)));
    }

    private List<NewAssetManifest> LoadLocked()
    {
        if (_manifests != null) return _manifests;

        var list = new List<NewAssetManifest>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(RootDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(RootDir))
            {
                var file = Path.Combine(dir, "asset.json");
                if (!File.Exists(file)) continue;
                try
                {
                    var manifest = JsonSerializer.Deserialize<NewAssetManifest>(
                        File.ReadAllText(file), NewAssetManifest.Json);
                    if (manifest != null && !string.IsNullOrWhiteSpace(manifest.Name))
                    {
                        list.Add(manifest);
                        seen.Add(manifest.Name);
                    }
                }
                catch (Exception e)
                {
                    AppPaths.Log($"New asset manifest unreadable: {file} ({e.Message})");
                }
            }
        }

        // 登记表里有、目录里没有 = 被外面删掉了。仍然列出来（标 Missing），
        // 否则用户看到的是「资产自己消失了」，而实际上它还可能被好几个样式引用着。
        foreach (var row in _host.Assets.Rows)
        {
            if (seen.Contains(row.Name)) continue;
            list.Add(new NewAssetManifest(
                row.Name, row.Id, row.Category, row.Part, row.Gender, row.Number,
                row.Material, null, [], null, ShapeVersion, row.Source) { Missing = true });
        }

        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        _manifests = list;
        return list;
    }
}
