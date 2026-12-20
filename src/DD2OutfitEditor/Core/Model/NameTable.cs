using System.Globalization;

namespace DD2OutfitEditor.Core;

/// <summary>
/// 资源 id（32 位哈希）→ 名字的唯一实现。
/// 样式表槽位里存的是 id 字符串，凡是要拿网格名 / 材质表名去比、去取候选的地方都必须过这张表；
/// 以前 <see cref="WorkspaceState"/> 里有一份，<see cref="MeshMaterials"/> 要再建一份时就该走这里。
/// </summary>
public static class NameTable
{
    public static Dictionary<string, string> Build(StylesBuilder.DataPayload? payload)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (payload?.res == null) return names;

        foreach (var item in payload.res)
        {
            if (item is null || item.Length < 2 || item[0] is not string name || string.IsNullOrWhiteSpace(name))
                continue;

            try
            {
                var hash = Convert.ToUInt32(item[1], CultureInfo.InvariantCulture);
                names[hash.ToString(CultureInfo.InvariantCulture)] = name;
            }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
            {
            }
        }

        return names;
    }
}
