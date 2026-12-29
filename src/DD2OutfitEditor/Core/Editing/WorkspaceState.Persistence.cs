namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    private readonly EditStore _edits;

    private readonly object _writeGate = new();

    private volatile string? _saveError;
    private string? _notifiedSaveError;

    /// <summary>最近一次落盘失败的原因；null = 最新改动已在磁盘上。</summary>
    public string? SaveError => _saveError;

    /// <summary>启动读盘告警：`newer_version`（未载入，已备份）/ `migrated`（已升级）/ null。</summary>
    public string? EditsWarning => _edits.LoadWarning;

    /// <summary>读盘时留下的备份路径（有告警时才有）。</summary>
    public string? EditsBackupPath => _edits.LastBackupPath;

    /// <summary>
    /// 立即把整份已应用改动同步写进 <c>edits.json</c>（全量落盘）。
    /// 所有「保存 / 复原 / 批量执行 / 网格手术补掩码 / 修改管理」路径都只走这一个入口 ——
    /// 不再有定时保存、脏标记、关窗兜底写（用户口径：一切应用类操作立即整份落盘）。
    /// 返回 true = 已落盘；false = 写失败（原因见 <see cref="SaveError"/>）。
    /// </summary>
    public bool SaveNow()
    {
        EditsPayload payload;
        lock (_gate) payload = CollectEditsLocked();

        bool ok;
        try
        {
            lock (_writeGate) ok = _edits.Save(payload);
        }
        catch (Exception e)
        {
            AppPaths.Log("Saving edits failed: " + e.Message);
            _saveError = e.Message;
            NotifySaveErrorIfChanged();
            return false;
        }

        _saveError = ok ? null : (_edits.LastError ?? "save_failed");
        if (!ok) AppPaths.Log("Saving edits failed: " + _saveError);
        NotifySaveErrorIfChanged();
        return ok;
    }

    /// <summary>落盘错误状态变了才发 `SaveStateChanged`（成功且没报错的重复保存不刷顶栏）。</summary>
    private void NotifySaveErrorIfChanged()
    {
        var next = _saveError;
        if (string.Equals(_notifiedSaveError, next, StringComparison.Ordinal)) return;
        _notifiedSaveError = next;
        SaveStateChanged?.Invoke();
    }
}
