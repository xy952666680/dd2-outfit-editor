using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>跨槽解析结果：<c>Name</c> = 目标槽资产（null = 同槽，不用改写）；<c>Error</c> 非空 = 失败；<c>Created</c> = 本次新建（保存失败要回滚）。</summary>
public sealed record CrossSlotTarget(string? Name, uint Id, string? Error, bool Created)
{
    public static readonly CrossSlotTarget None = new(null, 0, null, false);

    public static CrossSlotTarget Fail(string error) => new(null, 0, error, false);
}

public sealed partial class WorkspaceState
{
    /// <summary>
    /// 跨槽网格引用转资产回调（Web 注入 <c>CrossSlotService.Resolve</c>；null = 不转换）。
    /// 入参 = 源网格名 + 目标分类 + 目标部位 + 行里手选的材质名（没有 = null）；
    /// 返回复用 / 新建的目标槽资产，或 <see cref="CrossSlotTarget.None"/>（同槽）。
    /// </summary>
    public Func<string, string, string?, string?, CrossSlotTarget>? CrossSlotResolver { get; set; }

    /// <summary>本次保存里新建的自动资产回滚（转槽失败 / 保存中止时调；Web 注入）。</summary>
    public Action<IReadOnlyList<string>>? CrossSlotRollback { get; set; }

    private sealed record CrossSlotEdit(string RowKey, string Part, int Slot, string SourceName, string TargetCategory, string? TargetPart, string? MaterialName);

    private string? MeshNameLocked(string value)
    {
        var name = NameOf(value);
        if (name != null) return name;
        var id = IdOf(value);
        return id == null ? null : NameOf(id);
    }

    /// <summary>扫已落盘那份里所有「网格槽指向别槽网格」的引用（草稿不算：还没保存）。</summary>
    private List<CrossSlotEdit> CollectCrossSlotEditsLocked()
    {
        var edits = new List<CrossSlotEdit>();
        foreach (var (key, row) in _applied)
        {
            if (IsLocked(row)) continue;
            if (string.IsNullOrWhiteSpace(row.Category)) continue;
            foreach (var (part, slots) in row.Parts ?? new Dictionary<string, PartSlots>())
            {
                if (slots == null) continue;
                var slot = CrossSlotRefs.TargetSlot(row.Category, part);
                if (slot == null) continue;
                foreach (var meshSlot in CrossSlotRefs.MeshSlots)
                {
                    var raw = slots[meshSlot]?.Trim();
                    if (string.IsNullOrEmpty(raw) || raw is "0" or "U") continue;
                    var name = MeshNameLocked(raw);
                    if (name == null) continue;
                    var materialName = CrossSlotRefs.MaterialNameOf(slots, meshSlot, MeshNameLocked);
                    edits.Add(new CrossSlotEdit(key, part, meshSlot, name, slot.Value.Category, slot.Value.Part, materialName));
                }
            }
        }
        return edits;
    }

    private void ApplyCrossSlotEditsLocked(List<CrossSlotEdit> edits, Dictionary<(string, string, string?, string?), CrossSlotTarget> targets)
    {
        var names = new Dictionary<string, string>(Volatile.Read(ref _names), StringComparer.Ordinal);
        var ids = new Dictionary<string, string>(Volatile.Read(ref _ids), StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            var target = targets[(edit.SourceName, edit.TargetCategory, edit.TargetPart, edit.MaterialName)];
            if (target.Name == null) continue;
            var idText = target.Id.ToString(CultureInfo.InvariantCulture);
            names[idText] = target.Name;
            ids[target.Name] = idText;
            foreach (var dict in new[] { _applied, _working })
            {
                if (!dict.TryGetValue(edit.RowKey, out var row)) continue;
                if (row.Parts == null || !row.Parts.TryGetValue(edit.Part, out var slots) || slots == null) continue;
                CrossSlotRefs.RewriteSlots(slots, edit.Slot, target.Id);
                changed.Add(edit.RowKey);
            }
        }
        Volatile.Write(ref _names, names);
        Volatile.Write(ref _ids, ids);
        if (changed.Count > 0)
        {
            foreach (var key in changed)
            {
                _draftUndo.Remove(key);
                _draftRedo.Remove(key);
            }
            _editedCount = null;
            BumpDraftLocked();
        }
    }

    /// <summary>
    /// 保存前一步（<see cref="SaveNow"/> 叫）：把已落盘行的跨槽网格引用转成目标槽资产（复用 / 新建）并改写槽位值。
    /// 返回 null = 完成（可能新建 / 改写了东西）；错误码 = 失败（本次新建的资产回滚、行不改，保存中止）。
    /// 原版网格与导入库资产同一入口：认槽位 / 建资产全在注入的 <see cref="CrossSlotResolver"/>（Web 层 CrossSlotService）。
    /// </summary>
    private string? RewriteCrossSlotRefs(out List<string> created)
    {
        created = [];
        var resolver = CrossSlotResolver;
        if (resolver == null) return null;

        List<CrossSlotEdit> edits;
        lock (_gate) edits = CollectCrossSlotEditsLocked();
        if (edits.Count == 0) return null;

        var targets = new Dictionary<(string, string, string?, string?), CrossSlotTarget>();
        string? error = null;
        foreach (var edit in edits)
        {
            var key = (edit.SourceName, edit.TargetCategory, edit.TargetPart, edit.MaterialName);
            if (targets.ContainsKey(key)) continue;
            CrossSlotTarget target;
            try { target = resolver(edit.SourceName, edit.TargetCategory, edit.TargetPart, edit.MaterialName); }
            catch (Exception e)
            {
                AppPaths.Log($"cross-slot resolve failed: {edit.SourceName} -> {edit.TargetCategory}|{edit.TargetPart ?? "-"}: {e.Message}");
                target = CrossSlotTarget.Fail("asset_retarget_failed");
            }
            if (target.Error != null)
            {
                error = target.Error;
                break;
            }
            if (target.Created && target.Name != null) created.Add(target.Name);
            targets[key] = target;
        }
        if (error != null)
        {
            if (created.Count > 0) CrossSlotRollback?.Invoke(created);
            AppPaths.Log("cross-slot rewrite blocked save: " + error);
            return error;
        }

        lock (_gate) ApplyCrossSlotEditsLocked(edits, targets);
        return null;
    }
}
