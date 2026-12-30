using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodeWalker.GameFiles;
using GtaAtlas.Core.Game;

namespace GtaAtlas.Render
{
    /// <summary>
    /// The app-wide CodeWalker <see cref="GameFileCache"/>: initialised once in the background (slow: scans every RPF
    /// and loads all archetypes) and pumped by a content thread that loads the files renderers ask for.
    /// Keys must already be loaded (<see cref="GameSession.Open"/>).
    /// </summary>
    public sealed class GameAssets : IDisposable
    {
        private const long CacheBytes = 2L << 30; // upstream default
        private const double CacheSeconds = 10;

        private readonly Thread _pump;
        private readonly Lazy<PedFiles> _peds;
        private readonly Action<string> _error;
        private volatile bool _running = true;

        private GameAssets(GameInstall install, Action<string> error)
        {
            Cache = new GameFileCache(CacheBytes, CacheSeconds, install.Folder, install.Gen9, "", false, "")
            {
                EnableDlc = true, // with no SelectedDlc, Init picks the latest one
                LoadAudio = false,
                LoadPeds = false, // PedFiles does it on demand
                LoadVehicles = false, // ~3 s of vehicles.meta/carcols; the preview loads the yft directly (LoadVehicle)
                BuildExtendedJenkIndex = false,
            };
            _error = error ??= _ => { };
            _peds = new Lazy<PedFiles>(() => new PedFiles(Cache, _error)); // ~2 s, so only when a ped is first shown
            Ready = Task.Run(() =>
            {
                var progress = InitProgress.ForFolder(install.Folder);
                Progress = progress;
                if (!CacheInit.TryInitWithoutMaps(Cache, install, s => Status = s, error, progress))
                {
                    Progress = null; // upstream init reports no stages
                    Cache.Init(s => Status = s, error);
                }
            });
            _pump = new Thread(Pump) { IsBackground = true, Name = "GameAssets content" };
            _pump.Start();
        }

        public GameFileCache Cache { get; }

        /// <summary>Completes when the cache is initialised; faults if the scan failed.</summary>
        public Task Ready { get; }

        /// <summary>Latest progress message from the cache scan.</summary>
        public string Status { get; private set; } = "Starting";

        /// <summary>Estimated init completion; null when unknown (fallback init path).</summary>
        public InitProgress Progress { get; private set; }

        /// <summary>User-facing name of the init stage, e.g. "Loading models".</summary>
        public string StageLabel =>
            Ready.IsFaulted ? "Game files failed to load"
            : Ready.IsCompleted ? "Game files ready"
            : Progress?.Label ?? "Loading game files";

        /// <summary><see cref="StageLabel"/> with the percentage when known, e.g. "Loading models 62%".</summary>
        public string Describe() =>
            Progress is { } p && !Ready.IsCompleted ? $"{StageLabel} {p.Value * 100:0}%" : StageLabel;

        public static GameAssets Start(GameInstall install, Action<string> error = null) => new(install, error);

        /// <summary>
        /// Loads a vehicle's models: <c>name_hi.yft</c> (high detail only) and <c>name.yft</c> (all LODs, lower top level),
        /// blocking until the content thread has read them. Null if the game has neither.
        /// Call off the UI thread, after <see cref="Ready"/>.
        /// </summary>
        public VehicleModels LoadVehicle(string name, int timeoutMs = 10000)
        {
            name = name.ToLowerInvariant();
            var hi = LoadFragment(name + "_hi", timeoutMs);
            var lods = LoadFragment(name, timeoutMs);
            return hi == null && lods == null ? null : new VehicleModels(hi, lods);
        }

        /// <summary>Loads <c>model.yft</c>; null if missing or without a drawable.</summary>
        public FragType LoadFragment(string model, int timeoutMs = 10000)
        {
            var hash = JenkHash.GenHash(model.ToLowerInvariant());
            if (Cache.GetYftEntry(hash) == null)
                return null;
            var yft = Wait(() => Cache.GetYft(hash), y => y is not { Loaded: false }, timeoutMs);
            return yft?.Fragment?.Drawable != null ? yft.Fragment : null;
        }

        /// <summary>Loads an archetype's drawable (ydr or ydd entry), blocking like <see cref="LoadVehicle"/>; null if missing.</summary>
        public DrawableBase LoadDrawable(Archetype archetype, int timeoutMs = 10000)
        {
            // No file to wait for (TryGetDrawable tries the ydd entry, then ydr, then yft).
            if (archetype.DrawableDict == 0 && Cache.GetYdrEntry(archetype.Hash) == null && Cache.GetYftEntry(archetype.Hash) == null)
                return null;
            return Wait(() => Cache.TryGetDrawable(archetype), d => d != null, timeoutMs);
        }

        /// <summary>Ped files; the first use reads the ped list and variation data (~2 s).</summary>
        internal PedFiles Peds => _peds.Value;

        /// <summary>
        /// Finds a clip by dictionary and name, blocking; null if missing. A later pack may replace a dictionary with one
        /// that lacks the clip, so every copy is searched, newest first.
        /// </summary>
        internal ClipMapEntry LoadClip(string dict, string clip)
        {
            var hash = JenkHash.GenHash(dict.ToLowerInvariant());
            var current = Cache.GetYcdEntry(hash);
            if (Find(ReadFile<YcdFile>(Cache, current, _error), clip) is { } found)
                return found;
            var file = dict + ".ycd";
            return Cache.AllRpfs
                .SelectMany(r => r.AllEntries ?? [])
                .OfType<RpfFileEntry>()
                .Where(e => e != current && e.NameLower.Equals(file, StringComparison.OrdinalIgnoreCase))
                .Reverse()
                .Select(e => Find(ReadFile<YcdFile>(Cache, e, _error), clip))
                .FirstOrDefault(c => c != null);
        }

        private static ClipMapEntry Find(YcdFile ycd, string clip)
        {
            if (ycd?.ClipMap == null)
                return null;
            // Most entries are keyed by the clip's name; texture clips by their model's, so compare names too.
            return ycd.ClipMap.GetValueOrDefault(JenkHash.GenHash(clip.ToLowerInvariant()))
                ?? ycd.ClipMapEntries?.FirstOrDefault(c => clip.Equals(ShortName(c?.Clip?.Name), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>"pack:/some_clip.clip" → "some_clip".</summary>
        private static string ShortName(string name) => name == null ? null : System.IO.Path.GetFileNameWithoutExtension(name.Replace("pack:/", ""));

        /// <summary>Loads a map file by its path inside the game folder, with archetypes resolved; null if missing or unreadable.</summary>
        internal YmapFile LoadMap(string path)
        {
            var ymap = ReadFile<YmapFile>(Cache, Cache.RpfMan.GetEntry(path) as RpfFileEntry, _error);
            ymap?.InitYmapEntityArchetypes(Cache);
            return ymap;
        }

        /// <summary>Places an interior at the origin, with its default entity sets; null if the archetype isn't an MLO.</summary>
        internal YmapEntityDef CreateInterior(uint hash)
        {
            if (Cache.GetArchetype(hash) is not MloArchetype arch)
                return null;
            var instance = new CMloInstanceDef
            {
                CEntityDef = new CEntityDef
                {
                    archetypeName = hash,
                    rotation = new SharpDX.Vector4(0, 0, 0, 1),
                    scaleXY = 1,
                    scaleZ = 1,
                    parentIndex = -1,
                    lodLevel = rage__eLodType.LODTYPES_DEPTH_ORPHANHD,
                    lodDist = arch.LodDist,
                },
            };
            var entity = new YmapEntityDef(null, 0, ref instance);
            entity.SetArchetype(arch); // creates the interior's entities
            entity.MloInstance?.InitYmapEntityArchetypes(Cache);
            return entity.MloInstance == null ? null : entity;
        }

        /// <summary>Reads and parses a file right away, without the cache or its queue; null when missing or unreadable (logged).</summary>
        internal static T ReadFile<T>(GameFileCache cache, RpfFileEntry entry, Action<string> error) where T : GameFile, PackedFile, new()
        {
            if (entry == null)
                return null;
            try
            {
                var file = new T { RpfFileEntry = entry, Name = entry.Name };
                if (!cache.RpfMan.LoadFile(file, entry))
                    return null;
                file.Loaded = true;
                return file;
            }
            catch (Exception e)
            {
                error($"{entry.Path}: {e.Message}");
                return null;
            }
        }

        /// <summary>Polls <paramref name="get"/> until <paramref name="done"/>; re-requesting matters, as the cache drops requests not renewed within 0.5 s.</summary>
        private static T Wait<T>(Func<T> get, Func<T, bool> done, int timeoutMs)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            var value = get();
            while (!done(value) && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(2);
                value = get();
            }
            return value;
        }

        private void Pump()
        {
            while (_running)
            {
                if (!Cache.IsInited)
                {
                    Thread.Sleep(20);
                    continue;
                }
                Cache.BeginFrame();
                if (!Cache.ContentThreadProc())
                    Thread.Sleep(5);
            }
        }

        public void Dispose()
        {
            _running = false;
            _pump.Join(1000);
        }
    }

    /// <summary>A vehicle's <c>_hi</c> model and its regular, multi-LOD one; either may be missing.</summary>
    public sealed record VehicleModels(FragType Hi, FragType Lods);
}
