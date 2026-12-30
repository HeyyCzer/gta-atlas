using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaAtlas.Render
{
    /// <summary>An entity placed in a scene.</summary>
    public sealed class SceneEntity
    {
        internal SceneEntity(YmapEntityDef def) => Def = def;

        internal YmapEntityDef Def { get; }
        public string Name => Def.Name;
        public Vector3 Position => Def.Position;
        internal Vector3 Center => (Def.BBMin + Def.BBMax) * 0.5f;
        internal float Radius => (Def.BBMax - Def.BBMin).Length() * 0.5f;
    }

    /// <summary>A room of an interior, with the box around its contents.</summary>
    public sealed record SceneRoom(int Index, string Name, int Entities, Vector3 BBMin, Vector3 BBMax);

    /// <summary>A named group of interior entities scripts can switch on (furniture styles, upgrades...).</summary>
    public sealed class SceneSet
    {
        internal SceneSet(string name, int entities, bool visible)
        {
            Name = name;
            Entities = entities;
            Visible = visible;
        }

        public string Name { get; }
        public int Entities { get; }
        public bool Visible { get; internal set; }
    }

    /// <summary>
    /// Entities of an interior or a map file, and which of them to draw. Changing what's visible swaps the draw list, so
    /// the render thread never sees it half built.
    /// </summary>
    public sealed partial class SceneModel
    {
        private const uint ProxyArchetype = 1 << 11; // only casts shadows
        private const uint ProxyEntity = 1 << 23 | 1 << 25 | 1 << 27; // only in shadows, reflections, water reflections
        private const uint ProxyEntityExact = 1 << 29; // real models carry this bit too, but not alone
        private const int NoonHour = 12, NightHour = 23;

        private readonly GameFileCache _cache;
        private readonly List<(SceneEntity Entity, SceneSet Set)> _all = [];
        private readonly Dictionary<int, HashSet<int>> _roomContents = [];
        private volatile YmapEntityDef[] _visible = [];
        private int _room = -1;
        private bool _night;

        private SceneModel(GameFileCache cache) => _cache = cache;

        /// <summary>An interior shown on its own at the origin.</summary>
        internal static SceneModel Interior(YmapEntityDef mlo, GameFileCache cache)
        {
            var scene = new SceneModel(cache);
            scene.AddInterior(mlo, single: true);
            scene.Refresh();
            return scene;
        }

        /// <summary>
        /// The entities of a map file, interiors included. Only the most detailed ones: an entity with children in the
        /// same file is their low-detail stand-in. Takes the file over.
        /// </summary>
        internal static SceneModel Map(YmapFile ymap, GameFileCache cache)
        {
            var scene = new SceneModel(cache);
            var entities = (ymap.AllEntities ?? []).Where(e => e.Children == null).ToList();
            var interiors = entities.Count(e => e.MloInstance != null);
            foreach (var entity in entities)
            {
                if (entity.MloInstance != null)
                    scene.AddInterior(entity, interiors == 1);
                else
                    scene.Add(entity, null);
            }
            if (ymap.GrassInstanceBatches is { Length: > 0 } || ymap.DistantLODLights?.positions is { Length: > 0 })
            {
                ymap.AllEntities = null; // drawn one by one from here; the renderer's own pass is for the rest
                scene.Extras = ymap;
                scene.HasLights = ymap.DistantLODLights?.positions is { Length: > 0 };
            }
            scene.Content = Describe(ymap);
            scene.Refresh();
            return scene;
        }

        /// <summary>What a map file without models has instead, for people; null when it's empty.</summary>
        private static string Describe(YmapFile ymap)
        {
            var parts = new List<string>();
            Count(ymap.LODLights?.LodLights?.Length, "distant light");
            Count(ymap.BoxOccluders?.Length + (ymap.OccludeModels?.Length ?? 0) ?? ymap.OccludeModels?.Length, "occluder");
            Count(ymap.TimeCycleModifiers?.Length, "timecycle modifier");
            Count(ymap.CarGenerators?.Length, "car generator");
            return parts.Count == 0 ? null : string.Join(", ", parts);

            void Count(int? count, string what)
            {
                if (count > 0)
                    parts.Add($"{count:N0} {what}{(count == 1 ? "" : "s")}");
            }
        }

        private readonly List<SceneRoom> _rooms = [];
        private readonly List<SceneSet> _sets = [];

        /// <summary>Grass and distant lights, which the renderer draws from the map file itself; null without any.</summary>
        internal YmapFile Extras { get; private set; }

        /// <summary>Distant street and building lights, that only shine at night.</summary>
        public bool HasLights { get; private set; }

        public bool HasGrass => Extras?.GrassInstanceBatches is { Length: > 0 };

        /// <summary>What the map file has besides models, e.g. "12 occluders"; null when nothing.</summary>
        public string Content { get; private set; }

        public IReadOnlyList<SceneRoom> Rooms => _rooms;
        public IReadOnlyList<SceneSet> Sets => _sets;

        /// <summary>Everything that can be shown, entity sets included.</summary>
        public IReadOnlyList<SceneEntity> Entities { get; private set; } = [];

        /// <summary>Entities whose model isn't in the game files.</summary>
        public int Missing { get; private set; }

        public int VisibleCount => _visible.Length;

        /// <summary>Room whose contents are shown alone; -1 shows all of them.</summary>
        public int Room
        {
            get => _room;
            set
            {
                _room = value;
                Refresh();
            }
        }

        /// <summary>Shows what the game shows at night (lit windows) instead of at noon.</summary>
        public bool Night
        {
            get => _night;
            set
            {
                _night = value;
                Refresh();
            }
        }

        public void Show(SceneSet set, bool visible)
        {
            set.Visible = visible;
            Refresh();
        }

        internal YmapEntityDef[] Visible => _visible;
        internal Vector3 BBMin { get; private set; }
        internal Vector3 BBMax { get; private set; }

        /// <param name="single">The scene is this interior, so its rooms and entity sets are offered.</param>
        private void AddInterior(YmapEntityDef mlo, bool single)
        {
            var instance = mlo.MloInstance;
            foreach (var entity in instance.Entities ?? [])
                Add(entity, null);
            var sources = instance.EntitySets ?? [];
            var initial = DefaultSets(sources.Select(s => (s.EntitySet?.Name, s.VisibleOrForced)).ToList());
            for (var i = 0; i < sources.Length; i++)
            {
                var set = new SceneSet(sources[i].EntitySet?.Name ?? "", sources[i].Entities?.Count ?? 0, initial[i]);
                if (single)
                    _sets.Add(set);
                else if (!set.Visible)
                    continue;
                foreach (var entity in sources[i].Entities ?? [])
                    Add(entity, set);
            }
            if (single)
                AddRooms((MloArchetype)mlo.Archetype);
        }

        private void AddRooms(MloArchetype archetype)
        {
            foreach (var room in archetype.rooms ?? [])
            {
                var contents = (room.AttachedObjects ?? []).Select(i => (int)i).ToHashSet();
                _roomContents[room.Index] = contents;
                var drawn = _all.Where(e => e.Set == null && contents.Contains(e.Entity.Def.Index)).Select(e => e.Entity.Def).ToList();
                if (drawn.Count == 0)
                    continue;
                var (min, max) = Extents(drawn); // the box in the file is unusable
                _rooms.Add(new SceneRoom(room.Index, room.RoomName, drawn.Count, min, max));
            }
        }

        /// <summary>
        /// Sets to start with. No file says which ones the game's scripts turn on, but without their "shell" set some
        /// interiors are furniture floating in the dark.
        /// </summary>
        internal static bool[] DefaultSets(IReadOnlyList<(string Name, bool Visible)> sets)
        {
            var visible = sets.Select(s => s.Visible).ToArray();
            if (visible.Contains(true))
                return visible;
            var shell = sets.Select(s => s.Name).ToList().FindIndex(n => n?.Contains("shell", StringComparison.OrdinalIgnoreCase) == true);
            if (shell >= 0)
                visible[shell] = true;
            return visible;
        }

        private void Add(YmapEntityDef entity, SceneSet set)
        {
            if (entity.Archetype is { } proxy && IsProxy(proxy._BaseArchetypeDef.flags, entity._CEntityDef.flags, entity.Name, entity.MloParent != null))
                return;
            if (entity.Archetype is { } archetype && HasModel(archetype))
                _all.Add((new SceneEntity(entity), set));
            else
                Missing++;
        }

        private bool HasModel(Archetype archetype) => archetype.DrawableDict != 0
            ? _cache.GetYddEntry(archetype.DrawableDict) != null
            : _cache.GetYdrEntry(archetype.Hash) != null || _cache.GetYftEntry(archetype.Hash) != null;

        /// <summary>
        /// Stand-ins the game only draws into shadows or reflections: black slabs and white planes in a preview. Most have
        /// a flag; the rest are told by name, more loosely in interiors, where nothing else is called "prox".
        /// </summary>
        internal static bool IsProxy(uint archetypeFlags, uint entityFlags, string name, bool interior) =>
            (archetypeFlags & ProxyArchetype) != 0
            || (entityFlags & ProxyEntity) != 0
            || entityFlags == ProxyEntityExact
            || (interior && name.Contains("prox", StringComparison.OrdinalIgnoreCase))
            || ProxyName().IsMatch(name);

        [GeneratedRegex("(shad(ow)?|refl(ect(ion)?)?|mirror(refl)?|l(ig|it|ight)?)_?prox(y)?|proxy_l_|shadowonly|shadow_?blocker", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ProxyName();

        private void Refresh()
        {
            if (Entities.Count != _all.Count)
                Entities = _all.Select(e => e.Entity).ToList();
            var contents = _room >= 0 ? _roomContents.GetValueOrDefault(_room) : null;
            var hour = _night ? NightHour : NoonHour;
            _visible = _all
                .Where(e => e.Set?.Visible != false)
                .Where(e => contents == null || (e.Set == null && contents.Contains(e.Entity.Def.Index)))
                .Select(e => e.Entity.Def)
                .Where(e => e.Archetype is not TimeArchetype timed || timed.IsActive(hour))
                .ToArray();
            Frame();
        }

        /// <summary>Picks the boxes the camera frames, and the one around them.</summary>
        private void Frame()
        {
            IReadOnlyCollection<BoundingBox> boxes = _visible.Select(Box).ToList();
            if (_room < 0 && _rooms.Any(r => r.Index > 0))
            {
                // Room 0 ("limbo") has the shell, and often a backdrop much larger than the interior.
                var indoors = _roomContents.Where(r => r.Key > 0).SelectMany(r => r.Value).ToHashSet();
                var inside = _visible.Where(e => e.MloEntitySet == null && indoors.Contains(e.Index)).Select(Box).ToList();
                if (inside.Count > 0)
                    boxes = inside;
            }
            if (boxes.Count == 0 && HasGrass)
            {
                // Grass is only visible from up close: start at the middlemost patch.
                var patches = Extras.GrassInstanceBatches.Select(b => new BoundingBox(b.AABBMin, b.AABBMax)).ToList();
                var middle = Middle(patches);
                boxes = [patches.MinBy(b => Vector3.DistanceSquared(b.Center, middle))];
            }
            if (boxes.Count == 0 && HasLights)
                boxes = Extras.DistantLODLights.positions.Select(p => p.ToVector3()).Select(p => new BoundingBox(p - 1, p + 1)).ToList();
            Boxes = boxes.Count > 0 ? WithoutOutliers(boxes) : [new BoundingBox(new Vector3(-1), new Vector3(1))];
            (BBMin, BBMax) = Around(Boxes);
        }

        /// <summary>What the camera frames.</summary>
        internal IReadOnlyList<BoundingBox> Boxes { get; private set; } = [];

        private static BoundingBox Box(YmapEntityDef entity) => new(entity.BBMin, entity.BBMax);

        private static (Vector3 Min, Vector3 Max) Extents(IEnumerable<YmapEntityDef> entities) => Around(WithoutOutliers(entities.Select(Box).ToList()));

        private static (Vector3 Min, Vector3 Max) Around(IEnumerable<BoundingBox> boxes)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var box in boxes)
            {
                min = Vector3.Min(min, box.Minimum);
                max = Vector3.Max(max, box.Maximum);
            }
            return (min, max);
        }

        /// <summary>Leaves out the few boxes placed far from the rest: they would shrink everything else to a dot.</summary>
        internal static List<BoundingBox> WithoutOutliers(IReadOnlyCollection<BoundingBox> boxes)
        {
            var middle = Middle(boxes);
            var distances = boxes.Select(b => Vector3.Distance(b.Center, middle)).Order().ToList();
            var limit = Math.Max(50, distances[(int)(distances.Count * 0.9)] * 4);
            return boxes.Where(b => Vector3.Distance(b.Center, middle) <= limit).ToList();
        }

        private static Vector3 Middle(IReadOnlyCollection<BoundingBox> boxes) =>
            new(Median(boxes.Select(b => b.Center.X)), Median(boxes.Select(b => b.Center.Y)), Median(boxes.Select(b => b.Center.Z)));

        private static float Median(IEnumerable<float> values)
        {
            var sorted = values.Order().ToList();
            return sorted[sorted.Count / 2];
        }
    }
}
