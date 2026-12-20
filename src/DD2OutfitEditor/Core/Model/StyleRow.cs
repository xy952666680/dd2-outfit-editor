using System.Text.Json;
using System.Text.Json.Serialization;

namespace DD2OutfitEditor.Core;

/// <summary>一条样式记录；字段名与旧 /api/data 的 JSON 契约保持一致。</summary>
public sealed class StyleRow
{
    [JsonPropertyName("s")]
    public string Style { get; set; } = "";

    [JsonPropertyName("c")]
    public string Category { get; set; } = "";

    [JsonPropertyName("g")]
    public string Gender { get; set; } = "F";

    [JsonPropertyName("n")]
    public int Number { get; set; }

    [JsonPropertyName("i")]
    public string Item { get; set; } = "";

    [JsonPropertyName("p")]
    public Dictionary<string, PartSlots> Parts { get; set; } = new();

    [JsonPropertyName("x")]
    public Dictionary<string, string> Extra { get; set; } = new();

    // ---- 显示用（不序列化，不存任何数据）----
    // 探针给不出物品名时（{...} 里连 "item" 键都没有），列表统一退回样式 id。

    [JsonIgnore]
    public bool HasItem => !string.IsNullOrWhiteSpace(Item);

    /// <summary>列表里显示的主名：物品名优先，没有就样式 id。</summary>
    [JsonIgnore]
    public string DisplayName => HasItem ? Item : Style;

    /// <summary>带编号的主名，如 “[001] 防护铁板”。</summary>
    [JsonIgnore]
    public string DisplayText => $"[{Number:D3}] {DisplayName}";

    /// <summary>悬停提示：主名 + 样式 id。</summary>
    [JsonIgnore]
    public string DisplayTip =>
        HasItem && !string.Equals(Item, Style, StringComparison.Ordinal) ? $"{Item} · {Style}" : Style;
}

/// <summary>12 个有名字的部件槽；JSON 中仍写成固定顺序的字符串数组。</summary>
[JsonConverter(typeof(PartSlotsJsonConverter))]
public sealed class PartSlots
{
    public const int Count = 12;

    /// <summary>
    /// 这一槽算不算「空」：没写值、或写的是 `"0"`（「不穿」/「没这一件」的统一写法）。
    /// 网格槽 / 材质槽的清空判据只有这一处 —— `SetSlot` 与面板都调它，别再各自比字符串。
    /// </summary>
    public static bool IsEmpty(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() == "0";

    public string MeshId { get; set; } = "";
    public string SkinId { get; set; } = "";
    public string SubMeshId { get; set; } = "";
    public string SubSkinId { get; set; } = "";
    public string PartsEnable { get; set; } = "";
    public string SubPartsEnable { get; set; } = "";
    public string UseChain { get; set; } = "";
    public string UseGpuCloth { get; set; } = "";
    public string UseShellFur { get; set; } = "";
    public string SubUseChain { get; set; } = "";
    public string SubUseGpuCloth { get; set; } = "";
    public string SubUseShellFur { get; set; } = "";

    public string this[int slot]
    {
        get => slot switch
        {
            0 => MeshId,
            1 => SkinId,
            2 => SubMeshId,
            3 => SubSkinId,
            4 => PartsEnable,
            5 => SubPartsEnable,
            6 => UseChain,
            7 => UseGpuCloth,
            8 => UseShellFur,
            9 => SubUseChain,
            10 => SubUseGpuCloth,
            11 => SubUseShellFur,
            _ => throw new ArgumentOutOfRangeException(nameof(slot)),
        };
        set
        {
            switch (slot)
            {
                case 0: MeshId = value; break;
                case 1: SkinId = value; break;
                case 2: SubMeshId = value; break;
                case 3: SubSkinId = value; break;
                case 4: PartsEnable = value; break;
                case 5: SubPartsEnable = value; break;
                case 6: UseChain = value; break;
                case 7: UseGpuCloth = value; break;
                case 8: UseShellFur = value; break;
                case 9: SubUseChain = value; break;
                case 10: SubUseGpuCloth = value; break;
                case 11: SubUseShellFur = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(slot));
            }
        }
    }

    public string[] ToArray() =>
    [
        MeshId, SkinId, SubMeshId, SubSkinId, PartsEnable, SubPartsEnable,
        UseChain, UseGpuCloth, UseShellFur, SubUseChain, SubUseGpuCloth, SubUseShellFur,
    ];

    public static PartSlots FromArray(string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != Count)
            throw new ArgumentException($"Expected {Count} part slots.", nameof(values));

        return new PartSlots
        {
            MeshId = values[0] ?? "",
            SkinId = values[1] ?? "",
            SubMeshId = values[2] ?? "",
            SubSkinId = values[3] ?? "",
            PartsEnable = values[4] ?? "",
            SubPartsEnable = values[5] ?? "",
            UseChain = values[6] ?? "",
            UseGpuCloth = values[7] ?? "",
            UseShellFur = values[8] ?? "",
            SubUseChain = values[9] ?? "",
            SubUseGpuCloth = values[10] ?? "",
            SubUseShellFur = values[11] ?? "",
        };
    }
}

public sealed class PartSlotsJsonConverter : JsonConverter<PartSlots>
{
    public override PartSlots Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("PartSlots must be a 12-element string array.");

        var values = new string[PartSlots.Count];
        var count = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray) break;
            if (count >= PartSlots.Count)
                throw new JsonException("PartSlots has too many elements.");

            values[count++] = reader.TokenType == JsonTokenType.Null ? "" : reader.GetString() ?? "";
        }

        if (reader.TokenType != JsonTokenType.EndArray)
            throw new JsonException("PartSlots array was not terminated.");
        if (count != PartSlots.Count)
            throw new JsonException($"PartSlots must contain {PartSlots.Count} elements.");

        return PartSlots.FromArray(values);
    }

    public override void Write(Utf8JsonWriter writer, PartSlots value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        writer.WriteStartArray();
        foreach (var slot in value.ToArray())
            writer.WriteStringValue(slot);
        writer.WriteEndArray();
    }
}

public static class StyleSlotNames
{
    public static readonly string[] All =
    [
        "MeshID", "SkinID", "SubMeshID", "SubSkinID", "PartsEnable", "SubPartsEnable",
        "UseChain", "UseGpuCloth", "UseShellFur", "SubUseChain", "SubUseGpuCloth", "SubUseShellFur",
    ];
}

public static class StyleExtraKeys
{
    public const string PantsLgHideParts = "_PantsLgHideParts";
    public const string PantsWlHideParts = "_PantsWlHideParts";
    public const string HelmHideParts = "_HelmHideParts";
    public const string BtPartsKeep = "_BtPartsKeep";
    public const string FootPartsEnable = "_FootPartsEnable";
}
