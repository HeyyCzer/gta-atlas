using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GtaAtlas.Data;

namespace GtaAtlas.App.Browsing;

public sealed record DetailField(string Label, string Value);

/// <summary>How assets read on cards and in the detail panel.</summary>
public static partial class AssetText
{
    private static readonly Dictionary<string, string> KindTitles = new()
    {
        [AssetKind.Prop] = "Prop",
        [AssetKind.Vehicle] = "Vehicle",
        [AssetKind.Ped] = "Ped",
        [AssetKind.Clothing] = "Clothing",
        [AssetKind.Anim] = "Animation",
        [AssetKind.AnimDict] = "Anim dict",
        [AssetKind.Mlo] = "MLO",
        [AssetKind.Ymap] = "YMAP",
    };

    public static string KindTitle(string kind) => KindTitles.GetValueOrDefault(kind, kind);

    /// <summary>Dictionary a clip lives in (from its "dict/clip" key); null for other kinds.</summary>
    public static string? AnimDictOf(AssetSummary a)
    {
        if (a.Kind != AssetKind.Anim)
            return null;
        var slash = a.Key.LastIndexOf('/');
        return slash > 0 ? a.Key[..slash] : null;
    }

    /// <summary>Second line of a card: the readable name, or for a clip the dictionary it lives in.</summary>
    public static string? Subtitle(AssetSummary a) => string.IsNullOrEmpty(a.DisplayName) ? AnimDictOf(a) : a.DisplayName;

    /// <summary>What Ctrl+C copies: the name scripts use (a clip needs its dictionary too).</summary>
    public static string CopyText(AssetSummary a) => AnimDictOf(a) is { } dict ? $"{dict} {a.Name}" : a.Name;

    /// <summary>Readable names for data keys that splitting the camelCase doesn't explain.</summary>
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["ytyp"] = "YTYP",
        ["assetType"] = "Model type",
        ["drawableDict"] = "Drawable dict",
        ["textureDict"] = "Texture dict",
        ["clipDict"] = "Clip dict",
        ["physicsDict"] = "Physics dict",
        ["bbMin"] = "Bounds min",
        ["bbMax"] = "Bounds max",
        ["bsRadius"] = "Radius",
        ["lodDist"] = "LOD distance",
        ["txdName"] = "Texture dict",
        ["handlingId"] = "Handling",
        ["vehicleClass"] = "Class",
        ["rawClass"] = "Class (raw)",
        ["rawType"] = "Type (raw)",
        ["rawPedType"] = "Type (raw)",
        ["pedType"] = "Type",
        ["propsName"] = "Props file",
        ["clipDictionaryName"] = "Clip dict",
        ["movementClipSet"] = "Movement clipset",
        ["expressionSetName"] = "Expression set",
        ["facialClipsetGroupName"] = "Facial clipsets",
        ["slotName"] = "Slot name",
        ["localDrawable"] = "Drawable in pack",
        ["entitiesMin"] = "Entities min",
        ["entitiesMax"] = "Entities max",
        ["mloInstances"] = "Interiors",
        ["carGens"] = "Car generators",
        ["entitySets"] = "Entity sets",
    };

    /// <summary>Flattens the kind-specific JSON into label/value rows, leaving out what holds nothing (null, "", [], zero bounds).</summary>
    public static IReadOnlyList<DetailField> DataFields(string? json)
    {
        var fields = new List<DetailField>();
        if (string.IsNullOrWhiteSpace(json))
            return fields;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return [new DetailField("Data", Format(root))];

        if (Vector(root, "bbMin") is { } min && Vector(root, "bbMax") is { } max)
        {
            var size = max.Zip(min, (b, a) => b - a).ToArray();
            if (size.Any(s => s > 0))
                fields.Add(new DetailField("Size", string.Join(" × ", size.Select(s => s.ToString("0.##", CultureInfo.InvariantCulture))) + " m"));
        }
        foreach (var prop in root.EnumerateObject())
            Flatten(prop.Name, prop.Value, fields);
        return fields;
    }

    /// <summary>A [x, y, z] property; null if missing or malformed.</summary>
    public static float[]? Vector(JsonElement data, string name) =>
        data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 3
            ? v.EnumerateArray().Select(e => e.GetSingle()).ToArray()
            : null;

    private static string Label(string key) => Labels.TryGetValue(key, out var label) ? label : Humanize(key);

    /// <summary>"timeFlags" → "Time flags".</summary>
    private static string Humanize(string key)
    {
        var words = CamelWord().Replace(key, " $1").Trim().ToLowerInvariant();
        return words.Length == 0 ? key : char.ToUpperInvariant(words[0]) + words[1..];
    }

    [GeneratedRegex("(?<=[a-z0-9])([A-Z])")]
    private static partial Regex CamelWord();

    private static void Flatten(string key, JsonElement value, List<DetailField> fields)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return;
            case JsonValueKind.String when value.GetString() is null or "" or "null":
                return;
            case JsonValueKind.Array when value.GetArrayLength() == 0:
                return;
            case JsonValueKind.Array when key is "bbMin" or "bbMax" && value.EnumerateArray().All(e => e.GetSingle() == 0):
                return; // MLO archetypes carry no bounds
            case JsonValueKind.Object:
                foreach (var prop in value.EnumerateObject())
                    Flatten(prop.Name, prop.Value, fields);
                return;
            case JsonValueKind.Array when key == "textures":
                foreach (var texture in value.EnumerateArray())
                    fields.Add(new DetailField($"Texture {fields.Count(f => f.Label.StartsWith("Texture ", StringComparison.Ordinal))}", TextureName(texture) ?? "—"));
                return;
            case JsonValueKind.Array when value.EnumerateArray().Any(e => e.ValueKind is JsonValueKind.Object or JsonValueKind.Array):
                var i = 0;
                foreach (var item in value.EnumerateArray())
                    fields.Add(new DetailField($"{Label(key)} {i++}", Format(item)));
                return;
            default:
                fields.Add(new DetailField(Label(key), key == "duration" ? Format(value) + " s" : Format(value)));
                return;
        }
    }

    /// <summary>Shop name of a clothing texture, else the developers' comment.</summary>
    private static string? TextureName(JsonElement texture) =>
        Text(texture, "name") ?? Text(texture, "devName");

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Names of a clothing item's textures, in order; null where the game has none.</summary>
    public static IReadOnlyList<string?> ClothingTextures(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("textures", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(TextureName).ToList()
            : [];
    }

    private static string Format(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.TryGetInt64(out var l)
            ? l.ToString(CultureInfo.InvariantCulture)
            : value.GetDouble().ToString("0.###", CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Format)),
        JsonValueKind.Object => string.Join(", ", value.EnumerateObject()
            .Where(p => p.Value.ValueKind != JsonValueKind.Null)
            .Select(p => $"{p.Name}: {Format(p.Value)}")),
        _ => "",
    };
}
