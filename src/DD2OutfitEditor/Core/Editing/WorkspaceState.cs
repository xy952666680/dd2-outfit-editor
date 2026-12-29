using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// Blazor 四栏共享的工作区状态。Snapshot 始终只读，所有编辑都落在 working 深拷贝上，
/// 这样差异、复位都不会污染 /api/data 的原始数据。
/// </summary>
public sealed partial class WorkspaceState : IDisposable
{
    private readonly AppHost _host;

    private readonly object _gate = new();

    private Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private Dictionary<string, StyleRow> _originals = new(StringComparer.Ordinal);
    private Dictionary<string, StyleRow> _working = new(StringComparer.Ordinal);

    private StyleRow? _selected;
    private string? _selectedKey;
    private string _part = "";
    private string _extraPart = "";

    private bool _showOriginal;
    private int? _editedCount;
    private long _dataVersion;

    /// <summary>数据代次：每次 <see cref="Reload"/>（`StylesChanged` 重载工作副本）自增；缓存 / 会话戳用它判断行集换没换（别再比行数+首末样式名）。</summary>
    public long DataVersion => Volatile.Read(ref _dataVersion);

    private bool _disposed;

    public static WorkspaceState? Active { get; private set; }

    public WorkspaceState(AppHost host, EditStore edits)
    {
        _host = host;
        _edits = edits;
        Active = this;
        _host.StylesChanged += OnStylesChanged;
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
            NotifyChanged();
        }
    }

    /// <summary>切换「看原件 / 看改后」——按钮的唯一入口。</summary>
    public void ToggleOriginal() => ShowOriginal = !ShowOriginal;

    /// <summary>
    /// 兼容/测试保留（第12批定案）：**UI 组件不要再订阅**（第5批起 UI 订阅方已清零，由
    /// <c>A18-no-ui-workspace-changed</c> 守住）；生产界面统一走 <c>AppState.Changed</c> → <c>EditorContext.Changed</c>
    /// 一次提交单广播。直接调 WorkspaceState 的旧路径仍会发这里，AppState 命令用 <see cref="Silence"/> 抑制它；
    /// 测试用本事件验证「静默 0 次 / 直调 1 次 / flush 合并」语义。
    /// </summary>
    public event Action? Changed;

    private int _notifyDepth;
    private bool _notifyPending;

    /// <summary>
    /// 静默通知作用域：作用域内 <see cref="NotifyChanged"/> 只记 pending、不立刻发事件。
    /// 释放时按 flushOnDispose 决定是否补发一次（AppState 命令用 false：改完由 AppState 一次提交统一广播）。
    /// UI 不订 <see cref="Changed"/>，所以生产里它主要起「把旧路径的隐式通知关掉」的作用；测试仍用它验证语义。
    /// </summary>
    public IDisposable Silence(bool flushOnDispose = false)
    {
        lock (_gate) _notifyDepth++;
        return new NotifyScope(this, flushOnDispose);
    }

    private sealed class NotifyScope : IDisposable
    {
        private WorkspaceState? _owner;
        private readonly bool _flush;

        public NotifyScope(WorkspaceState owner, bool flush)
        {
            _owner = owner;
            _flush = flush;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndSilence(_flush);
        }
    }

    private void EndSilence(bool flush)
    {
        var fire = false;
        lock (_gate)
        {
            if (_notifyDepth > 0) _notifyDepth--;
            if (_notifyDepth == 0)
            {
                fire = _notifyPending && flush;
                _notifyPending = false;
            }
        }
        if (fire) Changed?.Invoke();
    }

    private void NotifyChanged()
    {
        lock (_gate)
        {
            if (_notifyDepth > 0)
            {
                _notifyPending = true;
                return;
            }
        }
        Changed?.Invoke();
    }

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
                // 当前部位要么不存在、要么这个部位没有网格（如 Tops_2020 的 AM 槽是空的）→
                // 落到该行第一个有网格的部位，编辑页不会停在空的页签上。
                if (!_selected.Parts.TryGetValue(_part, out var curSlots) || !PartHasMesh(curSlots))
                {
                    var firstWithMesh = _selected.Parts.FirstOrDefault(kv => PartHasMesh(kv.Value));
                    if (!string.IsNullOrEmpty(firstWithMesh.Key)) _part = firstWithMesh.Key;
                    else if (!_selected.Parts.ContainsKey(_part))
                        _part = _selected.Parts.Keys.FirstOrDefault() ?? "";
                }
                if (!string.Equals(_part, "other", StringComparison.Ordinal))
                    _extraPart = _part;
            }
        }

        NotifyChanged();
    }

    private static bool PartHasMesh(PartSlots? slots) =>
        slots != null && (!IsZeroMesh(slots[0]) || !IsZeroMesh(slots[2]));

    private static bool IsZeroMesh(string? value) =>
        string.IsNullOrWhiteSpace(value) || value == "0";

    public void SelectPart(string part)
    {
        lock (_gate)
        {
            part ??= "";
            if (part.Length > 0 && !string.Equals(part, "other", StringComparison.Ordinal))
                _extraPart = part;
            _part = part;
        }
        NotifyChanged();
    }

    /// <summary>批量替换扫描用的工作区快照；返回数组后不再随编辑原地变化。</summary>
    public IReadOnlyList<StyleRow> WorkingRows
    {
        get
        {
            lock (_gate) return _working.Values.ToArray();
        }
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
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            // 静态引用不能在 Dispose 后还指着已销毁的工作区（下一个实例/测试会拿到旧对象）
            if (ReferenceEquals(Active, this)) Active = null;
        }

        _host.StylesChanged -= OnStylesChanged;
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
            ResetDraftStateLocked();
            BumpDraftLocked();
            _selected = selectedKey != null && rebuilt.TryGetValue(selectedKey, out var selected)
                ? selected
                : null;
            _editedCount = null;
            // 全部还原之后原件 == 改后：留着「看原件」只会让按钮卡在选中态。
            Volatile.Write(ref _showOriginal, false);
        }

        SaveNow();
        NotifyChanged();
    }

    private void OnStylesChanged() => Reload(notify: true);

    private void Reload(bool notify)
    {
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

            var payload = _edits.Load();
            if (payload != null) _edits.Apply(payload, _working);
            else if (_edits.LoadWarning != null)
                AppPaths.Log($"edits not loaded ({_edits.LoadWarning}); backup={_edits.LastBackupPath}");

            // 已落盘那份 = 原件 + edits.json；草稿/步历史从零开始（没应用过的草稿不跨代）
            _applied = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
            foreach (var (key, row) in _working) _applied[key] = CloneRow(row);
            ResetDraftStateLocked();
            BumpDraftLocked();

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
            _dataVersion++;
        }

        if (notify) NotifyChanged();
    }

    /// <summary>edits.json 只写「已应用」那份（草稿在 working 里，不落盘）。</summary>
    private EditsPayload CollectEditsLocked() =>
        EditStore.Collect(
            _applied.Values,
            OriginalOfLocked,
            IsLocked,
            DateTimeOffset.UtcNow);

    private StyleRow? OriginalOfLocked(StyleRow row) =>
        _originals.TryGetValue(KeyOf(row), out var original) ? original : null;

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