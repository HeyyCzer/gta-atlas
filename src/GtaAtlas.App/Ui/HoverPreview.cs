using GtaAtlas.App.Browsing;
using GtaAtlas.Data;
using GtaAtlas.Render;

namespace GtaAtlas.App.Ui;

/// <summary>
/// Plays the animation under the mouse in the result list, over its card (or next to its row). One small viewport is
/// moved around; it's created on the first hover.
/// It waits outside the grid instead of being hidden: a frame presented while it hides would stay on the grid.
/// </summary>
internal sealed class HoverPreview : IDisposable
{
    private const int DelayMs = 180; // passing over cards shouldn't load them
    private static readonly Point Parked = new(-10_000, -10_000);

    private readonly AssetGridView _grid;
    private readonly AssetQueries _queries;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = DelayMs };
    private ModelViewport? _viewport;
    private GameAssets? _assets;
    private bool _paused;

    public HoverPreview(AssetGridView grid, AssetQueries queries)
    {
        _grid = grid;
        _queries = queries;
        _grid.HoverChanged += (_, _) => Restart();
        _timer.Tick += (_, _) => Load();
    }

    /// <summary>Game files to load from; nothing plays until they are set.</summary>
    public GameAssets? Assets
    {
        get => _assets;
        set
        {
            _assets = value;
            Restart();
        }
    }

    /// <summary>Stops playing, e.g. while the detail window is open.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            Restart();
        }
    }

    private void Restart()
    {
        _timer.Stop();
        if (_viewport is not null)
        {
            _viewport.Location = Parked;
            _viewport.Clear();
        }
        if (!_paused && Assets is { Ready.IsCompletedSuccessfully: true } && _grid.HoveredItem?.Kind is AssetKind.Anim or AssetKind.AnimDict)
            _timer.Start();
    }

    private void Load()
    {
        _timer.Stop();
        if (_grid.HoveredItem is not { } item || PreviewSources.ForThumbnail(_queries, ThumbKey.Of(item)) is not { } source)
            return;
        var bounds = _grid.HoverPreviewBounds;
        if (_viewport is null)
        {
            _viewport = new ModelViewport(Assets!, bounds.Size) { Passive = true, Location = Parked };
            // Clips without a model to show (cameras) never get here: their card stays as it is.
            _viewport.Drawn += (_, _) => _viewport.Location = _grid.HoverPreviewBounds.Location;
            _grid.Controls.Add(_viewport);
            _viewport.Visible = true;
        }
        _viewport.Size = bounds.Size;
        _viewport.Background = Theme.Tile(item.Kind);
        _viewport.Show(source);
    }

    public void Dispose()
    {
        _timer.Dispose();
        _viewport?.Close(); // releases the D3D device; a child form is not closed with its parent
        _viewport?.Dispose();
        _viewport = null;
    }
}
