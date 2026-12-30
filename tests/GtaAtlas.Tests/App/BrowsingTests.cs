using GtaAtlas.App.Browsing;
using GtaAtlas.Data;

namespace GtaAtlas.Tests.App;

public sealed class BrowseStateTests
{
    [Fact]
    public void Category_sets_kind_and_its_own_tags()
    {
        var q = new BrowseState().WithCategory(Category.Ipls).ToQuery();

        Assert.Equal(AssetKind.Ymap, q.Kind);
        Assert.Equal(["ipl"], q.Tags);
        Assert.Null(q.Text);
    }

    [Fact]
    public void Gender_applies_only_to_clothes()
    {
        var clothes = new BrowseState().WithCategory(Category.Clothes) with { Gender = Gender.Female };
        Assert.Equal(["Female"], clothes.ToQuery().Tags);

        var props = clothes.WithCategory(Category.Props);
        Assert.Equal(Gender.Any, props.Gender);
        Assert.Empty(props.ToQuery().Tags);
    }

    [Fact]
    public void Chips_toggle_and_reset_on_category_change()
    {
        var s = new BrowseState().WithCategory(Category.Vehicles).ToggleTag("Grotti").ToggleTag("Super");
        Assert.Equal(["Grotti", "Super"], s.ToQuery().Tags);

        s = s.ToggleTag("Grotti");
        Assert.Equal(["Super"], s.ToQuery().Tags);
        Assert.Empty(s.WithCategory(Category.Peds).Tags);
    }

    [Fact]
    public void Keeps_text_and_dlc_across_categories()
    {
        var s = new BrowseState { Text = "  bench ", Dlc = "mp2026_01" }.WithCategory(Category.All);
        var q = s.ToQuery(offset: 200, limit: 50);

        Assert.Equal("bench", q.Text);
        Assert.Equal("mp2026_01", q.Dlc);
        Assert.Null(q.Kind);
        Assert.Equal((200, 50), (q.Offset, q.Limit));
    }

    [Fact]
    public void Favorites_filter_stays_within_category_and_resets_on_switch()
    {
        var s = new BrowseState().WithCategory(Category.Clothes) with { FavoritesOnly = true };
        var q = s.ToQuery();
        Assert.True(q.FavoritesOnly);
        Assert.Equal(AssetKind.Clothing, q.Kind);

        Assert.False(s.WithCategory(Category.Props).ToQuery().FavoritesOnly);
    }
}

public sealed class ResultPagerTests
{
    private static readonly List<AssetSummary> Items =
        Enumerable.Range(0, 95).Select(i => new AssetSummary(i + 1, AssetKind.Prop, $"p{i:000}", $"p{i:000}", (uint)i, null, "base")).ToList();

    private readonly List<(int Offset, int Limit)> _calls = [];

    private SearchResult Search(SearchQuery q)
    {
        _calls.Add((q.Offset, q.Limit));
        return new SearchResult(Items.Skip(q.Offset).Take(q.Limit).ToList(), Items.Count);
    }

    [Fact]
    public void Loads_first_page_with_total()
    {
        var pager = ResultPager.Load(Search, new SearchQuery(), pageSize: 10);

        Assert.Equal(95, pager.Total);
        Assert.Equal([(0, 10)], _calls);
        Assert.Equal("p009", pager[9]!.Name);
        Assert.Single(_calls);
    }

    [Fact]
    public void Fetches_pages_on_demand_and_bounds_checks()
    {
        var pager = ResultPager.Load(Search, new SearchQuery(), pageSize: 10);

        Assert.Equal("p094", pager[94]!.Name);
        Assert.Equal((90, 10), _calls[^1]);
        Assert.Null(pager[95]);
        Assert.Null(pager[-1]);
        Assert.Equal(2, _calls.Count);
    }

    [Fact]
    public void Evicts_least_recently_used_pages()
    {
        var pager = ResultPager.Load(Search, new SearchQuery(), pageSize: 10, maxPages: 2);

        _ = pager[15]; // pages 0,1
        _ = pager[3];  // touch 0
        _ = pager[25]; // evicts 1
        Assert.Equal(2, pager.LoadedPages);

        _calls.Clear();
        _ = pager[3];
        Assert.Empty(_calls);
        _ = pager[15];
        Assert.Equal([(10, 10)], _calls);
    }

    [Fact]
    public void Finds_loaded_asset_position()
    {
        var pager = ResultPager.Load(Search, new SearchQuery(), pageSize: 10);
        Assert.Equal(4, pager.IndexOf(5));
        Assert.Equal(-1, pager.IndexOf(50)); // not loaded yet
    }

    [Fact]
    public void Keeps_query_filters_on_every_page()
    {
        SearchQuery? last = null;
        var pager = ResultPager.Load(q => { last = q; return Search(q); }, new SearchQuery { Kind = AssetKind.Prop, Text = "x" }, pageSize: 10);
        _ = pager[42];

        Assert.Equal(AssetKind.Prop, last!.Kind);
        Assert.Equal("x", last.Text);
        Assert.Equal(40, last.Offset);
    }
}

public sealed class AssetTextTests
{
    private static AssetSummary Summary(string kind, string key, string name, string? display = null) => new(1, kind, key, name, 1, display, "base");

    [Fact]
    public void Clip_subtitle_and_copy_include_dictionary()
    {
        var clip = Summary(AssetKind.Anim, "amb@world_human_seat/idle_a", "idle_a");

        Assert.Equal("amb@world_human_seat", AssetText.Subtitle(clip));
        Assert.Equal("amb@world_human_seat idle_a", AssetText.CopyText(clip));
    }

    [Fact]
    public void Display_name_is_the_subtitle()
    {
        var car = Summary(AssetKind.Vehicle, "velenogt", "velenogt", "Veleno GT");
        Assert.Equal("Veleno GT", AssetText.Subtitle(car));
        Assert.Equal("velenogt", AssetText.CopyText(car));
        Assert.Null(AssetText.Subtitle(Summary(AssetKind.Prop, "bench", "bench")));
    }

    [Fact]
    public void Data_reads_as_labelled_rows_without_empty_ones()
    {
        var fields = AssetText.DataFields(
            """{"make":"Grotti","timeFlags":2,"lodDist":12.5,"flags":null,"name":"","rooms":[],"bbMin":[-1,-2.25,0],"bbMax":[1,2.25,1],"duration":1.5}""");

        Assert.Equal(
        [
            new DetailField("Size", "2 × 4.5 × 1 m"),
            new DetailField("Make", "Grotti"),
            new DetailField("Time flags", "2"),
            new DetailField("LOD distance", "12.5"),
            new DetailField("Bounds min", "-1, -2.25, 0"),
            new DetailField("Bounds max", "1, 2.25, 1"),
            new DetailField("Duration", "1.5 s"),
        ], fields);
        Assert.Empty(AssetText.DataFields("""{"bbMin":[0,0,0],"bbMax":[0,0,0],"propsName":"null"}"""));
    }

    [Fact]
    public void Clothing_textures_show_shop_name_or_dev_name()
    {
        const string json = """{"textures":[{"texture":0,"name":"Red","label":"L"},{"texture":1,"devName":"Outfit"},{"texture":2}]}""";

        Assert.Equal(["Red", "Outfit", null], AssetText.ClothingTextures(json));
        Assert.Equal([new DetailField("Texture 0", "Red"), new DetailField("Texture 1", "Outfit"), new DetailField("Texture 2", "—")], AssetText.DataFields(json));
    }

    [Fact]
    public void No_data_no_fields() => Assert.Empty(AssetText.DataFields(null));
}

public sealed class ScriptSnippetTests
{
    private static AssetSummary Asset(string kind, string key, string name, uint hash = 1) => new(1, kind, key, name, hash, null, "base");

    [Fact]
    public void Clip_loads_its_dictionary_and_plays()
    {
        var lua = ScriptSnippets.Lua(Asset(AssetKind.Anim, "amb@seat/idle_a", "idle_a"));

        Assert.StartsWith("local dict = 'amb@seat'\nRequestAnimDict(dict)\n", lua);
        Assert.Contains("TaskPlayAnim(PlayerPedId(), dict, 'idle_a',", lua);
    }

    [Fact]
    public void Clothing_uses_the_component_or_prop_native_with_the_texture()
    {
        var item = Asset(AssetKind.Clothing, "c/6/138/f", "C/6/138/F");

        Assert.Equal("SetPedComponentVariation(PlayerPedId(), 6, 138, 2, 0)", ScriptSnippets.Lua(item, """{"prop":false,"slot":6,"drawable":138}""", 2));
        Assert.Equal("SetPedPropIndex(PlayerPedId(), 0, 7, 0, true)", ScriptSnippets.Lua(item, """{"prop":true,"slot":0,"drawable":7}"""));
        Assert.Null(ScriptSnippets.Lua(item));
    }

    [Fact]
    public void Models_known_only_by_hash_use_the_number()
    {
        Assert.Contains("local model = `prop_bench`", ScriptSnippets.Lua(Asset(AssetKind.Prop, "prop_bench", "prop_bench")));
        Assert.Contains("local model = 0x0000ABCD", ScriptSnippets.Lua(Asset(AssetKind.Prop, "0x0000abcd", "0x0000ABCD", 0xABCD)));
        Assert.Equal("RequestIpl('bh1_16_refurb')", ScriptSnippets.Lua(Asset(AssetKind.Ymap, "bh1_16_refurb", "bh1_16_refurb")));
        Assert.Null(ScriptSnippets.Lua(Asset(AssetKind.Mlo, "v_x", "v_x")));
    }
}

public sealed class DlcTableTests
{
    private static DlcSummary Dlc(int order, string name, int props) =>
        new(order, name, order, null, null, new Dictionary<string, int> { [AssetKind.Prop] = props });

    private static readonly List<DlcSummary> Dlcs = [Dlc(0, "base", 100), Dlc(1, "mpbeach", 5), Dlc(2, "mpheist", 5)];

    [Fact]
    public void Default_is_newest_first() =>
        Assert.Equal(["mpheist", "mpbeach", "base"], DlcTable.Sort(Dlcs, DlcTable.DefaultColumn, DlcTable.DefaultDescending).Select(d => d.Name));

    [Fact]
    public void Sorts_by_count_with_newest_breaking_ties()
    {
        var props = DlcTable.Columns.ToList().FindIndex(c => c.Title == "Props");
        Assert.Equal(["base", "mpheist", "mpbeach"], DlcTable.Sort(Dlcs, props, true).Select(d => d.Name));
    }

    [Fact]
    public void Toggle_flips_same_column_and_picks_natural_direction_for_new_one()
    {
        Assert.Equal((0, false), DlcTable.Toggle(0, true, 0));
        Assert.Equal((1, false), DlcTable.Toggle(0, true, 1)); // text: A→Z
        Assert.Equal((2, true), DlcTable.Toggle(1, false, 2)); // numbers: biggest first
    }
}

public sealed class ScrollAnimatorTests
{
    [Fact]
    public void Eases_toward_target_and_settles_exactly()
    {
        var a = new GtaAtlas.App.Motion.ScrollAnimator();
        a.ScrollTo(1000);

        Assert.True(a.Step(16));
        Assert.InRange(a.Position, 200, 300); // ~24% of the way per frame
        for (var i = 0; i < 100 && a.Step(16); i++)
        {
        }
        Assert.Equal(1000, a.Position);
        Assert.False(a.Step(16));
    }

    [Fact]
    public void Same_motion_regardless_of_frame_rate()
    {
        var fast = new GtaAtlas.App.Motion.ScrollAnimator();
        var slow = new GtaAtlas.App.Motion.ScrollAnimator();
        fast.ScrollTo(1000);
        slow.ScrollTo(1000);

        for (var i = 0; i < 4; i++)
            fast.Step(8);
        slow.Step(32);

        Assert.Equal(slow.Position, fast.Position, 3);
    }

    [Fact]
    public void Retargeting_keeps_current_position()
    {
        var a = new GtaAtlas.App.Motion.ScrollAnimator();
        a.ScrollTo(100);
        a.Step(16);
        var mid = a.Position;
        a.ScrollTo(500);

        Assert.Equal(mid, a.Position);
        a.Jump(42);
        Assert.Equal((42d, 42d), (a.Position, a.Target));
        Assert.False(a.IsAnimating);
    }
}
