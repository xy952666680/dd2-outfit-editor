using System.Collections;
using System.Globalization;
using ReeLib;

namespace DD2OutfitEditor.Core;

/// <summary>一条 NPC 预设改动：哪个 NPC 的第几套（1 起）、各分类换成哪件样式（null / 空 = 不穿、写 0）。</summary>
public sealed record NpcEdit(uint NpcId, int CostumeIndex, IReadOnlyDictionary<string, string?> Styles);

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
    public const string ErrLocateMismatch = "locate_mismatch";
    public const string ErrVerifyFailed = "verify_failed";

    /// <summary>结果：成功给字节与真正改动的字段数（某格新值 == 旧值算没改、不计数）；失败只给错误码。</summary>
    public sealed record Result(byte[]? Bytes, string? Error, int Changed);

    private sealed record Cell(int Slot, uint NpcId, int CostumeIndex, int InstanceIndex, int FieldIndex, uint OldValue, uint NewValue);

    public static Result Apply(byte[] original, IEnumerable<NpcEdit> edits)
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
        }
        if (cells.Count == 0) return new Result((byte[])original.Clone(), null, 0);

        var offsets = LocateFieldOffsets(table, cells.Keys);
        if (offsets == null) return Fail(ErrLocateMismatch);

        var patched = (byte[])original.Clone();
        foreach (var cell in cells.Values)
        {
            if (!offsets.TryGetValue((cell.InstanceIndex, cell.FieldIndex), out var off) || off < 0 || off + 4 > patched.Length)
                return Fail(ErrLocateMismatch);
            var fileValue = BitConverter.ToUInt32(original, (int)off);
            if (fileValue != cell.OldValue)
            {
                AppPaths.Log($"npc preset: 偏移 {off} 上的值 {fileValue} ≠ 解析旧值 {cell.OldValue}（拒写）");
                return Fail(ErrLocateMismatch);
            }
            Array.Copy(BitConverter.GetBytes(cell.NewValue), 0, patched, (int)off, 4);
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

        AppPaths.Log($"npc preset: {cells.Count} 个字段改好（{string.Join(",", cells.Values.Select(c => $"{c.NpcId}#{c.CostumeIndex}.{NpcTable.SlotFields[c.Slot].Category}"))}）");
        return new Result(patched, null, cells.Count);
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
