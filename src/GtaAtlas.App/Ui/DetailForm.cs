using GtaAtlas.App.Browsing;
using GtaAtlas.App.Ui.Controls;
using GtaAtlas.Data;
using GtaAtlas.Render;

namespace GtaAtlas.App.Ui;

/// <summary>
/// Modal detail window for one asset: 3D preview on the left, options for it and info on the right (Tab hides them).
/// ←/→ step through the current result list, Esc closes.
/// </summary>
internal sealed class DetailForm : Form
{
    private readonly AssetQueries _queries;
    private readonly Func<int, AssetSummary?> _itemAt;
    private readonly int _count;

    private readonly PreviewPane _preview;
    private readonly DetailHeader _header = new() { Dock = DockStyle.Top };
    private readonly PillButton _favorite = new() { Icon = Glyph.Star, Text = "Favorite" };
    private readonly PillButton _copyName = new() { Icon = Glyph.Copy, Text = "Copy name", Primary = true };
    private readonly PillButton _copyLua = new() { Icon = Glyph.Code, Text = "Copy Lua" };
    private readonly Segmented _tabs = new() { BackColor = Theme.Surface };
    private readonly Panel _tabBar;
    private readonly Panel _side;
    private readonly DetailView _info = new() { Dock = DockStyle.Fill };
    private readonly OptionList _optionList = new() { Dock = DockStyle.Fill };
    private readonly PreviewOptions _options;
    private readonly Toast _toast = new();

    private AssetDetail? _detail;
    private bool _isFavorite;
    private bool _wantInfo; // the user picked the Info tab; kept while browsing
    private AssetSummary? _clip; // playing: the asset itself, or the first of a dictionary
    private long _dictId;
    private IReadOnlyList<AssetSummary> _clips = [];

    public DetailForm(AssetQueries queries, GameAssets? assets, Func<int, AssetSummary?> itemAt, int count, int index)
    {
        _preview = new PreviewPane(assets) { Dock = DockStyle.Fill };
        _options = new PreviewOptions(_preview, _optionList);
        _queries = queries;
        _itemAt = itemAt;
        _count = count;
        Index = index;

        Text = "GTA Atlas";
        Icon = AppIcon.Get();
        Theme.ApplyWindowChrome(this);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.UiFont;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        KeyPreview = true;
        ClientSize = new Size(1180, 720);
        MinimumSize = new Size(820, 520);

        int Dip(int value) => LogicalToDeviceUnits(value);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = Dip(54),
            Padding = new Padding(Dip(24), 0, 0, 0),
            BackColor = Theme.Surface,
            WrapContents = false,
        };
        PillButton[] buttons = [_copyName, _copyLua, _favorite];
        foreach (var button in buttons)
        {
            button.BackColor = Theme.Surface;
            button.Margin = new Padding(0, 0, Dip(8), 0);
        }
        actions.Controls.AddRange(buttons);

        _tabBar = new Panel { Dock = DockStyle.Top, Height = Dip(58), BackColor = Theme.Surface };
        _tabs.Location = new Point(Dip(24), Dip(12));
        _tabBar.Controls.Add(_tabs);

        _side = new Panel { Dock = DockStyle.Right, Width = Dip(470), BackColor = Theme.Surface };
        _side.Controls.Add(_info);
        _side.Controls.Add(_optionList);
        _side.Controls.Add(_tabBar);
        _side.Controls.Add(new Divider { Dock = DockStyle.Top });
        _side.Controls.Add(actions);
        _side.Controls.Add(_header);

        Controls.Add(_preview);
        Controls.Add(_side);
        Controls.Add(_toast);

        _favorite.Click += (_, _) => ToggleFavorite();
        _copyName.Click += (_, _) =>
        {
            if (_detail is not null)
                Copy(AssetText.CopyText(_detail.Asset));
        };
        _info.Copied += (_, text) => Copy(text);
        _copyLua.Click += (_, _) =>
        {
            if (Lua() is { } lua && Clipboard2.TrySet(lua))
                _toast.Show("Copied Lua");
        };
        _tabs.SelectedChanged += (_, _) =>
        {
            _wantInfo = _tabs.Selected == 1;
            SyncTabs();
        };
        _preview.Navigate += (_, delta) => Step(delta);
        _preview.PanelToggled += (_, _) => _side.Visible = !_side.Visible;
        _preview.SetPeds(queries.Search(new SearchQuery { Kind = AssetKind.Ped, Limit = 5000 }).Items.Select(p => p.Name));
        _options.ClipPicked += (_, clip) => ShowAsset(clip);
        _options.ClipPeeked += (_, clip) =>
        {
            if ((clip ?? _clip) is { } shown)
                _preview.Peek(PreviewSources.For(shown));
        };

        ShowAsset(index);
    }

    /// <summary>Position in the result list currently shown; the main grid follows it on close.</summary>
    public int Index { get; private set; }

    /// <summary>Raised after the user toggles favorite, so lists filtered by favorites can refresh.</summary>
    public event EventHandler? FavoritesChanged;

    private void ShowAsset(int index)
    {
        if (_itemAt(index) is not { } item)
            return;
        Index = index;
        ShowAsset(item);
    }

    /// <summary>Shows an asset; one reached from the current asset (a sibling clip) may be outside the result list.</summary>
    private void ShowAsset(AssetSummary item)
    {
        _detail = _queries.Get(item.Id);
        _isFavorite = _queries.IsFavorite(item.Kind, item.Key);
        Text = $"{item.Name} — GTA Atlas";
        _header.Display(item);
        _info.Display(_detail);
        _preview.SetPosition(item, Index, _count);
        UpdateFavorite();
        _copyLua.Visible = Lua() is not null;

        var clips = Clips();
        var clip = item.Kind == AssetKind.AnimDict ? clips.FirstOrDefault() : item;
        _clip = clips.Count > 0 ? clip : null;
        _options.Display(_detail, clips, _clip);
        _tabs.Segments = [new Segment(null, PreviewOptions.Title(item.Kind) ?? ""), new Segment(null, "Info")];
        SyncTabs();
        var source = clip is null ? null : PreviewSources.For(clip, _detail);
        _preview.Show(_options.Apply(source), clip is null ? "This dictionary has no clips" : "No 3D preview for this asset");
    }

    /// <summary>Clips of the dictionary shown, or of the shown clip's.</summary>
    private IReadOnlyList<AssetSummary> Clips()
    {
        var dict = _detail?.Asset.Kind switch
        {
            AssetKind.AnimDict => _detail.Asset,
            AssetKind.Anim => _detail.Parent,
            _ => null,
        };
        if (dict is null)
            return [];
        if (dict.Id != _dictId)
        {
            _dictId = dict.Id;
            _clips = _queries.Search(new SearchQuery { Kind = AssetKind.Anim, ParentId = dict.Id, Limit = 10000 }).Items;
        }
        return _clips;
    }

    /// <summary>Kinds without options go straight to the info, without tabs.</summary>
    private void SyncTabs()
    {
        var hasOptions = _detail is not null && PreviewOptions.Title(_detail.Asset.Kind) is not null;
        var info = !hasOptions || _wantInfo;
        _tabBar.Visible = hasOptions;
        _tabs.Selected = _wantInfo ? 1 : 0;
        _info.Visible = info;
        _optionList.Visible = !info;
    }

    private string? Lua() => _detail is null ? null : ScriptSnippets.Lua(_detail.Asset, _detail.Data, _options.Texture);

    private void Step(int delta)
    {
        var next = Index + delta;
        if (next >= 0 && next < _count)
            ShowAsset(next);
    }

    private void ToggleFavorite()
    {
        if (_detail is null)
            return;
        _isFavorite = !_isFavorite;
        _queries.SetFavorite(_detail.Asset.Kind, _detail.Asset.Key, _isFavorite);
        UpdateFavorite();
        _toast.Show(_isFavorite ? "Added to favorites" : "Removed from favorites", _isFavorite ? Glyph.StarFilled : Glyph.Star);
        FavoritesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateFavorite()
    {
        _favorite.Icon = _isFavorite ? Glyph.StarFilled : Glyph.Star;
        _favorite.IconColor = _isFavorite ? Theme.Star : null;
        _favorite.Text = _isFavorite ? "Favorited" : "Favorite";
    }

    private void Copy(string text)
    {
        if (Clipboard2.TrySet(text))
            _toast.Show($"Copied {text}");
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Close();
                return true;
            case Keys.Left or Keys.Up or Keys.PageUp:
                Step(-1);
                return true;
            case Keys.Right or Keys.Down or Keys.PageDown:
                Step(1);
                return true;
            case Keys.Control | Keys.C when _detail is not null:
                Copy(AssetText.CopyText(_detail.Asset));
                return true;
            case Keys.Control | Keys.D:
                ToggleFavorite();
                return true;
            case Keys.Tab:
                _side.Visible = !_side.Visible;
                return true;
            case var key when _preview.Viewport is { } view && view.IsFlightKey(key & Keys.KeyCode) && (key & (Keys.Control | Keys.Alt)) == 0:
                if (!view.Focused)
                    view.Focus(); // it reads the keys itself
                break;
            case var key when _preview.HandleKey(key):
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Kind, name (wrapping) and subtitle at the top of the info column.</summary>
    private sealed class DetailHeader : ThemedControl
    {
        private AssetSummary? _item;

        public DetailHeader()
        {
            BackColor = Theme.Surface;
            Height = Px(130);
        }

        public void Display(AssetSummary item)
        {
            _item = item;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_item is null)
                return;

            var pad = Px(24);
            var color = Theme.KindColor(_item.Kind);
            var kind = AssetText.KindTitle(_item.Kind).ToUpperInvariant();
            var kindWidth = TextRenderer.MeasureText(kind, Theme.Caption).Width + Px(30);
            var pill = new Rectangle(pad, Px(22), kindWidth, Px(22));
            Theme.FillRounded(g, pill, Px(6), Color.FromArgb(0x26, color));
            Theme.DrawIcon(g, AssetGridView.KindGlyph(_item.Kind), new Rectangle(pill.X + Px(4), pill.Y, Px(16), pill.Height), color, Theme.IconSmall);
            TextRenderer.DrawText(g, kind, Theme.Caption, new Rectangle(pill.X + Px(20), pill.Y, pill.Width - Px(22), pill.Height), color, Theme.Line);

            var dlcWidth = TextRenderer.MeasureText(_item.Dlc, Theme.Caption).Width + Px(14);
            var dlc = new Rectangle(pill.Right + Px(6), pill.Y, dlcWidth, pill.Height);
            Theme.FillRounded(g, dlc, Px(6), Theme.Hover);
            TextRenderer.DrawText(g, _item.Dlc, Theme.Caption, dlc, Theme.Muted, Theme.Centered);

            var name = new Rectangle(pad, Px(54), Width - pad * 2, Px(34));
            TextRenderer.DrawText(g, _item.Name, Theme.Title, name, Theme.Text, Theme.Line);
            if (AssetText.Subtitle(_item) is { } sub)
                TextRenderer.DrawText(g, sub, Theme.UiFont, new Rectangle(pad, Px(88), Width - pad * 2, Px(24)), Theme.Muted, Theme.Line);
        }
    }
}

/// <summary>1px horizontal rule.</summary>
internal sealed class Divider : Control
{
    public Divider()
    {
        Height = 1;
        BackColor = Theme.Border;
    }
}

internal static class Clipboard2
{
    /// <summary>Clipboard.SetText, tolerating another process holding the clipboard.</summary>
    public static bool TrySet(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }
}
