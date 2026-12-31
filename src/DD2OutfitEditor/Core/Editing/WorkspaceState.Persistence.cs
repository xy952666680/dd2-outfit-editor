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
        // 先做跨槽网格引用转资产（Web 注入的 CrossSlotResolver；原版网格 / 导入库资产同一入口）：
        // 保存即生成目标槽资产并改写槽位值；失败则本次新建的回滚、edits.json 不动。
        string? crossSlotError;
        List<string> created = [];
        try { crossSlotError = RewriteCrossSlotRefs(out created); }
        catch (Exception e)
        {
            AppPaths.Log("cross-slot rewrite failed: " + e.Message);
            crossSlotError = "asset_retarget_failed";
        }
        if (crossSlotError != null)
        {
            _saveError = crossSlotError;
            NotifySaveErrorIfChanged();
            return false;
        }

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
            RollbackCreated(created);
            NotifySaveErrorIfChanged();
            return false;
        }
        if (!ok) RollbackCreated(created);

        _saveError = ok ? null : (_edits.LastError ?? "save_failed");
        if (!ok) AppPaths.Log("Saving edits failed: " + _saveError);
        NotifySaveErrorIfChanged();
        return ok;
    }

    /// <summary>edits.json 没写成：本次保存新建的跨槽资产要撤掉（不留孤儿资产）。</summary>
    private void RollbackCreated(List<string> created)
    {
        if (created.Count == 0) return;
        try { CrossSlotRollback?.Invoke(created); }
        catch (Exception e) { AppPaths.Log("cross-slot rollback failed: " + e.Message); }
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
