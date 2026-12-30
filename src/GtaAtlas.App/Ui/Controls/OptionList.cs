namespace GtaAtlas.App.Ui.Controls;

/// <summary>A line of an <see cref="OptionList"/>. State is read through callbacks, so rows never go stale.</summary>
internal abstract record OptionRow(string Label);

/// <summary>Section title with an optional muted note on the right.</summary>
internal sealed record OptionHeader(string Label, string? Note = null) : OptionRow(Label);

/// <summary>A value changed with ‹ › (or the mouse wheel over it).</summary>
internal sealed record OptionStepper(string Label, Func<string> Value, Action<int> Step) : OptionRow(Label);

/// <summary>An on/off switch.</summary>
internal sealed record OptionToggle(string Label, string? Detail, Func<bool> On, Action<bool> Set) : OptionRow(Label);

/// <summary>A clickable entry of a list; <paramref name="Selected"/> marks the current one.</summary>
/// <param name="Peek">Shows the entry while the mouse rests on it; <see cref="OptionList.PeekEnded"/> tells when to stop.</param>
internal sealed record OptionPick(string Label, string? Detail, Func<bool> Selected, Action Pick, Action? Peek = null) : OptionRow(Label);

/// <summary>
/// Scrollable, virtualized list of settings and entries (ped components, entity sets, rooms, clips): rows have one
/// height, so thousands cost nothing.
/// </summary>
internal sealed class OptionList : ThemedControl
{
    private readonly SmoothScroll _smooth;
    private IReadOnlyList<OptionRow> _rows = [];
    private int _hover = -1;
    private int _hoverStep; // -1 / +1 when over a stepper's arrow
    private readonly System.Windows.Forms.Timer _peekTimer = new() { Interval = 180 };
    private bool _peeking;

    public OptionList()
    {
        BackColor = Theme.Surface;
        _smooth = new SmoothScroll(this, () => MaxScroll);
        _smooth.Changed += (_, _) =>
        {
            UpdateHover(PointToClient(MousePosition));
            Invalidate();
        };
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer.Stop();
            if (_hover >= 0 && _hover < _rows.Count && _rows[_hover] is OptionPick { Peek: { } peek })
            {
                _peeking = true;
                peek();
            }
            else
                EndPeek();
        };
    }

    /// <summary>The mouse left the entry it was peeking at, or picked one.</summary>
    public event EventHandler? PeekEnded;

    private void EndPeek()
    {
        _peekTimer.Stop();
        if (!_peeking)
            return;
        _peeking = false;
        PeekEnded?.Invoke(this, EventArgs.Empty);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _smooth.Dispose();
            _peekTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Shown in place of rows when there are none.</summary>
    public string EmptyText { get; set; } = "";

    public IReadOnlyList<OptionRow> Rows => _rows;

    /// <summary>Replaces the rows. <paramref name="keepScroll"/>: the same list refreshed, not a new one.</summary>
    public void SetRows(IReadOnlyList<OptionRow> rows, bool keepScroll = false)
    {
        _rows = rows;
        if (keepScroll)
        {
            _hover = _hover < rows.Count ? _hover : -1;
            _smooth.Clamp();
        }
        else
        {
            _hover = -1;
            _peekTimer.Stop();
            _peeking = false;
            _smooth.Jump(0);
        }
        Invalidate();
    }

    /// <summary>Scrolls the row into view if it isn't.</summary>
    public void Reveal(int index)
    {
        if (index >= 0 && index < _rows.Count)
            _smooth.Reveal(index * RowHeight, (index + 1) * RowHeight + Px(8), Height);
    }

    private int RowHeight => Px(36);
    private int Pad => Px(24);
    private int ContentHeight => _rows.Count * RowHeight + Px(20);
    private int MaxScroll => Math.Max(0, ContentHeight - Height);

    private Rectangle RowBounds(int index) => new(Pad, Px(6) + index * RowHeight - _smooth.Value, Width - Pad * 2, RowHeight);

    private Rectangle StepBounds(Rectangle row, int dir)
    {
        var s = Px(26);
        var y = row.Y + (row.Height - s) / 2;
        return dir > 0 ? new Rectangle(row.Right - s, y, s, s) : new Rectangle(row.Right - StepperWidth(row), y, s, s);
    }

    private int StepperWidth(Rectangle row) => Math.Min(Px(210), row.Width * 3 / 5);

    private int HitTest(Point p)
    {
        if (!ClientRectangle.Contains(p))
            return -1;
        var index = (p.Y - Px(6) + _smooth.Value) / RowHeight;
        return p.Y - Px(6) + _smooth.Value >= 0 && index < _rows.Count ? index : -1;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _smooth?.Clamp();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_rows.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.UiFont, new Rectangle(Pad, Px(20), Width - Pad * 2, Px(80)), Theme.Faint,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return;
        }

        var first = Math.Max(0, (_smooth.Value - Px(6)) / RowHeight);
        for (var i = first; i < _rows.Count; i++)
        {
            var r = RowBounds(i);
            if (r.Top > Height)
                break;
            PaintRow(g, _rows[i], r, i == _hover);
        }

        if (MaxScroll > 0)
        {
            var h = Math.Max(Px(30), (int)((long)Height * Height / ContentHeight));
            var y = (int)((long)(Height - h) * _smooth.Value / MaxScroll);
            Theme.FillRounded(g, new Rectangle(Width - Px(6), y, Px(3), h), Px(1), Theme.BorderStrong);
        }
    }

    private void PaintRow(Graphics g, OptionRow row, Rectangle r, bool hover)
    {
        switch (row)
        {
            case OptionHeader h:
                TextRenderer.DrawText(g, h.Label.ToUpperInvariant(), Theme.Caption, r with { Y = r.Y + Px(6) }, Theme.Faint, Theme.Line);
                if (h.Note is not null)
                    TextRenderer.DrawText(g, h.Note, Theme.Small, r with { Y = r.Y + Px(6) }, Theme.Faint, Theme.Line | TextFormatFlags.Right);
                break;

            case OptionStepper s:
                var width = StepperWidth(r);
                TextRenderer.DrawText(g, s.Label, Theme.UiFont, r with { Width = r.Width - width - Px(8) }, Theme.Muted, Theme.Line);
                foreach (var dir in new[] { -1, 1 })
                {
                    var b = StepBounds(r, dir);
                    var active = hover && _hoverStep == dir;
                    Theme.FillRounded(g, b, Px(7), active ? Theme.Hover : Theme.Raised, active ? Theme.BorderStrong : Theme.Border);
                    Theme.DrawIcon(g, dir < 0 ? Glyph.ChevronLeft : Glyph.ChevronRight, b, active ? Theme.Text : Theme.Muted, Theme.IconSmall);
                }
                var value = Rectangle.FromLTRB(StepBounds(r, -1).Right, r.Top, StepBounds(r, 1).Left, r.Bottom);
                TextRenderer.DrawText(g, s.Value(), Theme.Bold, value, Theme.Text, Theme.Centered | TextFormatFlags.EndEllipsis);
                break;

            case OptionToggle t:
                var on = t.On();
                if (hover)
                    PaintHover(g, r);
                var track = new Rectangle(r.Right - Px(34), r.Y + (r.Height - Px(18)) / 2, Px(34), Px(18));
                PaintLabel(g, t.Label, t.Detail, r with { Width = r.Width - track.Width - Px(10) }, on ? Theme.Text : Theme.Muted, Theme.UiFont);
                Theme.FillRounded(g, track, track.Height / 2, on ? Theme.Accent : Theme.Raised, on ? null : Theme.BorderStrong);
                var knob = Px(12);
                Theme.FillRounded(g, new Rectangle(on ? track.Right - knob - Px(3) : track.X + Px(3), track.Y + (track.Height - knob) / 2, knob, knob),
                    knob / 2, on ? Theme.Back : Theme.Muted);
                break;

            case OptionPick p:
                var selected = p.Selected();
                if (selected)
                    Theme.FillRounded(g, Rectangle.Inflate(r, Px(10), -Px(1)), Px(8), Theme.AccentSoft);
                else if (hover)
                    PaintHover(g, r);
                PaintLabel(g, p.Label, p.Detail, r, selected ? Theme.Accent : hover ? Theme.Text : Theme.Muted, selected ? Theme.Bold : Theme.UiFont);
                break;
        }
    }

    private void PaintHover(Graphics g, Rectangle r) => Theme.FillRounded(g, Rectangle.Inflate(r, Px(10), -Px(1)), Px(8), Theme.Hover);

    private void PaintLabel(Graphics g, string label, string? detail, Rectangle r, Color color, Font font)
    {
        var detailWidth = detail is null ? 0 : Math.Min(r.Width / 2, TextRenderer.MeasureText(detail, Theme.Small).Width + Px(6));
        TextRenderer.DrawText(g, label, font, r with { Width = r.Width - detailWidth }, color, Theme.Line);
        if (detail is not null)
            TextRenderer.DrawText(g, detail, Theme.Small, new Rectangle(r.Right - detailWidth, r.Y, detailWidth, r.Height), Theme.Faint,
                Theme.Line | TextFormatFlags.Right);
    }

    private void UpdateHover(Point p)
    {
        var hit = HitTest(p);
        var step = 0;
        if (hit >= 0 && _rows[hit] is OptionStepper)
            step = StepBounds(RowBounds(hit), -1).Contains(p) ? -1 : StepBounds(RowBounds(hit), 1).Contains(p) ? 1 : 0;
        if (hit == _hover && step == _hoverStep)
            return;
        if (hit != _hover)
        {
            // The timer also ends the last peek: going from one entry to the next shouldn't flash back in between.
            _peekTimer.Stop();
            _peekTimer.Start();
        }
        _hover = hit;
        _hoverStep = step;
        Cursor = hit >= 0 && (step != 0 || _rows[hit] is OptionToggle or OptionPick) ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        UpdateHover(e.Location);
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = -1;
        _hoverStep = 0;
        EndPeek();
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        UpdateHover(e.Location);
        if (e.Button == MouseButtons.Left && _hover >= 0)
        {
            switch (_rows[_hover])
            {
                case OptionStepper s when _hoverStep != 0:
                    s.Step(_hoverStep);
                    break;
                case OptionToggle t:
                    t.Set(!t.On());
                    break;
                case OptionPick p:
                    _peekTimer.Stop();
                    _peeking = false; // what it showed stays
                    p.Pick();
                    break;
            }
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    // A fast second click arrives as a double click: count it too, so ‹ › keep up.
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (_hover >= 0 && _hoverStep != 0 && _rows[_hover] is OptionStepper s)
        {
            s.Step(_hoverStep);
            Invalidate();
        }
        base.OnMouseDoubleClick(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _smooth.By(-e.Delta * Px(100) / 120);
        base.OnMouseWheel(e);
    }
}
