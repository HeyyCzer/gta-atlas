using System.Diagnostics;
using System.Drawing;
using CodeWalker.GameFiles;
using GtaAtlas.Core;
using GtaAtlas.Core.Game;
using GtaAtlas.Render;

namespace GtaAtlas.Tests.Render;

/// <summary>Loads and draws one of everything that isn't a plain model, from the real game files.</summary>
[Collection(GameCollection.Name)]
public class PreviewRenderTests(ITestOutputHelper output)
{
    private const string Male = "mp_m_freemode_01";

    [Fact]
    public async Task Draws_peds_clothes_clips_interiors_and_maps()
    {
        var game = TestEnv.RequireGame();
        using var dir = new TempDir();
        var session = GameSession.Open(dir.ToAppPaths(), new AtlasSettings { GameFolder = game.Folder });
        using var assets = GameAssets.Start(session.Install);
        await assets.Ready.WaitAsync(TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
        using var renderer = new ThumbnailRenderer(assets);
        var pictures = new Dictionary<string, Color[]>();

        foreach (var (name, source) in new (string, PreviewSource)[]
                 {
                     ("ped", new PedSource("player_zero")),
                     ("animal", new PedSource("a_c_rottweiler")),
                     ("top worn", new ClothingSource(Male, Male + "_mp_m_christmas2018", false, 11, 4)),
                     ("top alone", new ClothingSource(Male, Male + "_mp_m_christmas2018", false, 11, 4, Worn: false)),
                     ("cap worn", new ClothingSource(Male, Male + "_mp_m_2024_02", true, 0, 15)),
                     ("cap worn again", new ClothingSource(Male, Male + "_mp_m_2024_02", true, 0, 15)),
                     ("cap alone", new ClothingSource(Male, Male + "_mp_m_2024_02", true, 0, 15, Worn: false)),
                     ("walk", new ClipSource("move_m@confident", "walk")),
                     ("animal clip", new ClipSource("creatures@cow@move", "gallop_turn_r")),
                     ("face clip", new ClipSource("facials@p_m_zero@base", "mood_frustrated_1")),
                     ("prop clip", new ClipSource("armenian_1_int-26", "prop_hotdogstand_01-26")),
                     ("interior", new MloSource(JenkHash.GenHash("v_franklins"))),
                     ("map", new YmapSource(@"x64q.rpf\levels\gta5\_hills\country_01\country_01_metadata.rpf\cs1_12.ymap")),
                     ("map with interior", new YmapSource(@"x64j.rpf\levels\gta5\_citye\indust_02\indust_02_metadata.rpf\id2_14_during2.ymap")),
                     ("grass", new YmapSource(@"x64p.rpf\levels\gta5\_hills\cityhills_03\ch3_instance_placement.rpf\ch3_06_grass_0.ymap")),
                 })
        {
            var clock = Stopwatch.StartNew();
            using var bitmap = await Task.Run(() => renderer.Render(source), TestContext.Current.CancellationToken);
            bitmap.Save(Path.Combine(Path.GetTempPath(), "GtaAtlasTests", $"preview_{name.Replace(' ', '_')}.png"));
            var pixels = pictures[name] = Pixels(bitmap);
            var drawn = pixels.Count(c => c.A > 128) / (double)pixels.Length;
            output.WriteLine($"{name}: {clock.ElapsedMilliseconds} ms, {drawn:P0} covered");
            Assert.True(drawn > 0.02, $"{name}: only {drawn:P1} covered");
            Assert.True(pixels.Where(c => c.A > 200).Select(c => c.ToArgb()).Distinct().Count() > 50, $"{name}: untextured or unlit");
        }

        // The ped is reused between renders: its pose must not depend on what was drawn before.
        var different = pictures["cap worn"].Zip(pictures["cap worn again"]).Count(p => Math.Abs(p.First.G - p.Second.G) > 24);
        Assert.True(different < pictures["cap worn"].Length * 0.01, $"{different} pixels changed");

        Assert.Throws<ModelNotFoundException>(() => renderer.Render(new PedSource("not_a_ped")));
        Assert.Throws<ModelNotFoundException>(() => renderer.Render(new ClipSource("move_m@confident", "not_a_clip")));
        Assert.Throws<ModelNotFoundException>(() => renderer.Render(new MloSource(JenkHash.GenHash("prop_bench_01a"))));
        Assert.Throws<ModelNotFoundException>(() => renderer.Render(new YmapSource("nowhere.ymap")));
    }

    [Fact]
    public async Task Finds_the_rooms_and_sets_of_interiors()
    {
        var game = TestEnv.RequireGame();
        using var dir = new TempDir();
        var session = GameSession.Open(dir.ToAppPaths(), new AtlasSettings { GameFolder = game.Folder });
        using var assets = GameAssets.Start(session.Install);
        await assets.Ready.WaitAsync(TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);

        var facility = SceneModel.Interior(assets.CreateInterior(JenkHash.GenHash("xm_x17dlc_int_02")), assets.Cache);
        Assert.NotEmpty(facility.Rooms);
        Assert.Contains(facility.Sets, s => s.Visible && s.Name.Contains("shell"));

        var before = facility.VisibleCount;
        facility.Show(facility.Sets.First(s => s.Visible), false);
        Assert.True(facility.VisibleCount < before);
        facility.Room = facility.Rooms[^1].Index;
        Assert.InRange(facility.VisibleCount, 1, before - 1);

        // A map file that holds one interior offers the same choices.
        var map = SceneModel.Map(assets.LoadMap(@"x64j.rpf\levels\gta5\_citye\indust_02\indust_02_metadata.rpf\id2_14_during2.ymap"), assets.Cache);
        Assert.NotEmpty(map.Rooms);
    }

    private static Color[] Pixels(Bitmap b)
    {
        var pixels = new Color[b.Width / 2 * (b.Height / 2)];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = b.GetPixel(i % (b.Width / 2) * 2, i / (b.Width / 2) * 2);
        return pixels;
    }
}
