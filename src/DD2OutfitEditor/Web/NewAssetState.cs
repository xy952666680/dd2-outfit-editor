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
    // "auto" = 保存时跨槽生成的副本（不是用户手动导入的）；手动导入没有这两个字段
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

    /// <summary>跨槽生成的（保存时转出的目标槽副本）——网格管理弹窗靠它分区：导入网格列表 / 改组网格列表 / 跨槽网格列表。</summary>
    [JsonIgnore]
    public bool Auto => string.Equals(Origin, AssetCatalog.OriginAuto, StringComparison.Ordinal);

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

/// <summary>
/// 「新增网格」会话态门面（第3批 3A）：清单/旧数据修复归 <see cref="AssetCatalog"/>，导入/恢复/注销/上传归
/// <see cref="AssetImportService"/>；导出计划执行与网格写盘暂留本类（3B 再拆）。
/// 对外公开 API / 事件 / LastError 不变。
/// </summary>

/// <summary>
/// 「新增网格」会话态门面（第3批 3B 完成拆分）：清单/旧数据修复归 <see cref="AssetCatalog"/>，导入/恢复/注销/上传归
/// <see cref="AssetImportService"/>，导出计划执行归 <see cref="ExportExecutor"/>，网格写盘/替换件恢复归 <see cref="MeshWriteStore"/>。
/// 对外公开 API / 事件 / LastError 保持原样。
/// </summary>
public sealed class NewAssetState
{
    private readonly WorkspaceState _workspace;
    private readonly AssetCatalog _catalog;
    private readonly AssetImportService _import;
    private readonly ExportExecutor _export;
    private readonly MeshWriteStore _meshWrite;
    private readonly CrossSlotService _crossSlot;

    /// <summary>manifest 的 <c>Origin</c>：跨槽生成的副本用这个值（手动导入留空）。</summary>
    public const string OriginAuto = AssetCatalog.OriginAuto;

    public NewAssetState(AppHost host, WorkspaceState workspace)
    {
        _workspace = workspace;
        _catalog = new AssetCatalog(host);
        _import = new AssetImportService(host, workspace, _catalog, e => LastError = e);
        _export = new ExportExecutor(host, workspace, _catalog, e => LastError = e);
        _meshWrite = new MeshWriteStore(host, workspace, _catalog, e => LastError = e);
        _crossSlot = new CrossSlotService(host, workspace, _catalog, _import);
        _import.Changed += () => Changed?.Invoke();
        _meshWrite.Changed += () => Changed?.Invoke();
        _crossSlot.Changed += () => Changed?.Invoke();
        _meshWrite.MeshReverted += name => MeshReverted?.Invoke(name);
        // 保存前一步：WorkspaceState.SaveNow 调它把跨槽网格引用转成目标槽资产（原版 / 导入库同一入口）
        workspace.CrossSlotResolver = _crossSlot.Resolve;
        workspace.CrossSlotRollback = _crossSlot.Rollback;
    }

    public static string RootDir => AssetCatalog.RootDir;

    public IReadOnlyList<NewAssetManifest> Assets => _catalog.Assets;

    public void Refresh() => _catalog.Refresh();

    public string? LastError { get; private set; }

    /// <summary>导入/删除资产后触发：批量面板靠它刷新源/目标候选（导入的网格没有任何样式引用）。</summary>
    public event Action? Changed;

    /// <summary>一件「网格修改」替换件被还原回原版（<see cref="RevertReplace"/> 成功）：网格缓存 / 3D 几何由订阅方（`FileEditState`）作废。</summary>
    public event Action<string>? MeshReverted;

    public NewAssetResult Import(string meshPath, string? mdfPath, string? chainPath, string? clspPath, string? name,
        string? sourceHint = null) =>
        _import.Import(meshPath, mdfPath, chainPath, clspPath, name, sourceHint);

    public RemoveResult Remove(string name) => _import.Remove(name);

    public NewAssetResult Restore(string name, string meshPath) => _import.Restore(name, meshPath);

    public Task<string> SaveUploadAsync(string fileName, Stream stream) => _import.SaveUploadAsync(fileName, stream);

    public void RegisterImported() => _import.RegisterImported();

    /// <summary>这个 id 被哪些样式槽位引用（只算会进包的），界面用它显示数字与明细。</summary>
    public IReadOnlyList<WorkspaceState.AssetRef> Referrers(uint id) => _workspace.Referrers(id);

    public bool IsReplaced(string? name) => _meshWrite.IsReplaced(name);
    public IReadOnlyList<string> ReplacedNames() => _meshWrite.ReplacedNames();
    public int RevertAllReplaces() => _meshWrite.RevertAllReplaces();
    public string? RevertReplace(string name) => _meshWrite.RevertReplace(name);

    public ExportExecutor.ExportPrepared? PlanExport(IEnumerable<ExportEntry> scripts, out string? error) =>
        _export.PlanExport(scripts, out error);

    public PackResult ExecuteExport(ExportExecutor.ExportPrepared plan, string modsDir, string modName, byte[]? npcTable = null) =>
        _export.ExecuteExport(plan, modsDir, modName, npcTable);

    public PackResult Pack(string modsDir, IEnumerable<ExportEntry> scripts, string? modName = null, byte[]? npcTable = null) =>
        _export.Pack(modsDir, scripts, modName, npcTable);

    public static long MaskOf(IEnumerable<int> gids) => ExportExecutor.MaskOf(gids);

    public static Dictionary<string, object?> AlignSkinIds(
        IReadOnlyDictionary<string, object?> diff, IReadOnlyDictionary<string, NewAssetManifest> imported) =>
        ExportExecutor.AlignSkinIds(diff, imported);

    public static bool ReferencedByExport(NewAssetManifest manifest, IEnumerable<ExportEntry> entries) =>
        ExportExecutor.ReferencedByExport(manifest, entries);

    public static List<NewAssetManifest> SelectUsed(IEnumerable<NewAssetManifest> assets, IReadOnlySet<string> used) =>
        ExportExecutor.SelectUsed(assets, used);

    public string? ValidateMeshWrite(string meshName) => _meshWrite.ValidateMeshWrite(meshName);

    public MeshWriteStore.MeshWriteBackup? CaptureMeshWriteBackup(string meshName) =>
        _meshWrite.CaptureMeshWriteBackup(meshName);

    public void RollbackMeshWrite(MeshWriteStore.MeshWriteBackup backup) => _meshWrite.RollbackMeshWrite(backup);

    public string? WriteMesh(string meshName, byte[] bytes, int[] gids) => _meshWrite.WriteMesh(meshName, bytes, gids);
}
