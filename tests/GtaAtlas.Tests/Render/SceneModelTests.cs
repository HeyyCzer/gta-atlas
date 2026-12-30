using GtaAtlas.Render;
using SharpDX;

namespace GtaAtlas.Tests.Render;

public class SceneModelTests
{
    [Theory]
    [InlineData(2048u, 0u, "v_shell", true, true)] // archetype flag
    [InlineData(0u, 1u << 25, "v_shell", true, true)] // entity only in reflections
    [InlineData(0u, 536870912u, "prop_a", false, true)]
    [InlineData(0u, 536870912u | 32, "v_57_franklin_int", true, false)] // real walls carry that bit along with others
    [InlineData(0u, 0u, "xm_int02_base4_proxy", true, true)]
    [InlineData(0u, 0u, "prop_proxy_hat_01", false, false)] // outside, the word alone says nothing
    [InlineData(0u, 0u, "ba_battle_club_shad_proxy", false, true)]
    [InlineData(0u, 0u, "prop_bench_01a", true, false)]
    public void Tells_shadow_and_reflection_stand_ins(uint archetype, uint entity, string name, bool interior, bool proxy) =>
        Assert.Equal(proxy, SceneModel.IsProxy(archetype, entity, name, interior));

    [Fact]
    public void Starts_with_a_shell_set_unless_the_file_picks_its_own()
    {
        Assert.Equal([false, true, false], SceneModel.DefaultSets([("tint", false), ("set_int_02_shell", false), ("shell_b", false)]));
        Assert.Equal([true, false], SceneModel.DefaultSets([("tint", true), ("shell", false)]));
        Assert.Equal([false], SceneModel.DefaultSets([(null!, false)]));
        Assert.Empty(SceneModel.DefaultSets([]));
    }

    [Fact]
    public void Framing_ignores_strays_but_not_a_wide_scene()
    {
        var town = Enumerable.Range(0, 40).Select(i => Box(i * 20)).ToList();
        Assert.Equal(40, SceneModel.WithoutOutliers(town).Count);

        var cluster = Enumerable.Range(0, 40).Select(i => Box(i)).Append(Box(9000)).ToList();
        Assert.Equal(40, SceneModel.WithoutOutliers(cluster).Count);

        static BoundingBox Box(float x) => new(new Vector3(x, 0, 0), new Vector3(x + 1, 1, 1));
    }
}
