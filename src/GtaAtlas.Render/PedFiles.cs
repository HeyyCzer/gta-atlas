using System;
using System.Collections.Generic;
using System.Linq;
using CodeWalker.GameFiles;
using CodeWalker.World;

namespace GtaAtlas.Render
{
    /// <summary>
    /// Finds and loads ped files. Created once, after <see cref="GameFileCache.InitPeds"/> (~2 s): that reads the ped list
    /// and variation data; this adds an index of component folders with every pack's files merged, because a patch ships
    /// only the files it changes. Reads files directly instead of through the cache queue, so nothing waits on a pump.
    /// </summary>
    internal sealed class PedFiles
    {
        private const string Idle = "idle";
        private static readonly string[] Freemode = ["mp_m_freemode_01", "mp_f_freemode_01"];

        private readonly GameFileCache _cache;
        private readonly Action<string> _error;

        // Folder name → file name → entry, and freemode variation files by name; later packs win.
        private readonly Dictionary<string, Dictionary<string, RpfFileEntry>> _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RpfFileEntry> _collections = new(StringComparer.OrdinalIgnoreCase);

        public PedFiles(GameFileCache cache, Action<string> error)
        {
            _cache = cache;
            _error = error;
            cache.LoadPeds = true;
            cache.InitPeds();
            var names = cache.PedsInitDict.Values.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var rpf in cache.ActiveMapRpfFiles.Values.Concat(cache.DlcActiveRpfs.SelectMany(WithChildren)))
                Index(rpf, names);
        }

        /// <summary>Every ped's name and the dictionary with its movement clips.</summary>
        public IEnumerable<(string Name, string ClipDict)> Peds => _cache.PedsInitDict.Values.Select(p => (p.Name, p.ClipDictionaryName));

        private static IEnumerable<RpfFile> WithChildren(RpfFile rpf) => rpf.Children == null ? [rpf] : [rpf, .. rpf.Children];

        private void Index(RpfFile rpf, HashSet<string> peds)
        {
            foreach (var entry in rpf.AllEntries ?? [])
            {
                if (entry is RpfDirectoryEntry { Files.Count: > 0 } dir && IsPedFolder(dir.NameLower, peds))
                {
                    if (!_folders.TryGetValue(dir.NameLower, out var files))
                        _folders[dir.NameLower] = files = new(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in dir.Files)
                        files[file.NameLower] = file;
                }
                else if (entry is RpfFileEntry ymt && ymt.NameLower.EndsWith(".ymt") && IsFreemode(ymt.NameLower))
                    _collections[ymt.NameLower[..^4]] = ymt;
            }
        }

        private static bool IsPedFolder(string name, HashSet<string> peds) =>
            IsFreemode(name) || peds.Contains(name) || (name.EndsWith("_p") && peds.Contains(name[..^2]));

        private static bool IsFreemode(string name) => Freemode.Any(p => name.StartsWith(p, StringComparison.Ordinal));

        /// <summary>Reads a file; null when missing or unreadable (logged).</summary>
        private T Load<T>(RpfFileEntry entry) where T : GameFile, PackedFile, new() => GameAssets.ReadFile<T>(_cache, entry, _error);

        /// <summary>
        /// Loads a ped in its first outfit (drawable 0 on every slot, no props), idling. Throws
        /// <see cref="ModelNotFoundException"/> when the game has no such ped or it has nothing to draw.
        /// </summary>
        public PedModel Load(string name)
        {
            var hash = (MetaHash)JenkHash.GenHash(name.ToLowerInvariant());
            if (!_cache.PedsInitDict.TryGetValue(hash, out var init))
                throw new ModelNotFoundException("Ped not found in game files.");

            var ped = new Ped
            {
                Name = name.ToLowerInvariant(),
                NameHash = hash,
                InitData = init,
                Yft = Load<YftFile>(_cache.GetYftEntry(hash)),
                Ydd = Load<YddFile>(_cache.GetYddEntry(hash)),
                Ytd = Load<YtdFile>(_cache.GetYtdEntry(hash)),
                Yed = Load<YedFile>(_cache.GetYedEntry(Hash(init.ExpressionDictionaryName))),
                Ymt = _cache.PedVariationsDict.GetValueOrDefault(hash),
                DrawableFilesDict = _cache.PedDrawableDicts.GetValueOrDefault(hash),
                TextureFilesDict = _cache.PedTextureDicts.GetValueOrDefault(hash),
                ClothFilesDict = _cache.PedClothDicts.GetValueOrDefault(hash),
            };
            if (ped.ClothFilesDict?.TryGetValue(hash, out var yld) == true)
                ped.Yld = Load<YldFile>(yld);
            ped.Skeleton = ped.Yft?.Fragment?.Drawable?.Skeleton?.Clone();
            ped.UpdateEntity();
            if (ped.Skeleton == null)
                throw new ModelNotFoundException("The ped has no skeleton file.");

            var info = ped.Ymt?.VariationInfo;
            var slots = new List<PedSlot>();
            for (var i = 0; i < PedNames.ComponentCount; i++)
            {
                var drawables = Components(info, i).Select((d, n) => new PedDrawable(n, d.TexData?.Length ?? 0)).ToList();
                if (drawables.Count > 0)
                    slots.Add(new PedSlot(false, i, drawables));
            }
            foreach (var anchor in (info?.PropInfo?.PropMetaData ?? []).GroupBy(p => (int)p.Data.anchorId).OrderBy(g => g.Key))
                slots.Add(new PedSlot(true, anchor.Key, Props(info, anchor.Key).Select((p, n) => new PedDrawable(n, p.TexData?.Length ?? 0)).ToList()));

            var model = new PedModel(this, ped, slots);
            foreach (var slot in slots.Where(s => !s.Prop))
                model.Wear(slot, 0, 0);
            model.SetDefaultOutfit();
            if (ped.Drawables.All(d => d == null))
                throw new ModelNotFoundException("The ped has no component models in the game files.");
            return model;
        }

        /// <summary>The ped's standing clip; for people whose own dictionary lacks one, a generic one. Null when there is none.</summary>
        public ClipMapEntry IdleClip(PedModel model)
        {
            var name = model.Name.ToLowerInvariant();
            return Find(model.Ped.InitData.ClipDictionaryName)
                ?? (name.StartsWith("a_c_") ? null : Find(name.Contains("_f_") ? "move_f@generic" : "move_m@generic"));

            ClipMapEntry Find(string dict) => Load<YcdFile>(_cache.GetYcdEntry(Hash(dict)))?.ClipMap?.GetValueOrDefault(Hash(Idle));
        }

        /// <summary>Loads a drawable of the ped's own variation data, or of a freemode clothing collection; null when its file is missing.</summary>
        public PedPart Part(Ped ped, string collection, bool prop, int slot, int drawable, int texture)
        {
            var own = collection.Equals(ped.Name, StringComparison.OrdinalIgnoreCase);
            // A patched base ymt counts here too: the cache keeps the last pack's.
            var info = own ? ped.Ymt?.VariationInfo : Collection(collection)?.VariationInfo;
            if (info == null)
                return null;
            return prop
                ? PropPart(ped, info, PedNames.PropFolder(ped.Name, collection), slot, drawable, texture)
                : ComponentPart(ped, info, collection, own, slot, drawable, texture);
        }

        private PedFile Collection(string name) => _collections.TryGetValue(name, out var entry) ? Load<PedFile>(entry) : null;

        private PedPart ComponentPart(Ped ped, MCPedVariationInfo info, string folder, bool own, int slot, int index, int texture)
        {
            var list = Components(info, slot);
            if (index < 0 || index >= list.Length)
                return null;
            var data = list[index];
            Drawable drawable = null;
            string name = null;
            foreach (var candidate in PedNames.ComponentCandidates(slot, index, data.PropMask))
            {
                name = candidate;
                drawable = (own ? ped.Ydd?.Dict?.GetValueOrDefault(Hash(candidate)) : null)
                    ?? First(Load<YddFile>(File(folder, candidate + ".ydd") ?? Own(own ? ped.DrawableFilesDict : null, candidate)));
                if (drawable != null)
                    break;
            }
            if (drawable == null)
                return null;

            // A few files are missing from the game: another texture of the drawable beats a white one.
            Texture diffuse = null;
            for (var i = texture; i < (data.TexData?.Length ?? 0) && diffuse == null; i++)
            {
                var tex = PedNames.ComponentTexture(slot, index, i, data.TexData[i].texId);
                diffuse = (own ? ped.Ytd?.TextureDict?.Dict?.GetValueOrDefault(Hash(tex)) : null)
                    ?? First(Load<YtdFile>(File(folder, tex + ".ytd") ?? Own(own ? ped.TextureFilesDict : null, tex)));
            }

            var clothData = (own ? ped.Yld?.Dict?.GetValueOrDefault(Hash(name)) : null)
                ?? Load<YldFile>(File(folder, name + ".yld") ?? Own(own ? ped.ClothFilesDict : null, name))?.ClothDictionary?.Clothes?.data_items?.FirstOrDefault();
            ClothInstance cloth = null;
            if (clothData != null)
            {
                cloth = new ClothInstance();
                cloth.Init(clothData, ped.Skeleton);
            }
            var expression = own ? ped.Yed?.ExprMap?.GetValueOrDefault(Hash(name)) : null;
            return new PedPart(name, (Drawable)drawable.ShallowCopy(), diffuse, cloth, expression);
        }

        private PedPart PropPart(Ped ped, MCPedVariationInfo info, string folder, int anchor, int index, int texture)
        {
            var list = Props(info, anchor);
            if (index < 0 || index >= list.Count)
                return null;
            var name = PedNames.Prop(anchor, index);
            // Small peds keep every prop in one <ped>_p.ydd/.ytd; the rest have a folder with a file per prop.
            var pack = Hash(folder);
            var drawable = First(Load<YddFile>(File(folder, name + ".ydd")))
                ?? Load<YddFile>(_cache.GetYddEntry(pack))?.Dict?.GetValueOrDefault(Hash(name));
            if (drawable == null)
                return null;
            var tex = PedNames.PropTexture(anchor, index, texture);
            var diffuse = First(Load<YtdFile>(File(folder, tex + ".ytd")))
                ?? Load<YtdFile>(_cache.GetYtdEntry(pack))?.TextureDict?.Dict?.GetValueOrDefault(Hash(tex));
            return new PedPart(name, (Drawable)drawable.ShallowCopy(), diffuse, null, null);
        }

        private RpfFileEntry File(string folder, string name) => _folders.GetValueOrDefault(folder)?.GetValueOrDefault(name);

        private static RpfFileEntry Own(Dictionary<MetaHash, RpfFileEntry> files, string name) => files?.GetValueOrDefault(Hash(name));

        private static Drawable First(YddFile ydd) => ydd?.Drawables?.FirstOrDefault();

        private static Texture First(YtdFile ytd) => ytd?.TextureDict?.Textures?.data_items?.FirstOrDefault();

        private static MetaHash Hash(string name) => JenkHash.GenHash((name ?? "").ToLowerInvariant());

        private static MCPVDrawblData[] Components(MCPedVariationInfo info, int slot)
        {
            var map = info?.ComponentIndices;
            if (map == null || slot >= map.Length || map[slot] == 255 || info.ComponentData3 == null || map[slot] >= info.ComponentData3.Length)
                return [];
            return info.ComponentData3[map[slot]].DrawblData3 ?? [];
        }

        private static List<MCPedPropMetaData> Props(MCPedVariationInfo info, int anchor) =>
            (info?.PropInfo?.PropMetaData ?? []).Where(p => p.Data.anchorId == anchor).OrderBy(p => p.Data.propId).ToList();
    }
}
