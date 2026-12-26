using System.Globalization;

namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    public bool SetExtra(string key, string? value)
    {
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected) || key is null) return false;

            var draftBefore = CaptureDraftBeforeLocked();
            _selected.Extra ??= new Dictionary<string, string>();
            _selected.Extra[key] = value ?? "";
            _editedCount = null;
            MirrorAllLocked();
            RecordDraftStepLocked(draftBefore);
        }

        Changed?.Invoke();
        return true;
    }

    public string? ExtraRaw(string key)
    {
        lock (_gate)
        {
            return _selected?.Extra != null && _selected.Extra.TryGetValue(key, out var value)
                ? value
                : null;
        }
    }

    public IReadOnlyList<ExtraMaskGroup> ExtraGroups(ExtraField field) =>
        MaskView.Groups(field.GroupEnum, _host.Styles?.flags);

    public ulong ExtraMaskValue(string key)
    {
        lock (_gate) return ExtraMaskLocked(key);
    }

    /// <summary>返回复选框状态；PartsKeep 字段按旧版取反，勾选统一表示“隐藏”。</summary>
    public bool ExtraBitChecked(ExtraField field, int gid)
    {
        if (gid is < 0 or > 63) return false;
        lock (_gate)
        {
            var on = (ExtraMaskLocked(field.Key) & (1UL << gid)) != 0;
            return ExtraFields.IsKeep(field) ? !on : on;
        }
    }

    public bool SetExtraBitHidden(ExtraField field, int gid, bool hidden)
    {
        if (gid is < 0 or > 63) return false;
        var set = ExtraFields.IsKeep(field) ? !hidden : hidden;
        var bit = 1UL << gid;
        return UpdateExtraMask(field.Key, mask => set ? (mask | bit) : (mask & ~bit));
    }

    public bool SetExtraMaskBits(ExtraField field, IEnumerable<int> gids, bool hidden)
    {
        var bits = new List<int>();
        foreach (var gid in gids)
            if (gid is >= 0 and <= 63) bits.Add(gid);
        if (bits.Count == 0) return false;

        var set = ExtraFields.IsKeep(field) ? !hidden : hidden;
        return UpdateExtraMask(field.Key, mask =>
        {
            foreach (var gid in bits)
            {
                var bit = 1UL << gid;
                mask = set ? (mask | bit) : (mask & ~bit);
            }
            return mask;
        });
    }

    public bool SetExtraMask(string key, ulong value) =>
        UpdateExtraMask(key, _ => value);

    public bool SetExtraEnum(string key, int value) =>
        UpdateExtraValue(key, _ => value.ToString(CultureInfo.InvariantCulture));

    public bool ResetExtra(string key) => UpdateExtraValue(key, _ =>
    {
        var original = _selected != null && _originals.TryGetValue(KeyOf(_selected), out var row)
            ? row
            : null;
        return original?.Extra != null && original.Extra.TryGetValue(key, out var value)
            ? value ?? ""
            : "0";
    });

    private ulong ExtraMaskLocked(string key)
    {
        var raw = _selected?.Extra != null && _selected.Extra.TryGetValue(key, out var value)
            ? value
            : null;
        return TryParseMask(raw, out var mask) ? mask : 0UL;
    }

    private bool UpdateExtraMask(string key, Func<ulong, ulong> update) =>
        UpdateExtraValue(key, raw =>
        {
            var mask = TryParseMask(raw, out var current) ? current : 0UL;
            return MaskStored(update(mask));
        });

    private bool UpdateExtraValue(string key, Func<string?, string> update)
    {
        lock (_gate)
        {
            if (_selected == null || IsLocked(_selected) || string.IsNullOrWhiteSpace(key))
                return false;

            _selected.Extra ??= new Dictionary<string, string>();
            _selected.Extra.TryGetValue(key, out var current);
            var next = update(current) ?? "";
            if (string.Equals(current ?? "", next, StringComparison.Ordinal)) return false;

            var draftBefore = CaptureDraftBeforeLocked();
            _selected.Extra[key] = next;
            _editedCount = null;
            MirrorAllLocked();
            RecordDraftStepLocked(draftBefore);
        }

        Changed?.Invoke();
        return true;
    }
}
