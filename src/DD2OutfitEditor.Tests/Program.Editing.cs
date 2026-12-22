using DD2OutfitEditor.Core;
using DD2OutfitEditor.Web;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 筛选作用域：值 / 锁 / 候选都从 Core 算，四个面各一组 ------------------
    private static void FilterScopes()
    {
        string[] cats = ["Tops", "Pants", "Helm"];
        string[] pantsParts = ["lg", "wl"];
        string[] topsParts = ["am", "bd", "bt", "wb"];

        // 网格列表：假人有性别就锁到它，且不显示部位
        var rowsLocked = FilterScope.ForRows("Pants", "M", "F", cats);
        Check("filter.rows.mannequinLock",
            rowsLocked.Value.Category == "Pants" && rowsLocked.Value.Gender == "F" &&
            rowsLocked.IsLocked(FilterField.Gender) &&
            rowsLocked.ReasonOf(FilterField.Gender) == FilterLockReason.Mannequin && !rowsLocked.ShowPart);

        var rowsFree = FilterScope.ForRows("", "M", null, cats);
        Check("filter.rows.freeGender",
            rowsFree.Value.Gender == "M" && !rowsFree.IsLocked(FilterField.Gender) &&
            !rowsFree.IsLocked(FilterField.Category));

        // 字段面板：默认跟随当前件；换装备后部位落在新分类里
        var itemFollow = FilterScope.ForItem(null, null, "Pants", "lg", false, cats, pantsParts);
        Check("filter.item.followItem",
            itemFollow.Value.Category == "Pants" && itemFollow.Value.Part == "lg" &&
            !itemFollow.IsLocked(FilterField.Part));

        var itemReset = FilterScope.ForItem(null, null, "Pants", "am", false, cats, pantsParts);
        Check("filter.item.partResetToCategory", itemReset.Value.Part == "lg", itemReset.Value.Part);

        var itemLocked = FilterScope.ForItem(null, null, "Tops", "am", true, cats, topsParts);
        Check("filter.item.crossEquipLock",
            itemLocked.IsLocked(FilterField.Category) && itemLocked.IsLocked(FilterField.Part) &&
            itemLocked.ReasonOf(FilterField.Part) == FilterLockReason.CrossEquip);

        // 批量·原组件：部位必须属于所选分类；性别跟假人
        var srcBad = FilterScope.ForBatchSource("Pants", "am", "", null, cats, pantsParts);
        Check("filter.batchSrc.partNotInCategory", srcBad.Value.Part == "", srcBad.Value.Part);

        var srcLocked = FilterScope.ForBatchSource("Pants", "wl", "M", "F", cats, pantsParts);
        Check("filter.batchSrc.mannequinLock",
            srcLocked.Value.Gender == "F" && srcLocked.IsLocked(FilterField.Gender) &&
            srcLocked.ShowAllParts);

        // 批量·目标：跨装备锁定开着 = 只读镜像，三个字段都锁
        var dst = FilterScope.ForBatchTarget("Pants", "wl", "M", crossEquipLock: true, cats, pantsParts);
        Check("filter.batchTarget.lockedMirror",
            dst.AllLocked && dst.Value.Category == "Pants" && dst.Value.Part == "wl" && dst.Value.Gender == "M" &&
            dst.ReasonOf(FilterField.Category) == FilterLockReason.CrossEquip &&
            dst.ReasonOf(FilterField.Gender) == FilterLockReason.CrossEquip);

        // 取消跨装备锁定 = 目标栏可改（可跨装备挑目标件），一个字段都不许锁
        var dstFree = FilterScope.ForBatchTarget("Helm", "one", "", crossEquipLock: false, cats, ["one"]);
        Check("filter.batchTarget.unlockedEditable",
            dstFree.Locks.Count == 0 && !dstFree.AllLocked && !dstFree.IsLocked(FilterField.Category) &&
            !dstFree.IsLocked(FilterField.Part) && !dstFree.IsLocked(FilterField.Gender) &&
            dstFree.Value.Category == "Helm" && dstFree.Value.Part == "one");
    }

    // ---- 批量计划：命中源组件的槽位换成目标组件，其余槽位不动 ----
    private static void BatchPlanChanges()
    {
        var row = NewRow("pants_523_wl_f", "wl", mesh: "111", mat: "222", subMesh: "333", subMat: "444", mask: "5");
        var pick = new BatchPlanPick(row, "wl", 0, false, 0);

        var plan = BatchReplace.Plan([pick], 111, 999);
        Check("plan.hasChanges", plan.HasChanges);
        Eq("plan.changeCount", 1, plan.Changes.Count);
        Eq("plan.slot", 0, plan.Changes[0].Slot);
        Eq("plan.from", "111", plan.Changes[0].OldValue);
        Eq("plan.to", "999", plan.Changes[0].NewValue);
        Eq("plan.styles", 1, plan.StyleCount);

        // 材质改写与掩码改写各自独立
        var withMat = BatchReplace.Plan([new BatchPlanPick(row, "wl", 777, false, 0)], 111, 999);
        Eq("plan.matChanges", 2, withMat.Changes.Count);
        Check("plan.matApplied", withMat.Changes.Any(c => c.Slot == 1 && c.NewValue == "777"));

        var withMask = BatchReplace.Plan([new BatchPlanPick(row, "wl", 0, true, 9)], 111, 999);
        Check("plan.maskApplied", withMask.Changes.Any(c => c.Slot == 4 && c.NewValue == "9"));
    }

    // ---- 换法只有一份：0..3 里等于源组件的槽换掉，**另一格（主或子）原样** ----
    // 用户口径：「替换主件，子件是原装备的一部分；替换子件，主件是原装备的一部分」。
    private static void BatchSwapPairs()
    {
        var slots = PartSlots.FromArray(["111", "222", "333", "444", "5", "6", "0", "0", "0", "0", "0", "0"]);

        var afterMain = BatchReplace.Resolve(slots, 111, 999);      // 换主件
        Eq("swap.main", "999", afterMain[0]);
        Eq("swap.mainSubKept", "333", afterMain[2]);
        Eq("swap.mainSubMatKept", "444", afterMain[3]);
        Eq("swap.mainMaskKept", "5", afterMain[4]);
        Eq("swap.mainSubMaskKept", "6", afterMain[5]);

        var afterSub = BatchReplace.Resolve(slots, 333, 999);       // 换子件
        Eq("swap.sub", "999", afterSub[2]);
        Eq("swap.subMainKept", "111", afterSub[0]);
        Eq("swap.subMainMatKept", "222", afterSub[1]);
        Eq("swap.subMaskKept", "5", afterSub[4]);

        // 同一个 id 同时落在主件与子件槽（全表 1029 个网格里 327 个是这样）→ 两格都换，
        // 执行（Plan）与预览（目标装备行）因此不会各换一格
        var twin = PartSlots.FromArray(["111", "222", "111", "444", "5", "6", "0", "0", "0", "0", "0", "0"]);
        var afterTwin = BatchReplace.Resolve(twin, 111, 999);
        Eq("swap.both", "999", afterTwin[0]);
        Eq("swap.bothSub", "999", afterTwin[2]);

        // 子件与主件同名 = 同一块网格，不叠第二份（编辑页与批量共用这一份判定）
        Eq<string?>("pair.same", null, PreviewPair.Sub("pants_001_lg_f", "pants_001_lg_f"));
        Eq<string?>("pair.keep", "pants_507_lg_f", PreviewPair.Sub("pants_507_lg_f", "pants_001_lg_f"));
        Eq<string?>("pair.empty", null, PreviewPair.Sub("", "pants_001_lg_f"));
        Eq<string?>("pair.null", null, PreviewPair.Sub(null, "pants_001_lg_f"));
    }

    // ---- 护栏：锁定样式、部件不存在、源目标相同 都不该产出改动 ----
    private static void BatchPlanGuards()
    {
        var row = NewRow("tops_001_bt_f", "bt", mesh: "111");

        Eq("plan.locked", 0, BatchReplace.Plan(
            [new BatchPlanPick(row, "bt", 0, false, 0)], 111, 999, _ => true).Changes.Count);

        Eq("plan.missingPart", 0, BatchReplace.Plan(
            [new BatchPlanPick(row, "am", 0, false, 0)], 111, 999).Changes.Count);

        Eq("plan.sameIds", 0, BatchReplace.Plan(
            [new BatchPlanPick(row, "bt", 0, false, 0)], 111, 111).Changes.Count);

        Eq("plan.empty", 0, BatchReplace.Plan([], 111, 999).Changes.Count);
    }

    // ---- 槽位表：Count / 索引器 / ToArray / StyleDiff.Suffixes 必须同长 ----
    // 漏一个字段不会编译失败，只会静默少导出（历史上漏过 SubUseShellFur）
    private static void SlotTable()
    {
        Eq("slots.count", 12, PartSlots.Count);
        Check("slots.isEmpty.zero", PartSlots.IsEmpty("0"));
        Check("slots.isEmpty.blank", PartSlots.IsEmpty(""));
        Check("slots.isEmpty.null", PartSlots.IsEmpty(null));
        Check("slots.isEmpty.id", !PartSlots.IsEmpty("3123540899"));
        Eq("slots.suffixes", PartSlots.Count, StyleDiff.Suffixes.Length);
        Eq("slots.suffixUnique", PartSlots.Count, StyleDiff.Suffixes.Distinct(StringComparer.Ordinal).Count());

        var slots = new PartSlots();
        var values = new[]
        {
            "m0", "s0", "m1", "s1", "p0", "p1",
            "m2", "s2", "m3", "s3", "m4", "s4",
        };
        for (var i = 0; i < PartSlots.Count; i++) slots[i] = values[i];
        Check("slots.roundtrip", slots.ToArray().SequenceEqual(values), string.Join(",", slots.ToArray()));
        Check("slots.fromArray", PartSlots.FromArray(values).ToArray().SequenceEqual(values));

        // 换网格 → 该部位掩码全开（槽 0→4 / 槽 2→5），另一份掩码不动；清空网格 → 材质一起清（槽 1 / 3）
        var allOn = WorkspaceState.MaskStored(ulong.MaxValue);
        Check("slots.maskAllOn.parse", WorkspaceState.TryParseMask(allOn, out var parsedAllOn) && parsedAllOn == ulong.MaxValue, allOn);
        Check("slots.maskAllOn.text", WorkspaceState.MaskText(ulong.MaxValue) == "18446744073709551615");
        var edit = new PartSlots { MeshId = "1", SkinId = "2", PartsEnable = "5", SubMeshId = "3", SubSkinId = "4", SubPartsEnable = "6" };
        WorkspaceState.ApplySlotSideEffects(edit, 0, "999");
        Check("slots.mesh.mask-all-on", edit.PartsEnable == allOn, edit.PartsEnable);
        Check("slots.mesh.subMask-untouched", edit.SubPartsEnable == "6", edit.SubPartsEnable);
        WorkspaceState.ApplySlotSideEffects(edit, 2, "888");
        Check("slots.submesh.mask-all-on", edit.SubPartsEnable == allOn, edit.SubPartsEnable);
        Check("slots.submesh.mainMask-untouched", edit.PartsEnable == allOn, edit.PartsEnable);
        WorkspaceState.ApplySlotSideEffects(edit, 0, "0");
        Check("slots.mesh.clear-material", edit.SkinId == "0", edit.SkinId);
        Check("slots.mesh.clear-keeps-mask", edit.PartsEnable == allOn, edit.PartsEnable);
        WorkspaceState.ApplySlotSideEffects(edit, 2, "");
        Check("slots.submesh.clear-material", edit.SubSkinId == "0", edit.SubSkinId);
        WorkspaceState.ApplySlotSideEffects(edit, 5, "7");
        Check("slots.other-slot-untouched", edit.PartsEnable == allOn && edit.SubPartsEnable == allOn, edit.PartsEnable);

        // NPC 性别 → 假人性别代码（选 NPC 预设时先切性别；读不到不猜）
        Check("npc.genderCode.male", MannequinState.GenderCode("Male") == "M", MannequinState.GenderCode("Male"));
        Check("npc.genderCode.female", MannequinState.GenderCode("Female") == "F", MannequinState.GenderCode("Female"));
        Check("npc.genderCode.unknown", MannequinState.GenderCode("") == null && MannequinState.GenderCode(null) == null);

        // 隐藏假人后列表性别解锁 → 点另一性别的行 = 假人跟着切性别（SameGender 是「要不要切」的唯一判据）
        var maleRow = new StyleRow { Category = "Facewear", Style = "Facewear_000", Gender = "M" };
        Check("mannequin.gender.same", MannequinState.SameGender(maleRow, "M"));
        Check("mannequin.gender.other", !MannequinState.SameGender(maleRow, "F"));
        Check("mannequin.gender.nulls", !MannequinState.SameGender(null, "F") && !MannequinState.SameGender(maleRow, null));
    }

    // ---- 批量候选：新导入的网格还没有任何样式引用，也必须能在源/目标栏里选到 ----------------
    private static void BatchComponents()
    {
        var rows = new[]
        {
            NewRow("Pants_001", "lg", "pants_001_lg_f"),
            NewRow("Pants_002", "lg", "pants_001_lg_f"),
        };
        var names = new[] { "pants_001_lg_f", "pants_9000_lg_f" };
        var catalog = MeshCatalog.Create(names.Select(n => (n, true)));
        var scan = BatchReplace.Scan(rows, catalog);
        var filter = new StyleFilterState("", "lg", "F");
        string? NameOf(uint id) => names.FirstOrDefault(n => StylesBuilder.HashName(n) == id);

        // 不传 extraMeshes：导入的网格没人引用，就不在候选里（这正是用户报的现象）
        var plain = scan.Components(filter, NameOf);
        Check("batch.components.no-extra", plain.All(c => c.Name != "pants_9000_lg_f"),
            string.Join(",", plain.Select(c => c.Name)));

        // 传了 extraMeshes：以 0 引用并入，id 与写样式行时同一个哈希
        var withExtra = scan.Components(filter, NameOf, ["pants_9000_lg_f"]);
        var imported = withExtra.FirstOrDefault(c => c.Name == "pants_9000_lg_f");
        Check("batch.components.extra-import", imported != null && imported.Refs.Count == 0,
            string.Join(",", withExtra.Select(c => c.Name)));
        Check("batch.components.extra-id",
            imported != null && imported.Id == StylesBuilder.HashName("pants_9000_lg_f"));

        // 部位不匹配时不混进来（lh 槽不该看到 lg 网格）
        Check("batch.components.extra-part-filter",
            scan.Components(new StyleFilterState("", "wl", "F"), NameOf, ["pants_9000_lg_f"])
                .All(c => c.Name != "pants_9000_lg_f"));
    }

    // ---- 候选池：主件 / 子件是两种用法，同一个网格按 id 合并成一条 ----
    private static void BatchComponentKinds()
    {
        // 同一个 id 111 在第 1 行当主件、第 2 行当子件（全表 327 个网格是这样）；333 只在子件槽出现
        var rows = new[]
        {
            NewRow("Pants_001", "lg", mesh: "111", mat: "222", subMesh: "333", subMat: "444"),
            NewRow("Pants_002", "lg", mesh: "555", mat: "666", subMesh: "111", subMat: "777"),
        };
        var catalog = MeshCatalog.Create([("pants_101_lg_f", true), ("pants_102_lg_f", true), ("pants_103_lg_f", true)]);
        var scan = BatchReplace.Scan(rows, catalog);
        string? NameOf(uint id) => id switch { 111 => "pants_101_lg_f", 333 => "pants_102_lg_f", 555 => "pants_103_lg_f", _ => null };

        var components = scan.Components(new StyleFilterState("", "lg", "F"), NameOf);
        Eq("cand.mergedOnce", 1, components.Count(c => c.Id == 111));
        var merged = components.FirstOrDefault(c => c.Id == 111);
        Check("cand.mergedSlots",
            merged != null && merged.Refs.Any(r => r.Slot == 0) && merged.Refs.Any(r => r.Slot == 2),
            merged == null ? "null" : string.Join(",", merged.Refs.Select(r => r.Slot)));
        Eq("cand.mergedHits", 2, merged?.Refs.Count ?? 0);

        // 只在子件槽出现过的网格也必须列出来（以前 `kind != BatchKind.Mesh` 把它挡掉了，于是「替换子件」没有入口）
        Check("cand.subOnlyListed", components.Any(c => c.Id == 333),
            string.Join(",", components.Select(c => c.Name)));

        // 按 id 取并集：主/子两条引用都在
        Eq("cand.refsById", 2, scan.RefsOfId(111)?.Count ?? 0);
        Eq("cand.refsByIdSubOnly", 1, scan.RefsOfId(333)?.Count ?? 0);
    }

    private static StyleRow NewRow(string style, string part, string mesh,
        string mat = "", string subMesh = "", string subMat = "", string mask = "")
    {
        return new StyleRow
        {
            Style = style,
            Category = "Pants",
            Gender = "F",
            Number = 1,
            Parts = new Dictionary<string, PartSlots>
            {
                [part] = new PartSlots
                {
                    MeshId = mesh,
                    SkinId = mat,
                    SubMeshId = subMesh,
                    SubSkinId = subMat,
                    PartsEnable = mask,
                },
            },
        };
    }

    // ---- 列表键盘导航：↑/↓ 在当前筛选后的列表里移动一格 ----------------
    // 到顶 / 到底停住不循环；没选中时 ↓ 落第一条、↑ 落最后一条；
    // 选中的那行被筛选掉（下标越界）时按方向重新落位，不许「什么都不动」。
    private static void ListNavSteps()
    {
        Eq("listnav.none.down（没选中时 ↓ 落第一条）", 0, ListNav.Step(ListNav.None, 10, 1));
        Eq("listnav.none.up（没选中时 ↑ 落最后一条）", 9, ListNav.Step(ListNav.None, 10, -1));
        Eq("listnav.down", 4, ListNav.Step(3, 10, 1));
        Eq("listnav.up", 2, ListNav.Step(3, 10, -1));
        Eq("listnav.top.stops（第一条再按 ↑ 停住）", 0, ListNav.Step(0, 10, -1));
        Eq("listnav.bottom.stops（最后一条再按 ↓ 停住）", 9, ListNav.Step(9, 10, 1));
        Eq("listnav.empty", ListNav.None, ListNav.Step(ListNav.None, 0, 1));
        Eq("listnav.stale.down", 0, ListNav.Step(99, 10, 1));
        Eq("listnav.stale.up", 9, ListNav.Step(99, 10, -1));
        Eq("listnav.single（只有一条时不动）", 0, ListNav.Step(0, 1, 1));
    }

    // ---- 自绘下拉关着时的 ↑/↓ 直接切值：跳过禁用、到界停住不循环、值不在候选里从两端进 ----
    private static void SelectNavSteps()
    {
        static (string Value, bool Disabled)[] Opts(params object[] items) =>
            items.Select(x => x is (string v, bool d) ? (v, d) : ((string)x, false)).ToArray();

        var opts = Opts("a", "b", "c", "d");

        Eq("selectnav.down", 1, SelectNav.Step(opts, "a", 1));
        Eq("selectnav.up", 1, SelectNav.Step(opts, "c", -1));
        Eq("selectnav.bottom.stops（末项再按 ↓ 停住）", SelectNav.None, SelectNav.Step(opts, "d", 1));
        Eq("selectnav.top.stops（首项再按 ↑ 停住）", SelectNav.None, SelectNav.Step(opts, "a", -1));
        Eq("selectnav.empty", SelectNav.None, SelectNav.Step([], "a", 1));

        // 跳过禁用项（b 禁止 → a ↓ 落 c，c ↑ 落 a）
        var withOff = Opts("a", ("b", true), "c");
        Eq("selectnav.skip.disabled.down", 2, SelectNav.Step(withOff, "a", 1));
        Eq("selectnav.skip.disabled.up", 0, SelectNav.Step(withOff, "c", -1));

        // 当前值不在候选里（含 null/空串）：↓ 落第一个可选项、↑ 落最后一个可选项（都是跳禁用后的）
        var edgeOff = Opts(("a", true), "b", "c", ("d", true));
        Eq("selectnav.missing.down", 1, SelectNav.Step(edgeOff, "zzz", 1));
        Eq("selectnav.missing.up", 2, SelectNav.Step(edgeOff, "zzz", -1));
        Eq("selectnav.null.down", 1, SelectNav.Step(edgeOff, null, 1));
        Eq("selectnav.allDisabled", SelectNav.None, SelectNav.Step(Opts(("a", true), ("b", true)), "a", 1));

        // 空串是「不穿」那一项的真实 Value，不能被当成「没有值」
        var withNone = Opts("", "a", "b");
        Eq("selectnav.blankValue.down", 1, SelectNav.Step(withNone, "", 1));
    }

    // ---- 批量两栏的键盘导航空间：左栏 = 全部行，右栏 = 只走勾选过的行 ----------------
    // 「下一个是谁」仍由 ListNav.Step 算；这里只锁「哪些行能被走到」这一条（右栏本来就只画勾选行）。
    private static void BatchNavSpaces()
    {
        static BatchItem Item(bool on) => new() { Row = new StyleRow { Style = "s", Gender = "F" }, On = on };

        var items = new[] { Item(false), Item(true), Item(false), Item(true) };
        Eq("batchnav.space.left（左栏 = 全部行）", "0,1,2,3", string.Join(",", BatchSession.NavSpace(items, checkedOnly: false)));
        Eq("batchnav.space.right（右栏 = 只走勾选行）", "1,3", string.Join(",", BatchSession.NavSpace(items, checkedOnly: true)));
        Eq("batchnav.space.rightEmpty（一件都没勾 = 没得走）", "", string.Join(",", BatchSession.NavSpace([Item(false)], checkedOnly: true)));

        // 候选弹层里「现在选中的是哪一个」：没选 / 换了筛选后不在候选里 → -1（= 从两端进），不许算到别人头上。
        static BatchComponentOption Opt(uint id) => new(new BatchComponent(id, BatchKind.Mesh, "m" + id, []), 1);
        var opts = new[] { Opt(11), Opt(22), Opt(33) };
        Eq("batchnav.cand.pos", 1, BatchSession.PosOfId(opts, 22));
        Eq("batchnav.cand.posNone（还没选组件）", -1, BatchSession.PosOfId(opts, null));
        Eq("batchnav.cand.posMissing（不在候选里）", -1, BatchSession.PosOfId(opts, 99));
        Eq("batchnav.cand.empty", -1, BatchSession.PosOfId([], 22));
    }

    // ---- 探针四类（头盔/披风/面饰/内衣）的开关字段是字符串 "true"/"false" ----
    // 以前 StylesBuilder 只认 JSON 布尔/数字，字符串落 "U" → 按钮显示关（实际数据是 true）、
    // 点回去写 "0" 跟原件 "U" 不等 → 差异一直留一条 `_UseChain: false`。
    private static void ProbeSwitchStrings()
    {
        var root = Path.Combine(Path.GetTempPath(), "dd2oe-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "reframework", "data"));
        try
        {
            File.WriteAllText(Path.Combine(root, "reframework", "data", "dd2_outfit_probe.json"), """
                {"styles":{
                  "Mantle|Mantle_001|Female":{"_MantleStyle":1545181358,"_MeshID":794763535,"_SkinID":1691554422,"_PartsEnable":15363,"_UseChain":"true","_UseGpuCloth":"false","style_no":1,"item":"测试披风","gender":"Female"},
                  "Helm|Helm_001|Female":{"_HelmStyle":1,"_MeshID":10,"_SkinID":11,"_PartsEnable":1,"_UseChain":"false","style_no":1,"item":"测试头盔","gender":"Female"}
                }}
                """);
            var payload = StylesBuilder.Build(new GameFiles(new FakePakStore()), root);
            Eq("probe.switch.rows", 2, payload.styles.Count);
            var mantle = payload.styles.Single(s => s.Style == "Mantle_001").Parts["one"];
            Eq("probe.switch.string-true", "1", mantle.UseChain);
            Eq("probe.switch.string-false", "0", mantle.UseGpuCloth);
            Eq("probe.switch.absent", "0", mantle.UseShellFur);
            var helm = payload.styles.Single(s => s.Style == "Helm_001").Parts["one"];
            Eq("probe.switch.string-false2", "0", helm.UseChain);
            Check("probe.switch.no-U", mantle.ToArray().Skip(6).All(v => v is "0" or "1"),
                string.Join(",", mantle.ToArray().Skip(6)));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
