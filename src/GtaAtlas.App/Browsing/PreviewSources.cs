using System.Text.Json;
using GtaAtlas.Data;
using GtaAtlas.Render;

namespace GtaAtlas.App.Browsing;

/// <summary>Maps indexed assets to what the 3D renderer needs to show them.</summary>
public static class PreviewSources
{
    /// <summary>Kinds that can be previewed.</summary>
    public static bool Supports(string kind) => kind is AssetKind.Prop or AssetKind.Vehicle or AssetKind.Ped or AssetKind.Clothing
        or AssetKind.Anim or AssetKind.AnimDict or AssetKind.Mlo or AssetKind.Ymap;

    /// <summary>Whether <see cref="For"/> needs the full <see cref="AssetDetail"/>, not just the summary.</summary>
    public static bool NeedsDetail(string kind) => kind is AssetKind.Clothing or AssetKind.Ymap;

    /// <summary>Null when the kind has no preview or the detail lacks what it takes. A dictionary has no preview of its own (its clips do).</summary>
    public static PreviewSource? For(AssetSummary a, AssetDetail? detail = null) => a.Kind switch
    {
        AssetKind.Prop => new PropSource(a.Hash),
        AssetKind.Vehicle => new VehicleSource(a.Name),
        AssetKind.Ped => new PedSource(a.Name),
        AssetKind.Mlo => new MloSource(a.Hash),
        AssetKind.Anim when AssetText.AnimDictOf(a) is { } dict => new ClipSource(dict, a.Name),
        AssetKind.Clothing when detail?.Data is { } data => Clothing(data),
        // Later packs override earlier ones: the last source is the file the game uses.
        AssetKind.Ymap when detail?.Sources is [.., var last] => new YmapSource(last.Path),
        _ => null,
    };

    /// <summary>What a thumbnail shows: clothes without the ped, and a dictionary's first clip.</summary>
    public static PreviewSource? ForThumbnail(AssetQueries queries, ThumbKey key)
    {
        if (queries.Find(key.Kind, key.Key) is not { } asset)
            return null;
        if (asset.Kind == AssetKind.AnimDict)
            asset = queries.Search(new SearchQuery { Kind = AssetKind.Anim, ParentId = asset.Id, Limit = 1 }).Items.FirstOrDefault() ?? asset;
        return For(asset, NeedsDetail(asset.Kind) ? queries.Get(asset.Id) : null) is var source && source is ClothingSource clothing
            ? clothing with { Worn = false }
            : source;
    }

    private static ClothingSource? Clothing(string data)
    {
        using var doc = JsonDocument.Parse(data);
        var e = doc.RootElement;
        return e.TryGetProperty("ped", out var ped) && e.TryGetProperty("collection", out var collection)
                && e.TryGetProperty("slot", out var slot) && e.TryGetProperty("localDrawable", out var drawable)
            ? new ClothingSource(ped.GetString()!, collection.GetString()!, e.TryGetProperty("prop", out var prop) && prop.GetBoolean(),
                slot.GetInt32(), drawable.GetInt32())
            : null;
    }
}
