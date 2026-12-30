using System;
using System.Collections.Generic;
using System.Linq;
using CodeWalker.GameFiles;
using CodeWalker.World;

namespace GtaAtlas.Render
{
    /// <summary>One drawable a ped can wear in a slot.</summary>
    /// <param name="Index">Position in the slot, as the game's natives count it.</param>
    /// <param name="Textures">How many textures it has.</param>
    public sealed record PedDrawable(int Index, int Textures);

    /// <summary>A component (0-11) or prop anchor of a loaded ped and what is on it.</summary>
    public sealed class PedSlot
    {
        internal PedSlot(bool prop, int index, IReadOnlyList<PedDrawable> drawables)
        {
            Prop = prop;
            Index = index;
            Drawables = drawables;
            Drawable = prop ? -1 : 0;
        }

        public bool Prop { get; }

        /// <summary>Component or anchor id.</summary>
        public int Index { get; }

        public string Title => PedNames.Title(Prop, Index);
        public IReadOnlyList<PedDrawable> Drawables { get; }

        /// <summary>Drawable worn; -1 for none.</summary>
        public int Drawable { get; internal set; }

        public int Texture { get; internal set; }

        /// <summary>Textures of the drawable worn.</summary>
        public int TextureCount => Drawable >= 0 && Drawable < Drawables.Count ? Drawables[Drawable].Textures : 0;
    }

    /// <summary>
    /// A ped with its files loaded and an outfit. <see cref="Wear"/> reads files, so call it off the UI thread; drawing
    /// takes <see cref="Sync"/>, so a frame never sees half a change.
    /// </summary>
    public sealed class PedModel
    {
        private readonly PedFiles _files;
        private readonly Dictionary<(bool, int), PedSlot> _bySlot;
        private readonly HashSet<(bool Prop, int Slot)> _changed = [];

        internal PedModel(PedFiles files, Ped ped, IReadOnlyList<PedSlot> slots)
        {
            _files = files;
            Ped = ped;
            Slots = slots;
            _bySlot = slots.ToDictionary(s => (s.Prop, s.Index));
        }

        public string Name => Ped.Name;

        /// <summary>Slots with something to choose from: components, then props.</summary>
        public IReadOnlyList<PedSlot> Slots { get; }

        internal Ped Ped { get; }
        internal object Sync { get; } = new();

        /// <summary>Props worn, by anchor.</summary>
        internal Dictionary<int, PedPart> Props { get; } = [];

        /// <summary>Marks the current outfit as the default <see cref="ResetOutfit"/> returns to.</summary>
        internal void SetDefaultOutfit() => _changed.Clear();

        private PedSlot Slot(bool prop, int index) => _bySlot.GetValueOrDefault((prop, index));

        /// <summary>Puts a drawable on a slot (-1 takes it off); out-of-range values are clamped. Blocks while files load.</summary>
        public void Wear(PedSlot slot, int drawable, int texture)
        {
            drawable = Math.Clamp(drawable, -1, slot.Drawables.Count - 1);
            texture = drawable < 0 ? 0 : Math.Clamp(texture, 0, Math.Max(0, slot.Drawables[drawable].Textures - 1));
            var part = drawable < 0 ? null : _files.Part(Ped, Ped.Name, slot.Prop, slot.Index, drawable, texture);
            lock (Sync)
            {
                slot.Drawable = drawable;
                slot.Texture = texture;
                Attach(slot.Prop, slot.Index, part);
            }
        }

        /// <summary>Goes back to the outfit it was loaded with.</summary>
        internal void ResetOutfit()
        {
            foreach (var (prop, index) in _changed.ToList())
            {
                if (Slot(prop, index) is { } slot)
                    Wear(slot, prop ? -1 : 0, 0);
                else
                    Attach(prop, index, null);
            }
            _changed.Clear();
        }

        /// <summary>Puts a part on, whatever collection it comes from; null clears the slot.</summary>
        internal void Attach(bool prop, int index, PedPart part)
        {
            lock (Sync)
            {
                _changed.Add((prop, index));
                if (prop)
                {
                    if (part == null)
                        Props.Remove(index);
                    else
                        Props[index] = part;
                    return;
                }
                Ped.DrawableNames[index] = part?.Name;
                Ped.Drawables[index] = part?.Drawable;
                Ped.Textures[index] = part?.Texture;
                Ped.Clothes[index] = part?.Cloth;
                Ped.Expressions[index] = part?.Expression;
            }
        }
    }

    /// <summary>Loaded files of one component or prop drawable. The drawable is a private copy: the renderer edits its skeleton.</summary>
    internal sealed record PedPart(string Name, Drawable Drawable, Texture Texture, ClothInstance Cloth, Expression Expression);
}
