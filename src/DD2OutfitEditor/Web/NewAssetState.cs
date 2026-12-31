using System.Text.Json;
using System.Text.Json.Serialization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>一条资产的落盘清单：导入库 <c>data/imports/&lt;名字&gt;/asset.json</c>，导出库 <c>data/exports/&lt;名字&gt;/asset.json</c>。</summary>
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
    // 派生件（导出库）用：replace = 原版网格改组覆盖件 / edited = 导入件改组副本 / cross-slot = 跨槽生成件；
    // From = 跨槽件的源网格名；导入库原件没有这两个字段
    string? Kind = null,
    string? From = null)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [JsonIgnore]
    public string Title => $"{Category} {Number:000}{(Part == null ? "" : " " + Part)} {Gender}";

    /// <summary>派生件（导出库）：Kind 非空。导入库原件 Kind 为空。</summary>
    [JsonIgnore]
    public bool IsDerived => !string.IsNullOrEmpty(Kind);

    [JsonIgnore] public bool IsImport => !IsDerived;
    [JsonIgnore] public bool IsReplace => string.Equals(Kind, AssetCatalog.KindReplace, StringComparison.Ordinal);
    [JsonIgnore] public bool IsEdited => string.Equals(Kind, AssetCatalog.KindEdited, StringComparison.Ordinal);
    [JsonIgnore] public bool IsCrossSlot => string.Equals(Kind, AssetCatalog.KindCrossSlot, StringComparison.Ordinal);

    /// <summary>这件清单的库目录（导入库 / 导出库）。</summary>
    [JsonIgnore] public string RootDir => AssetCatalog.RootFor(Kind);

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

    /// <summary>清单 <c>Kind</c>：跨槽生成件（导出库）。</summary>
    public const string KindCrossSlot = AssetCatalog.KindCrossSlot;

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

    /// <summary>导入库根（手动导入原件）。</summary>
    public static string RootDir => AssetCatalog.RootDir;

    /// <summary>导出库根（全部派生件：replace / edited / cross-slot）。</summary>
    public static string ExportRootDir => AssetCatalog.ExportRootDir;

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

    /// <summary>删导入库原件（引用 = 样式槽位 + 由它派生的导出库件；有引用拒绝）。</summary>
    public RemoveResult RemoveImport(string name) => _import.RemoveImport(name);

    /// <summary>删导出库派生件（样式槽位有引用拒绝）。</summary>
    public RemoveResult RemoveDerived(string name) => _import.RemoveDerived(name);

    public NewAssetResult Restore(string name, string meshPath) => _import.Restore(name, meshPath);

    /// <summary>改一件资产自带的材质副本（材质下拉在资产网格的行上选了别的 mdf2）：返回 null = 成功，否则错误码。</summary>
    public string? SetAssetMaterial(string name, string mdfName) => _import.SetAssetMaterial(name, mdfName);

    public Task<string> SaveUploadAsync(string fileName, Stream stream) => _import.SaveUploadAsync(fileName, stream);

    public void RegisterImported() => _import.RegisterImported();

    /// <summary>这个 id 被哪些样式槽位引用（只算会进包的），界面用它显示数字与明细。</summary>
    public IReadOnlyList<WorkspaceState.AssetRef> Referrers(uint id) => _workspace.Referrers(id);

    /// <summary>
    /// 一行资产的总引用数：样式槽位引用；导入库原件再加「由它派生的导出库件」（改组件 / 跨槽件）——
    /// 有派生件时导入原件不可删（删了派生件的源就没了）。
    /// </summary>
    public int RefCount(NewAssetManifest asset) =>
        _workspace.Referrers(asset.Id).Count + (asset.IsImport ? ChildNames(asset.Name).Count : 0);

    /// <summary>由这件导入原件派生出来的导出库件名字（改组件 / 跨槽件）。</summary>
    public IReadOnlyList<string> ChildNames(string name) => _catalog.DerivedChildrenOf(name);

    /// <summary>导出库里有同名件 = 已修改（replace / edited / cross-slot）。</summary>
    public bool IsReplaced(string? name) => _meshWrite.IsReplaced(name);

    /// <summary>能不能「还原」（删导出库那件回源）：只有原版覆盖件 / 导入件改组副本。</summary>
    public bool CanRevert(string? name) => _meshWrite.CanRevert(name);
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
