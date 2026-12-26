using System.Globalization;

namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    private string _maskMode = "main";

    public void SetMaskMode(string mode)
    {
        if (mode is not ("main" or "sub")) return;
        lock (_gate)
        {
            if (string.Equals(_maskMode, mode, StringComparison.Ordinal)) return;
            _maskMode = mode;
        }
        Changed?.Invoke();
    }

    /// <summary>单个 gid 对应的位值（越界返回 0）。显示与判定都走这里，别在 UI 里写 `1UL &lt;&lt; gid`。</summary>
    public static ulong MaskBit(int gid) => gid is >= 0 and < 64 ? 1UL << gid : 0;

    /// <summary>当前部位的掩码位是否开着；位语义只由 TryParseMask / MaskView 定义。</summary>
    public bool IsMaskBitOn(int gid) => TryParseMask(MaskRaw(), out var mask) && (mask & MaskBit(gid)) != 0;

    public static bool TryParseMask(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return true;

        var source = text.Trim();
        if (source.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(source.AsSpan(2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out value);

        if (source[0] is '-' or '+')
        {
            if (!long.TryParse(source, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var signed))
                return false;
            value = unchecked((ulong)signed);
            return true;
        }

        if (ulong.TryParse(source, NumberStyles.None, CultureInfo.InvariantCulture, out value))
            return true;

        if (!long.TryParse(source, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var legacy))
            return false;
        value = unchecked((ulong)legacy);
        return true;
    }

    public static string MaskText(ulong value) => value.ToString(CultureInfo.InvariantCulture);

    public static string MaskHex(ulong value) => "0x" + value.ToString("x", CultureInfo.InvariantCulture);

    public static string MaskStored(ulong value) =>
        unchecked((long)value).ToString(CultureInfo.InvariantCulture);

    /// <param name="mode">`main` / `sub`；省略 = 当前编辑的掩码模式（旧行为）</param>
    public string? MaskRaw(string? mode = null)
    {
        lock (_gate)
        {
            if (_selected == null || string.IsNullOrEmpty(_part) || _part == "other")
                return null;
            if (!_selected.Parts.TryGetValue(_part, out var slots)) return null;
            var useSub = string.Equals(mode ?? _maskMode, "sub", StringComparison.Ordinal);
            return slots[useSub ? 5 : 4];
        }
    }

    public bool SetMask(ulong value) => UpdateCurrentPart(slots =>
    {
        slots[_maskMode == "sub" ? 5 : 4] = MaskStored(value);
        return true;
    });

    public void ToggleMaskBit(int gid, bool on)
    {
        if (gid is < 0 or > 63) return;
        UpdateCurrentPart(slots =>
        {
            var slot = _maskMode == "sub" ? 5 : 4;
            var mask = TryParseMask(slots[slot], out var current) ? current : 0UL;
            var bit = 1UL << gid;
            slots[slot] = MaskStored(on ? (mask | bit) : (mask & ~bit));
            return true;
        });
    }

    public void SetMaskBits(IEnumerable<int> gids, bool on)
    {
        var bits = new List<int>();
        foreach (var gid in gids)
            if (gid is >= 0 and <= 63) bits.Add(gid);
        if (bits.Count == 0) return;

        UpdateCurrentPart(slots =>
        {
            var slot = _maskMode == "sub" ? 5 : 4;
            var mask = TryParseMask(slots[slot], out var current) ? current : 0UL;
            foreach (var gid in bits)
            {
                var bit = 1UL << gid;
                mask = on ? (mask | bit) : (mask & ~bit);
            }
            slots[slot] = MaskStored(mask);
            return true;
        });
    }

    /// <summary>
    /// 给当前选中这一行的某个部位（主件 / 子件）掩码补位 / 清位 —— 「文件修改」页分组手术新建 gid 自动置位用。
    /// 语义与 <see cref="SetMaskBits"/> 同一套（<see cref="TryParseMask"/> + <see cref="MaskBit"/>），
    /// 只是不吃当前 UI 的 `_part` / `_maskMode`（树里点的可能是另一部位 / 另一网格的组）。
    /// </summary>
    public bool SetPartMaskBits(string part, bool sub, IEnumerable<int> gids, bool on)
    {
        var bits = new List<int>();
        foreach (var gid in gids)
            if (gid is >= 0 and <= 63) bits.Add(gid);
        if (bits.Count == 0 || string.IsNullOrEmpty(part) || part == "other") return false;

        var changed = false;
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected) || !_selected.Parts.TryGetValue(part, out var slots))
                return false;

            var slot = sub ? 5 : 4;
            var had = TryParseMask(slots[slot], out var before) ? before : 0UL;
            var mask = had;
            foreach (var gid in bits)
            {
                var bit = MaskBit(gid);
                mask = on ? (mask | bit) : (mask & ~bit);
            }
            if (mask == had) return false;

            slots[slot] = MaskStored(mask);
            MirrorAllLocked();
            // 网格手术补位走自己的即时落盘：把这一部位同步进已落盘那份（选中行 + 跨性别镜像）
            if (_selected != null)
            {
                var key = _selectedKey ?? KeyOf(_selected);
                SyncAppliedPartLocked(key, part, slots);
                if (CrossGender && _twins.TryGetValue(key, out var twinKey) && _applied.ContainsKey(twinKey))
                    SyncAppliedPartLocked(twinKey, part, null);
            }
            _editedCount = null;
            changed = true;
        }
        if (changed)
        {
            SaveEdits();
            Changed?.Invoke();
        }
        return changed;
    }

    public void ResetMask()
    {
        var changed = false;
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected) ||
                string.IsNullOrEmpty(_part) || _part == "other")
            {
                return;
            }

            var draftBefore = CaptureDraftBeforeLocked();
            changed |= ResetMaskLocked(_selected);
            // 与「恢复默认」同口径：跨性别开着时另一性别的掩码也回原值，
            // 否则 mirror 会把对面还没重置的掩码又搬回来，表现成「点默认没反应」。
            if (CrossGender) changed |= ResetTwinMaskLocked(_selected);
            if (!changed) return;

            MirrorAllLocked();
            RecordDraftStepLocked(draftBefore);
            _editedCount = null;
        }

        Changed?.Invoke();
    }

    private bool ResetMaskLocked(StyleRow row)
    {
        var slot = _maskMode == "sub" ? 5 : 4;
        if (!_originals.TryGetValue(KeyOf(row), out var original) ||
            !original.Parts.TryGetValue(_part, out var originalSlots) ||
            !row.Parts.TryGetValue(_part, out var slots))
        {
            return false;
        }

        slots[slot] = originalSlots[slot] ?? "";
        return true;
    }

    private bool ResetTwinMaskLocked(StyleRow row)
    {
        if (!_twins.TryGetValue(KeyOf(row), out var twinKey)) return false;
        if (!_working.TryGetValue(twinKey, out var twin) || IsLocked(twin)) return false;
        return ResetMaskLocked(twin);
    }

    /// <summary>隐藏整件的反操作：把 0~3 槽恢复成原始值（不是重置掩码）。</summary>
    public void UnhidePart()
    {
        UpdateCurrentPart(slots =>
        {
            if (_selected == null ||
                !_originals.TryGetValue(KeyOf(_selected), out var original) ||
                !original.Parts.TryGetValue(_part!, out var o))
            {
                return false;
            }

            slots[0] = o[0] ?? "";
            slots[1] = o[1] ?? "";
            slots[2] = o[2] ?? "";
            slots[3] = o[3] ?? "";
            return true;
        });
    }

    public void HideWholePart()
    {
        UpdateCurrentPart(slots =>
        {
            slots[0] = "0";
            slots[1] = "0";
            slots[2] = "0";
            slots[3] = "0";
            return true;
        });
    }
}
