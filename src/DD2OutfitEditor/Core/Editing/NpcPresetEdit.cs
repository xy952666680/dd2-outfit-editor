using System.Collections;
using System.Globalization;
using ReeLib;

namespace DD2OutfitEditor.Core;

/// <summary>一条 NPC 预设改动：哪个 NPC 的第几套（1 起）、各分类换成哪件样式（null / 空 = 不穿、写 0）。
/// <paramref name="Hairs"/> = 这个 NPC 的外观级头发改动（<c>_HairStyle</c>，外观下标 0 起；样式 = 发型网格名，null = 无发型写 0）。</summary>
public sealed record NpcEdit(
    uint NpcId, int CostumeIndex, IReadOnlyDictionary<string, string?> Styles,
    IReadOnlyList<NpcHairEdit>? Hairs = null,
    IReadOnlyList<NpcAppearanceEdit>? Appearances = null);

/// <summary>一条头发改动：这个 NPC 的第 <paramref name="AppearanceIndex"/> 份外观（0 起）的 `_HairStyle` 换成 <paramref name="Style"/>（发型网格名；null / 空 = 0）。</summary>
public sealed record NpcHairEdit(int AppearanceIndex, string? Style);

/// <summary>一条外观数值改动（体型 / 脸部）：第 <paramref name="AppearanceIndex"/> 份外观（0 起）的
/// <paramref name="Field"/>（`_BodyEdit` / `_FaceEdit`）的 `EditValueData` 条目（hash → 游戏内部 s16 值）。
/// 已存在的 hash（含重复条目，全部）改 `_Value`、没有的 hash 按稀疏数组规则**追加**到数组尾（不删条目、不改已有顺序）。</summary>
public sealed record NpcAppearanceEdit(int AppearanceIndex, string Field, IReadOnlyList<NpcValueEdit> Values);

/// <summary>一条体型 / 脸部条目：<paramref name="Hash"/> = `BodyEditID` 哈希（`body-sliders.json` 的 hash），<paramref name="Value"/> = 游戏内部值（s16）。</summary>
public sealed record NpcValueEdit(uint Hash, int Value);

/// <summary>
/// NPC 预设写回（纯逻辑，可测）：把 <c>EditDataTable_Npc.user.3</c> 里某个 NPC 某套的几个 <c>_XxxStyle</c>
/// 换成别的样式哈希（<see cref="StylesBuilder.HashName"/>，与读表同一个空间）。
/// <para>
/// **不是整份重写，是就地改 4 字节**。实测：REE-Lib 的 <c>UserFile.WriteTo</c> 把实例信息表里的类 CRC
/// 换成内置类型库那份（与当前游戏文件对不上——`CostumeData` 等 19/20 个类都不同），进游戏全身乱；
/// 数据负载本身逐字节相同，唯一实质差异就是那列 CRC。就地补丁不碰 CRC / 头部，其余字节逐字节相同
/// （实测游戏认：科洛维丝两套 `_TopsStyle` 换成 `Tops_001` 后进游戏衣服变了）。
/// </para>
/// <para>
/// 定位：REE-Lib 解析 → 按 <c>InstanceList</c> 顺序复放一遍 <c>ReadRszField</c> 得到目标字段的绝对偏移
/// （要求 <c>Index == position</c>）→ 该处 4 字节必须等于解析出的旧值（不等就拒绝写）→ 只改这 4 字节 →
/// 读回重解析：NPC 数 / 套数不变、其余格逐值相同、只有计划里的格变成新值。任一不过回错误码、不交字节。
/// </para>
/// </summary>
public static class NpcPresetEdit
{
    public const string ErrNothingToEdit = "nothing_to_edit";
    public const string ErrLibraryMissing = "rsz_library_missing";
    public const string ErrReadFailed = "table_read_failed";
    public const string ErrNpcNotFound = "npc_not_found";
    public const string ErrCostumeOutOfRange = "costume_out_of_range";
    public const string ErrUnknownCategory = "unknown_category";
    public const string ErrFieldNotFound = "field_not_found";
    public const string ErrAppearanceOutOfRange = "appearance_out_of_range";
    public const string ErrUnknownHair = "unknown_hair";
    public const string ErrLocateMismatch = "locate_mismatch";
    public const string ErrVerifyFailed = "verify_failed";

    /// <summary>结果：成功给字节与真正改动的字段数（某格新值 == 旧值算没改、不计数）；失败只给错误码。</summary>
    public sealed record Result(byte[]? Bytes, string? Error, int Changed);

    private sealed record Cell(int Slot, uint NpcId, int CostumeIndex, int InstanceIndex, int FieldIndex, uint OldValue, uint NewValue);

    private sealed record HairCell(uint NpcId, int AppearanceIndex, int InstanceIndex, int FieldIndex, uint OldValue, uint NewValue);

    /// <summary>一份外观的一个 `EditValueData` 数组字段（`_BodyEdit` / `_FaceEdit`）的计划：原条目 → 新条目。</summary>
    private sealed class AppearancePlan
    {
        public required uint NpcId;
        public required int AppearanceIndex;
        public required string Field;
        public required List<NpcBodyEntry> Old;
        public required List<NpcBodyEntry> New;
        public int Changed;
    }

    /// <summary>把改动落到 <c>EditDataTable_Npc.user.3</c> 的字节上。
    /// <paramref name="hairValues"/> = 发型网格名 → <c>app.HairStyle</c> 枚举值（<see cref="NpcTable.HairStyleValues"/>；没有头发改动可传 null）。</summary>
    public static Result Apply(byte[] original, IEnumerable<NpcEdit> edits, IReadOnlyDictionary<string, uint>? hairValues = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(edits);
        var editList = edits.ToList();
        if (editList.Count == 0) return Fail(ErrNothingToEdit);

        var parser = PfbBuilder.SharedParser;
        if (parser == null) return Fail(ErrLibraryMissing);

        var table = TryRead(original, parser);
        if (table == null) return Fail(ErrReadFailed);

        var npcInstances = new Dictionary<uint, RszInstance>();
        foreach (var inst in table.RSZ.InstanceList)
        {
            if (inst.RszClass?.name != NpcTable.DataClassName) continue;
            var id = NpcTable.UIntField(inst, "_CharacterID");
            if (id != 0) npcInstances.TryAdd(id, inst);
        }
        var before = Snapshot(table);
        var hairCells = new Dictionary<(int Inst, int Field), HairCell>();
        var hairBefore = HairSnapshot(table);
        var appBefore = AppearanceSnapshot(table);
        var appPlans = new Dictionary<(int Inst, int Field), AppearancePlan>();

        // edits → 计划格（按目标实例下标 + 字段下标去重，后写的赢）
        var cells = new Dictionary<(int Inst, int Field), Cell>();
        foreach (var edit in editList)
        {
            if (!npcInstances.TryGetValue(edit.NpcId, out var npc)) return Fail(ErrNpcNotFound);
            var rows = CostumeRows(npc);
            if (edit.CostumeIndex < 1 || edit.CostumeIndex > rows.Count) return Fail(ErrCostumeOutOfRange);
            var row = rows[edit.CostumeIndex - 1];
            foreach (var (category, styleName) in edit.Styles)
            {
                var slot = SlotIndexOf(category);
                if (slot < 0) return Fail(ErrUnknownCategory);
                var fieldName = NpcTable.SlotFields[slot].Field;
                var fieldIndex = Array.FindIndex(row.Fields, f => f.name == fieldName);
                if (fieldIndex < 0) return Fail(ErrFieldNotFound);
                var name = styleName?.Trim();
                var newValue = string.IsNullOrEmpty(name) ? 0u : StylesBuilder.HashName(name);
                var oldValue = before[edit.NpcId][edit.CostumeIndex - 1][slot];
                if (newValue == oldValue) continue;
                cells[(row.Index, fieldIndex)] = new Cell(slot, edit.NpcId, edit.CostumeIndex, row.Index, fieldIndex, oldValue, newValue);
            }
            if (edit.Hairs != null)
            {
            var apps = AppearanceRows(npc);
            foreach (var hair in edit.Hairs)
            {
                if (hair.AppearanceIndex < 0 || hair.AppearanceIndex >= apps.Count) return Fail(ErrAppearanceOutOfRange);
                var appRow = apps[hair.AppearanceIndex];
                var hairField = Array.FindIndex(appRow.Fields, f => f.name == NpcTable.HairStyleField);
                if (hairField < 0) return Fail(ErrFieldNotFound);
                var hairName = string.IsNullOrWhiteSpace(hair.Style) ? null : hair.Style!.Trim();
                uint newHair;
                if (hairName == null) newHair = 0;
                else if (hairValues == null || !hairValues.TryGetValue(hairName, out newHair)) return Fail(ErrUnknownHair);
                var oldHair = NpcTable.UIntField(appRow, NpcTable.HairStyleField);
                if (newHair == oldHair) continue;
                hairCells[(appRow.Index, hairField)] = new HairCell(edit.NpcId, hair.AppearanceIndex, appRow.Index, hairField, oldHair, newHair);
            }
            }
            if (edit.Appearances == null) continue;
            var bodyApps = AppearanceRows(npc);
            foreach (var ae in edit.Appearances)
            {
                if (ae.AppearanceIndex < 0 || ae.AppearanceIndex >= bodyApps.Count) return Fail(ErrAppearanceOutOfRange);
                if (ae.Field is not (NpcTable.BodyEditField or NpcTable.FaceEditField)) return Fail(ErrFieldNotFound);
                var appRow = bodyApps[ae.AppearanceIndex];
                var fieldIdx = Array.FindIndex(appRow.Fields, f => f.name == ae.Field);
                if (fieldIdx < 0) return Fail(ErrFieldNotFound);
                if (!appPlans.TryGetValue((appRow.Index, fieldIdx), out var plan))
                {
                    var oldEntries = NpcTable.FieldEntries(appRow, ae.Field).ToList();
                    plan = new AppearancePlan
                    {
                        NpcId = edit.NpcId, AppearanceIndex = ae.AppearanceIndex, Field = ae.Field,
                        Old = oldEntries, New = oldEntries.ToList(),
                    };
                    appPlans[(appRow.Index, fieldIdx)] = plan;
                }
                foreach (var v in ae.Values)
                {
                    var value = (short)Math.Clamp(v.Value, short.MinValue, short.MaxValue);
                    // 同一 hash 可能有重复条目（原表实测有；读取端按最后一条生效）——全部改值，
                    // 不能只改第一条（否则改的那条被后面的旧值盖掉，静默不生效）。
                    var matched = false;
                    for (var i = 0; i < plan.New.Count; i++)
                    {
                        if (plan.New[i].Hash != v.Hash) continue;
                        matched = true;
                        if (plan.New[i].Value != value) plan.New[i] = new NpcBodyEntry(v.Hash, value);
                    }
                    if (!matched) plan.New.Add(new NpcBodyEntry(v.Hash, value));   // 稀疏数组：没有的键追加
                }
            }
        }
        foreach (var key in appPlans.Keys.ToArray())
        {
            var plan = appPlans[key];
            plan.Changed = CountAppearanceChanges(plan.Old, plan.New);
            if (plan.Changed == 0) appPlans.Remove(key);
        }
        if (cells.Count == 0 && hairCells.Count == 0 && appPlans.Count == 0) return new Result((byte[])original.Clone(), null, 0);

        var keys = cells.Keys.Concat(hairCells.Keys).Concat(appPlans.Keys).ToArray();
        var offsets = LocateFieldOffsets(table, keys);
        if (offsets == null) return Fail(ErrLocateMismatch);

        var patched = (byte[])original.Clone();
        foreach (var (instanceIndex, fieldIndex, oldValue, newValue) in
                 cells.Values.Select(c => (c.InstanceIndex, c.FieldIndex, c.OldValue, c.NewValue))
                      .Concat(hairCells.Values.Select(c => (c.InstanceIndex, c.FieldIndex, c.OldValue, c.NewValue))))
        {
            if (!offsets.TryGetValue((instanceIndex, fieldIndex), out var off) || off < 0 || off + 4 > patched.Length)
                return Fail(ErrLocateMismatch);
            var fileValue = BitConverter.ToUInt32(original, (int)off);
            if (fileValue != oldValue)
            {
                AppPaths.Log($"npc preset: 偏移 {off} 上的值 {fileValue} ≠ 解析旧值 {oldValue}（拒写）");
                return Fail(ErrLocateMismatch);
            }
            Array.Copy(BitConverter.GetBytes(newValue), 0, patched, (int)off, 4);
        }

        // 体型 / 脸部：`_BodyEdit` / `_FaceEdit` 是 `u32 count` + 每项 8 字节的内联数组（条目数会变）
        // → 从高偏移往低偏移整段替换（前面的偏移不动），旧条目字节与解析值逐条核对后才写
        foreach (var ((instIdx, fieldIdx), plan) in appPlans.Select(kv => (kv.Key, kv.Value)).OrderByDescending(x => offsets[x.Key]))
        {
            var off = offsets[(instIdx, fieldIdx)];
            if (off < 0 || off + 4 > original.Length) return Fail(ErrLocateMismatch);
            var oldCount = BitConverter.ToUInt32(original, (int)off);
            if (oldCount != plan.Old.Count) return Fail(ErrLocateMismatch);
            for (var i = 0; i < plan.Old.Count; i++)
            {
                var eo = (int)off + 4 + i * 8;
                if (eo + 8 > original.Length) return Fail(ErrLocateMismatch);
                var h = BitConverter.ToUInt32(original, eo);
                var v = BitConverter.ToInt16(original, eo + 4);
                if (h != plan.Old[i].Hash || v != plan.Old[i].Value)
                {
                    AppPaths.Log($"npc preset: 体型数组偏移 {eo} 上的条目 {h}:{v} ≠ 解析值 {plan.Old[i].Hash}:{plan.Old[i].Value}（拒写）");
                    return Fail(ErrLocateMismatch);
                }
            }
            var oldLen = 4 + plan.Old.Count * 8;
            var newLen = 4 + plan.New.Count * 8;
            var block = new byte[newLen];
            BitConverter.GetBytes((uint)plan.New.Count).CopyTo(block, 0);
            for (var i = 0; i < plan.New.Count; i++)
            {
                BitConverter.GetBytes(plan.New[i].Hash).CopyTo(block, 4 + i * 8);
                BitConverter.GetBytes((short)plan.New[i].Value).CopyTo(block, 4 + i * 8 + 4);
            }
            var next = new byte[patched.Length - oldLen + newLen];
            Buffer.BlockCopy(patched, 0, next, 0, (int)off);
            Buffer.BlockCopy(block, 0, next, (int)off, newLen);
            Buffer.BlockCopy(patched, (int)(off + oldLen), next, (int)off + newLen, patched.Length - (int)(off + oldLen));
            patched = next;
        }

        // 读回自证：所有格（含没改的）逐值等于「原值 + 计划改动」
        var back = TryRead(patched, parser);
        if (back == null) return Fail(ErrVerifyFailed);
        var after = Snapshot(back);
        var expected = before.ToDictionary(kv => kv.Key, kv => kv.Value.Select(a => (uint[])a.Clone()).ToList());
        foreach (var cell in cells.Values) expected[cell.NpcId][cell.CostumeIndex - 1][cell.Slot] = cell.NewValue;
        if (!SameValues(expected, after))
        {
            AppPaths.Log("npc preset: 读回与原表不一致（拒写）");
            return Fail(ErrVerifyFailed);
        }
        var hairAfter = HairSnapshot(back);
        var hairExpected = hairBefore.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
        foreach (var cell in hairCells.Values) hairExpected[cell.NpcId][cell.AppearanceIndex] = cell.NewValue;
        if (!SameHair(hairExpected, hairAfter))
        {
            AppPaths.Log("npc preset: 读回的头发与原表不一致（拒写）");
            return Fail(ErrVerifyFailed);
        }
        var appAfter = AppearanceSnapshot(back);
        var appExpected = appBefore.ToDictionary(kv => kv.Key,
            kv => kv.Value.Select(a => (Body: a.Body.ToList(), Face: a.Face.ToList())).ToList());
        foreach (var plan in appPlans.Values)
        {
            if (!appExpected.TryGetValue(plan.NpcId, out var appsOfNpc) ||
                plan.AppearanceIndex < 0 || plan.AppearanceIndex >= appsOfNpc.Count)
                return Fail(ErrVerifyFailed);
            appsOfNpc[plan.AppearanceIndex] = plan.Field == NpcTable.BodyEditField
                ? (plan.New.ToList(), appsOfNpc[plan.AppearanceIndex].Face)
                : (appsOfNpc[plan.AppearanceIndex].Body, plan.New.ToList());
        }
        if (!SameAppearance(appExpected, appAfter))
        {
            AppPaths.Log("npc preset: 读回的体型 / 脸部与原表不一致（拒写）");
            return Fail(ErrVerifyFailed);
        }

        var bodyChanged = appPlans.Values.Sum(p => p.Changed);
        AppPaths.Log($"npc preset: {cells.Count + hairCells.Count + bodyChanged} 个字段改好（{string.Join(",", cells.Values.Select(c => $"{c.NpcId}#{c.CostumeIndex}.{NpcTable.SlotFields[c.Slot].Category}").Concat(hairCells.Values.Select(c => $"{c.NpcId}#p{c.AppearanceIndex + 1}.{NpcTable.HairStyleField}")).Concat(appPlans.Values.Select(p => $"{p.NpcId}#p{p.AppearanceIndex + 1}.{p.Field}×{p.Changed}")))}）");
        return new Result(patched, null, cells.Count + hairCells.Count + bodyChanged);
    }

    /// <summary>失败结果（只给错误码，字节为 null）。</summary>
    private static Result Fail(string error) => new(null, error, 0);

    private static UserFile? TryRead(byte[] bytes, RszParser parser)
    {
        try { return NpcTable.ReadTable(bytes, parser); }
        catch (Exception e)
        {
            AppPaths.Log("npc preset: 解析失败 " + e.GetType().Name + ": " + e.Message);
            return null;
        }
    }

    private static int SlotIndexOf(string? category)
    {
        if (string.IsNullOrEmpty(category)) return -1;
        for (var i = 0; i < NpcTable.SlotFields.Length; i++)
            if (string.Equals(NpcTable.SlotFields[i].Category, category, StringComparison.Ordinal)) return i;
        return -1;
    }

    private static List<RszInstance> CostumeRows(RszInstance npc)
    {
        var list = new List<RszInstance>();
        var at = Array.FindIndex(npc.Fields, f => f.name == "_Costumes");
        if (at < 0 || at >= npc.Values.Length || npc.Values[at] is not IList rows) return list;
        foreach (var item in rows)
            if (item is RszInstance row) list.Add(row);
        return list;
    }

    /// <summary>这个 NPC 的 `_Appearances` 行（0 起，与 <see cref="NpcAppearance.Index"/> 同一顺序）。</summary>
    private static List<RszInstance> AppearanceRows(RszInstance npc)
    {
        var list = new List<RszInstance>();
        var at = Array.FindIndex(npc.Fields, f => f.name == "_Appearances");
        if (at < 0 || at >= npc.Values.Length || npc.Values[at] is not IList rows) return list;
        foreach (var item in rows)
            if (item is RszInstance row) list.Add(row);
        return list;
    }

    /// <summary>全表头发快照：npcId → 每份外观的 `_HairStyle` 枚举值（0 起）。</summary>
    private static Dictionary<uint, uint[]> HairSnapshot(UserFile table)
    {
        var map = new Dictionary<uint, uint[]>();
        foreach (var inst in table.RSZ.InstanceList)
        {
            if (inst.RszClass?.name != NpcTable.DataClassName) continue;
            var id = NpcTable.UIntField(inst, "_CharacterID");
            if (id == 0 || map.ContainsKey(id)) continue;
            var apps = AppearanceRows(inst);
            var values = new uint[apps.Count];
            for (var i = 0; i < values.Length; i++) values[i] = NpcTable.UIntField(apps[i], NpcTable.HairStyleField);
            map[id] = values;
        }
        return map;
    }

    /// <summary>一份外观的体型 / 脸部原始条目（`_BodyEdit` + `_FaceEdit`）。</summary>
    private static (List<NpcBodyEntry> Body, List<NpcBodyEntry> Face) AppearanceEntries(RszInstance appRow) =>
        (NpcTable.FieldEntries(appRow, NpcTable.BodyEditField).ToList(),
         NpcTable.FieldEntries(appRow, NpcTable.FaceEditField).ToList());

    /// <summary>全表体型 / 脸部快照：npcId → 每份外观的 (`_BodyEdit` 条目, `_FaceEdit` 条目)。</summary>
    private static Dictionary<uint, List<(List<NpcBodyEntry> Body, List<NpcBodyEntry> Face)>> AppearanceSnapshot(UserFile table)
    {
        var map = new Dictionary<uint, List<(List<NpcBodyEntry>, List<NpcBodyEntry>)>>();
        foreach (var inst in table.RSZ.InstanceList)
        {
            if (inst.RszClass?.name != NpcTable.DataClassName) continue;
            var id = NpcTable.UIntField(inst, "_CharacterID");
            if (id == 0 || map.ContainsKey(id)) continue;
            var list = new List<(List<NpcBodyEntry>, List<NpcBodyEntry>)>();
            foreach (var appRow in AppearanceRows(inst)) list.Add(AppearanceEntries(appRow));
            map[id] = list;
        }
        return map;
    }

    private static bool SameEntries(List<NpcBodyEntry> a, List<NpcBodyEntry> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (a[i].Hash != b[i].Hash || a[i].Value != b[i].Value) return false;
        return true;
    }

    private static bool SameAppearance(
        Dictionary<uint, List<(List<NpcBodyEntry> Body, List<NpcBodyEntry> Face)>> a,
        Dictionary<uint, List<(List<NpcBodyEntry> Body, List<NpcBodyEntry> Face)>> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (id, xs) in a)
        {
            if (!b.TryGetValue(id, out var ys) || ys.Count != xs.Count) return false;
            for (var i = 0; i < xs.Count; i++)
                if (!SameEntries(xs[i].Body, ys[i].Body) || !SameEntries(xs[i].Face, ys[i].Face)) return false;
        }
        return true;
    }

    /// <summary>数组条目改动数：逐位比对 + 追加数。</summary>
    private static int CountAppearanceChanges(List<NpcBodyEntry> oldEntries, List<NpcBodyEntry> newEntries)
    {
        var changed = 0;
        for (var i = 0; i < oldEntries.Count; i++)
        {
            if (i >= newEntries.Count) { changed++; continue; }
            if (oldEntries[i].Hash != newEntries[i].Hash || oldEntries[i].Value != newEntries[i].Value) changed++;
        }
        for (var i = oldEntries.Count; i < newEntries.Count; i++) changed++;
        return changed;
    }

    private static bool SameHair(Dictionary<uint, uint[]> a, Dictionary<uint, uint[]> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (id, xs) in a)
        {
            if (!b.TryGetValue(id, out var ys) || ys.Length != xs.Length) return false;
            for (var i = 0; i < xs.Length; i++) if (xs[i] != ys[i]) return false;
        }
        return true;
    }

    /// <summary>全表快照：npcId → 每套的 7 个样式哈希（按 <see cref="NpcTable.SlotFields"/> 顺序）。</summary>
    private static Dictionary<uint, List<uint[]>> Snapshot(UserFile table)
    {
        var map = new Dictionary<uint, List<uint[]>>();
        foreach (var inst in table.RSZ.InstanceList)
        {
            if (inst.RszClass?.name != NpcTable.DataClassName) continue;
            var id = NpcTable.UIntField(inst, "_CharacterID");
            if (id == 0 || map.ContainsKey(id)) continue;
            var costumes = new List<uint[]>();
            foreach (var row in CostumeRows(inst))
            {
                var values = new uint[NpcTable.SlotFields.Length];
                for (var i = 0; i < values.Length; i++) values[i] = NpcTable.UIntField(row, NpcTable.SlotFields[i].Field);
                costumes.Add(values);
            }
            map[id] = costumes;
        }
        return map;
    }

    private static bool SameValues(Dictionary<uint, List<uint[]>> a, Dictionary<uint, List<uint[]>> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (id, costumes) in a)
        {
            if (!b.TryGetValue(id, out var other) || other.Count != costumes.Count) return false;
            for (var c = 0; c < costumes.Count; c++)
            {
                var x = costumes[c];
                var y = other[c];
                if (x.Length != y.Length) return false;
                for (var i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 复放一遍 REE-Lib 的顺序读取来拿目标字段的**绝对文件偏移**（数据块里实例按 InstanceList 顺序紧排、
    /// 没有逐实例偏移表，只能顺着每个字段的宽度 + 对齐往后走）。拿不到 / 顺序假设不成立回 null。
    /// </summary>
    private static Dictionary<(int Inst, int Field), long>? LocateFieldOffsets(UserFile table, IEnumerable<(int Inst, int Field)> wanted)
    {
        var keys = wanted.ToHashSet();
        var h = table.RSZ.FileHandler;
        var instList = table.RSZ.InstanceList;
        for (var i = 0; i < instList.Count; i++)
            if (instList[i].Index != i) return null;   // Index == position 才敢按顺序复放

        var offsets = new Dictionary<(int, int), long>();
        h.Seek(table.RSZ.Header.dataOffset);
        for (var i = 0; i < instList.Count; i++)
        {
            var inst = instList[i];
            if (ReferenceEquals(inst, RszInstance.NULL)) continue;
            var cls = inst.RszClass;
            if (cls == null || cls.fields.Length == 0) continue;
            if (inst.RSZUserData != null) continue;
            h.Align(cls.fields[0].array ? 4 : cls.fields[0].align);
            for (var fi = 0; fi < cls.fields.Length; fi++)
            {
                var f = cls.fields[fi];
                h.Align(f.array ? 4 : f.align);
                var key = (inst.Index, fi);
                if (keys.Contains(key)) offsets[key] = h.Offset + h.Tell();
                inst.ReadRszField(h, fi);   // 只借它推进读取指针；值会重读成同一份
            }
        }
        foreach (var key in keys)
            if (!offsets.ContainsKey(key)) return null;
        return offsets;
    }
}
