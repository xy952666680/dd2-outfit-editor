using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>
/// 「文件修改」页会话态的**薄视图**（Phase 3B）：分组草稿 / 树缓存 / 眼睛 / 步历史 / 几何版本与落盘事务全部归
/// <see cref="AppState"/> 的 MeshDoc 切片（`AppState.MeshDoc.cs`）；这里只转发公开 API。
/// <see cref="Changed"/> 由 AppState 一次提交统一通知（`AppChange.MeshDoc`）。
/// </summary>
public sealed class FileEditState : IDisposable
{
    private readonly AppState _app;
    private bool _disposed;

    public FileEditState(AppState app)
    {
        _app = app;
        _app.MeshView = this;
    }

    public event Action? Changed;

    internal void NotifyChanged() => Changed?.Invoke();

    public long GeometryVersion => _app.GeometryVersion;

    public MeshTree? TreeOf(string? mesh) => _app.TreeOf(mesh);
    public MeshGroupDraft? DraftOf(string mesh) => _app.DraftOf(mesh);
    public MeshGroupDraft? EnsureDraft(string mesh) => _app.EnsureDraft(mesh);
    public bool ApplyGroupEdits(string mesh, IReadOnlyList<MeshGroupDraft.GroupEdit> edits, IReadOnlyList<int> addGids) =>
        _app.ApplyGroupEdits(mesh, edits, addGids);
    public bool MergeGroup(string mesh, int fromGid, int toGid) => _app.MergeGroup(mesh, fromGid, toGid);
    public bool MoveSubmesh(string mesh, int fromGid, int subIndex, int toGid) => _app.MoveSubmesh(mesh, fromGid, subIndex, toGid);
    public bool MoveComponent(string mesh, int fromGid, int subIndex, int componentId, int toGid) =>
        _app.MoveComponent(mesh, fromGid, subIndex, componentId, toGid);
    public bool MoveComponents(string mesh, IReadOnlyList<(int FromGid, int Source, int Comp)> comps, int toGid) =>
        _app.MoveComponents(mesh, comps, toGid);

    public int StepCount(IEnumerable<string> meshes) => _app.MeshStepCount(meshes);
    public bool CanUndo(IEnumerable<string> meshes) => _app.MeshCanUndo(meshes);
    public bool CanRedo(IEnumerable<string> meshes) => _app.MeshCanRedo(meshes);
    public bool UndoLast(IEnumerable<string> meshes) => _app.UndoLast(meshes);
    public bool RedoLast(IEnumerable<string> meshes) => _app.RedoLast(meshes);
    public void Discard(string mesh) => _app.Discard(mesh);
    public bool IsDirty(string mesh) => _app.IsDirty(mesh);

    public bool IsHidden(string mesh, int source, int comp) => _app.IsHidden(mesh, source, comp);
    public void SetHidden(string mesh, IEnumerable<(int Source, int Comp)> comps, bool hidden) => _app.SetHidden(mesh, comps, hidden);
    public MannequinPayload ApplyPreview(MannequinPayload payload) => _app.ApplyPreview(payload);

    public string? Apply(string mesh, string part, bool? sub) => _app.Apply(mesh, part, sub);
    public IReadOnlyList<string> DirtyMeshes() => _app.DirtyMeshes();
    public string? ApplyDraft(string mesh) => _app.ApplyDraft(mesh);
    public void InvalidateMesh(string mesh) => _app.InvalidateMesh(mesh);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(_app.MeshView, this)) _app.MeshView = null;
    }
}
