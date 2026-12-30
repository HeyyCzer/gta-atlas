using GtaAtlas.App.Browsing;
using GtaAtlas.Data;
using GtaAtlas.Render;

namespace GtaAtlas.Tests.App;

public sealed class PreviewSourcesTests : IDisposable
{
    private const string Shirt = """{"ped":"mp_m_freemode_01","prop":false,"slot":11,"drawable":276,"localDrawable":4,"collection":"mp_m_freemode_01_mp_m_x"}""";

    private readonly TempDir _dir = new();
    private readonly AssetQueries _queries;

    public PreviewSourcesTests()
    {
        var db = AtlasDb.Open(_dir.Sub("atlas.db"));
        IndexWriter.Rebuild(db, [new(DlcNames.Base, 0), new("patch", 1)],
        [
            Asset(AssetKind.Clothing, "c/11/276/m", "C/11/276/M") with { Data = Shirt },
            Asset(AssetKind.AnimDict, "dance@a", "dance@a"),
            Asset(AssetKind.Anim, "dance@a/idle", "idle") with { Parent = (AssetKind.AnimDict, "dance@a") },
            Asset(AssetKind.AnimDict, "empty@", "empty@"),
            Asset(AssetKind.Ymap, "map", "map") with { Sources = [new(DlcNames.Base, "x64a.rpf\\map.ymap"), new("patch", "patch.rpf\\map.ymap")] },
            Asset("weapon", "w", "w"),
        ]);
        _queries = new AssetQueries(db);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    private static AssetInput Asset(string kind, string key, string name) => new()
    {
        Kind = kind, Key = key, Name = name, Hash = 1, Dlc = DlcNames.Base, Sources = [new(DlcNames.Base, "f")],
    };

    private PreviewSource? For(string kind, string key)
    {
        var asset = _queries.Find(kind, key)!;
        return PreviewSources.For(asset, PreviewSources.NeedsDetail(kind) ? _queries.Get(asset.Id) : null);
    }

    [Fact]
    public void Clothes_use_the_index_within_their_collection()
    {
        Assert.Equal(new ClothingSource("mp_m_freemode_01", "mp_m_freemode_01_mp_m_x", false, 11, 4), For(AssetKind.Clothing, "c/11/276/m"));
        Assert.Null(PreviewSources.For(_queries.Find(AssetKind.Clothing, "c/11/276/m")!));
    }

    [Fact]
    public void Map_files_come_from_the_last_pack() => Assert.Equal(new YmapSource("patch.rpf\\map.ymap"), For(AssetKind.Ymap, "map"));

    [Fact]
    public void Clips_need_their_dictionary_and_dictionaries_have_no_preview()
    {
        Assert.Equal(new ClipSource("dance@a", "idle"), For(AssetKind.Anim, "dance@a/idle"));
        Assert.Null(For(AssetKind.AnimDict, "dance@a"));
        Assert.Null(For("weapon", "w"));
    }

    [Fact]
    public void Thumbnails_show_clothes_alone_and_the_first_clip_of_a_dictionary()
    {
        Assert.False(((ClothingSource)Thumbnail(AssetKind.Clothing, "c/11/276/m")!).Worn);
        Assert.Equal(new ClipSource("dance@a", "idle"), Thumbnail(AssetKind.AnimDict, "dance@a"));
        Assert.Null(Thumbnail(AssetKind.AnimDict, "empty@"));
        Assert.Null(Thumbnail(AssetKind.Prop, "not indexed anymore"));

        PreviewSource? Thumbnail(string kind, string key) => PreviewSources.ForThumbnail(_queries, new ThumbKey(kind, 1, key));
    }
}
