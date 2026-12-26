using System.Buffers.Binary;
using System.Text.Json;
using ReeLib.Common;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 把游戏里的样式数据（REFramework 的 probe dump）整理成前端要的样式表。
/// 数据来源：reframework/data/dd2_outfit_probe.json（探针一次导出全部分类）。
/// </summary>
public sealed class StylesBuilder
{
    private static readonly string[] Slots = StyleSlotNames.All;

    private static readonly Dictionary<string, string[]> Parts = new()
    {
        ["Tops"] = ["_Am", "_Bd", "_Bt", "_Wb"],
        ["Pants"] = ["_Lg", "_Wl"],
    };

    private static readonly Dictionary<string, string[]> Extra = new()
    {
        ["Tops"] = ["_PantsLgHideParts", "_PantsWlHideParts", "_HelmHideParts", "_BtPartsKeep"],
        ["Pants"] = ["_FootPartsEnable"],
    };

    private static readonly string[] ExtraCats = ["Helm", "Mantle", "Facewear", "Underwear", "Backpack"];
    private static readonly Dictionary<string, string> CatDir = new()
    {
        ["Helm"] = "helms", ["Mantle"] = "mantles", ["Backpack"] = "backpacks",
        ["Facewear"] = "facewear", ["Underwear"] = "underwear",
    };

    public sealed record DataPayload(
        object[][] res,
        Dictionary<string, object[][]> flags,
        List<StyleRow> styles,
        Dictionary<string, int[]> present,
        string? error);

    /// <summary>名字 -> 游戏里的 32 位哈希（murmur3 / UTF-16LE）。</summary>
    public static uint HashName(string name)
    {
        var bytes = new byte[name.Length * 2];
        for (int i = 0; i < name.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), name[i]);
        return MurMur3HashUtils.MurMur3Hash(bytes);
    }

    public static DataPayload Build(GameFiles files, string gameDir, Action<string>? log = null)
    {
        var dbDir = Path.Combine(gameDir ?? "", "reframework", "data");
        // 只认探针的唯一输出；两个分支（上装/下装、其他分类）都读同一份，按 key 前缀各自过滤
        var probeJson = Path.Combine(dbDir, "dd2_outfit_probe.json");
        if (!File.Exists(probeJson))
            return new DataPayload([], new(), [], new(), "probe_files_missing");
        var p12 = probeJson;
        var p13 = probeJson;

        // ---- 资源表：pak 索引里的 mesh / mdf2 ----
        var res = new List<object[]>();
        foreach (var name in files.MeshNames.Concat(files.MdfNames).Distinct().Order())
        {
            var isMesh = files.Has(name, "mesh") ? 1 : 0;
            var isMdf = files.Has(name, "mdf2") ? 1 : 0;
            res.Add([name, HashName(name), isMesh, isMdf]);
        }

        // ---- 位表 ----
        // 优先用探针导出的 part_flags（仓库里就一份文件都不用留）；
        // 探针没带（旧版探针 / 还没在游戏里跑过）才退回 res/partflags.json。
        var flags = ReadProbePartFlags(p12, p13) ?? new Dictionary<string, object[][]>();
        foreach (var f in flags.Count > 0 ? [] : PartFlagFiles())
        {
            if (!File.Exists(f)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.EndsWith("PartFlags") || prop.Value.ValueKind != JsonValueKind.Object) continue;
                var arr = new List<object[]>();
                foreach (var e in prop.Value.EnumerateObject())
                    if (e.Value.ValueKind == JsonValueKind.Number)
                        arr.Add([e.Name, NumStr(e.Value)]);
                flags[prop.Name] = arr.ToArray();
            }
        }

        var styles = new List<StyleRow>();
        var present = new Dictionary<string, int[]>();

        // ---- 上装 / 下装（probe12）----
        if (File.Exists(p12))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(p12));
            if (doc.RootElement.TryGetProperty("styles", out var st) && st.ValueKind == JsonValueKind.Object)
            {
                foreach (var kv in st.EnumerateObject())
                {
                    var parts = kv.Name.Split('|');
                    if (parts.Length != 3) continue;
                    var (cat, sname, gender) = (parts[0], parts[1], parts[2]);
                    if (!Parts.ContainsKey(cat)) continue;
                    var row = kv.Value;
                    var no = GetInt(row, "style_no");
                    if (no == 0) continue;

                    var rowParts = new Dictionary<string, PartSlots>();
                    foreach (var pre in Parts[cat])
                    {
                        // ID 是 32 位哈希，游戏里以有符号 int 返回（-1175693507 == 3119273789），统一转无符号
                        var v = new PartSlots
                        {
                            MeshId = (GetLong(row, pre + "MeshID") & 0xFFFFFFFF).ToString(),
                            SkinId = (GetLong(row, pre + "SkinID") & 0xFFFFFFFF).ToString(),
                            SubMeshId = (GetLong(row, pre + "SubMeshID") & 0xFFFFFFFF).ToString(),
                            SubSkinId = (GetLong(row, pre + "SubSkinID") & 0xFFFFFFFF).ToString(),
                            PartsEnable = GetLong(row, pre + "PartsEnable").ToString(),
                            SubPartsEnable = GetLong(row, pre + "SubPartsEnable").ToString(),
                            UseChain = GetBool(row, pre + "UseChain") ? "1" : "0",
                            UseGpuCloth = GetBool(row, pre + "UseGpuCloth") ? "1" : "0",
                            UseShellFur = GetBool(row, pre + "UseShellFur") ? "1" : "0",
                            SubUseChain = GetBool(row, pre + "SubUseChain") ? "1" : "0",
                            SubUseGpuCloth = GetBool(row, pre + "SubUseGpuCloth") ? "1" : "0",
                            SubUseShellFur = GetBool(row, pre + "SubUseShellFur") ? "1" : "0",
                        };

                        // 全 0 的部件等于“这件装备不用这个部件”
                        if (v.ToArray().Take(6).All(x => x == "0" || x == "U")) continue;
                        rowParts[pre[1..].ToLowerInvariant()] = v;
                    }
                    if (rowParts.Count == 0) continue;

                    var xs = new Dictionary<string, string>();
                    if (Extra.TryGetValue(cat, out var extraKeys))
                        foreach (var k in extraKeys)
                            if (row.TryGetProperty(k, out var ev))
                                xs[k] = GetLong(row, k).ToString();

                    styles.Add(new StyleRow
                    {
                        Style = sname,
                        Category = cat,
                        Gender = gender == "Female" ? "F" : "M",
                        Number = no,
                        Item = CleanItem(row),
                        Parts = rowParts,
                        Extra = xs,
                    });
                }
            }
        }

        // ---- 头盔 / 披风 / 面饰 / 内衣 / 背包（probe13）----
        if (File.Exists(p13))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(p13));
            if (doc.RootElement.TryGetProperty("styles", out var st) && st.ValueKind == JsonValueKind.Object)
            {
                foreach (var kv in st.EnumerateObject())
                {
                    var parts = kv.Name.Split('|');
                    if (parts.Length != 3) continue;
                    var (cat, sname, gender) = (parts[0], parts[1], parts[2]);
                    if (!ExtraCats.Contains(cat)) continue;

                    var row = kv.Value;
                    var v = new PartSlots();
                    var pres = new SortedSet<int>();
                    for (int i = 0; i < Slots.Length; i++)
                    {
                        if (!row.TryGetProperty("_" + Slots[i], out var e) || e.ValueKind == JsonValueKind.Null)
                        {
                            v[i] = i >= 6 ? "0" : "U";
                            continue;
                        }
                        pres.Add(i);
                        // 槽 6~11 是开关（UseChain / UseGpuCloth / UseShellFur / Sub*）：探针在这四类里把布尔写成
                        // **字符串** `"true"` / `"false"`，跟 Tops/Pants 一样走 GetBool。落到 "U" 会出两个毛病：
                        // 按钮显示关（实际数据是 true）、点回去写 "0" 跟原件 "U" 不等 → 差异一直留着 `_UseChain: false`。
                        if (i >= 6)
                        {
                            v[i] = GetBool(row, "_" + Slots[i]) ? "1" : "0";
                            continue;
                        }
                        v[i] = e.ValueKind switch
                        {
                            JsonValueKind.True => "1",
                            JsonValueKind.False => "0",
                            // 数字可能是 double（如 1.0）或超 int 范围，一律当 long 处理
                            // 前 4 位是 32 位 ID，取无符号
                            JsonValueKind.Number => i < 4
                                ? (GetLong(row, "_" + Slots[i]) & 0xFFFFFFFF).ToString()
                                : NumStr(e),
                            _ => "U",
                        };
                    }

                    var xs = new Dictionary<string, string>();
                    foreach (var f in row.EnumerateObject())
                    {
                        if (!f.Name.StartsWith('_') || f.Name.EndsWith('@')) continue;
                        if (Slots.Contains(f.Name[1..])) continue;
                        if (f.Name.EndsWith("Style") || f.Name is "_Gender" or "_HairStyleForcedDisplay") continue;
                        if (f.Value.ValueKind == JsonValueKind.Number)
                            xs[f.Name] = NumStr(f.Value);
                    }

                    styles.Add(new StyleRow
                    {
                        Style = sname, Category = cat, Gender = gender == "Female" ? "F" : "M",
                        Number = GetInt(row, "style_no"), Item = CleanItem(row),
                        Parts = new Dictionary<string, PartSlots> { ["one"] = v },
                        Extra = xs,
                    });
                    present[cat] = pres.ToArray();
                }
            }
        }

        present["Tops"] = Enumerable.Range(0, 12).ToArray();
        present["Pants"] = Enumerable.Range(0, 12).ToArray();

        styles = styles.OrderBy(r => r.Category).ThenBy(r => r.Number).ThenBy(r => r.Gender).ToList();
        log?.Invoke($"Styles {styles.Count} / resources {res.Count}");
        return new DataPayload(res.ToArray(), flags, styles, present, null);
    }

    private static string CleanItem(JsonElement row)
    {
        var item = row.TryGetProperty("item", out var e) ? e.GetString() ?? "" : "";
        item = System.Text.RegularExpressions.Regex.Replace(item, "<[^>]+>", "").Trim();
        if (item.Contains("#Rejected#") || item.StartsWith("item_name_")) return "";
        return item;
    }

    /// <summary>数字统一成整数字符串：double（1.0 / 0.5）与超出 long 的都兜住。</summary>
    /// <summary>
    /// 从探针 JSON 里读 part_flags：{ "TopsAmPartFlags": { "ALL": "123", "Chest": "4096", ... } }。
    /// 64 位常量在 Lua 里会失真，所以探针按字符串导出，这里用 long 解析；
    /// ALL 一律按「其它位全部或起来」重算，避免上游给的合计值不准。
    /// </summary>
    private static Dictionary<string, object[][]>? ReadProbePartFlags(params string?[] probeFiles)
    {
        var result = new Dictionary<string, object[][]>();
        foreach (var file in probeFiles)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file!));
                if (!doc.RootElement.TryGetProperty("part_flags", out var pf) || pf.ValueKind != JsonValueKind.Object) continue;

                foreach (var grp in pf.EnumerateObject())
                {
                    if (grp.Value.ValueKind != JsonValueKind.Object) continue;
                    var list = new List<(string Name, long Value)>();
                    foreach (var e in grp.Value.EnumerateObject())
                    {
                        long v;
                        if (e.Value.ValueKind == JsonValueKind.String) long.TryParse(e.Value.GetString(), out v);
                        else if (e.Value.TryGetInt64(out var l)) v = l;
                        else continue;
                        if (e.Name == "value__") continue;
                        list.Add((e.Name, v));
                    }
                    if (list.Count == 0) continue;

                    var single = list.Where(x => x.Name != "ALL" && x.Value != 0).Aggregate(0L, (acc, x) => acc | x.Value);
                    var arr = list
                        .Where(x => x.Name != "ALL")
                        .Select(x => new object[] { x.Name, x.Value.ToString() })
                        .ToList();
                    if (single != 0) arr.Add(["ALL", single.ToString()]);
                    result[grp.Name] = arr.ToArray();
                }
            }
            catch { /* 探针 JSON 坏了就当没有，走 res/partflags.json */ }
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>位表文件：优先 res/partflags.json，其次任何仍带 *PartFlags 的 res/*.json。</summary>
    private static IEnumerable<string> PartFlagFiles()
    {
        var dir = AppPaths.ResDir;
        var merged = Path.Combine(dir, "partflags.json");
        if (File.Exists(merged)) yield return merged;
        else if (Directory.Exists(dir))
            foreach (var f in Directory.GetFiles(dir, "*.json").OrderBy(x => x))
                yield return f;
    }

    private static string NumStr(JsonElement e)
    {
        if (e.TryGetInt64(out var l)) return l.ToString();
        if (e.TryGetDouble(out var d)) return ((long)Math.Round(d)).ToString();
        return "0";
    }

    private static long GetLong(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var e)) return 0;
        return e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetInt64(out var l) ? l : (long)Math.Round(e.GetDouble()),
            JsonValueKind.String => long.TryParse(e.GetString(), out var s) ? s : 0,
            _ => 0,
        };
    }

    private static int GetInt(JsonElement row, string name) => (int)GetLong(row, name);

    private static bool GetBool(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var e)) return false;
        return e.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => e.GetString() == "true",
            _ => false,
        };
    }
}
