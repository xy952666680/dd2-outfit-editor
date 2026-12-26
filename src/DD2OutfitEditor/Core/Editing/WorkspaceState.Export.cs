namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    public StyleRow? OriginalOf(StyleRow row)
    {
        if (row is null) return null;
        lock (_gate) return OriginalOfLocked(row);
    }

    public Dictionary<string, object?>? DiffOf(StyleRow row)
    {
        if (row is null) return null;
        lock (_gate)
        {
            var original = OriginalOfLocked(row);
            return StyleDiff.Diff(row, original, NameOf, IsLocked(row));
        }
    }

    /// <summary>当前选中样式的可导出差异；锁定或没有改动时为 null。</summary>
    public ExportEntry? CurrentExport()
    {
        lock (_gate)
        {
            if (_selected == null) return null;
            var diff = StyleDiff.Diff(_selected, OriginalOfLocked(_selected), NameOf, IsLocked(_selected));
            return diff == null ? null : new ExportEntry(_selected, diff);
        }
    }

    /// <summary>全部未锁定且已落盘有改动的样式（草稿不算），按样式表原顺序返回；打包时逐条算差异。</summary>
    public IReadOnlyList<ExportEntry> ExportEntries()
    {
        lock (_gate)
        {
            var entries = new List<ExportEntry>();
            foreach (var row in _applied.Values)
            {
                var diff = StyleDiff.Diff(row, OriginalOfLocked(row), NameOf, IsLocked(row));
                if (diff != null) entries.Add(new ExportEntry(row, diff));
            }
            return entries;
        }
    }

    public int EditedCount
    {
        get
        {
            lock (_gate)
            {
                if (_editedCount is { } cached) return cached;
                _editedCount = StyleDiff.EditedCount(
                    _applied.Values,
                    OriginalOfLocked,
                    NameOf,
                    IsLocked);
                return _editedCount.Value;
            }
        }
    }
}
