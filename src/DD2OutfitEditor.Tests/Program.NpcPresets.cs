using DD2OutfitEditor.Core;
using ReeLib;

namespace DD2OutfitEditor.Tests;

/// <summary>NPC 预设写回（就地 4 字节补丁）与 NPC 预设包形状的护栏。</summary>
internal static partial class Program
{
    private static void NpcPresets()
    {
        var parser = PfbBuilder.SharedParser;
        Check("npcPreset.parser", parser != null);
        if (parser == null) return;

        // 锚点：样式名 → 游戏表里的值（实测 罗德里克 上衣 Tops_2163 = 2298458799）
        Eq("npcPreset.hashAnchor", 2298458799u, StylesBuilder.HashName("Tops_2163"));

        var fixture = TinyNpcTable(parser);
        Check("npcPreset.fixture", fixture.Length > 0, $"len={fixture.Length}");
        if (fixture.Length == 0) return;

        var before = ReadNpcPresets(fixture, parser, out var costumes);
        Eq("npcPreset.fixture.npcs", 2, before.Count);
        Eq("npcPreset.fixture.costumes", 3, costumes);
        Eq("npcPreset.fixture.value", StylesBuilder.HashName("Tops_001"), before[1001][0]["Tops"]);

        // 改一套的一个字段：只有那 4 个字节变，别的格一个不动
        var r1 = NpcPresetEdit.Apply(fixture, [Edit(1001, 1, ("Tops", "Tops_010"))]);
        Check("npcPreset.single.ok", r1.Error == null && r1.Bytes != null, r1.Error);
        Eq("npcPreset.single.changed", 1, r1.Changed);
        var d1 = DiffBytes(fixture, r1.Bytes!);
        Check("npcPreset.single.diffBytes", d1 > 0 && d1 <= 4, $"diff={d1}");
        var after1 = ReadNpcPresets(r1.Bytes!, parser, out _);
        Eq("npcPreset.single.value", StylesBuilder.HashName("Tops_010"), after1[1001][0]["Tops"]);
        Eq("npcPreset.single.same-row-untouched", before[1001][0]["Pants"], after1[1001][0]["Pants"]);
        Eq("npcPreset.single.same-npc-other-set", before[1001][1]["Tops"], after1[1001][1]["Tops"]);
        Eq("npcPreset.single.other-npc", before[1002][0]["Tops"], after1[1002][0]["Tops"]);

        // 同一个 NPC 两套一起改 → 8 字节
        var r2 = NpcPresetEdit.Apply(fixture,
        [
            Edit(1001, 1, ("Tops", "Tops_011")),
            Edit(1001, 2, ("Tops", "Tops_012")),
        ]);
        Check("npcPreset.twoSets.ok", r2.Error == null, r2.Error);
        Eq("npcPreset.twoSets.changed", 2, r2.Changed);
        var d2 = DiffBytes(fixture, r2.Bytes!);
        Check("npcPreset.twoSets.diffBytes", d2 > 0 && d2 <= 8, $"diff={d2}");
        var after2 = ReadNpcPresets(r2.Bytes!, parser, out _);
        Eq("npcPreset.twoSets.v1", StylesBuilder.HashName("Tops_011"), after2[1001][0]["Tops"]);
        Eq("npcPreset.twoSets.v2", StylesBuilder.HashName("Tops_012"), after2[1001][1]["Tops"]);

        // 同一套两个分类 → 8 字节；清空（null）→ 写 0
        var r3 = NpcPresetEdit.Apply(fixture,
        [
            Edit(1002, 1, ("Tops", "Tops_013"), ("Pants", "Pants_013")),
        ]);
        Eq("npcPreset.twoFields.changed", 2, r3.Changed);
        var d3 = DiffBytes(fixture, r3.Bytes!);
        Check("npcPreset.twoFields.diffBytes", d3 > 0 && d3 <= 8, $"diff={d3}");
        var r4 = NpcPresetEdit.Apply(fixture, [Edit(1002, 1, ("Tops", null))]);
        Eq("npcPreset.clear.changed", 1, r4.Changed);
        Eq("npcPreset.clear.value", 0u, ReadNpcPresets(r4.Bytes!, parser, out _)[1002][0]["Tops"]);

        // 改成当前值 = 没改：Changed 0、字节与原件相同（不报错）
        var r5 = NpcPresetEdit.Apply(fixture, [Edit(1001, 1, ("Tops", "Tops_001"))]);
        Check("npcPreset.noop.ok", r5.Error == null && r5.Bytes != null, r5.Error);
        Eq("npcPreset.noop.changed", 0, r5.Changed);
        Eq("npcPreset.noop.diffBytes", 0, DiffBytes(fixture, r5.Bytes!));

        // 头发（外观级 `_HairStyle`，app.HairStyle 枚举值不是哈希）：按 AppearanceIndex 写该外观那一格 + 读回校验
        var hairVals = new Dictionary<string, uint>(StringComparer.Ordinal) { ["hair_028"] = 2521048866u };
        var rh = NpcPresetEdit.Apply(fixture,
            [new NpcEdit(1001, 1, new Dictionary<string, string?>(), [new NpcHairEdit(0, "hair_028")])], hairVals);
        Check("npcHair.write.ok", rh.Error == null && rh.Bytes != null, rh.Error);
        Eq("npcHair.write.changed", 1, rh.Changed);
        var hd = DiffBytes(fixture, rh.Bytes!);
        Check("npcHair.write.diffBytes", hd > 0 && hd <= 4, $"diff={hd}");
        Eq("npcHair.write.value", 2521048866u, ReadHair(rh.Bytes!, parser, 1001, 0));
        Eq("npcHair.write.otherNpc", 0u, ReadHair(rh.Bytes!, parser, 1002, 0));
        Eq("npcHair.write.topsUntouched", StylesBuilder.HashName("Tops_001"), ReadNpcPresets(rh.Bytes!, parser, out _)[1001][0]["Tops"]);
        // 清头发 = 写 0（不需要枚举表）
        var rc = NpcPresetEdit.Apply(rh.Bytes!, [new NpcEdit(1001, 1, new Dictionary<string, string?>(), [new NpcHairEdit(0, null)])]);
        Check("npcHair.clear.ok", rc.Error == null && rc.Bytes != null, rc.Error);
        Eq("npcHair.clear.value", 0u, ReadHair(rc.Bytes!, parser, 1001, 0));
        // 改成当前值 = 没改
        var rnoop = NpcPresetEdit.Apply(fixture, [new NpcEdit(1001, 1, new Dictionary<string, string?>(), [new NpcHairEdit(0, null)])], hairVals);
        Eq("npcHair.noop.changed", 0, rnoop.Changed);
        // 未知发型名 / 外观下标越界 → 错误码、不交字节
        var ru = NpcPresetEdit.Apply(fixture,
            [new NpcEdit(1001, 1, new Dictionary<string, string?>(), [new NpcHairEdit(0, "hair_999")])], hairVals);
        Eq("npcHair.unknown", NpcPresetEdit.ErrUnknownHair, ru.Error ?? "");
        var ro = NpcPresetEdit.Apply(fixture,
            [new NpcEdit(1001, 1, new Dictionary<string, string?>(), [new NpcHairEdit(1, "hair_028")])], hairVals);
        Eq("npcHair.appearanceRange", NpcPresetEdit.ErrAppearanceOutOfRange, ro.Error ?? "");
        // 槽位 + 头发一起改 → 两格都落
        var rboth = NpcPresetEdit.Apply(fixture,
            [new NpcEdit(1001, 1, new Dictionary<string, string?>(StringComparer.Ordinal) { ["Tops"] = "Tops_010" }, [new NpcHairEdit(0, "hair_028")])], hairVals);
        Check("npcHair.both.ok", rboth.Error == null && rboth.Bytes != null, rboth.Error);
        Eq("npcHair.both.changed", 2, rboth.Changed);
        Eq("npcHair.both.tops", StylesBuilder.HashName("Tops_010"), ReadNpcPresets(rboth.Bytes!, parser, out _)[1001][0]["Tops"]);
        Eq("npcHair.both.hair", 2521048866u, ReadHair(rboth.Bytes!, parser, 1001, 0));

        // 体型读表：`_BodyEdit` 原始条目（顺序原样、不换算）+ 脸部位置（在 `_FaceEdit`，不在 `_BodyEdit`）
        Eq("npcBody.facePositionHash", 3546631858u, BodySliderCatalog.FacePositionHash);
        var bodyUser = NpcTable.ReadTable(fixture, parser);
        Check("npcBody.read.table", bodyUser != null);
        var appInsts = bodyUser!.RSZ.InstanceList
            .Where(i => i.RszClass?.name == "app.charaedit.ch000.AppearanceData").ToList();
        Eq("npcBody.read.appearances", 2, appInsts.Count);
        var body0 = NpcTable.BodyEntriesOf(appInsts[0]);
        Eq("npcBody.read.count", 2, body0.Count);
        Eq("npcBody.read.firstHash", 1497737450u, body0.Count > 0 ? body0[0].Hash : 0u);
        Eq("npcBody.read.firstValue", 170, body0.Count > 0 ? body0[0].Value : 0);
        Eq("npcBody.read.secondValue", 73, body0.Count > 1 ? body0[1].Value : 0);
        Eq("npcBody.read.facePosition", -55, NpcTable.FacePositionOf(appInsts[0]));
        Check("npcBody.read.facePositionNotInBody", body0.All(e => e.Hash != BodySliderCatalog.FacePositionHash));
        Check("npcBody.read.empty", NpcTable.BodyEntriesOf(appInsts[1]).Count == 0 && NpcTable.FacePositionOf(appInsts[1]) == null);

        // 读出来显示：内部值 → 面板 UI 值（按外观性别的 gain/range；缺键 neutral；脸部位置单独填；量化后回算不丢值）
        {
            var app = new NpcAppearance(0, "x", "Male", null, null,
                [new NpcBodyEntry(1497737450u, 170), new NpcBodyEntry(1673052757u, 73), new NpcBodyEntry(999u, 5)], -55);
            var ui = NpcBodyValues.ToUi(app, "M", BodySliderCatalog.Sliders);
            Eq("npcBody.toUi.height", 170d, ui["General_Height_Height"]);
            Eq("npcBody.toUi.bust", 272d, ui["Core_Torso_Bust__Size"]);       // M gain 0.268：73/0.268=272.4 → 步长 1 → 272
            Eq("npcBody.toUi.face", 55d, ui["Face_General_Face__Up__1__Down"]); // ui2f 取反：内部 −55 → UI 55
            Eq("npcBody.toUi.neutral", 0d, ui["General_Height_Torso__Length"]); // 缺键 = neutral
            var bust = BodySliderCatalog.Sliders.First(s => s.Key == "Core_Torso_Bust__Size");
            Eq("npcBody.toUi.roundTrip", 73d, Math.Round(BodySliderMath.UiToInternal(bust, "M", ui[bust.Key])));
        }

        // 各类拒绝路径：都给错误码、不交字节
        var dup = NpcPresetEdit.Apply(fixture, []);
        Eq("npcPreset.err.empty", NpcPresetEdit.ErrNothingToEdit, dup.Error);
        Check("npcPreset.err.empty.nobytes", dup.Bytes == null);
        var eNpc = NpcPresetEdit.Apply(fixture, [Edit(9999, 1, ("Tops", "Tops_010"))]);
        Eq("npcPreset.err.npc", NpcPresetEdit.ErrNpcNotFound, eNpc.Error);
        Check("npcPreset.err.npc.nobytes", eNpc.Bytes == null);
        var eSet = NpcPresetEdit.Apply(fixture, [Edit(1002, 2, ("Tops", "Tops_010"))]);
        Eq("npcPreset.err.costumeHigh", NpcPresetEdit.ErrCostumeOutOfRange, eSet.Error);
        var eSet0 = NpcPresetEdit.Apply(fixture, [Edit(1002, 0, ("Tops", "Tops_010"))]);
        Eq("npcPreset.err.costumeZero", NpcPresetEdit.ErrCostumeOutOfRange, eSet0.Error);
        var eCat = NpcPresetEdit.Apply(fixture, [Edit(1001, 1, ("Gloves", "Tops_010"))]);
        Eq("npcPreset.err.category", NpcPresetEdit.ErrUnknownCategory, eCat.Error);
        var eBad = NpcPresetEdit.Apply([1, 2, 3], [Edit(1001, 1, ("Tops", "Tops_010"))]);
        Eq("npcPreset.err.badTable", NpcPresetEdit.ErrReadFailed, eBad.Error);

        // 预设包：顶层一个条目 C0.NpcPresets（modinfo.ini + 整张表；不管几个 NPC 都只这一条）
        var packFiles = NpcPresetPack.Build(r1.Bytes!, "MyMod");
        var names = packFiles.Select(Packed).ToList();
        Check("npcPack.item", names.Contains(FmmBundle.NpcFolder + "/modinfo.ini"), string.Join(" | ", names));
        Check("npcPack.table", names.Contains(FmmBundle.NpcFolder + "/" + NpcTable.TablePath), string.Join(" | ", names));
        Eq("npcPack.fileCount", 2, names.Count);
        var inis = packFiles.Where(f => f.path == "modinfo.ini").ToList();
        Check("npcPack.modinfo-ascii", inis.Count == 1 && inis.All(f => f.content.All(b => b < 0x80)));
        Check("npcPack.modinfo.bundle", inis.All(f => System.Text.Encoding.UTF8.GetString(f.content).Contains("NameAsBundle=MyMod", StringComparison.Ordinal)));
        var tableFile = packFiles.First(f => f.path == NpcTable.TablePath);
        Check("npcPack.bytes", tableFile.content.SequenceEqual(r1.Bytes!));

        // 同一个 zip 里和样式行包并存：a0/a1 在前、C0.NpcPresets 最后
        var combined = FmmBundle.Build(
            [new FmmBundle.BundleItem(1, "Tops.001.F", "[001] Tops_001 F", "1 field(s) changed", [("reframework/data/x.json", new byte[] { 1, 2 })])],
            [], "MyMod", r1.Bytes!).Select(Packed).ToList();
        Check("npcPack.combined.c0", combined.Contains(FmmBundle.NpcFolder + "/" + NpcTable.TablePath), string.Join(" | ", combined));
        Check("npcPack.combined.order",
            combined.IndexOf(FmmBundle.ItemFolder(true, "[001] Tops_001 F") + "/modinfo.ini") <
            combined.IndexOf(FmmBundle.NpcFolder + "/modinfo.ini"), string.Join(" | ", combined));

        // 真打一次 zip 再读回条目名
        var dir = Path.Combine(Path.GetTempPath(), "dd2oe-npcpack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var packed = NpcPresetPack.Pack(dir, r1.Bytes!, "NpcTest");
            Check("npcPack.zip.ok", packed.error == null && packed.path != null, packed.error);
            Check("npcPack.zip.name", packed.path != null && Path.GetFileName(packed.path) == "NpcTest.zip", packed.path ?? "null");
            if (packed.path != null)
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(packed.path);
                var entries = zip.Entries.Select(e => e.FullName).ToList();
                Check("npcPack.zip.table", entries.Contains(FmmBundle.NpcFolder + "/" + NpcTable.TablePath), string.Join(";", entries));
                Eq("npcPack.zip.entryCount", 2, entries.Count);
            }
            Eq("npcPack.zip.missingDir", "mods_dir_not_found", NpcPresetPack.Pack(Path.Combine(dir, "nope"), r1.Bytes!, "x").error);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* 清理失败不影响断言 */ }
        }
    }

    private static NpcEdit Edit(uint npcId, int costume, params (string Category, string? Style)[] styles) =>
        new(npcId, costume, styles.ToDictionary(s => s.Category, s => s.Style, StringComparer.Ordinal));

    private static int DiffBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return -1;
        var n = 0;
        for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) n++;
        return n;
    }

    /// <summary>测试侧的读表：npcId → 每套的「分类 → 样式哈希」。</summary>
    private static Dictionary<uint, List<Dictionary<string, uint>>> ReadNpcPresets(byte[] bytes, RszParser parser, out int costumeCount)
    {
        costumeCount = 0;
        var map = new Dictionary<uint, List<Dictionary<string, uint>>>();
        var user = NpcTable.ReadTable(bytes, parser);
        if (user == null) return map;
        foreach (var inst in user.RSZ.InstanceList)
        {
            if (inst.RszClass?.name != NpcTable.DataClassName) continue;
            var id = NpcTable.UIntField(inst, "_CharacterID");
            var rows = new List<Dictionary<string, uint>>();
            var at = Array.FindIndex(inst.Fields, f => f.name == "_Costumes");
            if (at >= 0 && inst.Values[at] is System.Collections.IList list)
                foreach (var item in list)
                    if (item is RszInstance row)
                    {
                        var d = new Dictionary<string, uint>();
                        foreach (var (field, cat) in NpcTable.SlotFields) d[cat] = NpcTable.UIntField(row, field);
                        rows.Add(d);
                        costumeCount++;
                    }
            map[id] = rows;
        }
        return map;
    }

    /// <summary>测试侧的读头发：某 NPC 某外观的 `_HairStyle` 枚举值。</summary>
    private static uint ReadHair(byte[] bytes, RszParser parser, uint npcId, int appearanceIndex)
    {
        var user = NpcTable.ReadTable(bytes, parser);
        if (user == null) return 0;
        foreach (var inst in user.RSZ.InstanceList)
        {
            if (inst.RszClass?.name != NpcTable.DataClassName) continue;
            if (NpcTable.UIntField(inst, "_CharacterID") != npcId) continue;
            var at = Array.FindIndex(inst.Fields, f => f.name == "_Appearances");
            if (at < 0 || inst.Values[at] is not System.Collections.IList apps) return 0;
            var rows = apps.OfType<RszInstance>().ToList();
            if (appearanceIndex < 0 || appearanceIndex >= rows.Count) return 0;
            return NpcTable.UIntField(rows[appearanceIndex], NpcTable.HairStyleField);
        }
        return 0;
    }

    /// <summary>离线造一张迷你 EditDataTable_Npc.user.3：NPC 1001（两套）/ 1002（一套），每套填 Tops + Pants。</summary>
    private static byte[] TinyNpcTable(RszParser parser)
    {
        var option = new RszFileOption(GameName.dd2, parser);
        var user = new UserFile(option, new FileHandler(new MemoryStream(), "tiny.user.3") { FileVersion = 3 });
        var rsz = user.RSZ;
        rsz.Header.version = 16;

        static void Set(RszInstance inst, string field, object value)
        {
            var at = Array.FindIndex(inst.Fields, f => f.name == field);
            if (at < 0) throw new InvalidOperationException("fixture: no field " + field);
            inst.Values[at] = value;
        }

        var table = rsz.CreateInstance("app.charaedit.ch000.EditDataTable");
        rsz.AddToObjectTable(table);

        RszInstance Costume(byte no, string? tops, string? pants)
        {
            var c = rsz.CreateInstance("app.charaedit.ch000.CostumeData");
            Set(c, "_CostumeID", no);
            Set(c, "_TopsStyle", tops == null ? 0u : StylesBuilder.HashName(tops));
            Set(c, "_PantsStyle", pants == null ? 0u : StylesBuilder.HashName(pants));
            return c;
        }

        RszInstance BodyEntry(uint hash, short value)
        {
            var e = rsz.CreateInstance("app.CharacterEditDefine.EditValueData");
            Set(e, "_EditKeyHash", hash);
            Set(e, "_Value", value);
            return e;
        }

        RszInstance Data(uint id, bool withBody, params RszInstance[] costumes)
        {
            var data = rsz.CreateInstance("app.charaedit.ch000.EditDataTable.Data");
            var app = rsz.CreateInstance("app.charaedit.ch000.AppearanceData");
            Set(app, "_Gender", 2776536455u);
            Set(app, "_Species", 2501532887u);
            if (withBody)
            {
                Set(app, "_BodyEdit", new List<object> { BodyEntry(1497737450u, 170), BodyEntry(1673052757u, 73) });
                Set(app, "_FaceEdit", new List<object> { BodyEntry(3546631858u, -55) });
            }
            Set(data, "_CharacterID", id);
            Set(data, "_Appearances", new List<object> { app });
            Set(data, "_Costumes", costumes.Cast<object>().ToList());
            return data;
        }

        var npc1 = Data(1001, true, Costume(1, "Tops_001", "Pants_001"), Costume(2, "Tops_002", "Pants_002"));
        var npc2 = Data(1002, false, Costume(1, "Tops_003", "Pants_003"));
        Set(table, "_EditDatas", new List<object> { npc1, npc2 });

        using var outMs = new MemoryStream();
        using (var outFh = new FileHandler(outMs, "tiny.user.3") { FileVersion = 3 })
        {
            if (!user.WriteTo(outFh, saveFile: false)) return [];
        }
        return outMs.ToArray();
    }
}
