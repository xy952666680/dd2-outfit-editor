namespace DD2OutfitEditor.Core;

/// <summary>草稿里的一条 submesh：取自源 submesh + 一组连通块（空 = 该 submesh 已被挪空、自动删掉）。</summary>
public sealed class MeshGroupDraftSubmesh
{
    public int Source { get; init; }
    public List<int> Components { get; init; } = [];
}

public sealed class MeshGroupDraftGroup
{
    public int Gid { get; set; }
    public bool IsNew { get; init; }
    public List<MeshGroupDraftSubmesh> Submeshes { get; init; } = [];
}

/// <summary>
/// 「文件修改」页的网格分组草稿（纯逻辑，可测）：从 <see cref="MeshTree"/> 起一份可变目标树，
/// 所有拖拽动作都落在这里（先缓存），点「应用」时 <see cref="ToPlan"/> 交给 <see cref="MeshGroupSurgery.Apply"/> 落盘。
/// <para>
/// 规则（用户口径）：组拖到组 = 合并；submesh / 连通块拖到组 = 换组（目标组里同源 submesh 已有就并进去）；
/// 连通块拖进新组 = 自动建 submesh；被拖空的 submesh 自动删除、空掉的旧组跟着删；
/// 组管理里新开的组（空组）也落盘：文件里会出现一个 0 条 submesh 的组（关掉 = 从草稿里删掉、落盘时消失）。
/// </para>
/// </summary>
public sealed class MeshGroupDraft
{
    private readonly MeshPlan _original;
    private readonly Dictionary<int, MeshTreeSubmesh> _sources;

    public MeshTree Tree { get; }
    public List<MeshGroupDraftGroup> Groups { get; } = [];

    public MeshGroupDraft(MeshTree tree)
    {
        Tree = tree;
        _sources = tree.Groups.SelectMany(g => g.Submeshes).ToDictionary(s => s.Index);
        foreach (var group in tree.Groups)
        {
            var subs = new List<MeshGroupDraftSubmesh>(group.Submeshes.Count);
            foreach (var sub in group.Submeshes)
                subs.Add(new MeshGroupDraftSubmesh
                {
                    Source = sub.Index,
                    Components = sub.Components.Select(c => c.Id).ToList(),
                });
            Groups.Add(new MeshGroupDraftGroup { Gid = group.Gid, Submeshes = subs });
        }
        _original = ToPlan();
    }

    public MeshTreeSubmesh? SourceOf(int source) => _sources.GetValueOrDefault(source);

    /// <summary>当前草稿的深拷贝（撤销 / 重做按步回退用）。</summary>
    public List<MeshGroupDraftGroup> Snapshot() => CloneGroups(Groups);

    /// <summary>把草稿整体换回某份快照（撤销 / 重做）。</summary>
    public void Restore(List<MeshGroupDraftGroup> snapshot)
    {
        Groups.Clear();
        Groups.AddRange(CloneGroups(snapshot));
    }

    private static List<MeshGroupDraftGroup> CloneGroups(List<MeshGroupDraftGroup> src) =>
        src.Select(g => new MeshGroupDraftGroup
        {
            Gid = g.Gid,
            IsNew = g.IsNew,
            Submeshes = g.Submeshes.Select(s => new MeshGroupDraftSubmesh
            {
                Source = s.Source,
                Components = [.. s.Components],
            }).ToList(),
        }).ToList();

    /// <summary>计划与原始树不同（有未应用的改动）。空组也进计划，所以「组管理里开了一个新组」就算改动（应用可点）。</summary>
    public bool IsDirty
    {
        get
        {
            var plan = ToPlan();
            if (plan.Groups.Count != _original.Groups.Count) return true;
            for (var i = 0; i < plan.Groups.Count; i++)
            {
                var a = plan.Groups[i];
                var b = _original.Groups[i];
                if (a.Gid != b.Gid || a.Submeshes.Count != b.Submeshes.Count) return true;
                for (var j = 0; j < a.Submeshes.Count; j++)
                {
                    var sa = a.Submeshes[j];
                    var sb = b.Submeshes[j];
                    if (sa.Source != sb.Source) return true;
                    if (sa.Components.Count != sb.Components.Count) return true;
                    for (var k = 0; k < sa.Components.Count; k++)
                        if (sa.Components[k] != sb.Components[k]) return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 当前草稿 → 落盘计划：空的 submesh 不进计划（自动删），**空组要留**——
    /// 组管理里「开启」的组（含新开的占位组）就是要在文件里存在一个 0 条 submesh 的组，
    /// 否则应用之后文件里没有这个 gid，编辑页也就列不出它。
    /// </summary>
    public MeshPlan ToPlan()
    {
        var groups = new List<MeshPlanGroup>();
        foreach (var group in Groups)
        {
            var subs = group.Submeshes
                .Where(s => s.Components.Count > 0)
                .Select(s => new MeshPlanSubmesh(s.Source, s.Components.OrderBy(c => c).ToArray()))
                .ToList();
            groups.Add(new MeshPlanGroup(group.Gid, subs));
        }
        return new MeshPlan(groups);
    }

    /// <summary>
    /// 组管理弹窗的一次「确定」：把改动一次算一步。
    /// <para>
    /// 规则：<c>Keep=false</c> = 关闭 / 删除该组，只允许空组（含 submesh 的组不能关）；
    /// <c>NewGid != OldGid</c> = 改组号（改名，部位名跟着查表变）；<c>addGids</c> = 新立的空组（gid 必须空闲）。
    /// 保留的组新组号要 0–63、互不相同、且不与未改动的组撞号；同批里互换组号（A→B、B→A）用两段改号处理。
    /// </para>
    /// </summary>
    public bool ApplyGroupEdits(IReadOnlyList<GroupEdit> edits, IReadOnlyList<int> addGids)
    {
        if (edits.Count == 0 && addGids.Count == 0) return false;
        if (addGids.Count == 0 && edits.All(e => e.Keep && e.NewGid == e.OldGid)) return false;   // 全是原样 = 没改

        var touched = new HashSet<int>();
        foreach (var e in edits)
        {
            if (!touched.Add(e.OldGid)) return false;                       // 同一个组被改两次
            if (!Groups.Any(g => g.Gid == e.OldGid)) return false;          // 原组不存在
            if (!e.Keep)
            {
                var src = Groups.First(g => g.Gid == e.OldGid);
                if (src.Submeshes.Count > 0) return false;                  // 含 submesh 不得关闭
            }
            else if (e.NewGid < 0 || e.NewGid > MeshGroupSurgery.MaxGid)
            {
                return false;
            }
        }

        var kept = edits.Where(e => e.Keep).ToList();
        var finalGids = new HashSet<int>(kept.Select(e => e.NewGid));
        if (finalGids.Count != kept.Count) return false;                    // 保留组之间撞号
        foreach (var gid in addGids)
        {
            if (gid < 0 || gid > MeshGroupSurgery.MaxGid) return false;
            if (!finalGids.Add(gid)) return false;                          // 新组与保留组 / 其他新组撞号
        }
        foreach (var g in Groups)
            if (!touched.Contains(g.Gid) && finalGids.Contains(g.Gid)) return false;   // 与未改动的组撞号

        var map = kept.ToDictionary(e => e.OldGid, e => e.NewGid);
        foreach (var e in edits.Where(e => !e.Keep))
            Groups.RemoveAll(g => g.Gid == e.OldGid);

        var pending = Groups.Where(g => map.ContainsKey(g.Gid)).Select(g => (Group: g, NewGid: map[g.Gid])).ToList();
        for (var i = 0; i < pending.Count; i++) pending[i].Group.Gid = -(i + 1);   // 先挪到哨兵号：支持同批互换
        foreach (var (group, newGid) in pending) group.Gid = newGid;

        // 新开的组按组号插进列表（插在最后一个 Gid ≤ 新号的组后面；没有就更到最前），不追加到末尾
        foreach (var gid in addGids)
        {
            var at = 0;
            for (var i = 0; i < Groups.Count; i++)
                if (Groups[i].Gid <= gid) at = i + 1;
            Groups.Insert(at, new MeshGroupDraftGroup { Gid = gid, IsNew = true });
        }
        return true;
    }

    /// <summary>组管理弹窗里的一行改动：Keep=false 删除空组；否则把 OldGid 改成 NewGid。</summary>
    public readonly record struct GroupEdit(int OldGid, int NewGid, bool Keep);

    /// <summary>本网格已占用之外的最小 gid（0–63）。</summary>
    public int NextFreeGid()
    {
        var used = new HashSet<int>(Groups.Select(g => g.Gid));
        for (var gid = 0; gid <= MeshGroupSurgery.MaxGid; gid++)
            if (!used.Contains(gid)) return gid;
        return -1;
    }

    /// <summary>在树末尾立一个空组当拖拽落点（返回 gid；-1 = 没有空号）。</summary>
    public int NewGroup()
    {
        var gid = NextFreeGid();
        if (gid < 0) return -1;
        Groups.Add(new MeshGroupDraftGroup { Gid = gid, IsNew = true });
        return gid;
    }

    /// <summary>组拖到组 = 合并（源组的 submesh 全并进目标组，源组删掉）。</summary>
    public bool MergeGroup(int fromGid, int toGid)
    {
        if (fromGid == toGid) return false;
        var from = Groups.FirstOrDefault(g => g.Gid == fromGid);
        var to = Groups.FirstOrDefault(g => g.Gid == toGid);
        if (from == null || to == null) return false;
        foreach (var sub in from.Submeshes)
            Absorb(to, sub);
        from.Submeshes.Clear();
        Groups.Remove(from);
        return true;
    }

    /// <summary>submesh 拖到组 = 换组（空掉的源 submesh 自动删；源组没东西了就删组）。</summary>
    public bool MoveSubmesh(int fromGid, int subIndex, int toGid)
    {
        if (fromGid == toGid) return false;
        var from = Groups.FirstOrDefault(g => g.Gid == fromGid);
        var to = Groups.FirstOrDefault(g => g.Gid == toGid);
        if (from == null || to == null || subIndex < 0 || subIndex >= from.Submeshes.Count) return false;
        var sub = from.Submeshes[subIndex];
        from.Submeshes.RemoveAt(subIndex);
        if (from.Submeshes.Count == 0 && !from.IsNew) Groups.Remove(from);
        Absorb(to, sub);
        return true;
    }

    /// <summary>
    /// 连通块拖到组 = 换组；目标组同源 submesh 已有就并进去，没有就自动建一条；
    /// 源 submesh 被拖空 → 自动删；源组空了（且不是本次新建的空组）→ 跟着删。
    /// </summary>
    public bool MoveComponent(int fromGid, int subIndex, int componentId, int toGid)
    {
        if (fromGid == toGid) return false;
        var from = Groups.FirstOrDefault(g => g.Gid == fromGid);
        var to = Groups.FirstOrDefault(g => g.Gid == toGid);
        if (from == null || to == null || subIndex < 0 || subIndex >= from.Submeshes.Count) return false;
        var sub = from.Submeshes[subIndex];
        if (!sub.Components.Remove(componentId)) return false;
        if (sub.Components.Count == 0) from.Submeshes.RemoveAt(subIndex);
        if (from.Submeshes.Count == 0 && !from.IsNew) Groups.Remove(from);
        Absorb(to, new MeshGroupDraftSubmesh { Source = sub.Source, Components = [componentId] });
        return true;
    }

    /// <summary>
    /// 多选一起拖：一批连通块一起挪进目标组（高亮选区一次性拖动）。
    /// 已经在目标组里的、找不到的跳过；挪空的源 submesh 自动删、空掉的旧组跟着删；
    /// 一条都没挪动返回 false（不算一步）。
    /// </summary>
    public bool MoveComponents(IReadOnlyList<(int FromGid, int Source, int Comp)> comps, int toGid)
    {
        if (comps.Count == 0) return false;
        var to = Groups.FirstOrDefault(g => g.Gid == toGid);
        if (to == null) return false;
        var moved = 0;
        foreach (var (fromGid, source, comp) in comps)
        {
            if (fromGid == toGid) continue;
            var from = Groups.FirstOrDefault(g => g.Gid == fromGid);
            if (from == null) continue;
            var sub = from.Submeshes.FirstOrDefault(s => s.Source == source);
            if (sub == null || !sub.Components.Remove(comp)) continue;
            if (sub.Components.Count == 0) from.Submeshes.Remove(sub);
            if (from.Submeshes.Count == 0 && !from.IsNew) Groups.Remove(from);
            Absorb(to, new MeshGroupDraftSubmesh { Source = source, Components = [comp] });
            moved++;
        }
        return moved > 0;
    }

    /// <summary>把一条（来自别的组的）submesh 并进目标组：同源 submesh 已存在就拼连通块，否则追加一条。</summary>
    private static void Absorb(MeshGroupDraftGroup to, MeshGroupDraftSubmesh sub)
    {
        var existing = to.Submeshes.FirstOrDefault(s => s.Source == sub.Source);
        if (existing == null)
        {
            to.Submeshes.Add(new MeshGroupDraftSubmesh
            {
                Source = sub.Source,
                Components = sub.Components.OrderBy(c => c).ToList(),
            });
            return;
        }
        existing.Components.AddRange(sub.Components.Where(c => !existing.Components.Contains(c)));
        existing.Components.Sort();
    }
}
