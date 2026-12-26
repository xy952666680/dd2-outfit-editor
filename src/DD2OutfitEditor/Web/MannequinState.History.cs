namespace DD2OutfitEditor.Web;

/// <summary>
/// 角色面板底部「修改 N 步 + 撤销 / 重做」的步历史（口径照装备修改页 <c>WorkspaceState.Draft</c>）：
/// <list type="bullet">
/// <item>**只统计 NPC编辑 模式下的操作**（<see cref="CharacterPanelModeState.IsNpcEdit"/>）：模拟模式下的改动
///       （选装备槽 / 发型 / 性别 / 重置 / 点左栏穿装）一律不记步，步数保持原样；</item>
/// <item>一步 = 一次对假人外观（性别 / 发型 / 槽位）的改动：<c>SetGender</c> / <c>SetSlot</c> /
///       <c>SetHair</c> / <c>ResetSlots</c> / <c>Wear</c> 各记一步（<c>Wear</c> 内部连调
///       性别 + 槽位只算一步：`BeginChangeLocked` / `EndChangeLocked` 按深度合并）；</item>
/// <item>步数 <see cref="StepCount"/> 只数撤销栈（撤销一步就少一步，重做栈不计数）；</item>
/// <item>撤销 / 重做按快照回退整份外观，<see cref="Visible"/>（显隐）不进历史；</item>
/// <item>外部同步（NPC 套装页的 <see cref="ApplyNpcPreset"/> / 3D 预览部件 <see cref="SetPreviewParts"/>）不记步。</item>
/// </list>
/// </summary>
public sealed partial class MannequinState
{
    private readonly List<OutfitSnapshot> _histUndo = new();
    private readonly List<OutfitSnapshot> _histRedo = new();
    private int _histDepth;
    private OutfitSnapshot? _histPending;

    private sealed class OutfitSnapshot
    {
        public string? Gender;
        public string? Hair;
        public string?[] Slots = [];

        public bool SameAs(OutfitSnapshot other)
        {
            if (!string.Equals(Gender, other.Gender, StringComparison.Ordinal)) return false;
            if (!string.Equals(Hair, other.Hair, StringComparison.Ordinal)) return false;
            if (Slots.Length != other.Slots.Length) return false;
            for (var i = 0; i < Slots.Length; i++)
                if (!string.Equals(Slots[i], other.Slots[i], StringComparison.Ordinal)) return false;
            return true;
        }
    }

    /// <summary>当前可撤销的步数（底栏「修改 N 步」；只数撤销栈）。</summary>
    public int StepCount
    {
        get { lock (_gate) return _histUndo.Count; }
    }

    public bool CanUndo
    {
        get { lock (_gate) return _histUndo.Count > 0; }
    }

    public bool CanRedo
    {
        get { lock (_gate) return _histRedo.Count > 0; }
    }

    /// <summary>撤销一步：外观回到上一步之前的快照。没有可撤销步时回 false、什么都不动。</summary>
    public bool Undo()
    {
        lock (_gate)
        {
            if (_histUndo.Count == 0) return false;
            var target = _histUndo[^1];
            _histUndo.RemoveAt(_histUndo.Count - 1);
            _histRedo.Add(CaptureLocked());
            ApplySnapshotLocked(target);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>重做一步：把刚撤销的那一步再盖回去。没有可重做步时回 false。</summary>
    public bool Redo()
    {
        lock (_gate)
        {
            if (_histRedo.Count == 0) return false;
            var target = _histRedo[^1];
            _histRedo.RemoveAt(_histRedo.Count - 1);
            _histUndo.Add(CaptureLocked());
            ApplySnapshotLocked(target);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>进入一次改动（最外层才拍快照；嵌套调用只加深深度，合并成一步）。调用方须持 <see cref="_gate"/>。</summary>
    private void BeginChangeLocked()
    {
        // 模拟模式不记步：只在 NPC编辑 模式下拍快照（模拟态的改动不进撤销栈）
        if (_histDepth++ == 0) _histPending = _panelMode.IsNpcEdit ? CaptureLocked() : null;
    }

    /// <summary>离开一次改动：最外层收尾时比对新旧快照，变了就压进撤销栈并清空重做栈。调用方须持 <see cref="_gate"/>。</summary>
    private void EndChangeLocked()
    {
        if (--_histDepth > 0) return;
        var before = _histPending;
        _histPending = null;
        if (before == null) return;
        if (before.SameAs(CaptureLocked())) return;
        _histUndo.Add(before);
        _histRedo.Clear();
    }

    private OutfitSnapshot CaptureLocked()
    {
        var snap = new OutfitSnapshot
        {
            Gender = _gender,
            Hair = _hair,
            Slots = new string?[Categories.Length],
        };
        for (var i = 0; i < Categories.Length; i++)
            snap.Slots[i] = _slots.TryGetValue(Categories[i], out var value) ? value : null;
        return snap;
    }

    private void ApplySnapshotLocked(OutfitSnapshot snap)
    {
        _gender = snap.Gender;
        _hair = snap.Hair;
        for (var i = 0; i < Categories.Length; i++)
            _slots[Categories[i]] = i < snap.Slots.Length ? snap.Slots[i] : null;
    }
}
