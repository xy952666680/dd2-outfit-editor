using System.Globalization;

namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    /// <summary>单个 gid 对应的位值（越界返回 0）。显示与判定都走这里，别在 UI 里写 `1UL &lt;&lt; gid`。</summary>
    public static ulong MaskBit(int gid) => gid is >= 0 and < 64 ? 1UL << gid : 0;

    /// <summary>当前部位某一侧（主件 / 子件）的掩码位是否开着；位语义只由 TryParseMask / MaskView 定义。</summary>
    public bool IsMaskBitOn(int gid, bool sub) => TryParseMask(MaskRaw(sub), out var mask) && (mask & MaskBit(gid)) != 0;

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

    /// <param name="sub">false = 主件（槽 4 PartsEnable）；true = 子件（槽 5 SubPartsEnable）</param>
    public string? MaskRaw(bool sub)
    {
        lock (_gate)
        {
            if (_selected == null || string.IsNullOrEmpty(_part) || _part == "other")
                return null;
            if (!_selected.Parts.TryGetValue(_part, out var slots)) return null;
            return slots[sub ? 5 : 4];
        }
    }

    public bool SetMask(bool sub, ulong value) => UpdateCurrentPart(slots =>
    {
        slots[sub ? 5 : 4] = MaskStored(value);
        return true;
    });

    public void ToggleMaskBit(int gid, bool on, bool sub)
    {
        if (gid is < 0 or > 63) return;
        UpdateCurrentPart(slots =>
        {
            var slot = sub ? 5 : 4;
            var mask = TryParseMask(slots[slot], out var current) ? current : 0UL;
            var bit = 1UL << gid;
            slots[slot] = MaskStored(on ? (mask | bit) : (mask & ~bit));
            return true;
        });
    }

    public void SetMaskBits(IEnumerable<int> gids, bool on, bool sub)
    {
        var bits = new List<int>();
        foreach (var gid in gids)
            if (gid is >= 0 and <= 63) bits.Add(gid);
        if (bits.Count == 0) return;

        UpdateCurrentPart(slots =>
        {
            var slot = sub ? 5 : 4;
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
    /// 只是不吃当前 UI 的 `_part`（树里点的可能是另一部位的组）。
    /// 返回：null = 没改动；true = 已改且已落盘；false = 已改但落盘失败（原因见 <see cref="SaveError"/>）。
    /// </summary>
    public bool? SetPartMaskBits(string part, bool sub, IEnumerable<int> gids, bool on) =>
        ApplyPartMaskBitsAndSave(part, sub, gids, on) is { } outcome
            ? (outcome.Changed == true ? outcome.Saved : outcome.Changed)
            : null;

    /// <summary>一次掩码补位的结果：Changed=null 没改动；Saved=false 时 Revert 可撤销内存里的改动（不写盘）。</summary>
    public sealed record MaskEditOutcome(bool? Changed, bool Saved, Action? Revert);

    /// <summary>
    /// 掩码补位 + `SaveNow()` 一步完成，并带回滚：落盘失败时调用方可以 <see cref="MaskEditOutcome.Revert"/>
    /// 把内存里的掩码改动恢复到改前（`edits.json` 写入失败时磁盘本来就是旧内容）。
    /// </summary>
    public MaskEditOutcome ApplyPartMaskBitsAndSave(string part, bool sub, IEnumerable<int> gids, bool on)
    {
        var bits = new List<int>();
        foreach (var gid in gids)
            if (gid is >= 0 and <= 63) bits.Add(gid);
        if (bits.Count == 0 || string.IsNullOrEmpty(part) || part == "other")
            return new(null, true, null);

        Action? revert = null;
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected) || !_selected.Parts.TryGetValue(part, out var slots))
                return new(null, true, null);

            var slot = sub ? 5 : 4;
            var prev = slots[slot];
            var had = TryParseMask(prev, out var before) ? before : 0UL;
            var mask = had;
            foreach (var gid in bits)
            {
                var bit = MaskBit(gid);
                mask = on ? (mask | bit) : (mask & ~bit);
            }
            if (mask == had) return new(null, true, null);

            slots[slot] = MaskStored(mask);
            // 网格手术补位走自己的即时落盘：把这一部位同步进已落盘那份（只这一行）
            var key = _selectedKey ?? KeyOf(_selected);
            SyncAppliedPartLocked(key, part, slots);
            _editedCount = null;

            revert = () =>
            {
                lock (_gate)
                {
                    if (_selected == null || !_selected.Parts.TryGetValue(part, out var cur)) return;
                    cur[slot] = prev;
                    var k = _selectedKey ?? KeyOf(_selected);
                    SyncAppliedPartLocked(k, part, cur);
                    _editedCount = null;
                }
                Changed?.Invoke();
            };
        }

        var saved = SaveNow();
        Changed?.Invoke();
        return new(true, saved, saved ? null : revert);
    }

    public void ResetMask(bool sub)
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
            changed |= ResetMaskLocked(_selected, sub);
            if (!changed) return;

            RecordDraftStepLocked(draftBefore);
            _editedCount = null;
        }

        Changed?.Invoke();
    }

    private bool ResetMaskLocked(StyleRow row, bool sub)
    {
        var slot = sub ? 5 : 4;
        if (!_originals.TryGetValue(KeyOf(row), out var original) ||
            !original.Parts.TryGetValue(_part, out var originalSlots) ||
            !row.Parts.TryGetValue(_part, out var slots))
        {
            return false;
        }

        slots[slot] = originalSlots[slot] ?? "";
        return true;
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