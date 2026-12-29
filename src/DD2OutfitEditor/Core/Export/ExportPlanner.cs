namespace DD2OutfitEditor.Core;

/// <summary>导出计划用到的资产视图（Core 不引用 Web 的 NewAssetManifest）。</summary>
public sealed record ExportAssetRef(
    string Name,
    uint Id,
    string Category,
    string? Part,
    bool Auto,
    string? From);

/// <summary>一条「跨槽转资产」计划：源资产 → 目标槽位的新名字 / 新 id（计划阶段不写盘）。</summary>
public sealed record ExportRetargetPlan(string SourceName, string Category, string? Part, string NewName, uint NewId);

/// <summary>纯计划结果：改写后的条目 + 待生成的转槽资产 + 错误码（失败时零写盘）。</summary>
public sealed record ExportPlan(
    IReadOnlyList<ExportEntry> Entries,
    IReadOnlyList<ExportRetargetPlan> Retargets,
    string? Error);

/// <summary>
/// 导出的纯计划器（不碰磁盘 / 不改状态）：跨槽引用改写 + 悬空引用检查。
/// 消费方（NewAssetState.PlanExport）再补选资产、替换件、指纹过期校验；
/// 真正的转槽落盘放到 ExecuteExport，失败可回滚本次新建的自动资产。
/// </summary>
public static class ExportPlanner
{
    public static ExportPlan Build(
        IReadOnlyList<ExportEntry> entries,
        IReadOnlyList<ExportAssetRef> assets,
        IEnumerable<string> takenNames,
        Func<string, bool> isKnownAssetValue,
        Func<ExportAssetRef, bool> canRetarget,
        Action<string>? log = null)
    {
        var byName = new Dictionary<string, ExportAssetRef>(StringComparer.Ordinal);
        var byId = new Dictionary<string, ExportAssetRef>(StringComparer.Ordinal);
        var auto = new Dictionary<string, ExportAssetRef>(StringComparer.Ordinal);
        foreach (var m in assets)
        {
            byName[m.Name] = m;
            byId[m.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = m;
            if (m.Auto && !string.IsNullOrEmpty(m.From)) auto[RetargetKey(m.From, m.Category, m.Part)] = m;
        }

        var taken = new HashSet<string>(takenNames, StringComparer.OrdinalIgnoreCase);
        foreach (var m in assets) taken.Add(m.Name);

        var result = new List<ExportEntry>(entries.Count);
        var retargets = new List<ExportRetargetPlan>();
        foreach (var entry in entries)
        {
            var category = NewAssetService.AssetCategoryOf(entry.Row?.Category);
            if (entry.Row == null || category == null || entry.Diff.Count == 0)
            {
                result.Add(entry);
                continue;
            }

            Dictionary<string, object?>? copy = null;
            foreach (var key in entry.Diff.Keys.ToList())
            {
                if (!NewAssetService.TrySlotPart(key, out var slotPart)) continue;
                var text = Convert.ToString(entry.Diff[key], System.Globalization.CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(text)) continue;
                var asset = byName.TryGetValue(text, out var byNameHit) ? byNameHit
                    : byId.TryGetValue(text, out var byIdHit) ? byIdHit : null;
                if (asset == null) continue;   // 原版 / 不认识的：交给后面的悬空检查
                if (NewAssetService.SameSlot(asset.Category, asset.Part, category, slotPart)) continue;

                var cacheKey = RetargetKey(asset.Name, category, slotPart);
                if (!auto.TryGetValue(cacheKey, out var target))
                {
                    if (!canRetarget(asset))
                    {
                        log?.Invoke($"export retarget failed: {entry.Row.Style}|{entry.Row.Gender} {key} " +
                                    $"{asset.Name} -> {category}|{slotPart ?? "-"}");
                        return new ExportPlan(result, retargets, "asset_retarget_failed");
                    }
                    var name = NewAssetService.RetargetName(asset.Name, category, slotPart, taken);
                    if (name == null)
                    {
                        log?.Invoke($"export retarget failed: {entry.Row.Style}|{entry.Row.Gender} {key} " +
                                    $"{asset.Name} -> {category}|{slotPart ?? "-"}");
                        return new ExportPlan(result, retargets, "asset_retarget_failed");
                    }
                    var id = NewAssetService.IdOf(name);
                    target = new ExportAssetRef(name, id, category, slotPart, true, asset.Name);
                    auto[cacheKey] = target;
                    taken.Add(name);
                    retargets.Add(new ExportRetargetPlan(asset.Name, category, slotPart, name, id));
                }

                copy ??= new Dictionary<string, object?>(entry.Diff, StringComparer.Ordinal);
                copy[key] = target.Name;
                var skinKey = key[..^"MeshID".Length] + "SkinID";
                if (copy.TryGetValue(skinKey, out var skinValue) && IsAssetValue(skinValue, asset))
                    copy[skinKey] = target.Name;
                log?.Invoke($"export retarget: {entry.Row.Style}|{entry.Row.Gender} {key} {asset.Name} -> {target.Name} " +
                            $"({target.Category}|{target.Part ?? "-"})");
            }
            result.Add(copy == null ? entry : new ExportEntry(entry.Row, copy));
        }

        var plannedNames = new HashSet<string>(retargets.Select(r => r.NewName), StringComparer.Ordinal);
        var plannedIds = new HashSet<string>(
            retargets.Select(r => r.NewId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            StringComparer.Ordinal);
        var dangling = new List<string>();
        foreach (var entry in result)
        {
            foreach (var (key, value) in entry.Diff)
            {
                if (!key.EndsWith("MeshID", StringComparison.Ordinal)) continue;
                var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrEmpty(text) || text is "0" or "U") continue;
                if (isKnownAssetValue(text) || plannedNames.Contains(text) || plannedIds.Contains(text)) continue;
                dangling.Add($"{entry.Row.Style}|{entry.Row.Gender}:{text}");
            }
        }
        if (dangling.Count > 0)
        {
            log?.Invoke($"pack blocked: {dangling.Count} dangling ref(s) [{string.Join(", ", dangling.Take(8))}]");
            return new ExportPlan(result, retargets, "asset_missing");
        }

        return new ExportPlan(result, retargets, null);
    }

    private static string RetargetKey(string from, string category, string? part) =>
        $"{from}|{category}|{part ?? ""}";

    private static bool IsAssetValue(object? value, ExportAssetRef asset)
    {
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        return text == asset.Name ||
               text == asset.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
