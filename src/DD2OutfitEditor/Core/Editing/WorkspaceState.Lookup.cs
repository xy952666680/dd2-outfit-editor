using System.Globalization;

namespace DD2OutfitEditor.Core;

public sealed partial class WorkspaceState
{
    public string? NameOf(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        if (key is "U" or "0") return null;
        return Volatile.Read(ref _names).TryGetValue(key, out var name) ? name : null;
    }

    public string? IdOf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = name.Trim();
        if (Volatile.Read(ref _ids).TryGetValue(key, out var id)) return id;
        // 新导入的网格/材质不在快照里：id 就是名字的哈希（与游戏一致）。
        // 不兜这一层，用户在下拉里选中新网格会被写回 "0"（= 不穿），看起来就是「选不了」。
        return StylesBuilder.HashName(key).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 登记一个不在快照里的名字（新导入的网格/材质）：正反两向都进表，
    /// 否则 <see cref="IdOf"/> 能算哈希但 <see cref="NameOf"/> 反查不到名字，槽位存了值却显示成空。
    /// </summary>
    public void RegisterExtraName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var key = name.Trim();
        var hash = StylesBuilder.HashName(key).ToString(CultureInfo.InvariantCulture);
        lock (_gate)
        {
            var names = new Dictionary<string, string>(_names, StringComparer.Ordinal) { [hash] = key };
            var ids = new Dictionary<string, string>(_ids, StringComparer.Ordinal) { [key] = hash };
            Volatile.Write(ref _names, names);
            Volatile.Write(ref _ids, ids);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// 摘掉一个「导入独有的」名字（资产被删除后）：正反两张表一起撤，否则 <see cref="NameOf"/> 还能把它解析出来，
    /// <see cref="IsKnownAssetValue"/> 因此以为资产还在 —— 出包的悬空引用检查会漏掉它。
    /// 原版资源表本来就有的名字不撤：pak（或散文件）里还能读到同名网格，就说明这个名字不是导入给的。
    /// </summary>
    public void UnregisterExtraName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var key = name.Trim();
        if (_host.Files.Read(key, "mesh") != null) return;
        var hash = StylesBuilder.HashName(key).ToString(CultureInfo.InvariantCulture);
        lock (_gate)
        {
            var cur = Volatile.Read(ref _names);
            if (!cur.TryGetValue(hash, out var mapped) || !string.Equals(mapped, key, StringComparison.Ordinal)) return;
            var names = new Dictionary<string, string>(cur, StringComparer.Ordinal);
            names.Remove(hash);
            var ids = new Dictionary<string, string>(Volatile.Read(ref _ids), StringComparer.Ordinal);
            ids.Remove(key);
            Volatile.Write(ref _names, names);
            Volatile.Write(ref _ids, ids);
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<string> MeshCandidates(string part, string? category = null)
    {
        StyleRow? row;
        lock (_gate) row = _selected;
        return row == null
            ? Array.Empty<string>()
            : _host.Meshes.Candidates(part, row.Gender, category ?? row.Category);
    }

    /// <summary>全部装备分类（筛选用）：按固定顺序排（<see cref="StyleTerms.CategoryOrder"/>），其余补后。</summary>
    public IReadOnlyList<string> Categories()
    {
        var rows = _host.Styles?.styles;
        if (rows == null) return Array.Empty<string>();
        var seen = new List<string>();
        foreach (var row in rows)
        {
            if (!string.IsNullOrEmpty(row.Category) && !seen.Contains(row.Category)) seen.Add(row.Category);
        }
        return StyleTerms.SortCategories(seen);
    }

    /// <summary>某个装备下出现过的部位键（am/bd/bt/wb…），跟着装备走。</summary>
    public IReadOnlyList<string> PartsOf(string category, string gender)
    {
        var rows = _host.Styles?.styles;
        if (rows == null) return Array.Empty<string>();
        var seen = new List<string>();
        foreach (var row in rows)
        {
            if (!string.Equals(row.Category, category, StringComparison.Ordinal)) continue;
            if (!string.Equals(row.Gender, gender, StringComparison.Ordinal)) continue;
            foreach (var key in row.Parts.Keys)
                if (!seen.Contains(key)) seen.Add(key);
        }
        return seen;
    }

    /// <summary>部位键 → 部位表名（组名 / 固定组表都查它）。</summary>
    private static string? PartFlagsTable(string part) => part switch
    {
        "am" => "TopsAmPartFlags",
        "bd" => "TopsBdPartFlags",
        "bt" => "TopsBtPartFlags",
        "wb" => "TopsWbPartFlags",
        "lg" => "PantsLgPartFlags",
        "wl" => "PantsWlPartFlags",
        _ => null,
    };

    /// <summary>这个部位的固定组表（按位号升序，组名来自部位表；表缺失时退化为 0..31 空名）。</summary>
    public IReadOnlyList<ExtraMaskGroup> GroupTable(string part)
    {
        var table = PartFlagsTable(part);
        return table == null ? [] : MaskView.Groups(table, _host.Styles?.flags);
    }

    public string GroupName(string part, int gid)
    {
        if (gid is < 0 or > 63) return "";
        var table = PartFlagsTable(part);
        if (table == null || _host.Styles?.flags == null ||
            !_host.Styles.flags.TryGetValue(table, out var entries))
        {
            return "";
        }

        var bit = 1UL << gid;
        foreach (var entry in entries)
        {
            if (entry is not { Length: >= 2 } || entry[0] is not string name || name == "ALL") continue;
            var raw = entry[1]?.ToString();
            if (TryParseMask(raw, out var value) && value == bit) return name;
        }
        return "";
    }

    /// <summary>一处引用：哪个样式（性别）的哪个部位的第几格。</summary>
    public sealed record AssetRef(string Style, string Gender, string Part, int Slot)
    {
        /// <summary>槽位名（0 网格 / 1 皮肤 / 2 子网格 / 3 子皮肤），给界面显示用。</summary>
        public string SlotName => Slot switch
        {
            0 => "mesh",
            1 => "skin",
            2 => "subMesh",
            3 => "subSkin",
            _ => "?",
        };
    }

    /// <summary>
    /// 谁引用了这个 id —— 只算<b>会进包</b>的引用（槽位值变了、且指向它）。
    /// 判据与导出一致：原值本来就是它的不算（用户改回去了，删掉这件资产也不会影响这一格）。
    /// 只扫工作副本，不另存引用表：工作副本是唯一真相，另存一份就是第二份会漂的数据。
    /// </summary>
    public IReadOnlyList<AssetRef> Referrers(uint id)
    {
        var list = new List<AssetRef>();
        if (id == 0) return list;
        lock (_gate)
        {
            foreach (var working in _working.Values)
            {
                if (working?.Parts == null) continue;
                var original = OriginalOfLocked(working);
                foreach (var (part, slots) in working.Parts)
                {
                    PartSlots? was = null;
                    if (original != null && original.Parts.TryGetValue(part, out var w)) was = w;
                    for (var i = 0; i < 4; i++)
                    {
                        if (SlotId(slots[i]) != id) continue;
                        if (was != null && SlotId(was[i]) == id) continue;
                        list.Add(new AssetRef(working.Style, working.Gender, part, i));
                    }
                }
            }
        }
        return list;
    }

    /// <summary>
    /// 这个槽位值指的是不是一个「有名字的」资产（原版 / 正常导入）。
    /// 空、<c>0</c>、<c>U</c> 视为「不带引用」，算已知。
    /// 悬空判定就靠它：名字和哈希都查不到 → 这件资产已经不在了（被删 / 注销 / 目录缺失）。
    /// </summary>
    public bool IsKnownAssetValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var key = value.Trim();
        if (key is "U" or "0") return true;
        if (NameOf(key) != null) return true;      // 数字 id → 有名字
        var id = IdOf(key);                         // 名字 → 哈希（未知名字本来也这么算，与游戏同规则）
        return id != null && NameOf(id) != null;    // 哈希反查得到名字 → 真的存在
    }

    private uint SlotId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var key = value.Trim();
        if (key is "U" or "0") return 0;
        if (uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var direct)) return direct;
        var mapped = IdOf(key);
        return mapped != null && uint.TryParse(mapped, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
    }

    public bool IsEdited(StyleRow row)
    {
        if (row == null) return false;
        lock (_gate)
        {
            if (!_working.TryGetValue(KeyOf(row), out var working)) return false;
            return StyleDiff.Diff(working, OriginalOfLocked(working), NameOf, IsLocked(working)) != null;
        }
    }
}
