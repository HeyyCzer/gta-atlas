using System.Collections.Concurrent;
using GtaAtlas.App.Browsing;
using GtaAtlas.App.Ui.Controls;
using GtaAtlas.Data;
using GtaAtlas.Render;

namespace GtaAtlas.App.Ui;

/// <summary>
/// The side panel tab that controls what the viewport shows, rebuilt when it shows something else: a ped's outfit, a
/// drawable's textures, the clips of a dictionary, an interior's rooms and entity sets, a map file's entities.
/// </summary>
internal sealed class PreviewOptions
{
    private readonly PreviewPane _preview;
    private readonly OptionList _list;
    private readonly Random _random = new();

    private AssetDetail? _detail;
    private IReadOnlyList<AssetSummary> _clips = [];
    private AssetSummary? _clip;

    // Outfit asked for, which the ped catches up with as files load.
    private readonly ConcurrentDictionary<PedSlot, (int Drawable, int Texture)> _outfit = [];
    private Task _dressing = Task.CompletedTask;

    private bool _worn = true; // kept while browsing clothes
    private int _room = -1;
    private bool _isolate;
    private SceneEntity? _entity;

    public PreviewOptions(PreviewPane preview, OptionList list)
    {
        _preview = preview;
        _list = list;
        list.PeekEnded += (_, _) => ClipPeeked?.Invoke(this, null);
        preview.ModelChanged += (_, _) =>
        {
            _outfit.Clear();
            _entity = null;
            _room = -1;
            Rebuild();
        };
    }

    /// <summary>A clip of the listed dictionary was picked.</summary>
    public event EventHandler<AssetSummary>? ClipPicked;

    /// <summary>The mouse rests on a clip of the list, to be played meanwhile; null when it left.</summary>
    public event EventHandler<AssetSummary?>? ClipPeeked;

    /// <summary>Texture picked for the clothing shown.</summary>
    public int Texture { get; private set; }

    /// <summary>Tab title for a kind; null when there is nothing to choose.</summary>
    public static string? Title(string kind) => kind switch
    {
        AssetKind.Ped => "Outfit",
        AssetKind.Clothing => "Textures",
        AssetKind.Anim or AssetKind.AnimDict => "Clips",
        AssetKind.Mlo => "Interior",
        AssetKind.Ymap => "Entities",
        _ => null,
    };

    /// <summary>
    /// Sets the asset the options are for, before it's loaded into the viewport.
    /// </summary>
    /// <param name="clips">Clips of the dictionary shown, and <paramref name="clip"/> the one playing.</param>
    public void Display(AssetDetail? detail, IReadOnlyList<AssetSummary> clips, AssetSummary? clip)
    {
        var sameList = clips.Count > 0 && ReferenceEquals(clips, _clips);
        _detail = detail;
        _clips = clips;
        _clip = clip;
        Texture = 0;
        Rebuild(sameList);
        if (!sameList && clip is not null)
            _list.Reveal(_list.Rows.ToList().FindIndex(r => r is OptionPick p && p.Selected()));
    }

    /// <summary>What to show for the asset, with the choices made here applied.</summary>
    public PreviewSource? Apply(PreviewSource? source) =>
        source is ClothingSource clothing ? clothing with { Worn = _worn, Texture = Texture } : source;

    private void Rebuild(bool keepScroll = true)
    {
        var rows = new List<OptionRow>();
        var view = _preview.Viewport;
        switch (_detail?.Asset.Kind)
        {
            case AssetKind.Ped when view?.Ped is { } ped:
                Outfit(rows, view, ped);
                break;
            case AssetKind.Clothing:
                Clothing(rows);
                break;
            case AssetKind.Anim or AssetKind.AnimDict:
                Clips(rows, view);
                break;
            // Most map files with an interior have nothing else.
            case AssetKind.Mlo or AssetKind.Ymap when view?.Scene is { } scene:
                if (scene.Rooms.Count > 0)
                    Interior(rows, view, scene);
                else
                    Map(rows, view, scene);
                break;
        }
        _list.EmptyText = view is null ? "Options show up here once the preview loads." : "Nothing to choose for this one.";
        _list.SetRows(rows, keepScroll);
    }

    private void Outfit(List<OptionRow> rows, ModelViewport view, PedModel ped)
    {
        (int Drawable, int Texture) Worn(PedSlot slot) => _outfit.GetValueOrDefault(slot, (slot.Drawable, slot.Texture));

        void Wear(PedSlot slot, int drawable, int texture)
        {
            _outfit[slot] = (drawable, texture);
            // One change at a time, skipping choices the user already stepped past.
            _dressing = _dressing.ContinueWith(_ =>
            {
                if (_outfit.TryGetValue(slot, out var wanted) && wanted == (drawable, texture))
                    ped.Wear(slot, drawable, texture);
            }, TaskScheduler.Default);
            Rebuild();
        }

        rows.Add(new OptionToggle("Idle movement", null, () => view.Playback.Playing, on => view.Playback.Playing = on));
        rows.Add(new OptionPick("Random outfit", null, () => false, () =>
        {
            foreach (var slot in ped.Slots)
            {
                var drawable = _random.Next(slot.Prop ? -1 : 0, slot.Drawables.Count);
                Wear(slot, drawable, drawable < 0 ? 0 : _random.Next(Math.Max(1, slot.Drawables[drawable].Textures)));
            }
        }));

        foreach (var group in ped.Slots.GroupBy(s => s.Prop))
        {
            rows.Add(new OptionHeader(group.Key ? "Props" : "Components"));
            foreach (var slot in group)
            {
                var first = slot.Prop ? -1 : 0;
                var count = slot.Drawables.Count;
                rows.Add(new OptionStepper(slot.Title,
                    () => Worn(slot).Drawable is >= 0 and var d ? $"{d}  /  {count - 1}" : "None",
                    step => Wear(slot, Cycle(Worn(slot).Drawable + step, first, count), 0)));
                var textures = Worn(slot).Drawable is var worn and >= 0 && worn < count ? slot.Drawables[worn].Textures : 0;
                if (textures > 1)
                    rows.Add(new OptionStepper("    Texture", () => $"{Worn(slot).Texture}  /  {textures - 1}",
                        step => Wear(slot, Worn(slot).Drawable, Cycle(Worn(slot).Texture + step, 0, textures))));
            }
        }
    }

    /// <summary>Wraps a value into [first, end).</summary>
    private static int Cycle(int value, int first, int end) => value < first ? end - 1 : value >= end ? first : value;

    private void Clothing(List<OptionRow> rows)
    {
        rows.Add(new OptionToggle("Worn by the ped", null, () => _worn, on =>
        {
            _worn = on;
            _preview.Reload(Apply);
        }));
        var textures = AssetText.ClothingTextures(_detail!.Data);
        rows.Add(new OptionHeader("Textures", textures.Count.ToString()));
        for (var i = 0; i < textures.Count; i++)
        {
            var texture = i;
            rows.Add(new OptionPick(textures[i] ?? $"Texture {i}", textures[i] is null ? null : i.ToString(), () => Texture == texture, () =>
            {
                Texture = texture;
                _preview.Reload(Apply, keepCamera: true);
            }));
        }
    }

    private void Clips(List<OptionRow> rows, ModelViewport? view)
    {
        if (view?.ClipTarget is { } target)
        {
            if (view.Ped is not null)
                rows.Add(new OptionToggle("Root motion", "moves off the spot", () => view.RootMotion, on => view.RootMotion = on));
            if (target is not ClipTarget.Body)
                rows.Add(new OptionHeader(target switch
                {
                    ClipTarget.Partial => "Moves only some bones",
                    ClipTarget.Face => "Moves only the face",
                    ClipTarget.Object => "Made for an object",
                    ClipTarget.Camera => "Made for a camera",
                    _ => "Scrolls a model's textures",
                }));
        }
        rows.Add(new OptionHeader("Clips in this dictionary", _clips.Count.ToString("N0")));
        foreach (var clip in _clips)
            rows.Add(new OptionPick(clip.Name, null, () => clip.Id == _clip?.Id, () => ClipPicked?.Invoke(this, clip),
                () => ClipPeeked?.Invoke(this, clip)));
    }

    private void Interior(List<OptionRow> rows, ModelViewport view, SceneModel scene)
    {
        rows.Add(new OptionToggle("Only the picked room", null, () => _isolate, on =>
        {
            _isolate = on;
            GoTo(_room);
        }));
        rows.Add(new OptionToggle("Night", null, () => scene.Night, on => scene.Night = on));
        MissingNote(rows, scene);

        rows.Add(new OptionHeader("Rooms", scene.Rooms.Count.ToString()));
        rows.Add(new OptionPick("Whole interior", null, () => _room < 0, () => GoTo(-1)));
        foreach (var room in scene.Rooms)
            rows.Add(new OptionPick(room.Name, Objects(room.Entities), () => _room == room.Index, () => GoTo(room.Index)));

        if (scene.Sets.Count > 0)
        {
            rows.Add(new OptionHeader("Entity sets", scene.Sets.Count.ToString()));
            foreach (var set in scene.Sets)
                rows.Add(new OptionToggle(set.Name, Objects(set.Entities), () => set.Visible, on => scene.Show(set, on)));
        }

        void GoTo(int index)
        {
            _room = index;
            scene.Room = _isolate ? index : -1;
            if (!_isolate && scene.Rooms.FirstOrDefault(r => r.Index == index) is { } room)
                view.EnterRoom(room);
            else
                view.ResetCamera();
        }
    }

    private void Map(List<OptionRow> rows, ModelViewport view, SceneModel scene)
    {
        rows.Add(new OptionToggle("Night", null, () => scene.Night, on => scene.Night = on));
        rows.Add(new OptionPick("Show everything", null, () => _entity is null, () =>
        {
            _entity = null;
            view.ResetCamera();
        }));
        MissingNote(rows, scene);
        if (scene.HasGrass)
            rows.Add(new OptionHeader("Has grass", "zoom in to see it"));
        if (scene.HasLights)
            rows.Add(new OptionHeader("Has distant lights", "shown at night"));
        if (scene.Entities.Count == 0)
            return;
        rows.Add(new OptionHeader("Entities", scene.Entities.Count.ToString("N0")));
        foreach (var entity in scene.Entities.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var p = entity.Position;
            rows.Add(new OptionPick(entity.Name, FormattableString.Invariant($"{p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}"), () => _entity == entity, () =>
            {
                _entity = entity;
                view.Focus(entity);
            }));
        }
    }

    private static void MissingNote(List<OptionRow> rows, SceneModel scene)
    {
        if (scene.Missing > 0)
            rows.Add(new OptionHeader($"{Objects(scene.Missing)} not in the game files"));
    }

    private static string Objects(int count) => count == 1 ? "1 object" : $"{count:N0} objects";
}
