using GtaAtlas.App.Browsing;
using GtaAtlas.App.Ui.Controls;
using GtaAtlas.Data;
using GtaAtlas.Render;

namespace GtaAtlas.App.Ui;

/// <summary>
/// Left area of the detail window: 3D viewport (placeholder with status until something shows), view toolbar, clip
/// timeline, position and prev/next. The viewport is a native D3D window that nothing can be painted over, so controls
/// sit above and below it.
/// </summary>
internal sealed class PreviewPane : ThemedControl
{
    private static readonly string[] LodNames = ["High", "Medium", "Low", "Very low"];

    private readonly GameAssets? _assets;
    private readonly Dropdown _lodPick = new() { Text = "LOD" };
    private readonly Dropdown _pedPick = new() { Text = "Ped", Visible = false };
    private readonly PillButton _wireframe = new() { Text = "Wireframe" };
    private readonly PillButton _bounds = new() { Text = "Bounds" };
    private readonly PillButton _skeleton = new() { Text = "Skeleton" };
    private readonly PillButton _panel = new() { Icon = Glyph.Panel };
    private readonly TimelineBar _timeline = new() { Visible = false };
    private readonly ToolTip _toolTip = new();
    private IReadOnlyList<DetailLevel> _lods = [DetailLevel.High];
    private DetailLevel _lod; // requested; kept while browsing models that lack it
    private ModelViewport? _viewport;
    private AssetSummary? _item;
    private PreviewSource? _source;
    private int _index;
    private int _count;
    private int _hoverArrow;
    private string _message = "";

    public PreviewPane(GameAssets? assets)
    {
        _assets = assets;
        foreach (var c in Toolbar.Append(_panel))
        {
            c.BackColor = Theme.Back;
            c.Height = Px(34);
            c.Visible = false;
            Controls.Add(c);
        }
        _panel.Visible = true;
        _panel.Width = Px(36);
        Controls.Add(_timeline);
        _toolTip.SetToolTip(_lodPick, "Level of detail (L)");
        _toolTip.SetToolTip(_pedPick, "Who plays the clip; Auto picks one whose skeleton fits");
        _toolTip.SetToolTip(_wireframe, "Wireframe (W)");
        _toolTip.SetToolTip(_bounds, "Bounding box (B)");
        _toolTip.SetToolTip(_skeleton, "Skeleton bones (S)");
        _toolTip.SetToolTip(_panel, "Show or hide the side panel (Tab)");
        _lodPick.SelectedChanged += (_, _) => SetLod((DetailLevel)_lodPick.SelectedValue!);
        _pedPick.SelectedChanged += (_, _) =>
        {
            if (_source is ClipSource clip)
                Show(clip);
        };
        _wireframe.Click += (_, _) => Toggle(_wireframe);
        _bounds.Click += (_, _) => Toggle(_bounds);
        _skeleton.Click += (_, _) => Toggle(_skeleton);
        _panel.Click += (_, _) => PanelToggled?.Invoke(this, EventArgs.Empty);
    }

    private Control[] Toolbar => [_lodPick, _wireframe, _bounds, _skeleton, _pedPick];

    /// <summary>Raised with -1/+1 by the arrows.</summary>
    public event EventHandler<int>? Navigate;

    /// <summary>The side panel button was clicked.</summary>
    public event EventHandler? PanelToggled;

    /// <summary>What the viewport shows changed (loaded, failed or cleared): options for it must be rebuilt.</summary>
    public event EventHandler? ModelChanged;

    /// <summary>The viewport while it shows something, else null.</summary>
    public ModelViewport? Viewport => _viewport is { Visible: true } v ? v : null;

    /// <summary>Peds offered to play clips; the first entry is "Auto".</summary>
    public void SetPeds(IEnumerable<string> peds)
    {
        _pedPick.Items = [new PickerItem(null, "Auto"), .. peds.Select(p => new PickerItem(p, p))];
        _pedPick.Select(null);
    }

    /// <summary>W/B/S toggle view options, L cycles the level of detail, Space plays/pauses, comma/period step frames. False when no model is shown.</summary>
    public bool HandleKey(Keys key)
    {
        if (Viewport is null)
            return false;
        switch (key)
        {
            case Keys.W:
                Toggle(_wireframe);
                break;
            case Keys.B:
                Toggle(_bounds);
                break;
            case Keys.S:
                Toggle(_skeleton);
                break;
            case Keys.L:
                var shown = _lods.ToList().IndexOf(ModelLods.Effective(_lods, _lod));
                SetLod(_lods[(shown + 1) % _lods.Count]);
                break;
            case Keys.Space when _timeline.Visible:
                _timeline.TogglePlay();
                break;
            case Keys.Oemcomma when _timeline.Visible:
                _timeline.StepFrame(-1);
                break;
            case Keys.OemPeriod when _timeline.Visible:
                _timeline.StepFrame(1);
                break;
            default:
                return false;
        }
        return true;
    }

    private void Toggle(PillButton button)
    {
        button.Checked = !button.Checked;
        ApplyViewOptions();
    }

    private void SetLod(DetailLevel lod)
    {
        _lod = lod;
        ApplyViewOptions();
        SyncLodPick();
    }

    private void ApplyViewOptions()
    {
        if (_viewport is null)
            return;
        _viewport.Lod = _lod;
        _viewport.Wireframe = _wireframe.Checked;
        _viewport.ShowBounds = _bounds.Checked;
        _viewport.ShowSkeleton = _skeleton.Checked;
    }

    /// <summary>Lists the levels the current model has, with the one actually drawn selected.</summary>
    private void SyncLodPick()
    {
        _lodPick.Items = _lods.Select(l => new PickerItem(l, LodNames[(int)l])).ToList();
        _lodPick.Select(ModelLods.Effective(_lods, _lod));
        LayoutToolbar();
    }

    /// <summary>Shows the controls that apply to the loaded model; none while nothing is shown.</summary>
    private void SyncToolbar()
    {
        var v = Viewport;
        _lodPick.Visible = v is not null && _lods.Count > 1;
        _wireframe.Visible = _bounds.Visible = v is not null;
        _skeleton.Visible = v is { HasSkeleton: true };
        _pedPick.Visible = v is not null && _source is ClipSource && _pedPick.Items.Count > 1;
        var clip = v?.HasClip == true;
        _timeline.Playback = clip ? v!.Playback : null;
        if (_timeline.Visible != clip)
        {
            _timeline.Visible = clip;
            PerformLayout();
        }
        LayoutToolbar();
    }

    private void LayoutToolbar()
    {
        var x = Stage.X;
        foreach (var c in Toolbar.Where(c => c.Visible))
        {
            c.Location = new Point(x, Px(24));
            x += c.Width + Px(8);
        }
        _panel.Location = new Point(Stage.Right - _panel.Width, Px(24));
    }

    /// <summary>Position in the result list, for the footer.</summary>
    public void SetPosition(AssetSummary item, int index, int count)
    {
        _item = item;
        _index = index;
        _count = count;
        Invalidate();
    }

    /// <summary>Shows another clip without leaving the current one: the camera stays, and so does it until this one is ready.</summary>
    public void Peek(PreviewSource? source)
    {
        if (source is ClipSource clip)
            Reload(_ => clip with { Ped = _pedPick.SelectedValue as string }, keepCamera: true);
    }

    /// <summary>Loads something into the viewport; null shows the placeholder with <paramref name="message"/>.</summary>
    public void Show(PreviewSource? source, string message = "No 3D preview for this asset")
    {
        // The picked ped stays while browsing clips.
        if (source is ClipSource clip)
            source = clip with { Ped = _pedPick.SelectedValue as string };
        _source = source;
        if (source is null || _assets is null)
        {
            _message = source is null ? message : "3D preview needs the game folder";
            if (_viewport is not null)
            {
                _viewport.Clear();
                _viewport.Visible = false;
            }
            SyncToolbar();
            ModelChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            return;
        }

        if (_viewport is null)
        {
            _viewport = new ModelViewport(_assets, Rectangle.Inflate(Stage, -1, -1).Size) { Background = Theme.Surface };
            _viewport.ItemLoaded += (_, error) => OnItemLoaded(error);
            Controls.Add(_viewport);
            ApplyViewOptions();
            LayoutViewport();
        }
        _message = _assets.Ready.IsCompleted ? "Loading…" : "Loading game files…";
        _viewport.Show(source);
        Invalidate();
        if (!_assets.Ready.IsCompleted)
            _ = RepaintWhileScanning();
    }

    /// <summary>Shows the current source again with a change made to it, keeping it on screen meanwhile if <paramref name="keepCamera"/>.</summary>
    public void Reload(Func<PreviewSource?, PreviewSource?> change, bool keepCamera = false)
    {
        _source = change(_source);
        if (_source is not null)
            _viewport?.Show(_source, keepCamera);
    }

    private void OnItemLoaded(string? error)
    {
        _message = $"Preview unavailable: {error}";
        _viewport!.Visible = error is null;
        _lods = _viewport.AvailableLods;
        SyncLodPick();
        SyncToolbar();
        ModelChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>Repaints the cache scan status until the game files are ready.</summary>
    private async Task RepaintWhileScanning()
    {
        while (_assets is { Ready.IsCompleted: false } && !IsDisposed)
        {
            Invalidate();
            await Task.Delay(250);
        }
    }

    private int FooterHeight => Px(56) + (_timeline.Visible ? _timeline.Height + Px(4) : 0);
    private Rectangle Stage => new(Px(24), Px(70), Math.Max(1, Width - Px(48)), Math.Max(1, Height - Px(70) - FooterHeight));
    private Rectangle Arrow(int dir) => new(Px(24) + (dir < 0 ? 0 : Px(40)), Height - Px(44), Px(34), Px(30));

    private void LayoutViewport()
    {
        if (_viewport is not null)
            _viewport.Bounds = Rectangle.Inflate(Stage, -1, -1);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        LayoutViewport();
        LayoutToolbar();
        _timeline.SetBounds(Stage.X, Stage.Bottom + Px(8), Stage.Width, _timeline.Height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _viewport is not null)
        {
            _viewport.Close(); // releases the D3D device; a child form is not closed with its parent
            _viewport.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_item is null)
            return;

        var stage = Stage;
        var color = Theme.KindColor(_item.Kind);
        var showing = Viewport is not null;
        using (var path = Theme.RoundedRect(stage, Px(showing ? 2 : 16)))
        using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(stage, Color.FromArgb(0x1C, color), Color.FromArgb(0x04, color), 90f))
        {
            using var back = new SolidBrush(Theme.Surface);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillPath(back, path);
            g.FillPath(brush, path);
            using var pen = new Pen(Theme.Border);
            g.DrawPath(pen, path);
        }
        if (!showing)
        {
            var icon = new Rectangle(stage.X, stage.Y + stage.Height / 2 - Px(70), stage.Width, Px(100));
            Theme.DrawIcon(g, AssetGridView.KindGlyph(_item.Kind), icon, Color.FromArgb(0xA0, color), Theme.IconHuge);
            var text = _assets is { Ready.IsCompleted: false } && _viewport is not null ? $"{_message}\n{_assets.Describe()}" : _message;
            TextRenderer.DrawText(g, text, Theme.UiFont, new Rectangle(stage.X + Px(16), icon.Bottom + Px(8), stage.Width - Px(32), Px(48)), Theme.Faint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        foreach (var dir in new[] { -1, 1 })
        {
            var r = Arrow(dir);
            var enabled = dir < 0 ? _index > 0 : _index < _count - 1;
            Theme.FillRounded(g, r, Px(8), enabled && _hoverArrow == dir ? Theme.Hover : Theme.Raised, Theme.Border);
            Theme.DrawIcon(g, dir < 0 ? Glyph.ChevronLeft : Glyph.ChevronRight, r, enabled ? Theme.Text : Theme.Faint);
        }

        var position = $"{_index + 1:N0} of {_count:N0}";
        var footer = new Rectangle(Arrow(1).Right + Px(12), Arrow(1).Y, stage.Right - Arrow(1).Right - Px(12), Px(30));
        TextRenderer.DrawText(g, position, Theme.Bold, footer, Theme.Muted, Theme.Line);
        var used = TextRenderer.MeasureText(position, Theme.Bold).Width + Px(16);
        TextRenderer.DrawText(g, Hints(showing), Theme.Small, footer with { X = footer.X + used, Width = Math.Max(0, footer.Width - used) }, Theme.Faint,
            Theme.Line | TextFormatFlags.Right);
    }

    private string Hints(bool showing) => !showing
        ? "←  →  browse     Ctrl+D  favorite     Esc  close"
        : _viewport!.Scene is not null
            ? "Drag  look     WASD QE  fly     Shift  faster     Wheel  zoom     R  reset"
            : "Drag  orbit     Right-drag  pan     Wheel  zoom     R  reset     ←  →  browse";

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hover = Arrow(-1).Contains(e.Location) ? -1 : Arrow(1).Contains(e.Location) ? 1 : 0;
        if (hover != _hoverArrow)
        {
            _hoverArrow = hover;
            Cursor = hover != 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverArrow = 0;
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (_hoverArrow != 0)
            Navigate?.Invoke(this, _hoverArrow);
        base.OnMouseDown(e);
    }
}
