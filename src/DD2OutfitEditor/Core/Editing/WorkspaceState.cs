using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// Blazor 四栏共享的工作区状态。Snapshot 始终只读，所有编辑都落在 working 深拷贝上，
/// 这样差异、复位和跨性别同步都不会污染 /api/data 的原始数据。
/// </summary>
public sealed partial class WorkspaceState : IDisposable
{
    private readonly AppHost _host;

    private readonly object _gate = new();

    private Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private Dictionary<string, StyleRow> _originals = new(StringComparer.Ordinal);
    private Dictionary<string, StyleRow> _working = new(StringComparer.Ordinal);
    private Dictionary<string, string> _twins = new(StringComparer.Ordinal);   // "s|F" → "s|M"

    private StyleRow? _selected;
    private string? _selectedKey;
    private string _part = "";
    private string _extraPart = "";
    private bool _crossGender = true;

    private bool _showSubMesh = true;
    private bool _showOriginal;
    private int? _editedCount;

    private bool _disposed;

    public static WorkspaceState? Active { get; private set; }

    public WorkspaceState(AppHost host, EditStore edits)
    {
        _host = host;
        _edits = edits;
        _crossGender = host.Settings.CrossGender;
        Active = this;
        _host.StylesChanged += OnStylesChanged;
        _host.LoadStarted += OnLoadStarted;
        Reload(notify: false);
    }

    public StyleRow? Selected
    {
        get
        {
            lock (_gate) return _selected;
        }
    }

    public string Part
    {
        get
        {
            lock (_gate) return _part;
        }
    }

    /// <summary>切到「其他」前最后选中的实际部位，用于 ExtraFields.For(part)。</summary>
    public string ExtraPart
    {
        get
        {
            lock (_gate) return _extraPart;
        }
    }

    public bool CrossGender
    {
        get => Volatile.Read(ref _crossGender);
        set => Volatile.Write(ref _crossGender, value);
    }

    public string MaskMode
    {
        get
        {
            lock (_gate) return _maskMode;
        }
    }

    public bool ShowSubMesh
    {
        get => Volatile.Read(ref _showSubMesh);
        set
        {
            if (Volatile.Read(ref _showSubMesh) == value) return;
            Volatile.Write(ref _showSubMesh, value);
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// 3D 里「当前装备」画原件还是工作副本：true = 原始外观（`OriginalOf` 那行的槽位），
    /// false = 现在正在改的这份。**只影响 3D 预览**——字段面板 / 列表 / 差异 / 导出照旧吃工作副本。
    /// 换选另一件装备、重载数据、清除这件之后自动收回 false（那时原件与改后已经一样，
    /// 留着只会让按钮卡在一个按不动也切不回来的选中态）。
    /// </summary>
    public bool ShowOriginal
    {
        get => Volatile.Read(ref _showOriginal);
        set
        {
            if (Volatile.Read(ref _showOriginal) == value) return;
            Volatile.Write(ref _showOriginal, value);
            Changed?.Invoke();
        }
    }

    /// <summary>切换「看原件 / 看改后」——按钮的唯一入口。</summary>
    public void ToggleOriginal() => ShowOriginal = !ShowOriginal;

    public event Action? Changed;

    /// <summary>落盘失败 / 恢复正常时触发（可能在后台线程）；订阅方自行 InvokeAsync。</summary>
    public event Action? SaveStateChanged;

    public void Select(StyleRow? row)
    {
        lock (_gate)
        {
            var previousKey = _selectedKey;
            if (row == null)
            {
                _selected = null;
                _selectedKey = null;
                _part = "";
                Volatile.Write(ref _showOriginal, false);
            }
            else
            {
                var key = KeyOf(row);
                _selectedKey = key;
                // 换了另一件装备 → 「看原件」必须收回去：上一件的原件不能拿来画这一件。
                // 同一次点击重选同一行不清，否则用户点一下列表就把刚切的外观打回去。
                if (!string.Equals(previousKey, key, StringComparison.Ordinal))
                    Volatile.Write(ref _showOriginal, false);
                _selected = _working.TryGetValue(key, out var working) ? working : CloneRow(row);
                if (!_selected.Parts.ContainsKey(_part))
                    _part = _selected.Parts.Keys.FirstOrDefault() ?? "";
                if (!string.Equals(_part, "other", StringComparison.Ordinal))
                    _extraPart = _part;
            }
        }

        Changed?.Invoke();
    }

    public void SelectPart(string part)
    {
        lock (_gate)
        {
            part ??= "";
            if (part.Length > 0 && !string.Equals(part, "other", StringComparison.Ordinal))
                _extraPart = part;
            _part = part;
        }
        Changed?.Invoke();
    }

    /// <summary>批量替换扫描用的工作区快照；返回数组后不再随编辑原地变化。</summary>
    public IReadOnlyList<StyleRow> WorkingRows
    {
        get
        {
            lock (_gate) return _working.Values.ToArray();
        }
    }

    /// <summary>把当前选中样式的改动同步到同名另一性别；开启跨性别修改时立即对齐（草稿层面，不落盘）。</summary>
    public void SyncCrossGender()
    {
        lock (_gate)
        {
            var before = CaptureDraftBeforeLocked();
            MirrorAllLocked();
            RecordDraftStepLocked(before);
            _editedCount = null;
        }

        Changed?.Invoke();
    }

    public Dictionary<string, object?>? CurrentDiff
    {
        get
        {
            lock (_gate)
            {
                return _selected == null
                    ? null
                    : StyleDiff.Diff(_selected, OriginalOfLocked(_selected), NameOf, IsLocked(_selected));
            }
        }
    }

    public void Dispose()
    {
        System.Threading.Timer? timer;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            timer = _saveTimer;
            _saveTimer = null;
        }

        if (timer != null)
        {
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            timer.Dispose();
        }

        _host.StylesChanged -= OnStylesChanged;
        _host.LoadStarted -= OnLoadStarted;
        if (!_discard) FlushEdits();
        AppPaths.Log("workspace disposed");
    }

    public void ResetAll()
    {
        string? selectedKey = null;
        lock (_gate)
        {
            if (_selected != null) selectedKey = KeyOf(_selected);

            var rebuilt = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
            var applied = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
            foreach (var (key, original) in _originals)
            {
                rebuilt[key] = CloneRow(original);
                applied[key] = CloneRow(original);
            }

            _working = rebuilt;
            _applied = applied;
            _twins = BuildTwins(_working.Values);
            ResetDraftStateLocked();
            _selected = selectedKey != null && rebuilt.TryGetValue(selectedKey, out var selected)
                ? selected
                : null;
            _editedCount = null;
            // 全部还原之后原件 == 改后：留着「看原件」只会让按钮卡在选中态。
            Volatile.Write(ref _showOriginal, false);
        }

        SaveEdits();
        FlushEdits();
        Changed?.Invoke();
    }

    private void OnStylesChanged() => Reload(notify: true);

    /// <summary>换数据前先把内存里的改动落盘（此时旧快照仍然有效，diff 是对的）。</summary>
    private void OnLoadStarted() => FlushIfDirty();

    /// <summary>有未落盘改动就先写一次（不排定时器、不发事件）。</summary>
    private void FlushIfDirty()
    {
        lock (_gate)
        {
            if (!_dirty || _disposed) return;
        }
        FlushEdits();
    }

    private void Reload(bool notify)
    {
        // 载入开始已经通过 LoadStarted 落过盘；这里再兜一次（错过事件的极端情况）。
        FlushIfDirty();

        var originals = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
        var working = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
        foreach (var row in _host.Snapshot.Rows)
        {
            var key = KeyOf(row);
            originals[key] = row;
            working[key] = CloneRow(row);
        }

        var names = BuildNames(_host.Styles);
        var ids = BuildIds(names);
        RefreshLocks();

        lock (_gate)
        {
            Volatile.Write(ref _names, names);
            Volatile.Write(ref _ids, ids);
            _originals = originals;
            _working = working;
            _twins = BuildTwins(_working.Values);

            var payload = _edits.Load();
            if (payload != null) _edits.Apply(payload, _working);
            else if (_edits.LoadWarning != null)
                AppPaths.Log($"edits not loaded ({_edits.LoadWarning}); backup={_edits.LastBackupPath}");

            // 已落盘那份 = 原件 + edits.json；草稿/步历史从零开始（没应用过的草稿不跨代）
            _applied = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
            foreach (var (key, row) in _working) _applied[key] = CloneRow(row);
            ResetDraftStateLocked();

            if (_host.Styles == null)
            {
                _selected = null;
            }
            else if (_selectedKey != null)
            {
                if (_working.TryGetValue(_selectedKey, out var selected))
                {
                    _selected = selected;
                }
                else
                {
                    _selected = null;
                    _selectedKey = null;
                }
            }
            else
            {
                _selected = null;
            }
            _editedCount = null;
            // 数据换了一代：原件表也换了，「看原件」不跟着跨代。
            Volatile.Write(ref _showOriginal, false);
        }

        if (notify) Changed?.Invoke();
    }

    private void WriteEdits()
    {
        EditsPayload payload;
        int version;
        lock (_gate)
        {
            payload = CollectEditsLocked();
            version = Interlocked.Increment(ref _writeVersion);
        }

        if (TryWriteEdits(payload, version) != WriteOutcome.Ok) return;

        lock (_gate)
        {
            if (version == Volatile.Read(ref _writeVersion)) _dirty = false;
        }
    }

    /// <summary>edits.json 只写「已应用」那份（草稿在 working 里，不落盘）。</summary>
    private EditsPayload CollectEditsLocked() =>
        EditStore.Collect(
            _applied.Values,
            OriginalOfLocked,
            IsLocked,
            DateTimeOffset.UtcNow);

    private enum WriteOutcome { Ok, Superseded, Failed }

    /// <summary>写一次快照。失败不抛：原因记到 SaveError 并触发 SaveStateChanged，dirty 保留等下次重试。</summary>
    private WriteOutcome TryWriteEdits(EditsPayload payload, int version)
    {
        try
        {
            bool saved;
            lock (_writeGate)
            {
                if (version != Volatile.Read(ref _writeVersion)) return WriteOutcome.Superseded;
                saved = _edits.Save(payload);
            }

            if (!saved)
            {
                SetSaveError(_edits.LastError ?? "save_failed");
                return WriteOutcome.Failed;
            }

            SetSaveError(null);
            return WriteOutcome.Ok;
        }
        catch (Exception e)
        {
            SetSaveError(e.Message);
            return WriteOutcome.Failed;
        }
    }

    private void SetSaveError(string? message)
    {
        if (string.Equals(_saveError, message, StringComparison.Ordinal)) return;
        _saveError = message;
        lock (_gate)
        {
            // 失败：留着 dirty，下一次定时/关窗还会再写；恢复：下面的成功路径会清 dirty。
            if (message != null) _dirty = true;
        }
        SaveStateChanged?.Invoke();
    }

    private StyleRow? OriginalOfLocked(StyleRow row) =>
        _originals.TryGetValue(KeyOf(row), out var original) ? original : null;

    /// <summary>
    /// 与旧 mirrorAllEdited 一致：只搬源样式相对原始值已经改变的槽/字段，
    /// 目标已有相同值就跳过，目标被 MOD 锁定则完全不动。
    /// </summary>
    private void MirrorAllLocked()
    {
        // 只把「当前选中的这条」的改动搬到另一性别。
        // 旧实现是遍历所有样式双向搬：把一条改回原值后，另一性别还留着的旧改动会立刻搬回来，
        // 表现成「改回原值/点默认没反应」。单向（选中行 → 同款另一性别）既保住同步语义，又不会互相打架。
        if (!CrossGender || _selected == null) return;

        var source = _selected;
        {
            if (IsLocked(source)) return;
            if (!_originals.TryGetValue(KeyOf(source), out var original)) return;

            // 另一性别按预建索引直接取，避免每条样式都全表扫一遍（1813² 会让一次按键拖到 20ms）
            if (!_twins.TryGetValue(KeyOf(source), out var twinKey)) return;
            if (!_working.TryGetValue(twinKey, out var target)) return;
            if (IsLocked(target)) return;

            _originals.TryGetValue(twinKey, out var targetOriginal);

            foreach (var (part, sourceSlots) in source.Parts)
            {
                if (!target.Parts.TryGetValue(part, out var targetSlots)) continue;
                original.Parts.TryGetValue(part, out var sourceOriginal);
                PartSlots? targetOriginalSlots = null;
                targetOriginal?.Parts.TryGetValue(part, out targetOriginalSlots);

                for (var i = 0; i < PartSlots.Count; i++)
                {
                    var value = sourceSlots[i] ?? "";
                    var targetValue = targetSlots[i] ?? "";
                    if (string.Equals(targetValue, value, StringComparison.Ordinal)) continue;

                    // 两边都还停在各自原值上时不要搬：男女款的网格/材质原值本来就不同。
                    // 只要有一侧动过（包括「改回原值」），就以选中行为准同步过去。
                    var sourceChanged = !string.Equals(value, sourceOriginal?[i] ?? "", StringComparison.Ordinal);
                    var targetChanged = !string.Equals(targetValue, targetOriginalSlots?[i] ?? "", StringComparison.Ordinal);
                    if (!sourceChanged && !targetChanged) continue;

                    targetSlots[i] = value;
                }
            }

            target.Extra ??= new Dictionary<string, string>();
            foreach (var (key, value) in source.Extra)
            {
                var current = value ?? "";
                var targetValue = target.Extra.TryGetValue(key, out var existing) ? existing ?? "" : "";
                if (string.Equals(targetValue, current, StringComparison.Ordinal)) continue;

                var sourceOriginalValue = original.Extra != null && original.Extra.TryGetValue(key, out var oldValue)
                    ? oldValue ?? ""
                    : "";
                var targetOriginalValue = targetOriginal?.Extra != null &&
                                          targetOriginal.Extra.TryGetValue(key, out var oldTargetValue)
                    ? oldTargetValue ?? ""
                    : "";
                var sourceChanged = !string.Equals(current, sourceOriginalValue, StringComparison.Ordinal);
                var targetChanged = !string.Equals(targetValue, targetOriginalValue, StringComparison.Ordinal);
                if (!sourceChanged && !targetChanged) continue;

                target.Extra[key] = current;
            }
        }
    }

    private static string KeyOf(StyleRow row) => row.Style + "|" + row.Gender;

    /// <summary>
    /// 按「样式名 + 性别」取工作区行（唯一入口）。换性别时找「同一个件的另一性别版本」就用它：
    /// 返回 null = 没有对应件（编辑页 `FindStyle` 据此清空槽位，批量据此不列出来）。
    /// </summary>
    public StyleRow? RowOf(string style, string gender)
    {
        lock (_gate)
        {
            return _working.TryGetValue(style + "|" + gender, out var row) ? row : null;
        }
    }

    /// <summary>同名男女两份样式的配对索引；只有恰好一男一女时才互相指向。</summary>
    private static Dictionary<string, string> BuildTwins(IEnumerable<StyleRow> rows)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!groups.TryGetValue(row.Style, out var keys))
                groups[row.Style] = keys = new List<string>(2);
            keys.Add(KeyOf(row));
        }

        var twins = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var keys in groups.Values)
        {
            if (keys.Count != 2) continue;
            if (keys[0].EndsWith("|F", StringComparison.Ordinal) == keys[1].EndsWith("|F", StringComparison.Ordinal)) continue;
            twins[keys[0]] = keys[1];
            twins[keys[1]] = keys[0];
        }
        return twins;
    }

    private static StyleRow CloneRow(StyleRow row) => new()
    {
        Style = row.Style,
        Category = row.Category,
        Gender = row.Gender,
        Number = row.Number,
        Item = row.Item,
        Parts = CloneParts(row.Parts),
        Extra = CloneExtra(row.Extra),
    };

    private static Dictionary<string, PartSlots> CloneParts(Dictionary<string, PartSlots>? source)
    {
        var result = new Dictionary<string, PartSlots>(source?.Comparer ?? StringComparer.Ordinal);
        if (source == null) return result;
        foreach (var (key, slots) in source)
        {
            if (slots != null) result[key] = PartSlots.FromArray(slots.ToArray());
        }
        return result;
    }

    private static Dictionary<string, string> CloneExtra(Dictionary<string, string>? source) =>
        source == null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(source, source.Comparer);

    private Dictionary<string, string> BuildNames(StylesBuilder.DataPayload? payload)
    {
        var names = NameTable.Build(payload);
        // 导入的新网格没有快照条目，但 id 仍是名字哈希；一起进表，重启后下拉与反查都能用
        foreach (var mesh in _host.ImportedMeshes)
            names[StylesBuilder.HashName(mesh).ToString(CultureInfo.InvariantCulture)] = mesh;
        return names;
    }

    private static Dictionary<string, string> BuildIds(Dictionary<string, string> names)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, name) in names) ids.TryAdd(name, id);
        return ids;
    }
}
