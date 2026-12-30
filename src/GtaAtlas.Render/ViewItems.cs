using System;
using System.Collections.Generic;
using System.Linq;
using CodeWalker;
using CodeWalker.GameFiles;
using CodeWalker.Rendering;
using SharpDX;

namespace GtaAtlas.Render
{
    /// <summary>Something a view can draw: a model alone at the origin, a ped, or a scene in world coordinates.</summary>
    internal abstract class ViewItem
    {
        public virtual Vector3 BBMin { get; protected init; }
        public virtual Vector3 BBMax { get; protected init; }

        /// <summary>Boxes the camera has to fit; tighter than the one around them all.</summary>
        public virtual IReadOnlyList<BoundingBox> Boxes => [new BoundingBox(BBMin, BBMax)];

        public IReadOnlyList<DetailLevel> Lods { get; protected init; } = [DetailLevel.High];

        /// <summary>Camera yaw that shows the model's front three-quarter view (props face -Y, vehicles and peds +Y).</summary>
        public float FrontYaw { get; protected init; } = -0.25f * MathUtil.Pi;

        /// <summary>Camera pitch to start at.</summary>
        public float FrontPitch { get; protected init; } = 0.3f;

        public virtual bool HasSkeleton => false;

        /// <summary>Clip that moves the item; null when it's still.</summary>
        public ClipPlayer Clip { get; protected init; }

        /// <summary>The clip is what's being looked at, not just an idle stance.</summary>
        public bool IsClip { get; protected init; }

        public PedModel Ped { get; protected init; }
        public SceneModel Scene { get; protected init; }

        /// <summary>Models of the last <see cref="Render"/> still loading, for items made of several.</summary>
        public int Pending { get; protected set; }

        /// <summary>Queues the item for drawing. Render thread, with <see cref="Clip"/> already set to the wanted time.</summary>
        public abstract void Render(Renderer renderer, DetailLevel lod, bool rootMotion);

        /// <summary>
        /// Loads what a source describes, blocking; call off the UI thread after <see cref="GameAssets.Ready"/>.
        /// Throws <see cref="ModelNotFoundException"/> when there is nothing to show.
        /// </summary>
        public static ViewItem Load(GameAssets assets, PreviewSource source, PedCache peds) => source switch
        {
            PropSource p => Prop(assets, p.Hash),
            VehicleSource v => new VehicleItem(assets.LoadVehicle(v.Name) ?? throw new ModelNotFoundException("Vehicle model not found in game files."), v.Name),
            PedSource p => IdlePed(assets, p.Name),
            ClothingSource c => ClothingItem.Load(peds, c, assets),
            ClipSource c => Animation(assets, c, peds),
            MloSource m => new SceneItem(SceneModel.Interior(
                assets.CreateInterior(m.Hash) ?? throw new ModelNotFoundException("Interior not found in game files."), assets.Cache)),
            YmapSource y => new SceneItem(SceneModel.Map(
                assets.LoadMap(y.Path) ?? throw new ModelNotFoundException("Map file not found in game files."), assets.Cache)),
            _ => throw new ArgumentException($"No preview for {source}", nameof(source)),
        };

        private static ArchetypeItem Prop(GameAssets assets, uint hash, ClipPlayer clip = null)
        {
            var arch = assets.Cache.GetArchetype(hash) ?? throw new ModelNotFoundException("Archetype not found in game files.");
            var drawable = assets.LoadDrawable(arch) ?? throw new ModelNotFoundException("Model file not found in game files.");
            return new ArchetypeItem(arch, drawable, clip);
        }

        private static PedItem IdlePed(GameAssets assets, string name)
        {
            var ped = assets.Peds.Load(name);
            return new PedItem(ped, Idle(assets, ped), isClip: false);
        }

        /// <summary>A player for the ped's standing clip; null if it has none.</summary>
        protected static ClipPlayer Idle(GameAssets assets, PedModel ped) => assets.Peds.IdleClip(ped) is { } idle ? new ClipPlayer(idle) : null;

        private static ViewItem Animation(GameAssets assets, ClipSource source, PedCache peds)
        {
            var clip = new ClipPlayer(assets.LoadClip(source.Dict, source.Clip) ?? throw new ModelNotFoundException("Clip not found in game files."));
            if (source.Ped == null)
            {
                if (clip.Target == ClipTarget.Camera)
                    throw new ModelNotFoundException("this clip moves a camera, not a model.");
                if (clip.Target is ClipTarget.Object or ClipTarget.Texture)
                    return Object(assets, source, clip) ?? throw new ModelNotFoundException(
                        clip.Target == ClipTarget.Object
                            ? "this clip moves an object, and its name doesn't tell which. Pick a ped to try it on."
                            : "this clip scrolls the textures of a model its name doesn't tell.");
            }
            var name = source.Ped ?? ClipActors.Ped(source.Dict, source.Clip, assets.Peds.Peds);
            var ped = peds.Get(name);
            var stance = Idle(assets, ped);
            BoundingBox? view = clip.Target == ClipTarget.Face ? PedItem.Around(ped, stance, 0.2f, PedItem.Head) : null;
            return new PedItem(ped, clip, isClip: true, view, stance: stance);
        }

        /// <summary>The prop a clip is named after (or its dictionary is), playing it; null when neither names one.</summary>
        private static ArchetypeItem Object(GameAssets assets, ClipSource source, ClipPlayer clip)
        {
            foreach (var name in new[] { ClipActors.ModelName(source.Clip), source.Dict })
            {
                var hash = JenkHash.GenHash(name.ToLowerInvariant());
                if (assets.Cache.GetArchetype(hash) is null or MloArchetype)
                    continue;
                try
                {
                    // Texture clips are played by the renderer itself, from the archetype's own dictionary.
                    return Prop(assets, hash, clip.Target == ClipTarget.Object ? clip : null);
                }
                catch (ModelNotFoundException)
                {
                }
            }
            return null;
        }
    }

    internal sealed class ArchetypeItem : ViewItem
    {
        private readonly Archetype _archetype;
        private readonly YmapEntityDef _entity; // only for clips: carries the movement

        public ArchetypeItem(Archetype archetype, DrawableBase drawable, ClipPlayer clip = null)
        {
            _archetype = archetype;
            BBMin = archetype.BBMin;
            BBMax = archetype.BBMax;
            Lods = ModelLods.Available(drawable);
            HasSkeleton = drawable.Skeleton?.Bones?.Items is { Length: > 1 };
            if (clip == null)
                return;
            Clip = clip;
            IsClip = true;
            _entity = new YmapEntityDef();
            _entity.SetArchetype(archetype);
        }

        public override bool HasSkeleton { get; }

        public override void Render(Renderer renderer, DetailLevel lod, bool rootMotion)
        {
            if (Clip != null)
            {
                // An object's movement is the point of its clip, so it always shows.
                var (position, rotation) = Clip.RootMotion(Clip.Entry.PlayTime);
                _entity.SetPosition(position);
                _entity.SetOrientation(rotation);
            }
            renderer.RenderArchetype(_archetype, _entity, null, false, Clip?.Entry);
        }
    }

    internal sealed class VehicleItem : ViewItem
    {
        private readonly VehicleModels _models;
        private readonly uint _txd;

        /// <summary>Same as Renderer.RenderVehicle, without CodeWalker's Vehicle (which needs the slow vehicles.meta load).</summary>
        public VehicleItem(VehicleModels models, string name)
        {
            _models = models;
            _txd = JenkHash.GenHash(name.ToLowerInvariant()); // the vehicle's own ytd shares its model name
            var main = (models.Hi ?? models.Lods).Drawable;
            BBMin = main.BoundingBoxMin;
            BBMax = main.BoundingBoxMax;
            Lods = ModelLods.Vehicle(models.Hi?.Drawable, models.Lods?.Drawable);
            FrontYaw = 0.75f * MathUtil.Pi;
        }

        public override bool HasSkeleton => true;

        public override void Render(Renderer renderer, DetailLevel lod, bool rootMotion)
        {
            var hi = ModelLods.UsesHi(_models.Hi?.Drawable, _models.Lods?.Drawable, lod);
            renderer.RenderFragment(null, null, hi ? _models.Hi : _models.Lods, _txd);
        }
    }

    /// <summary>A dressed ped, standing or playing a clip.</summary>
    internal class PedItem : ViewItem
    {
        public const float Flesh = 0.17f; // from the outermost bones to the skin, hair and shoes
        public const ushort Head = 31086, LeftHand = 18905, RightHand = 57005;

        /// <summary>Bones prop anchors hang from, by anchor id.</summary>
        private static readonly ushort[] AnchorBones =
            [Head, Head, Head, Head, LeftHand, RightHand, 61007, 43810, 11816, 14201, 52301, 60309, 28422];

        private readonly YmapEntityDef _propEntity = new();
        private readonly ClipPlayer _stance;
        private bool _posed;

        public PedItem(PedModel ped, ClipPlayer clip, bool isClip, BoundingBox? view = null, float yaw = 0.85f * MathUtil.Pi, ClipPlayer stance = null)
        {
            Ped = ped;
            Clip = clip;
            IsClip = isClip;
            _stance = stance;
            FrontYaw = (stance ?? clip) == null ? yaw + MathUtil.Pi : yaw; // standing turns the skeleton around from its rest pose
            FrontPitch = 0.15f;
            var box = view ?? ClipPlayer.Bounds(ped.Ped.Skeleton, clip, Flesh, stance: stance);
            BBMin = box.Minimum;
            BBMax = box.Maximum;
            Lods = ped.Ped.Drawables.Where(d => d != null).Select(ModelLods.Available).MaxBy(l => l.Count) ?? [DetailLevel.High];
        }

        public override bool HasSkeleton => true;

        /// <summary>Box around one bone of the ped as a clip starts.</summary>
        public static BoundingBox Around(PedModel ped, ClipPlayer clip, float margin, ushort bone) =>
            ClipPlayer.Bounds(ped.Ped.Skeleton, clip, margin, samples: 1, b => b.Tag == bone);

        public override void Render(Renderer renderer, DetailLevel lod, bool rootMotion)
        {
            lock (Ped.Sync)
            {
                var ped = Ped.Ped;
                if (!_posed)
                {
                    _posed = true; // bones the clip doesn't move would keep the last clip's pose
                    ped.Skeleton.ResetBoneTransforms();
                    _stance?.Pose(ped.Skeleton, 0);
                }
                ped.AnimClip = Clip?.Entry;
                (ped.Position, ped.Rotation) = rootMotion && Clip != null ? Clip.RootMotion(Clip.Entry.PlayTime) : (Vector3.Zero, Quaternion.Identity);
                ped.UpdateEntity();
                renderer.RenderPed(ped); // poses the skeleton as it goes

                foreach (var (anchor, prop) in Ped.Props)
                {
                    if (!ped.Skeleton.BonesMap.TryGetValue(AnchorBones[Math.Clamp(anchor, 0, AnchorBones.Length - 1)], out var bone))
                        continue;
                    bone.AnimTransform.Decompose(out _, out var rotation, out var position);
                    _propEntity.SetPosition(ped.Position + ped.Rotation.Multiply(position));
                    _propEntity.SetOrientation(ped.Rotation * rotation);
                    renderer.RenderDrawable(prop.Drawable, null, _propEntity, 0, null, prop.Texture);
                }
            }
        }
    }

    /// <summary>One clothing drawable without the ped.</summary>
    internal sealed class ClothingItem : ViewItem
    {
        /// <summary>Stands a prop up: they are in the space of the bone they hang from, X up the head or along the arm and Y forward.</summary>
        private static readonly Quaternion Upright = Quaternion.RotationMatrix(new Matrix(
            0, 0, 1, 0,
            0, -1, 0, 0,
            1, 0, 0, 0,
            0, 0, 0, 1));

        private readonly PedPart _part;
        private readonly YmapEntityDef _entity; // only for props: turns them

        private ClothingItem(PedPart part, bool prop)
        {
            _part = part;
            var corners = Bounds(part.Drawable).GetCorners();
            if (prop)
            {
                _entity = new YmapEntityDef();
                _entity.SetPosition(Vector3.Zero); // (1, 1, 1) by default
                _entity.SetOrientation(Upright);
                corners = corners.Select(c => Upright.Multiply(c)).ToArray();
            }
            BBMin = corners.Aggregate(Vector3.Min);
            BBMax = corners.Aggregate(Vector3.Max);
            Lods = ModelLods.Available(part.Drawable);
            FrontYaw = -0.15f * MathUtil.Pi; // clothes are modelled on the rest pose, which faces -Y
            FrontPitch = 0.15f;
        }

        /// <summary>The drawable alone, or worn by its ped with the camera on that part of the body.</summary>
        public static ViewItem Load(PedCache peds, ClothingSource source, GameAssets assets)
        {
            var ped = peds.Get(source.Ped);
            var part = assets.Peds.Part(ped.Ped, source.Collection, source.Prop, source.Slot, source.Drawable, source.Texture)
                ?? throw new ModelNotFoundException("Clothing model not found in game files.");
            if (!source.Worn)
                return new ClothingItem(part, source.Prop);
            ped.Attach(source.Prop, source.Slot, part);
            var clip = Idle(assets, ped);
            var (view, yaw) = View(ped, clip, source.Prop, source.Slot);
            return new PedItem(ped, clip, isClip: false, view, yaw * MathUtil.Pi);
        }

        /// <summary>Box around the body part a slot dresses, and the yaw (in half turns) it's best seen from.</summary>
        private static (BoundingBox Box, float Yaw) View(PedModel ped, ClipPlayer clip, bool prop, int slot)
        {
            const float front = 0.85f, left = 0.55f, right = 1.45f;
            switch (prop, slot)
            {
                case (true, 2): // earrings
                    return (Around(0.17f, PedItem.Head), 0.6f);
                case (true, <= 3) or (false, 0 or 1 or 2): // hats, glasses; head, mask, hair
                    return (Around(0.22f, PedItem.Head), front);
                case (true, 4 or 6):
                    return (Around(0.2f, PedItem.LeftHand), left);
                case (true, 5 or 7):
                    return (Around(0.2f, PedItem.RightHand), right);
            }
            var body = ClipPlayer.Bounds(ped.Ped.Skeleton, clip, PedItem.Flesh);
            var (low, high) = slot switch // fractions of the height
            {
                4 => (0f, 0.6f), // legs
                6 => (0f, 0.22f), // shoes
                _ => (0.4f, 1f),
            };
            var height = body.Maximum.Z - body.Minimum.Z;
            return (new BoundingBox(
                body.Minimum with { Z = body.Minimum.Z + height * low },
                body.Maximum with { Z = body.Minimum.Z + height * high }), front);

            BoundingBox Around(float margin, ushort bone) => PedItem.Around(ped, clip, margin, bone);
        }

        /// <summary>Box of the most detailed models: the drawable's own is that of the whole ped, or empty.</summary>
        private static BoundingBox Bounds(DrawableBase drawable)
        {
            var parts = (drawable.DrawableModels?.High ?? drawable.AllModels ?? []).SelectMany(m => m.BoundsData ?? []).ToList();
            return parts.Count == 0
                ? new BoundingBox(drawable.BoundingBoxMin, drawable.BoundingBoxMax)
                : new BoundingBox(parts.Select(p => p.Min.XYZ()).Aggregate(Vector3.Min), parts.Select(p => p.Max.XYZ()).Aggregate(Vector3.Max));
        }

        public override void Render(Renderer renderer, DetailLevel lod, bool rootMotion) =>
            renderer.RenderDrawable(_part.Drawable, null, _entity, 0, null, _part.Texture);
    }

    /// <summary>An interior or map file.</summary>
    internal sealed class SceneItem : ViewItem
    {
        public SceneItem(SceneModel scene)
        {
            Scene = scene;
            if (scene.VisibleCount == 0 && scene.Extras == null)
                throw new ModelNotFoundException(
                    scene.Entities.Count > 0 ? "everything in it is switched off."
                    : scene.Missing > 0 ? "none of its models are in the game files."
                    : scene.Content is { } content ? $"it has no models, only {content}."
                    : "it's empty.");
            FrontYaw = 0.75f * MathUtil.Pi;
            FrontPitch = 0.7f; // from above: walls and ceilings are single-sided, so near ones vanish and the inside shows
        }

        public override Vector3 BBMin => Scene.BBMin;
        public override Vector3 BBMax => Scene.BBMax;
        public override IReadOnlyList<BoundingBox> Boxes => Scene.Boxes;

        public override void Render(Renderer renderer, DetailLevel lod, bool rootMotion)
        {
            var pending = 0;
            foreach (var entity in Scene.Visible)
            {
                // Not culled: models out of view would be unloaded, and stream in again as the camera turns.
                if (!renderer.RenderArchetype(entity.Archetype, entity, null, false))
                    pending++;
            }
            Pending = pending;
            if (Scene.Extras != null)
                RenderExtras(renderer);
        }

        private void RenderExtras(Renderer renderer)
        {
            renderer.renderworldDetailDistMult = 50; // grass fades out a few steps away in the game
            renderer.timecycle.SetTime(Scene.Night || Scene.VisibleCount == 0 ? 23 : 12); // lights only show at night
            renderer.RenderYmap(Scene.Extras);
            renderer.timecycle.SetTime(12);
            renderer.renderworldDetailDistMult = 1;
        }
    }

    /// <summary>
    /// Keeps the last ped a view used, so stepping through clips or clothes doesn't reload it. One per view: two
    /// renderers must not draw the same ped. Not thread safe; loads of a view run one at a time.
    /// </summary>
    internal sealed class PedCache(GameAssets assets)
    {
        private PedModel _ped;

        /// <summary>The ped in its default outfit.</summary>
        public PedModel Get(string name)
        {
            if (_ped?.Name.Equals(name, StringComparison.OrdinalIgnoreCase) != true)
                _ped = assets.Peds.Load(name);
            else
                _ped.ResetOutfit();
            return _ped;
        }
    }

    /// <summary>The game files have nothing to show for the asset; retrying won't help.</summary>
    public sealed class ModelNotFoundException(string message) : Exception(message);

    /// <summary>
    /// Hides the models of other LODs in every drawable rendered this frame (the renderer draws all levels with
    /// <c>SelectionFlagsTestAll</c>). Drawables seen for the first time were already queued with all levels, so they
    /// show mixed for one frame. Also hides geometry that only bends surface normals, which without deferred shading shows
    /// as a purple film. Flags are reset per item so the renderer's dictionaries don't keep old models alive.
    /// Render thread only.
    /// </summary>
    internal sealed class LodFilter
    {
        private readonly HashSet<DrawableBase> _flagged = new();
        private ViewItem _item;
        private DetailLevel _lod;

        public void Apply(Renderer renderer, ViewItem item, DetailLevel lod)
        {
            var flags = renderer.SelectionModelDrawFlags;
            if (item != _item || lod != _lod)
            {
                _item = item;
                _lod = lod;
                flags.Clear();
                renderer.SelectionGeometryDrawFlags.Clear();
                _flagged.Clear();
            }
            foreach (var rendered in renderer.RenderedDrawables)
            {
                if (rendered.Drawable == null || !_flagged.Add(rendered.Drawable))
                    continue;
                foreach (var model in ModelLods.Hidden(rendered.Drawable, lod))
                    flags[model] = false;
                foreach (var geometry in (rendered.Drawable.AllModels ?? []).SelectMany(m => m.Geometries ?? []))
                {
                    if (geometry.Shader?.FileName.Hash is 341123999 or 2706821972) // decal_normal_only.sps, mirror_decal.sps
                        renderer.SelectionGeometryDrawFlags[geometry] = false;
                }
            }
        }
    }

    internal static class RendererExtensions
    {
        /// <summary>
        /// Key light from over the camera's left shoulder, so the side in view is lit whatever way the model faces.
        /// <c>lightdirx/y</c> are the renderer's yaw/pitch of the direction towards the light (world is Z-up).
        /// </summary>
        public static void AimLight(this Renderer renderer, Vector3 towardsCamera)
        {
            var side = Vector3.Cross(Vector3.UnitZ, towardsCamera);
            if (side.LengthSquared() < 1e-6f)
                return; // straight from above or below: keep the last one
            var light = Vector3.Normalize(towardsCamera + Vector3.Normalize(side) * 0.5f + Vector3.UnitZ * 0.6f);
            renderer.lightdiry = (float)Math.Asin(light.Z);
            renderer.lightdirx = (float)Math.Atan2(light.X, -light.Y);
        }

        /// <summary>Every drawable drawn last frame has its geometry and textures on the GPU, and nothing waits for upload.</summary>
        public static bool FullyLoaded(this Renderer renderer)
        {
            var cache = renderer.RenderableCache;
            if (cache.TotalQueueLength > 0)
                return false;
            foreach (var rendered in renderer.RenderedDrawables)
            {
                var renderable = cache.GetRenderable(rendered.Drawable);
                if (renderable is not { IsLoaded: true, AllTexturesLoaded: true })
                    return false;
            }
            return true;
        }

        private static readonly System.Reflection.PropertyInfo ClearColour = typeof(DXManager).GetProperty(nameof(DXManager.clearcolour));

        /// <summary>Sets the colour render targets are cleared to (the setter is private upstream).</summary>
        public static void SetClearColour(this DXManager dx, System.Drawing.Color c) =>
            ClearColour.SetValue(dx, new Color(c.R, c.G, c.B, c.A));
    }
}
