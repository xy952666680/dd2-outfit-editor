using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Tests;

internal static partial class Program
{
    // ---- 列表显示：[编号] 物品名，没有物品名退回样式 id ----
    private static void DisplayNames()
    {
        var row = new StyleRow { Style = "tops_001_bt_f", Number = 7 };
        Eq("display.noItem", "[007] tops_001_bt_f", row.DisplayText);

        row.Item = "旅装上衣";
        Eq("display.withItem", "[007] 旅装上衣", row.DisplayText);
    }

    // ---- 预览策略：编辑页 = 整件装备 + 焦点部位；批量 = 当前焦点那一份 --------------
    private static void PreviewPolicies()
    {
        static string? NameOf(string id) => string.IsNullOrEmpty(id) ? null : id;

        var row = new StyleRow
        {
            Style = "s1",
            Category = "Tops",
            Gender = "F",
            Item = "测试上衣",
            Parts = new Dictionary<string, PartSlots>
            {
                ["am"] = new()
                {
                    MeshId = "tops_001_am_f", SkinId = "tops_001_am_f_mat",
                    PartsEnable = "0x3", SubPartsEnable = "0x200000000",
                },
                ["bd"] = new()
                {
                    MeshId = "tops_001_bd_f",
                    SkinId = "tops_001_bd_f_mat",
                    SubMeshId = "tops_001_bd_f_sub",
                    SubSkinId = "tops_001_bd_f_sub_mat",
                    PartsEnable = "5", SubPartsEnable = "0x40",
                },
                ["one"] = new(),               // 空槽：仍然出一条空记录（= 这一大类接管但没件）
            },
        };

        // 覆盖键必须带分类：`one` 被 Helm / Mantle / Facewear / Underwear 共用，
        // 只按部位做键会让「穿了披风」把头盔那条也跳过（用户报「披风和头盔不能同时穿戴」）。
        Check("preview.key.one-category-scoped",
            OverrideKeys.For("Helm", "one") != OverrideKeys.For("Mantle", "one") &&
            OverrideKeys.For("Mantle", "one").EndsWith("|one", StringComparison.Ordinal) &&
            OverrideKeys.For(null, "one") == "|one");

        var spec = EditorPreview.Build(row, null, false, "bd", NameOf);
        Check("preview.editor.spec", spec != null);
        Eq("preview.editor.parts（整件全部位，含空槽）", 3, spec!.Parts.Count);
        Eq("preview.editor.emptyPart（空槽 = 接管但不画）", "", spec.Parts.Single(p => p.Part == "one").Mesh);
        Eq("preview.editor.focus", "bd", spec.Focus);
        Eq("preview.editor.focus.mesh", "tops_001_bd_f", spec.Parts.Single(p => p.Part == "bd").Mesh);
        Eq("preview.editor.parts.category（覆盖键靠它区分 one）", "Tops", spec.Parts[0].Category);
        Eq("preview.editor.focus.mask", "5", spec.Parts.Single(p => p.Part == "bd").Mask);
        Eq("preview.editor.other.mask（其余部位带自己的 PartsEnable，不是 \"U\"）", "0x3",
            spec.Parts.Single(p => p.Part == "am").Mask);
        Eq("preview.editor.other.subMask（子件带 SubPartsEnable）", "0x200000000",
            spec.Parts.Single(p => p.Part == "am").SubMask);

        // 主件与子件同时预览（不再有主/子模式、也没有显示子网格开关）
        var withSub = EditorPreview.Build(row, null, false, "bd", NameOf)!;
        var bdPart = withSub.Parts.Single(p => p.Part == "bd");
        Eq("preview.editor.subMesh", "tops_001_bd_f_sub", bdPart.SubMesh);
        Eq("preview.editor.subMaterial", "tops_001_bd_f_sub_mat", bdPart.SubMaterial);
        Eq("preview.editor.subMask（槽 5）", "0x40", bdPart.SubMask);
        Eq("preview.editor.mode", "main", bdPart.Mode);

        // 焦点件本身没网格 → 什么都不画（不许退化成「画别的部位」）
        Check("preview.editor.otherNull", EditorPreview.Build(row, null, false, "other", NameOf) == null);
        Check("preview.editor.missingPartNull", EditorPreview.Build(row, null, false, "zz", NameOf) == null);
        // 焦点的槽被清空 = 「不穿」：**不能**返回 null（null 会让假人自己的槽件留在身上），
        // 要给出一条 Mesh 空的记录，让装配层知道这一大类被接管、且没有件。
        var emptyRow = new StyleRow { Parts = new Dictionary<string, PartSlots> { ["bd"] = new() } };
        var empty = EditorPreview.Build(emptyRow, null, false, "bd", NameOf);
        Check("preview.editor.focusNoMesh.notNull", empty != null);
        Eq("preview.editor.focusNoMesh.empty", "", empty?.Parts.Single(p => p.Part == "bd").Mesh);

        // ---- 「看原始外观」：同一件装备，改后 vs 原件 ----
        // 切到原始 = 整件换回原件槽位（网格 / 材质表 / 掩码 / 子件），正在编的 maskRaw 不参与；
        // 焦点部位不变（假人关着时只画焦点那条，换了来源也得有焦点）。
        var originalRow = new StyleRow
        {
            Style = "s1", Category = "Tops", Gender = "F",
            Parts = new Dictionary<string, PartSlots>
            {
                ["bd"] = new() { MeshId = "tops_001_bd_f", SkinId = "tops_001_bd_f_mat", PartsEnable = "0x3" },
            },
        };
        var editedRow = new StyleRow
        {
            Style = "s1", Category = "Tops", Gender = "F",
            Parts = new Dictionary<string, PartSlots>
            {
                ["bd"] = new() { MeshId = "tops_999_bd_f", SkinId = "tops_999_bd_f_mat", PartsEnable = "0x1" },
            },
        };
        var asEdited = EditorPreview.Build(editedRow, originalRow, false, "bd", NameOf)!;
        Eq("preview.original.off.mesh", "tops_999_bd_f", asEdited.Parts.Single(p => p.Part == "bd").Mesh);
        var asOriginal = EditorPreview.Build(editedRow, originalRow, true, "bd", NameOf)!;
        Eq("preview.original.on.mesh", "tops_001_bd_f", asOriginal.Parts.Single(p => p.Part == "bd").Mesh);
        Eq("preview.original.on.material", "tops_001_bd_f_mat", asOriginal.Parts.Single(p => p.Part == "bd").Material);
        Eq("preview.original.on.mask（取原件槽位）", "0x3",
            asOriginal.Parts.Single(p => p.Part == "bd").Mask);
        Eq("preview.original.on.focus（焦点不跟着换来源）", "bd", asOriginal.Focus);
        // 原件查不到就退回工作副本：按钮亮着却画个空人，比不切还糟。
        var noOriginal = EditorPreview.Build(editedRow, null, true, "bd", NameOf)!;
        Eq("preview.original.noOriginal.fallback", "tops_999_bd_f",
            noOriginal.Parts.Single(p => p.Part == "bd").Mesh);

        // 批量页的 spec 没有焦点：岛照 parts 全画（组件 1 条 / 装备全部位）
        var batchSpec = new PreviewSpec("tops_001_bd_f", [new PreviewPart("tops_001_bd_f", null)], "main", "");
        Eq("preview.batch.noFocus", null, batchSpec.Focus);
        Eq("preview.part.defaultMask（空 = 不过滤，不占位）", "", new PreviewPart("m", null).Mask);
    }

    // ---- 批量页「当前装备」策略：组件框（1 条）/ 装备行（整件，目标行先把该部位换成目标组件）---------
    // 夹具和 `PreviewPolicies` 一个风格：样式行 + 槽位；id → 名字给一张表（Core 只认这一个取数入口）。
    private static void BatchPreviewPolicies()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["101"] = "pants_001_lg_f",
            ["111"] = "pants_001_lg_f_mat",
            ["202"] = "pants_009_lg_f",
            ["301"] = "pants_001_lg_f_sub",
            ["311"] = "pants_001_lg_f_sub_mat",
            ["401"] = "pants_001_wl_f",
            ["411"] = "pants_001_wl_f_mat",
        };
        Func<string, string?> nameOf = id => names.TryGetValue(id, out var name) ? name : null;
        var labels = new BatchPreviewLabels("源组件", "目标组件", "(无名)");
        // 组件框的输入是 Web 侧已解析好的结果：Part / Category / Material / Mask 都是取数，不是规则
        var source = new BatchPreviewComponent("pants_001_lg_f", 101, "lg", "Pants", "pants_001_lg_f_mat", "0x2");
        var target = new BatchPreviewComponent("pants_009_lg_f", 202, "lg", "Pants", "pants_009_lg_f_mat", "0x8");
        PreviewSpec? Build(BatchPreviewRequest request) =>
            BatchPreview.Build(request, labels, nameOf);

        // 1) 组件框（原组件）：当前装备 = 那**一个**组件 —— 一条、不带子件、掩码为空（组件框不套掩码）
        var componentSource = Build(new BatchPreviewRequest(BatchPreviewFocus.ComponentSource, source, target, null));
        Check("batchPreview.component.source.spec", componentSource != null);
        Eq("batchPreview.component.source.parts", 1, componentSource!.Parts.Count);
        var sourceCell = componentSource.Parts[0];
        Eq("batchPreview.component.source.name", "pants_001_lg_f", componentSource.Name);
        Eq("batchPreview.component.source.mesh", "pants_001_lg_f", sourceCell.Mesh);
        Eq("batchPreview.component.source.material", "pants_001_lg_f_mat", sourceCell.Material);
        Eq("batchPreview.component.source.subMesh", null, sourceCell.SubMesh);
        Eq("batchPreview.component.source.mask（组件框不套掩码）", "", sourceCell.Mask);
        Eq("batchPreview.component.source.subMask", null, sourceCell.SubMask);
        Eq("batchPreview.component.source.part", "lg", sourceCell.Part);
        Eq("batchPreview.component.source.category", "Pants", sourceCell.Category);
        Eq("batchPreview.component.source.mode", "main", sourceCell.Mode);
        Eq("batchPreview.component.source.badge", "源组件 · pants_001_lg_f", componentSource.Badge);
        Eq("batchPreview.component.source.focus（批量没有焦点件）", null, componentSource.Focus);

        // 2) 组件框（目标组件）：同一条规则，只是角标用目标那侧、网格/材质来自目标组件
        var componentTarget = Build(new BatchPreviewRequest(BatchPreviewFocus.ComponentTarget, source, target, null));
        Check("batchPreview.component.target.spec", componentTarget != null);
        Eq("batchPreview.component.target.parts", 1, componentTarget!.Parts.Count);
        var targetCell = componentTarget.Parts[0];
        Eq("batchPreview.component.target.name", "pants_009_lg_f", componentTarget.Name);
        Eq("batchPreview.component.target.mesh", "pants_009_lg_f", targetCell.Mesh);
        Eq("batchPreview.component.target.material", "pants_009_lg_f_mat", targetCell.Material);
        Eq("batchPreview.component.target.part", "lg", targetCell.Part);
        Eq("batchPreview.component.target.category", "Pants", targetCell.Category);
        Eq("batchPreview.component.target.badge", "目标组件 · pants_009_lg_f", componentTarget.Badge);

        // 装备行夹具：lg = 这一行代表的部位（槽位 0 就是源组件 101），wl = 其余部位（必须照旧）
        StyleRow Equipment() => new()
        {
            Style = "pants_001",
            Category = "Pants",
            Gender = "F",
            Number = 1,
            Item = "守卫下装",
            Parts = new Dictionary<string, PartSlots>
            {
                ["lg"] = new() { MeshId = "101", SkinId = "111", PartsEnable = "0x2", SubPartsEnable = "0x40" },
                ["wl"] = new() { MeshId = "401", SkinId = "411", PartsEnable = "0x1" },
            },
        };
        var equipment = Equipment();
        BatchPreviewItem Row(bool sourceRow, bool targetRow, bool matTouched = false, uint matId = 0,
            bool maskDirty = false, ulong mask = 0) =>
            new(equipment.Style, equipment.Item, equipment.Category, "lg", equipment.Parts,
                sourceRow, targetRow, matTouched, matId, maskDirty, mask);

        // 3) 装备行·原装备行：整件装备按槽位原值给 —— 不套目标材质、不套目标掩码（只读那一栏）
        var leftSpec = Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target, Row(sourceRow: true, targetRow: false)));
        Check("batchPreview.item.left.spec", leftSpec != null);
        Eq("batchPreview.item.left.parts（整件全部位）", 2, leftSpec!.Parts.Count);
        Eq("batchPreview.item.left.name（主条 = 这一行的部位）", "pants_001_lg_f", leftSpec.Name);
        Eq("batchPreview.item.left.badge", "[pants_001] 守卫下装", leftSpec.Badge);
        var leftLg = leftSpec.Parts.Single(p => p.Part == "lg");
        Eq("batchPreview.item.left.lg.mesh", "pants_001_lg_f", leftLg.Mesh);
        Eq("batchPreview.item.left.lg.material", "pants_001_lg_f_mat", leftLg.Material);
        Eq("batchPreview.item.left.lg.subMesh（子件槽为空）", null, leftLg.SubMesh);
        Eq("batchPreview.item.left.lg.mask", "0x2", leftLg.Mask);
        Eq("batchPreview.item.left.lg.subMask", "0x40", leftLg.SubMask);
        Eq("batchPreview.item.left.lg.part", "lg", leftLg.Part);
        Eq("batchPreview.item.left.lg.category", "Pants", leftLg.Category);
        Eq("batchPreview.item.left.lg.mode", "main", leftLg.Mode);
        var leftWl = leftSpec.Parts.Single(p => p.Part == "wl");
        Eq("batchPreview.item.left.wl.mesh", "pants_001_wl_f", leftWl.Mesh);
        Eq("batchPreview.item.left.wl.material", "pants_001_wl_f_mat", leftWl.Material);
        Eq("batchPreview.item.left.wl.mask", "0x1", leftWl.Mask);
        Eq("batchPreview.item.left.wl.subMask", "", leftWl.SubMask);

        // 4) 装备行·目标行：该部位主件换成目标组件（材质跟目标），其余部位照旧；掩码跟换来的网格走
        //    （目标行编辑中 = 掩码取这一行当前那份 item.Mask，不是槽位里原样式的 PartsEnable）
        var rightSpec = Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target,
            Row(sourceRow: false, targetRow: true, mask: 7)));
        Check("batchPreview.item.right.spec", rightSpec != null);
        Eq("batchPreview.item.right.parts", 2, rightSpec!.Parts.Count);
        Eq("batchPreview.item.right.name", "pants_009_lg_f", rightSpec.Name);
        Eq("batchPreview.item.right.badge", "[pants_001] 守卫下装", rightSpec.Badge);
        var rightLg = rightSpec.Parts.Single(p => p.Part == "lg");
        Eq("batchPreview.item.right.lg.mesh（换成目标网格）", "pants_009_lg_f", rightLg.Mesh);
        Eq("batchPreview.item.right.lg.material（目标组件的 mdf）", "pants_009_lg_f_mat", rightLg.Material);
        Eq("batchPreview.item.right.lg.mask（跟换来的网格走）", "7", rightLg.Mask);
        Eq("batchPreview.item.right.lg.subMask（子件没换 → 自己的槽位）", "0x40", rightLg.SubMask);
        var rightWl = rightSpec.Parts.Single(p => p.Part == "wl");
        Eq("batchPreview.item.right.wl.mesh（其余部位照旧）", "pants_001_wl_f", rightWl.Mesh);
        Eq("batchPreview.item.right.wl.material", "pants_001_wl_f_mat", rightWl.Material);
        Eq("batchPreview.item.right.wl.mask", "0x1", rightWl.Mask);

        // 4b) 用户在下拉里改过材质（MatTouched + MatId）→ 听用户的，别被目标组件的 mdf 盖掉
        var touchedSpec = Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target,
            Row(sourceRow: false, targetRow: true, matTouched: true, matId: 111, mask: 7)));
        Eq("batchPreview.item.right.matTouched", "pants_001_lg_f_mat",
            touchedSpec!.Parts.Single(p => p.Part == "lg").Material);

        // 5) 主件空、子件有：仍然出一条（只画子件）—— 按主件早退会把子件一起吞掉
        var subOnlyRow = new StyleRow
        {
            Style = "pants_002",
            Category = "Pants",
            Gender = "F",
            Number = 2,
            Parts = new Dictionary<string, PartSlots>
            {
                ["bd"] = new() { SubMeshId = "301", SubSkinId = "311", PartsEnable = "0x9", SubPartsEnable = "0x80" },
            },
        };
        var subOnly = Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target,
            new BatchPreviewItem(subOnlyRow.Style, subOnlyRow.Item, subOnlyRow.Category, "bd", subOnlyRow.Parts,
                true, false, false, 0, false, 0)));
        Check("batchPreview.item.subOnly.spec", subOnly != null);
        Eq("batchPreview.item.subOnly.parts", 1, subOnly!.Parts.Count);
        Eq("batchPreview.item.subOnly.name（主件空 = 没有主名）", "", subOnly.Name);
        var subCell = subOnly.Parts[0];
        Eq("batchPreview.item.subOnly.mesh", "", subCell.Mesh);
        Eq("batchPreview.item.subOnly.material（主件空 → 不带材质）", null, subCell.Material);
        Eq("batchPreview.item.subOnly.subMesh", "pants_001_lg_f_sub", subCell.SubMesh);
        Eq("batchPreview.item.subOnly.subMaterial", "pants_001_lg_f_sub_mat", subCell.SubMaterial);
        Eq("batchPreview.item.subOnly.mask", "0x9", subCell.Mask);
        Eq("batchPreview.item.subOnly.subMask", "0x80", subCell.SubMask);
        Eq("batchPreview.item.subOnly.badge（没物品名走 NoName 文案）", "[pants_002] (无名)", subOnly.Badge);

        // 5b) 主/子两件都空：这一部位真的没东西 → 不出，整份也就没有 → null
        var blankRow = new StyleRow
        {
            Style = "pants_003",
            Category = "Pants",
            Parts = new Dictionary<string, PartSlots> { ["bd"] = new() },
        };
        Check("batchPreview.item.bothEmpty.null",
            Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target,
                new BatchPreviewItem(blankRow.Style, blankRow.Item, blankRow.Category, "bd", blankRow.Parts,
                    true, false, false, 0, false, 0))) == null);

        // 5c) 被换的是**子件**：子件格必须画（否则「换了子件看不见」），材质/掩码跟换来的网格走
        var subSwapRow = new StyleRow
        {
            Style = "pants_004",
            Category = "Pants",
            Parts = new Dictionary<string, PartSlots>
            {
                ["bd"] = new() { SubMeshId = "101", SubSkinId = "311", PartsEnable = "0x9", SubPartsEnable = "0x80" },
            },
        };
        var subSwapped = Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target,
            new BatchPreviewItem(subSwapRow.Style, subSwapRow.Item, subSwapRow.Category, "bd", subSwapRow.Parts,
                false, true, false, 0, false, 7)));
        Check("batchPreview.item.subSwapped.spec", subSwapped != null);
        Eq("batchPreview.item.subSwapped.parts（子件被换也要出）", 1, subSwapped!.Parts.Count);
        var swappedCell = subSwapped.Parts[0];
        Eq("batchPreview.item.subSwapped.mesh（主件没换）", "", swappedCell.Mesh);
        Eq("batchPreview.item.subSwapped.subMesh（换来的目标网格）", "pants_009_lg_f", swappedCell.SubMesh);
        Eq("batchPreview.item.subSwapped.subMaterial（目标组件的 mdf）", "pants_009_lg_f_mat", swappedCell.SubMaterial);
        Eq("batchPreview.item.subSwapped.mask（主件没换 → 自己的槽位）", "0x9", swappedCell.Mask);
        Eq("batchPreview.item.subSwapped.subMask（被换的一格跟换来的网格走）", "7", swappedCell.SubMask);

        // 6) 装备行没有可看的行：回落到目标组件框那个组件（角标仍走目标那侧）；连目标也没有 → null
        var fallback = Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, target, null));
        Check("batchPreview.item.fallback.spec", fallback != null);
        Eq("batchPreview.item.fallback.parts", 1, fallback!.Parts.Count);
        Eq("batchPreview.item.fallback.name", "pants_009_lg_f", fallback.Name);
        Eq("batchPreview.item.fallback.mesh", "pants_009_lg_f", fallback.Parts[0].Mesh);
        Eq("batchPreview.item.fallback.material", "pants_009_lg_f_mat", fallback.Parts[0].Material);
        Eq("batchPreview.item.fallback.badge", "目标组件 · pants_009_lg_f", fallback.Badge);
        Check("batchPreview.item.noComponent.null",
            Build(new BatchPreviewRequest(BatchPreviewFocus.Item, source, null, null)) == null);
    }

    // ---- 装备槽补满：7 槽（含背包、内衣），模拟与 NPC 编辑同一张表 ----
    private static void NpcCostumeSlots()
    {
        // 装备页签 / 假人 / NPC 预设都按 StyleTerms.CategoryOrder 的 7 槽（背包补最后）；不再跳内衣
        Eq("npcCostume.slots", "Tops,Pants,Helm,Facewear,Mantle,Underwear,Backpack",
            string.Join(",", DD2OutfitEditor.Web.MannequinState.Categories));
        Eq("npcPreset.slots", "Tops,Pants,Helm,Facewear,Mantle,Underwear,Backpack",
            string.Join(",", DD2OutfitEditor.Web.MannequinState.NpcPresetCategories));
        // 分类候选框固定顺序：Tops Pants Helm Facewear Mantle Underwear Backpack；文案硬编码原值
        Eq("styleTerms.order", "Tops,Pants,Helm,Facewear,Mantle,Underwear,Backpack",
            string.Join(",", DD2OutfitEditor.Core.StyleTerms.SortCategories(["Backpack", "Mantle", "Tops", "Underwear", "Helm", "Facewear", "Pants"])));
        Eq("styleTerms.part", "AM", DD2OutfitEditor.Core.StyleTerms.Part("am"));

        // 发型：app.HairStyle 的枚举名 Style_028 → 网格 hair_028（不是哈希反推，实测 0 命中）
        const string hpp = "enum HairStyle {\n    None = 0,\n    Style_000 = 3812533812,\n    Style_028 = 2521048866,\n};";
        var hairMap = NpcTable.ParseHairStyleNames(hpp);
        Eq("npcHair.count", 2, hairMap.Count);
        Eq("npcHair.style028", "hair_028", hairMap[2521048866u]);
        Check("npcHair.none-not-mapped", !hairMap.ContainsKey(0u));

        // 性别 / 种族：`app.Gender` / `app.Species` 的值是**名字哈希**（不是 0/1 下标），
        // 拿游戏头文件里的真值当锚——猜 0=男/1=女 会全错。
        const string enums = "namespace app {\r\n    enum Gender {\r\n        None = 0,\r\n" +
                             "        Male = 2776536455,\r\n        Female = 1910070090,\r\n    };\r\n}\r\n" +
                             "namespace app {\r\n    enum Species {\r\n        Human = 2501532887,\r\n" +
                             "        Beastman = 3666037007,\r\n    };\r\n}";
        var genderMap = NpcTable.ParseEnumNames(enums, "Gender");
        var speciesMap = NpcTable.ParseEnumNames(enums, "Species");
        Eq("npcGender.male", "Male", genderMap.GetValueOrDefault(2776536455u));
        Eq("npcGender.female", "Female", genderMap.GetValueOrDefault(1910070090u));
        Eq("npcSpecies.human", "Human", speciesMap.GetValueOrDefault(2501532887u));
        Eq("npcSpecies.beastman", "Beastman", speciesMap.GetValueOrDefault(3666037007u));
        Eq("npcEnum.missing", 0, NpcTable.ParseEnumNames(enums, "NoSuchEnum").Count);

        // NPC 列表「展开外观 → 筛选 → 搜索 → 排序」：列表按外观列行（一个 NPC 一份外观一行）；
        // 性别 / 种族看这一份外观自己的；搜索只认这份外观的真名；排序把没名字的行排最后
        var pool = new[]
        {
            new NpcEntry("丝莉", 1, null, [], "Female", "Human"),
            new NpcEntry("丹尼", 2, null, [], "Male", "Beastman"),
            new NpcEntry("Bob", 3, null, [], "Male", "Human"),
            new NpcEntry("alice", 4, null, [], "Female", "Human"),
            new NpcEntry("ch300999", 5, null, [], null, null, false),   // 没名字：界面显示 ch300999·p1
        };
        IReadOnlyList<NpcRow> Pick(string? g, string? sp, string q, NpcSort sort = NpcSort.Default, string? lang = "zh-CN")
            => NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery(g, sp, q, sort), lang);

        Eq("npcFilter.all", 5, Pick(null, null, "").Count);
        Eq("npcFilter.female", 2, Pick("Female", null, "").Count);
        Eq("npcFilter.beastman", 1, Pick(null, "Beastman", "").Count);
        Eq("npcFilter.and", 2, Pick("Female", "Human", "").Count);
        Eq("npcFilter.unknownNotMatched", 2, Pick("Male", null, "").Count);   // 没标注性别的不命中

        // 搜索：只搜真名（中文匹配中文、英文匹配英文、不分大小写）；空搜索 = 全匹配
        Eq("npcSearch.chinese", 1, Pick(null, null, "丝").Count);
        Eq("npcSearch.english", 1, Pick(null, null, "alice").Count);
        Eq("npcSearch.caseInsensitive", 1, Pick(null, null, "ALICE").Count);
        Eq("npcSearch.emptyIsAll", 5, Pick(null, null, "   ").Count);
        Eq("npcSearch.noMatch", 0, Pick(null, null, "没人叫这个").Count);
        Eq("npcSearch.ignoresCode", 0, Pick(null, null, "300999").Count);   // 编号不参与搜索
        Eq("npcSearch.ignoresMeta", 0, Pick(null, null, "兽人").Count);     // 种族 / 性别 / 套数都不搜

        // 排序：首字母排真名，没名字的整批排最后；默认 = 原始顺序
        Eq("npcSort.unnamedLast", "ch300999·p1", Pick(null, null, "", NpcSort.Name)[^1].DisplayName);
        Eq("npcSort.keepsDefaultOrder", "丝莉", Pick(null, null, "", NpcSort.Default)[0].DisplayName);
        Eq("npcSort.count", 5, Pick(null, null, "", NpcSort.Name).Count);
        Eq("npcSort.latinFirst", "alice", Pick(null, null, "", NpcSort.Name, "en")[0].DisplayName);
        Eq("npcSort.cultureFallback", 5, Pick(null, null, "", NpcSort.Name, "xx-unsupported").Count);
        Eq("npcQuery.all", 5, NpcFilter.Apply(NpcFilter.Rows(pool), NpcQuery.All).Count);

        // 多外观（P1..Pn）：按外观列行、各行自己的名字；没真名 = `{代号}·p{N}`（p 小写、N 从 1 起）；
        // 搜索只匹配行自己的名字（搜匹斯提亚不带上科洛维丝）；同一 NPC 的行相邻、共享套装
        var two = new[]
        {
            new NpcEntry("科洛维丝", 819194497, null,
                [new NpcCostume(1, new Dictionary<string, uint>()), new NpcCostume(2, new Dictionary<string, uint>())],
                "Female", "Human", true,
                [
                    new NpcAppearance(0, "科洛维丝", "Female", "Human", null, []),
                    new NpcAppearance(1, "匹斯提亚", "Female", "Human", null, []),
                ], "ch300377"),
            new NpcEntry("威廉", 1452901959, null, [new NpcCostume(1, new Dictionary<string, uint>())],
                "Male", "Human", true,
                [
                    new NpcAppearance(0, "威廉", "Male", "Human", null, []),
                    new NpcAppearance(1, null, "Male", "Human", null, []),
                ], "ch300021"),
            new NpcEntry("ch300555", 555, null, [new NpcCostume(1, new Dictionary<string, uint>())],
                null, null, false,
                [new NpcAppearance(0, null, null, null, null, []), new NpcAppearance(1, null, null, null, null, [])],
                "ch300555"),
        };
        var rowPool = NpcFilter.Rows(two);
        Eq("npcRows.count", 6, rowPool.Count);
        Eq("npcRows.order", "科洛维丝,匹斯提亚,威廉,ch300021·p2,ch300555·p1,ch300555·p2",
            string.Join(",", rowPool.Select(r => r.DisplayName)));
        var hits = NpcFilter.Apply(rowPool, new NpcQuery(null, null, "匹斯提亚", NpcSort.Default));
        Eq("npcRows.search.secondName", 1, hits.Count);
        Eq("npcRows.search.secondName.row", "匹斯提亚", hits.Count == 1 ? hits[0].DisplayName : "");
        Eq("npcRows.search.unnamedCode", 0, NpcFilter.Apply(rowPool, new NpcQuery(null, null, "ch300021", NpcSort.Default)).Count);
        Eq("npcRows.search.firstNameNotSecond", "科洛维丝",
            NpcFilter.Apply(rowPool, new NpcQuery(null, null, "科洛维丝", NpcSort.Default)).SingleOrDefault()?.DisplayName ?? "");
        // 首字母排序：每行按自己的名字排（同一 NPC 的 p1 / p2 可以不相邻），没名字的排最后
        var latinPool = NpcFilter.Rows(
        [
            new NpcEntry("洛", 900, null, [new NpcCostume(1, new Dictionary<string, uint>())], null, null, true,
                [new NpcAppearance(0, "Zed", null, null, null, []), new NpcAppearance(1, "amy", null, null, null, [])], "ch900"),
        ]);
        Eq("npcRows.sort.namedByName", "amy,Zed",
            string.Join(",", NpcFilter.Apply(latinPool, new NpcQuery(null, null, "", NpcSort.Name), "en").Select(r => r.DisplayName)));
        Eq("npcRows.applyNpcs.dedupe", 3, NpcFilter.ApplyNpcs(two, NpcQuery.All).Count);

        // 「只看已改」：已改集合由调用方给（NpcPresetState.EditedIds），与性别/种族/搜索叠加；同一 NPC 的每行都算已改
        var editedIds = new HashSet<uint> { 1, 2 };
        Eq("npcFilter.editedOnly", 2,
            NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery(null, null, "", NpcSort.Default, EditFilter.Edited), null, editedIds).Count);
        Eq("npcFilter.editedOnly.plusGender", 1,
            NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery("Female", null, "", NpcSort.Default, EditFilter.Edited), null, editedIds).Count);
        Eq("npcFilter.editedOnly.offIgnoresSet", 5,
            NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery(null, null, "", NpcSort.Default), null, editedIds).Count);
        Eq("npcFilter.editedOnly.noSet", 0,
            NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery(null, null, "", NpcSort.Default, EditFilter.Edited)).Count);
        Eq("npcFilter.editedOnly.allRowsOfNpc", 2,
            NpcFilter.Apply(rowPool, new NpcQuery(null, null, "", NpcSort.Default, EditFilter.Edited), null, new HashSet<uint> { 819194497 }).Count);
        // 编辑筛选「编辑中」吃 draftIds（Preset.DraftIds 口径），与「已修改」互不串
        Eq("npcFilter.editing", 1,
            NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery(null, null, "", NpcSort.Default, EditFilter.Editing), null, editedIds,
                new HashSet<uint> { 3 }).Count);
        Eq("npcFilter.editing.ignoresEdited", 0,
            NpcFilter.Apply(NpcFilter.Rows(pool), new NpcQuery(null, null, "", NpcSort.Default, EditFilter.Editing), null, editedIds).Count);

        // 探针名字按外观下标存：同一 NPC 两个外观各有自己的名字
        var probeMap = NpcTable.ParseProbeNames(
            """{"npc":{"names":[{"id":"819194497","records":[{"appearance":"0","costume":"0","name":"科洛维丝"},{"appearance":"1","costume":"1","name":"匹斯提亚"}]},{"id":"5","records":[{"name":null},{"name":"ch300999"},{"name":"阿五"}]}]}}""");
        Eq("npcProbeNames.count", 2, probeMap.Count);
        Eq("npcProbeNames.p1", "科洛维丝", probeMap[819194497u].GetValueOrDefault(0));
        Eq("npcProbeNames.p2", "匹斯提亚", probeMap[819194497u].GetValueOrDefault(1));
        Eq("npcProbeNames.defaultIndex", "阿五", probeMap[5u].GetValueOrDefault(0));   // 没写 appearance 当 0；ch3 编号不算名字
        Check("npcProbeNames.badJsonEmpty", NpcTable.ParseProbeNames("not json").Count == 0);
        Check("styleFilter.editFilter", StyleFilter.MatchEditFilter(EditFilter.Edited, true, false) &&
            !StyleFilter.MatchEditFilter(EditFilter.Edited, false, true) &&
            StyleFilter.MatchEditFilter(EditFilter.Editing, false, true) &&
            !StyleFilter.MatchEditFilter(EditFilter.Editing, true, false) &&
            StyleFilter.MatchEditFilter(EditFilter.None, false, false));

        // 名字内容就是编号（ch300936）的不算真名
        Eq("npcCodeName.ch", true, NpcTable.IsCodeName("ch300936"));
        Eq("npcCodeName.upper", true, NpcTable.IsCodeName("CH1234"));
        Eq("npcCodeName.realName", false, NpcTable.IsCodeName("丝莉"));
        Eq("npcCodeName.chineseCode", false, NpcTable.IsCodeName("ch车01"));
        Eq("npcCodeName.tooShort", false, NpcTable.IsCodeName("ch1"));
    }

    // ---- 内衣按部位显隐：有上衣藏上半（gid 1）、有裤子藏下半（gid 0），两件都有则整件不画 ----
    private static void UnderwearVisibility()
    {
        Eq("underwear.none", 0UL, UnderwearRule.HiddenMask(hasTops: false, hasPants: false));
        Eq("underwear.tops", 1UL << UnderwearRule.UpperGid, UnderwearRule.HiddenMask(true, false));
        Eq("underwear.pants", 1UL << UnderwearRule.LowerGid, UnderwearRule.HiddenMask(false, true));
        Eq("underwear.both",
            (1UL << UnderwearRule.UpperGid) | (1UL << UnderwearRule.LowerGid),
            UnderwearRule.HiddenMask(true, true));
        // 位号与游戏枚举 app.UnderwearPartFlags 对齐：Pants = 1（bit0）、Top = 2（bit1）
        Eq("underwear.flags.lower", 1UL, 1UL << UnderwearRule.LowerGid);
        Eq("underwear.flags.upper", 2UL, 1UL << UnderwearRule.UpperGid);

        static Dictionary<string, string?> Slots(string? tops, string? pants, string? under = "Underwear_000")
            => new(StringComparer.Ordinal) { ["Tops"] = tops, ["Pants"] = pants, ["Underwear"] = under };

        Eq("underwear.slots.empty", 0UL, UnderwearRule.HiddenMask(Slots(null, null)));
        Eq("underwear.slots.tops", 2UL, UnderwearRule.HiddenMask(Slots("Tops_001", null)));
        Eq("underwear.slots.pants", 1UL, UnderwearRule.HiddenMask(Slots(" ", "Pants_001")));
        Eq("underwear.slots.both", 3UL, UnderwearRule.HiddenMask(Slots("Tops_001", "Pants_001")));
        // 覆盖部位（当前装备 / 组件预览）也算穿着
        Eq("underwear.override.tops", 2UL, UnderwearRule.HiddenMask(Slots(null, null), ["Tops"]));
        Eq("underwear.override.pants", 1UL, UnderwearRule.HiddenMask(Slots(null, null), ["Pants"]));
        Eq("underwear.override.otherCategoryOnly", 0UL, UnderwearRule.HiddenMask(Slots(null, null), ["Helm", "Mantle"]));
    }
}