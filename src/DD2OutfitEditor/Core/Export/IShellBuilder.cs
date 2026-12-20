namespace DD2OutfitEditor.Core;

/// <summary>
/// 壳生成插座：把「拿模板壳 + 目标资源路径 → 一份新壳字节」包成一个可替换的实现。
///
/// 为什么要有：它背面挂 REE-Lib 的 RSZ 类型库，库与游戏对不上时历史上反复出过坏壳
/// （只改了头部路径、RSZ 里还指着捐赠者）。抽成插座之后，坏的那套可以整个换掉，
/// 测试也能拿假实现验调用链（不必挂着 49 MB 类型库）。
///
/// 失败必须抛，**不许返回原样模板**——那就是「头改了、RSZ 还指着捐赠者」的坏壳。
/// </summary>
public interface IShellBuilder
{
    /// <summary>类型库在不在；false 时调用方必须报错而不是出一个坏包。</summary>
    bool IsReady { get; }

    byte[] Rebuild(byte[] template, string payload);
}

/// <summary>
/// 默认实现：转手给现有的静态 <see cref="PfbBuilder"/>（全仓只此一处 new 它）。
/// 为什么不把逻辑搬进来：<see cref="PfbBuilder.ReadNames"/> / <see cref="PfbBuilder.ReadPayload"/> /
/// <see cref="PfbBuilder.LooksValid"/> / <see cref="PfbBuilder.ParsesSampleShell"/> 是诊断与测试入口，要继续静态可用；
/// 这里只包「能重打壳」这一件事，换实现时调用方一行都不用改。
/// </summary>
public sealed class RszShellBuilder : IShellBuilder
{
    public static readonly RszShellBuilder Instance = new();

    public bool IsReady => PfbBuilder.HasRszLibrary;

    public byte[] Rebuild(byte[] template, string payload) => PfbBuilder.Rebuild(template, payload);
}
