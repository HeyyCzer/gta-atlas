namespace GtaAtlas.Render
{
    /// <summary>What to show in a <see cref="ModelViewport"/> or a thumbnail; one record per kind of asset.</summary>
    public abstract record PreviewSource;

    /// <summary>A prop, by archetype hash.</summary>
    public sealed record PropSource(uint Hash) : PreviewSource;

    /// <summary>A vehicle, by model name.</summary>
    public sealed record VehicleSource(string Name) : PreviewSource;

    /// <summary>A ped in its default outfit, idling.</summary>
    public sealed record PedSource(string Name) : PreviewSource;

    /// <summary>
    /// A freemode clothing drawable: <paramref name="Collection"/> is the .ymt stem (mp_m_freemode_01_mp_m_2023_02),
    /// <paramref name="Drawable"/> the index within it. <paramref name="Worn"/> puts it on the ped; otherwise it's shown alone.
    /// </summary>
    public sealed record ClothingSource(string Ped, string Collection, bool Prop, int Slot, int Drawable, int Texture = 0, bool Worn = true)
        : PreviewSource;

    /// <summary>A clip playing on a ped; without <paramref name="Ped"/> one that fits the clip's skeleton is picked.</summary>
    public sealed record ClipSource(string Dict, string Clip, string Ped = null) : PreviewSource;

    /// <summary>An MLO interior, by archetype hash.</summary>
    public sealed record MloSource(uint Hash) : PreviewSource;

    /// <summary>The entities of one .ymap, by its path inside the game folder.</summary>
    public sealed record YmapSource(string Path) : PreviewSource;
}
