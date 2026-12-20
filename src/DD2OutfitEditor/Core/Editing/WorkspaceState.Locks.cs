namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    private HashSet<string> _locks = new(StringComparer.Ordinal);
    private int _locksVersion;

    /// <summary>锁定集合的版本号；列表用它判断 MOD 开关切换后是否需要重绘。</summary>
    public int LocksVersion => Volatile.Read(ref _locksVersion);

    public bool IsLocked(StyleRow row)
    {
        if (row is null || !_host.Settings.LoadMods) return false;
        return Volatile.Read(ref _locks).Contains(KeyOf(row));
    }

    /// <summary>重新扫描游戏里的 MME database；只有“加载 MOD”开启时才把条目视为锁定。</summary>
    public void RefreshLocks()
    {
        // 锁定只看「会被我们导出的 JSON 抢资源」的：MME JSON + .mesh/.mdf2 替换。
        // 纯贴图（.tex）不锁——换了贴图不影响改掩码/换网格。
        var locks = _host.Settings.LoadMods
            ? ModIndex.LockKeys(_host.Settings.GameDir)
            : new HashSet<string>(StringComparer.Ordinal);

        Volatile.Write(ref _locks, locks);
        Interlocked.Increment(ref _locksVersion);
    }

    /// <summary>顶栏切换「加载MOD」后立刻刷新锁定态；完整样式重载由 AppHost 的后台流程负责。</summary>
    public void ReloadLocks()
    {
        lock (_gate)
        {
            RefreshLocks();
            _editedCount = null;
        }
        Changed?.Invoke();
    }

    /// <summary>按「样式名|性别」判锁定，供批量替换等不持有 StyleRow 的调用方使用。</summary>
    public bool IsLocked(string style, string gender) =>
        Volatile.Read(ref _locks).Contains(style + "|" + gender);
}
