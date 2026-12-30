using GtaAtlas.Render;

namespace GtaAtlas.Tests.Render;

public class PlaybackTests
{
    private static Playback Loaded(float duration)
    {
        var p = new Playback();
        p.Load(duration);
        return p;
    }

    [Fact]
    public void Loops_by_default_and_applies_speed()
    {
        var p = Loaded(2);
        p.Speed = 2;

        Assert.Equal(1, p.Advance(0.5f), 4);
        Assert.Equal(0.5f, p.Advance(0.75f), 4); // 2.5 wraps
        Assert.True(p.Playing);
    }

    [Fact]
    public void Without_loop_stops_on_the_last_frame_and_play_restarts()
    {
        var p = Loaded(2);
        p.Loop = false;

        Assert.Equal(2, p.Advance(5));
        Assert.False(p.Playing);
        p.Playing = true;
        Assert.Equal(0, p.Time);
    }

    [Fact]
    public void Paused_holds_and_seek_clamps()
    {
        var p = Loaded(2);
        p.Playing = false;
        p.Seek(1.5f);
        Assert.Equal(1.5f, p.Advance(1));
        p.Seek(9);
        Assert.Equal(2, p.Time);
        p.Seek(float.NaN);
        Assert.Equal(0, p.Time);
    }

    [Fact]
    public void Loading_a_clip_rewinds_but_keeps_speed()
    {
        var p = Loaded(2);
        p.Speed = 0.5f;
        p.Advance(1);
        p.Load(float.NaN);

        Assert.Equal((0f, 0f, 0.5f), (p.Time, p.Duration, p.Speed));
        Assert.Equal(0, p.Advance(1)); // nothing to play
    }
}
