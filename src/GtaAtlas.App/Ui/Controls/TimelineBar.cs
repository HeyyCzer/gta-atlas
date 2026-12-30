using System.Globalization;
using GtaAtlas.Render;

namespace GtaAtlas.App.Ui.Controls;

/// <summary>
/// Transport of the animation shown in the viewport: play/pause, scrubbing, time, speed and loop. Reads and drives a
/// <see cref="Playback"/>; repaints every display frame while visible.
/// </summary>
internal sealed class TimelineBar : ThemedControl
{
    private static readonly float[] Speeds = [0.1f, 0.25f, 0.5f, 1f, 1.5f, 2f];

    private readonly ToolTip _toolTip = new();
    private Playback? _playback;
    private bool _scrubbing;
    private bool _resume; // playing when the scrub started
    private Part _hover;
    private (float Time, float Duration, bool Playing) _painted;

    private enum Part
    {
        None,
        Play,
        Track,
        Speed,
        Loop,
    }

    public TimelineBar()
    {
        Height = Px(44);
    }

    public Playback? Playback
    {
        get => _playback;
        set
        {
            _playback = value;
            _scrubbing = false;
            Invalidate();
        }
    }

    public void TogglePlay()
    {
        if (_playback is { } p)
            p.Playing = !p.Playing;
        Invalidate();
    }

    /// <summary>Moves one 30 fps frame and pauses.</summary>
    public void StepFrame(int direction)
    {
        if (_playback is not { } p)
            return;
        p.Playing = false;
        p.Seek(p.Time + direction / 30f);
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        FrameClock.Unsubscribe(OnFrame);
        if (Visible && !IsDisposed)
            FrameClock.Subscribe(OnFrame);
    }

    protected override void Dispose(bool disposing)
    {
        FrameClock.Unsubscribe(OnFrame);
        if (disposing)
            _toolTip.Dispose();
        base.Dispose(disposing);
    }

    private void OnFrame()
    {
        if (_playback is { } p && _painted != (p.Time, p.Duration, p.Playing))
            Invalidate();
    }

    private Rectangle PlayBounds => new(0, (Height - Px(34)) / 2, Px(34), Px(34));
    private Rectangle LoopBounds => new(Width - Px(35), (Height - Px(34)) / 2, Px(34), Px(34));
    private Rectangle SpeedBounds => new(LoopBounds.Left - Px(60), LoopBounds.Y, Px(54), Px(34));
    private Rectangle TimeBounds => new(SpeedBounds.Left - Px(124), 0, Px(116), Height);
    private Rectangle TrackBounds => Rectangle.FromLTRB(PlayBounds.Right + Px(16), 0, TimeBounds.Left - Px(8), Height);

    private Part HitTest(Point p) =>
        PlayBounds.Contains(p) ? Part.Play
        : LoopBounds.Contains(p) ? Part.Loop
        : SpeedBounds.Contains(p) ? Part.Speed
        : Rectangle.Inflate(TrackBounds, Px(6), 0).Contains(p) ? Part.Track
        : Part.None;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_playback is not { } p)
            return;
        _painted = (p.Time, p.Duration, p.Playing);

        Button(PlayBounds, Part.Play, false);
        Theme.DrawIcon(g, p.Playing ? Glyph.Pause : Glyph.Play, PlayBounds, Theme.Text);
        Button(LoopBounds, Part.Loop, p.Loop);
        Theme.DrawIcon(g, Glyph.Repeat, LoopBounds, p.Loop ? Theme.Accent : Theme.Muted);
        Button(SpeedBounds, Part.Speed, p.Speed != 1);
        TextRenderer.DrawText(g, $"{p.Speed.ToString("0.##", CultureInfo.InvariantCulture)}×", Theme.Bold, SpeedBounds,
            p.Speed != 1 ? Theme.Accent : Theme.Text, Theme.Centered);

        TextRenderer.DrawText(g, $"{Seconds(_painted.Time)} / {Seconds(_painted.Duration)} s", Theme.Mono, TimeBounds, Theme.Muted,
            Theme.Line | TextFormatFlags.Right);

        var track = TrackBounds;
        if (track.Width <= 0)
            return;
        var line = new Rectangle(track.X, Height / 2 - Px(2), track.Width, Px(4));
        Theme.FillRounded(g, line, Px(2), Theme.BorderStrong);
        var x = _painted.Duration > 0 ? (int)(track.Width * (_painted.Time / _painted.Duration)) : 0;
        if (x > Px(4))
            Theme.FillRounded(g, line with { Width = x }, Px(2), Theme.Accent);
        var knob = Px(_hover == Part.Track || _scrubbing ? 14 : 10);
        Theme.FillRounded(g, new Rectangle(track.X + x - knob / 2, (Height - knob) / 2, knob, knob), knob / 2, Theme.Accent);

        void Button(Rectangle r, Part part, bool on) =>
            Theme.FillRounded(g, r, Px(9), _hover == part ? Theme.Hover : Theme.Raised, on ? Theme.Accent : _hover == part ? Theme.BorderStrong : Theme.Border);
    }

    private static string Seconds(float s) => s.ToString("0.00", CultureInfo.InvariantCulture);

    private void ScrubTo(int x)
    {
        var track = TrackBounds;
        if (_playback is { } p && track.Width > 0)
            p.Seek(p.Duration * Math.Clamp((x - track.X) / (float)track.Width, 0, 1));
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_scrubbing)
            ScrubTo(e.X);
        var hit = _scrubbing ? Part.Track : HitTest(e.Location);
        if (hit != _hover)
        {
            _hover = hit;
            Cursor = hit == Part.None ? Cursors.Default : Cursors.Hand;
            _toolTip.SetToolTip(this, hit switch
            {
                Part.Play => "Play / pause (Space)",
                Part.Loop => "Loop",
                Part.Speed => "Speed: click for faster, right-click for slower",
                _ => null,
            });
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (!_scrubbing)
            _hover = Part.None;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_playback is not { } p)
            return;
        switch (HitTest(e.Location))
        {
            case Part.Play when e.Button == MouseButtons.Left:
                TogglePlay();
                break;
            case Part.Loop when e.Button == MouseButtons.Left:
                p.Loop = !p.Loop;
                break;
            case Part.Speed:
                p.Speed = NextSpeed(p.Speed, e.Button == MouseButtons.Right ? -1 : 1);
                break;
            case Part.Track when e.Button == MouseButtons.Left:
                _scrubbing = true;
                _resume = p.Playing;
                p.Playing = false;
                ScrubTo(e.X);
                break;
        }
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_scrubbing)
            return;
        _scrubbing = false;
        if (_playback is { } p && _resume)
            p.Playing = true;
        Invalidate();
    }

    /// <summary>The next preset in a direction, wrapping around.</summary>
    internal static float NextSpeed(float current, int direction)
    {
        var i = Array.FindIndex(Speeds, s => Math.Abs(s - current) < 0.001f);
        return i < 0 ? 1 : Speeds[(i + direction + Speeds.Length) % Speeds.Length];
    }
}
