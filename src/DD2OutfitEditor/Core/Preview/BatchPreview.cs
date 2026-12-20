using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>批量页焦点落在哪：原组件框 / 目标组件框 / 装备行。</summary>
public enum BatchPreviewFocus { ComponentSource, ComponentTarget, Item }

/// <summary>组件框里的那一个组件（Web 侧已解析：Part / Category / Material / Mask 都是取数结果，不是规则）。</summary>
public sealed record BatchPreviewComponent(string Name, uint Id, string? Part, string? Category, string? Material, string? Mask);

/// <summary>焦点装备行：这件样式在各部位上的槽位 + 这一行的材质/掩码状态。</summary>
public sealed record BatchPreviewItem(
    string Style, string? ItemName, string Category, string Part,
    IReadOnlyDictionary<string, PartSlots> Slots,
    bool IsSourceRow, bool IsTargetRow,
    bool MatTouched, uint MatId, bool MaskDirty, ulong Mask);

/// <summary>批量页 3D 请求：只带数据，不认识 BatchSession / BatchItem。</summary>
public sealed record BatchPreviewRequest(BatchPreviewFocus Focus, BatchPreviewComponent? Source, BatchPreviewComponent? Target, BatchPreviewItem? Item);

/// <summary>角标文案（Web 用 Localizer 填；Core 不写中文）。</summary>
public sealed record BatchPreviewLabels(string SourceBadge, string TargetBadge, string NoName);

/// <summary>
/// 批量页的「当前装备」策略（② 参数层，纯函数）—— 和 <see cref="EditorPreview"/> 并排住在 Core/Preview。
/// <para>
/// 为什么搬进来：这条规则原本是 `BatchSession.CurrentEquipment` 的一段私有实现，长在 Web 会话类里，
/// 于是它和「批量面板此刻选了什么」绑死：没法脱离 Blazor 单测，也没法和编辑页那条策略并排读
/// （两条策略本该是同一层的兄弟，以前一个在 Core 一个在 Web）。现在 Web 只把会话态翻译成
/// <see cref="BatchPreviewRequest"/>，规则全在这里。
/// </para>
/// <para>
/// 焦点是「原组件 / 目标组件 / 原装备行 / 目标装备行」四选一：组件框 = 那一个组件（1 条），
/// 装备行 = **这整件装备**（这件样式在各部位上的网格全给出来）；画单件还是穿上假人是岛的事。
/// </para>
/// </summary>
public static class BatchPreview
{
    /// <summary>批量页「当前装备」唯一策略：组件框 = 那一个组件；装备行 = 这整件装备（目标行先把该部位换成目标组件）。</summary>
    /// <param name="showSubMesh">「显示子网格」开关（原来是 `WorkspaceState.ShowSubMesh`）。</param>
    /// <param name="nameOf">id 字符串 → 网格名的解析（`WorkspaceState.NameOf`；测试里给一张表）。</param>
    public static PreviewSpec? Build(
        BatchPreviewRequest request,
        BatchPreviewLabels labels,
        bool showSubMesh,
        Func<string, string?> nameOf)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(nameOf);

        // 0 = 「这一格没填」：别拿去查表，否则会画出一块不存在的网格（或把空串当成名字）
        string? NameOfId(uint id) => id == 0 ? null : nameOf(id.ToString(CultureInfo.InvariantCulture));

        // ① 原组件框 / ② 目标组件框：当前装备 = 那一个组件
        if (request.Focus is BatchPreviewFocus.ComponentSource or BatchPreviewFocus.ComponentTarget)
        {
            var component = request.Focus == BatchPreviewFocus.ComponentSource ? request.Source : request.Target;
            var name = component?.Name;
            if (string.IsNullOrEmpty(name)) return null;
            var badgeText = request.Focus == BatchPreviewFocus.ComponentSource ? labels.SourceBadge : labels.TargetBadge;
            // 组件也要落到具体部位：假人部位表里「这条是 current」靠的就是 Part，
            // 没 Part 就没人接管这个槽 -> 关掉假人时整张表全 ×，3D 直接空。
            return new PreviewSpec(name, [new PreviewPart(name, component?.Material, Part: component?.Part, Category: component?.Category)], "main",
                badgeText + " · " + name);
        }

        // ③ 装备行（原装备 / 目标装备，两栏一样）：当前装备 = **这整件装备**
        //    —— 这件样式在各部位上的网格全给出来；画法交给岛。
        var item = request.Item;
        if (item == null)
        {
            // 装备行没有可看的行（列表空了 / 高亮失效）：回落到目标组件框的组件，
            // 否则 3D 停在上一次那件上，面板和画面各说各的。
            var fallback = request.Target?.Name;
            if (string.IsNullOrEmpty(fallback)) return null;
            return new PreviewSpec(fallback,
                [new PreviewPart(fallback, request.Target?.Material, Part: request.Target?.Part, Category: request.Target?.Category)], "main",
                labels.TargetBadge + " · " + fallback);
        }

        // 右栏 = 目标装备：这件装备**换成目标组件之后**的样子。左栏 = 它现在原样（槽位原值，只读）。
        // 「怎么换」不在这里判 —— 计算层 `BatchReplace.Resolve` 那一份说了算（0..3 里等于原组件的槽换掉），
        // 这里只做翻译：id → 名字 / 材质 / 掩码。以前这里自己写了一遍「无条件换 slot0」，
        // 于是「换了主件、子件被丢」和「执行换子件、预览换主件」两种症状都长在那条重复实现上。
        var leftRow = item.IsSourceRow;
        // targetRow 与 editingTarget 是**同一个条件**（原实现里就是两遍 `!leftRow && FocusItem == DstHl`）。
        // 两个变量名连同各自的注释一并保留：它们分别在「换不换」和「掩码跟谁走」两段里出现，
        // 以后真要拆开时能照着改，不是合并时漏写了一遍。
        var targetRow = !leftRow && item.IsTargetRow;
        var sourceId = request.Source?.Id ?? 0;
        var targetId = request.Target?.Id ?? 0;
        var canSwap = targetRow && sourceId != 0 && targetId != 0;

        // 掩码只跟目标侧有关：原组件那一侧不着「正在改的那份」，改用它自己的 PartsEnable。
        // 目标一选中 ApplyTargetMaskAsync 就把目标网格的掩码铺到所有行，直接可用。
        var editingTarget = !leftRow && item.IsTargetRow;
        var focusMask = editingTarget ? item.Mask.ToString(CultureInfo.InvariantCulture) : null;

        var parts = new List<PreviewPart>();
        string? primary = null;
        foreach (var (part, slots) in item.Slots)
        {
            var isRowPart = string.Equals(part, item.Part, StringComparison.Ordinal);

            // 这一部位「换完之后」的 6 个槽位：目标行 + 这一行代表的部位 → 计算层那一份换法；其余照抄原值。
            // 主/子分开：换主件不动子件、换子件不动主件。
            var swapped = canSwap && isRowPart ? BatchReplace.Resolve(slots, sourceId, targetId) : null;
            var mainId = swapped?[0] ?? slots[0];
            var subId = swapped?[2] ?? slots[2];
            var mainSwapped = swapped != null && !string.Equals(mainId, slots[0] ?? "", StringComparison.Ordinal);
            var subSwapped = swapped != null && !string.Equals(subId, slots[2] ?? "", StringComparison.Ordinal);

            var mesh = NameOfId(BatchReplace.ToId(mainId)) ?? "";

            // 子件：**被换的那一格必须画**（否则「换了子件看不见」）；没被换时看「显示子网格」开关。
            // 与主件同名就是同一块网格，不叠第二份（`PreviewPair.Sub`，与编辑页共用这一份判定）。
            string? subMesh = null;
            string? subMaterial = null;
            if (subSwapped || showSubMesh)
            {
                subMesh = PreviewPair.Sub(NameOfId(BatchReplace.ToId(subId)), mesh);
                if (subMesh != null)
                    subMaterial = subSwapped
                        ? request.Target?.Material ?? NameOfId(BatchReplace.ToId(slots[3]))
                        : NameOfId(BatchReplace.ToId(slots[3]));
            }

            // 主件空、子件有：仍然出一条（只画子件）—— 按主件早退会把子件一起吞掉。
            // 两件都空才是这一部位真的没东西（假人槽件按覆盖键跳过，不该再由这里补）。
            if (string.IsNullOrEmpty(mesh) && string.IsNullOrEmpty(subMesh)) continue;

            // 材质：被换的那一格用目标组件的 mdf（用户在下拉里改过就听用户的）；没换的格子照抄槽位原值。
            // **左栏（原装备行）恒用槽位原值**——材质下拉只作用于目标行，别把只读那一栏也改掉。
            var mainMaterial = string.IsNullOrEmpty(mesh)
                ? null
                : targetRow && isRowPart && mainSwapped
                    ? (item.MatTouched ? NameOfId(item.MatId) : request.Target?.Material) ??
                      NameOfId(BatchReplace.ToId(slots[1]))
                    : NameOfId(BatchReplace.ToId(slots[1]));

            // 掩码一律来自槽位数据（有就原样带，没有就是空 = 不过滤，不写 "U" 占位符）。
            // 被换的那一格跟换来的网格走：组件自己的 PartsEnable，或用户展开后勾过的那份。
            // 拿原样式的掩码去门控新网格，gid 编号对不上 → visible 全 false → 整件不渲染。
            var ownMask = slots[4] ?? "";
            var ownSubMask = slots[5] ?? "";
            var swappedMask = targetRow && isRowPart
                ? request.Target?.Mask ??
                  (item.MaskDirty ? item.Mask.ToString(CultureInfo.InvariantCulture) : null)
                : null;
            // 被换的那一格（主或子）跟换来的网格走；没换的格子照抄自己的槽位
            var swappedCellMask = focusMask ?? swappedMask;
            var partMask = mainSwapped ? swappedCellMask ?? ownMask : ownMask;
            var subMask = subSwapped ? swappedCellMask ?? ownSubMask : ownSubMask;
            parts.Add(new PreviewPart(mesh, mainMaterial, subMesh, subMaterial, part,
                partMask, "main", item.Category, subMask));
            if (!string.IsNullOrEmpty(mesh) && (primary == null || isRowPart)) primary = mesh;
        }
        if (parts.Count == 0) return null;

        // 掩码只跟目标侧有关：原组件那一侧永远不着掩码。
        // （这一行没有消费者：掩码已经逐格进了 PreviewPart；原实现同样留着它，先原样搬过来）
        var mask = editingTarget ? item.Mask.ToString(CultureInfo.InvariantCulture) : "U";

        var badge = "[" + item.Style + "] " +
                    (string.IsNullOrEmpty(item.ItemName) ? labels.NoName : item.ItemName);
        return new PreviewSpec(primary ?? parts.Select(p => p.Mesh).FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? parts[0].Mesh,
            parts, "main", badge);
    }
}
