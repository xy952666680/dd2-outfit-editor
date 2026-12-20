using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DD2OutfitEditor.Core;

public enum BatchKind { Mesh, Mat, SubMesh, SubMat }

public sealed record BatchRef(string Style, string Gender, string Part, int Slot, uint Id, BatchKind Kind);

public sealed record BatchComponent(uint Id, BatchKind Kind, string? Name, IReadOnlyList<BatchRef> Refs);

public sealed record BatchMaterial(uint Id, string? Name, int Hits);

public sealed record BatchSlotChange(StyleRow Row, string Part, int Slot, string OldValue, string NewValue);

public sealed record BatchPlanPick(
    StyleRow Row,
    string Part,
    uint MaterialId,
    bool MaskDirty,
    ulong Mask);

public sealed record BatchPlanLine(string Style, string Gender, string Part, int Slot);

public sealed record BatchPlan(
    IReadOnlyList<BatchSlotChange> Changes,
    IReadOnlyList<BatchPlanLine> Lines,
    int StyleCount,
    int RefCount,
    bool HasChanges)
{
    public static readonly BatchPlan Empty =
        new(Array.Empty<BatchSlotChange>(), Array.Empty<BatchPlanLine>(), 0, 0, false);
}

/// <summary>
/// 批量替换的纯逻辑索引。扫描包含锁定样式（和旧实现不同），这样一类组件的引用
/// 总数仍然完整；左栏清单与 apply 由调用方另行排除锁定样式。
/// </summary>
public sealed class BatchScan
{
    private static readonly (BatchKind Kind, int Slot)[] Slots =
    [
        (BatchKind.Mesh, 0),
        (BatchKind.Mat, 1),
        (BatchKind.SubMesh, 2),
        (BatchKind.SubMat, 3),
    ];

    private readonly BatchRef[] _refs;
    private readonly Dictionary<string, StyleRow> _rows;
    private readonly Dictionary<(BatchKind Kind, uint Id), List<BatchRef>> _components;
    private readonly MeshCatalog _catalog;

    private BatchScan(
        BatchRef[] refs,
        Dictionary<string, StyleRow> rows,
        Dictionary<(BatchKind Kind, uint Id), List<BatchRef>> components,
        MeshCatalog catalog)
    {
        _refs = refs;
        _rows = rows;
        _components = components;
        _catalog = catalog;
    }

    public static BatchScan Empty { get; } = new(
        Array.Empty<BatchRef>(),
        new Dictionary<string, StyleRow>(StringComparer.Ordinal),
        new Dictionary<(BatchKind Kind, uint Id), List<BatchRef>>(),
        MeshCatalog.Empty);

    public IReadOnlyList<BatchRef> Refs => _refs;

    /// <summary>
    /// 候选组件按旧 compsFor：只认真实网格，按命中数降序、名字 ordinal 升序，最多 500 条。
    /// <paramref name="extraMeshes"/>：用户新导入、还没有任何样式引用的网格——
    /// 它们不在 <c>_components</c> 里，但批量替换的**目标**必须能选到（不然导入就没意义），
    /// 以 0 引用的形式并进来。
    /// </summary>
    public IReadOnlyList<BatchComponent> Components(
        StyleFilterState filter, Func<uint, string?> nameOf, IEnumerable<string>? extraMeshes = null)
    {
        ArgumentNullException.ThrowIfNull(nameOf);

        var fixedPart = filter.Part ?? "";
        var genderFilter = NormalizeGender(filter.Gender);
        HashSet<string>? allowed = string.IsNullOrEmpty(fixedPart)
            ? null
            : new HashSet<string>(_catalog.CandidatesForPart(fixedPart, genderFilter), StringComparer.Ordinal);
        var result = new List<(BatchComponent Component, int Hits)>();

        // 主件 / 子件是**两种用法**，同一个网格可能两边都当过（全表 1029 个网格里 327 个是这样）：
        // 按 id 合并成一条候选、refs 取并集 —— 换到哪一格由这一行自己的槽位说了算
        // （`BatchReplace.Resolve`），候选列表不替它分池。
        // 以前这里写死 `kind != BatchKind.Mesh` → 只在子件槽出现过的 37 个网格根本选不到，
        // 于是「替换子件」这门根本没有入口。
        var merged = new Dictionary<uint, List<BatchRef>>();
        foreach (var ((kind, id), references) in _components)
        {
            if (kind is not (BatchKind.Mesh or BatchKind.SubMesh)) continue;
            if (!merged.TryGetValue(id, out var bucket)) merged[id] = bucket = new List<BatchRef>();
            bucket.AddRange(references);
        }

        foreach (var (id, references) in merged)
        {
            var name = nameOf(id);
            if (string.IsNullOrEmpty(name)) continue;
            if (allowed != null && !allowed.Contains(name)) continue;

            // 谓词统一在 StyleFilter（与网格列表同一套语义）
            var hits = references.Count(reference => StyleFilter.MatchRef(reference, CategoryOf(reference), filter));
            if (hits == 0) continue;

            // Kind 只是这条候选的「主要身份」，换哪一格不看它（看槽位）
            var primaryKind = references.Exists(reference => reference.Slot == 0) ? BatchKind.Mesh : BatchKind.SubMesh;
            result.Add((new BatchComponent(id, primaryKind, name, references.ToArray()), hits));
        }

        if (extraMeshes != null)
        {
            var known = new HashSet<string>(result.Select(item => item.Component.Name ?? ""), StringComparer.Ordinal);
            foreach (var name in extraMeshes)
            {
                if (string.IsNullOrWhiteSpace(name) || !known.Add(name)) continue;
                if (allowed != null && !allowed.Contains(name)) continue;
                // 导入的网格一律算真实网格；id 与写入样式行时同一个哈希
                var id = StylesBuilder.HashName(name);
                result.Add((new BatchComponent(id, BatchKind.Mesh, name, Array.Empty<BatchRef>()), 0));
            }
        }

        // 候选按序号排（pants_001 → 1），不再按引用数
        result.Sort((left, right) =>
        {
            var byNumber = NumberOf(left.Component.Name).CompareTo(NumberOf(right.Component.Name));
            return byNumber != 0
                ? byNumber
                : StringComparer.Ordinal.Compare(left.Component.Name ?? "", right.Component.Name ?? "");
        });

        return result.Take(500).Select(item => item.Component).ToArray();
    }

    /// <summary>
    /// 材质候选按旧 matCandidates：先找同索引里以“网格名_”开头的 mat/submat；
    /// 没有才退回引用该网格的样式实际填过的 slot1。
    /// </summary>

    /// <summary>
    /// 同一个网格的**全部**引用：`(Mesh, id)` 与 `(SubMesh, id)` 取并集（主/子是两种用法，不是两个东西）。
    /// 换性别镜像组件、或要看「这个网格能在哪些行里被换」时都用这一份，别再按 Kind 分两次取。
    /// </summary>
    public IReadOnlyList<BatchRef>? RefsOfId(uint id)
    {
        var refs = new List<BatchRef>();
        if (_components.TryGetValue((BatchKind.Mesh, id), out var main)) refs.AddRange(main);
        if (_components.TryGetValue((BatchKind.SubMesh, id), out var sub)) refs.AddRange(sub);
        return refs.Count == 0 ? null : refs.OrderBy(reference => reference.Slot).ToArray();
    }

    public StyleRow? RowOf(BatchRef reference) =>
        _rows.TryGetValue(KeyOf(reference.Style, reference.Gender), out var row) ? row : null;

    public int HitsFor(BatchComponent component, string part, string? gender, Func<BatchRef, bool>? skip = null)
    {
        var filter = new StyleFilterState("", part ?? "", NormalizeGender(gender) ?? "");
        return component.Refs.Count(reference =>
            StyleFilter.MatchRef(reference, CategoryOf(reference), filter) &&
            (skip == null || !skip(reference)));
    }

    /// <summary>
    /// JS Number(raw) &gt;&gt;&gt; 0：先 trim，再按 double 解析、截断、模 2^32。
    /// 实现只有一份，在 `BatchReplace.ToId`（换法 / 计划 / 预览三家共用）：这里留个转发是因为
    /// Web 侧还有调用点，别为了改名去动它们的语义。
    /// </summary>
    public static uint ToId(string? raw) => BatchReplace.ToId(raw);

    // part 为空 = 不限部位（批量替换是独立功能，进来先看全部组件）
    /// <summary>从网格名里取序号：pants_523_wl_f → 523；取不到就排最后。</summary>
    public static int NumberOf(string? name)
    {
        if (string.IsNullOrEmpty(name)) return int.MaxValue;
        var parts = name.Split('_');
        for (var i = 1; i < parts.Length; i++)
        {
            if (int.TryParse(parts[i], out var value)) return value;
        }
        return int.MaxValue;
    }

    /// <summary>某引用所属样式的分类（Tops / Pants …），分类筛选和批量面板都要用。</summary>
    public string? CategoryOf(BatchRef reference) => RowOf(reference)?.Category;


    private static string? NormalizeGender(string? gender)
    {
        if (string.IsNullOrWhiteSpace(gender) ||
            string.Equals(gender, "ALL", StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.Equals(gender, "F", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(gender, "Female", StringComparison.OrdinalIgnoreCase))
            return "F";
        if (string.Equals(gender, "M", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(gender, "Male", StringComparison.OrdinalIgnoreCase))
            return "M";
        return gender;
    }

    private static string KeyOf(string style, string gender) => style + "|" + gender;


    internal static BatchScan Create(IEnumerable<StyleRow> rows, MeshCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(catalog);

        var refs = new List<BatchRef>();
        var rowsByKey = new Dictionary<string, StyleRow>(StringComparer.Ordinal);
        var components = new Dictionary<(BatchKind Kind, uint Id), List<BatchRef>>();

        foreach (var row in rows)
        {
            if (row is null) continue;
            var style = row.Style ?? "";
            var gender = row.Gender ?? "";
            rowsByKey.TryAdd(KeyOf(style, gender), row);
            if (row.Parts is null) continue;

            foreach (var (part, slots) in row.Parts)
            {
                if (slots is null || string.IsNullOrEmpty(part)) continue;
                foreach (var (kind, slot) in Slots)
                {
                    var id = ToId(slots[slot]);
                    if (id == 0) continue;

                    var reference = new BatchRef(style, gender, part, slot, id, kind);
                    refs.Add(reference);
                    if (!components.TryGetValue((kind, id), out var list))
                        components[(kind, id)] = list = new List<BatchRef>();
                    list.Add(reference);
                }
            }
        }

        return new BatchScan(refs.ToArray(), rowsByKey, components, catalog);
    }
}

public static class BatchReplace
{
    /// <summary>
    /// JS Number(raw) &gt;&gt;&gt; 0：先 trim，再按 double 解析、截断、模 2^32。
    /// 槽位里的 id 是**字符串**，凡是拿它做判断的地方（换法 / 计划 / 预览）都必须走这一份：
    /// 以前预览层自己又写了一遍，差一个 trim 或负数取模就会把同一格判成「填了」和「没填」两种。
    /// </summary>
    public static uint ToId(string? raw)
    {
        if (raw == null) return 0;
        var text = raw.Trim();
        if (text.Length == 0) return 0;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return 0;
        if (double.IsNaN(value) || double.IsInfinity(value)) return 0;

        const double modulus = 4294967296d;
        var truncated = Math.Truncate(value);
        var wrapped = truncated % modulus;
        if (wrapped < 0) wrapped += modulus;
        return (uint)wrapped;
    }

    public static BatchScan Scan(IEnumerable<StyleRow> rows, MeshCatalog catalog) =>
        BatchScan.Create(rows, catalog);

    /// <summary>
    /// 换成目标组件之后，这一部位 6 个槽位长什么样 —— **计算层唯一一份换法**。
    /// <para>
    /// 规则：0..3 里凡是取值等于 <paramref name="sourceId"/> 的槽写成 <paramref name="targetId"/>，
    /// 其余槽原样 —— **换主件不动子件、换子件不动主件**（主/子是不是同一件事由这一行自己的槽位说了算，
    /// 不按名字判：全表 1029 个网格里有 327 个既当过主件又当过子件）。
    /// </para>
    /// <para>
    /// 两个消费者都调这一份：写盘（<see cref="Plan"/> = 它与原值的差异）和 3D 预览
    /// （目标装备行直接用它的 0/2 格）。以前参数层自己写了一遍「无条件换 slot0」，于是出现
    /// 「换了主件、子件被丢」和「执行改的是子件、预览换的是主件」这类两套换法的症状。
    /// </para>
    /// </summary>
    public static string[] Resolve(PartSlots slots, uint sourceId, uint targetId)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var targetText = targetId.ToString(CultureInfo.InvariantCulture);
        var values = new string[6];
        for (var slot = 0; slot < values.Length; slot++)
            values[slot] = slots[slot] ?? "";
        for (var slot = 0; slot <= 3; slot++)
        {
            if (ToId(values[slot]) == sourceId)
                values[slot] = targetText;
        }
        return values;
    }

    /// <summary>
    /// 生成逐槽变更。锁定样式在这里再防御性跳过；调用方仍需保证不把锁定项传进来。
    /// 只写 uint 十进制 / ulong 十进制字符串，绝不写名称。
    /// </summary>
    public static BatchPlan Plan(
        IEnumerable<BatchPlanPick> picks,
        uint sourceId,
        uint targetId,
        Func<StyleRow, bool>? isLocked = null)
    {
        ArgumentNullException.ThrowIfNull(picks);
        var changes = new List<BatchSlotChange>();
        var lines = new List<BatchPlanLine>();
        var changedStyles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pick in picks)
        {
            var row = pick.Row;
            if (row is null || isLocked?.Invoke(row) == true) continue;
            if (string.IsNullOrEmpty(pick.Part) || !row.Parts.TryGetValue(pick.Part, out var slots))
                continue;

            var oldValues = new string[5];
            for (var slot = 0; slot < oldValues.Length; slot++)
                oldValues[slot] = slots[slot] ?? "";

            var finalValues = Resolve(slots, sourceId, targetId);   // 换法只有这一份（0..3 里等于原组件的换掉）
            if (pick.MaterialId != 0)
                finalValues[1] = pick.MaterialId.ToString(CultureInfo.InvariantCulture);
            if (pick.MaskDirty)
                finalValues[4] = pick.Mask.ToString(CultureInfo.InvariantCulture);

            var hasChange = false;
            for (var slot = 0; slot <= 3; slot++)
            {
                if (string.Equals(oldValues[slot], finalValues[slot], StringComparison.Ordinal)) continue;
                changes.Add(new BatchSlotChange(row, pick.Part, slot, oldValues[slot], finalValues[slot]));
                hasChange = true;
                if (ToId(oldValues[slot]) == sourceId)
                    lines.Add(new BatchPlanLine(row.Style, row.Gender, pick.Part, slot));
            }

            if (!string.Equals(oldValues[4], finalValues[4], StringComparison.Ordinal))
            {
                changes.Add(new BatchSlotChange(row, pick.Part, 4, oldValues[4], finalValues[4]));
                hasChange = true;
            }

            if (hasChange)
                changedStyles.Add(row.Style + "|" + row.Gender);
        }

        return new BatchPlan(
            changes.ToArray(),
            lines.ToArray(),
            changedStyles.Count,
            lines.Count,
            changes.Count > 0);
    }

    /// <summary>纯写入；锁定判断由 Workspace 调用方负责。</summary>
    public static int Apply(IEnumerable<BatchSlotChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var count = 0;
        foreach (var change in changes)
        {
            if (change?.Row is null || string.IsNullOrEmpty(change.Part)) continue;
            if (!change.Row.Parts.TryGetValue(change.Part, out var slots)) continue;
            if (change.Slot is < 0 or >= PartSlots.Count) continue;
            if (string.Equals(slots[change.Slot] ?? "", change.NewValue, StringComparison.Ordinal)) continue;

            slots[change.Slot] = change.NewValue;
            count++;
        }
        return count;
    }
}
