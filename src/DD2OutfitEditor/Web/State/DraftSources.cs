using System.Globalization;
using DD2OutfitEditor.Core;

namespace DD2OutfitEditor.Web;

/// <summary>网格草稿来源（<see cref="FileEditState"/> → MeshDoc 切片）；键 = 网格名。</summary>
public sealed class MeshDraftSource : IDraftSource
{
    private readonly FileEditState _fe;

    public MeshDraftSource(FileEditState fe) => _fe = fe;

    public DraftKind Kind => DraftKind.Mesh;

    /// <summary>有未保存草稿的网格名（<c>MeshGroupDraft.IsDirty</c>）。</summary>
    public IReadOnlyList<string> Keys() => _fe.DirtyMeshes();

    /// <summary>逐张保存（网格手术落盘）；失败的网格留在清单里并记日志。</summary>
    public int Save(IEnumerable<string> keys)
    {
        var done = 0;
        foreach (var key in keys)
        {
            var error = _fe.ApplyDraft(key);
            if (error == null)
            {
                done++;
                continue;
            }
            AppPaths.Log($"edit manager: save mesh draft {key} failed ({error})");
        }
        return done;
    }

    /// <summary>逐张丢弃草稿（回原始结构，步历史一起清）。</summary>
    public int Discard(IEnumerable<string> keys)
    {
        var done = 0;
        foreach (var key in keys)
        {
            if (!_fe.IsDirty(key)) continue;
            _fe.Discard(key);
            done++;
        }
        return done;
    }
}

/// <summary>样式草稿来源（<see cref="EditorContext"/> → StyleDoc 切片）；键 = 「样式|性别」。</summary>
public sealed class StyleDraftSource : IDraftSource
{
    private readonly EditorContext _ctx;

    public StyleDraftSource(EditorContext ctx) => _ctx = ctx;

    public DraftKind Kind => DraftKind.Style;

    /// <summary>有草稿的样式行键（<c>_working</c> ≠ <c>_applied</c>）。</summary>
    public IReadOnlyList<string> Keys() => _ctx.DraftStyleKeys();

    /// <summary>逐行保存草稿（写进已落盘那份 + 整份落盘 edits.json，一次提交）。</summary>
    public int Save(IEnumerable<string> keys) => _ctx.CommitStyleDraftRows(keys);

    /// <summary>逐行丢弃草稿（回到已落盘那份，不碰已落盘改动、不写盘）。</summary>
    public int Discard(IEnumerable<string> keys) => _ctx.CancelStyleDraftRows(keys);
}

/// <summary>NPC 草稿来源（<see cref="NpcPresetState"/> → NpcDoc 切片）；键 = NPC id 的十进制字符串。</summary>
public sealed class NpcDraftSource : IDraftSource
{
    private readonly NpcPresetState _preset;

    public NpcDraftSource(NpcPresetState preset) => _preset = preset;

    public DraftKind Kind => DraftKind.Npc;

    /// <summary>NPC id → 草稿键（唯一转换处；弹窗把选区 id 转键也走这里）。</summary>
    public static string KeyOf(uint id) => id.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseKey(string key, out uint id) =>
        uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out id);

    /// <summary>有未保存草稿的 NPC（槽位 / 头发 / 体型任一 <c>DraftIds</c>）。</summary>
    public IReadOnlyList<string> Keys() =>
        _preset.DraftIds.OrderBy(id => id).Select(KeyOf).ToList();

    /// <summary>逐 NPC 保存草稿（提交进已应用 + 落盘 npc-edits.json）；成功提交的计入。</summary>
    public int Save(IEnumerable<string> keys)
    {
        var done = 0;
        foreach (var key in keys)
            if (TryParseKey(key, out var id) && _preset.ApplyNpc(id)) done++;
        return done;
    }

    /// <summary>逐 NPC 丢弃草稿（回到已应用那份，不碰已应用、不写盘）。</summary>
    public int Discard(IEnumerable<string> keys)
    {
        var done = 0;
        foreach (var key in keys)
            if (TryParseKey(key, out var id) && _preset.CancelNpc(id)) done++;
        return done;
    }
}
