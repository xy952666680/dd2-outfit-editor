namespace DD2OutfitEditor.Core;

/// <summary>草稿来源种类：修改管理「编辑中」页三栏（网格 / 样式 / NPC）。</summary>
public enum DraftKind
{
    Mesh,
    Style,
    Npc,
}

/// <summary>
/// 「草稿只有一个入口」：三处草稿（网格分组草稿 / 样式行草稿 / NPC 草稿）各自实现一份，
/// 列出 / 保存 / 丢弃都经这个接口；调用方（修改管理「编辑中」页）只认这个接口，不认底层类型。
/// <para>
/// 只收**调用口径**，不合并数据：草稿仍住在各自切片（回退基准与落盘副作用不同，见 docs/architecture.md），
/// 每份实现的保存 / 丢弃各自调自己切片的按项命令。
/// </para>
/// 键的约定：网格 = 网格名；样式 = 「样式|性别」（<see cref="StyleRow"/> 的行键）；NPC = NPC id 的十进制字符串。
/// </summary>
public interface IDraftSource
{
    /// <summary>这个来源管哪种草稿。</summary>
    DraftKind Kind { get; }

    /// <summary>当前有未保存草稿的键（来源自己的稳定顺序）。</summary>
    IReadOnlyList<string> Keys();

    /// <summary>把给定的键「保存」进已落盘 / 已应用的那份；返回真的提交了几项（跳过不存在 / 锁定的）。</summary>
    int Save(IEnumerable<string> keys);

    /// <summary>丢弃给定的键的草稿（回到已落盘 / 已应用，不删已落盘改动）；返回真的丢了几个键的草稿。</summary>
    int Discard(IEnumerable<string> keys);
}
