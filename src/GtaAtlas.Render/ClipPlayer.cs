using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CodeWalker;
using CodeWalker.GameFiles;
using SharpDX;

namespace GtaAtlas.Render
{
    /// <summary>What a clip moves, judged by its tracks.</summary>
    public enum ClipTarget
    {
        /// <summary>A ped's body.</summary>
        Body,

        /// <summary>A few bones only: gestures, hands, additive layers.</summary>
        Partial,

        /// <summary>Facial bones or controls only.</summary>
        Face,

        /// <summary>A prop, door, vehicle...</summary>
        Object,

        /// <summary>A scene camera.</summary>
        Camera,

        /// <summary>Texture coordinates of a model.</summary>
        Texture,
    }

    /// <summary>
    /// One clip, played on a skeleton at a chosen time. Works on a private copy of the dictionary entry, which the game
    /// file cache may share with other views.
    /// </summary>
    internal sealed class ClipPlayer
    {
        // Animation tracks (what a sequence drives on its bone).
        private const byte Position = 0, Rotation = 1, MoverPosition = 5, MoverRotation = 6;

        /// <summary>Bones every biped and quadruped shares: pelvis, spine, neck, head and limbs.</summary>
        private static readonly HashSet<ushort> CoreBones =
        [
            11816, 57597, 23553, 24816, 24817, 24818, 39317, 31086, // pelvis, spine, neck, head
            58271, 63931, 14201, 51826, 36864, 52301, // legs
            64729, 45509, 61163, 18905, 10706, 40269, 28252, 57005, // arms
        ];

        /// <summary>
        /// Under a millisecond, and different from the last players'. The renderer skips posing a model whose time didn't
        /// change since it last drew it (0 for a new one), which is wrong when another clip or a reset came in between.
        /// </summary>
        private readonly float _nudge = 1e-4f * (1 + (uint)Interlocked.Increment(ref _players) % 8);

        private static int _players;

        private readonly (Animation Anim, float Start, float End, float Rate)[] _parts;
        private readonly Vector3 _startPosition;
        private readonly Quaternion _startRotation;

        public ClipPlayer(ClipMapEntry entry)
        {
            Entry = new ClipMapEntry { Hash = entry.Hash, Clip = entry.Clip, OverridePlayTime = true };
            _parts = entry.Clip switch
            {
                ClipAnimation c => [(c.Animation, c.StartTime, c.EndTime, c.Rate)],
                ClipAnimationList l => (l.Animations?.Data ?? []).Select(a => (a.Animation, a.StartTime, a.EndTime, a.Rate)).ToArray(),
                _ => [],
            };
            _parts = _parts.Where(p => p.Anim?.BoneIds?.data_items != null && p.Anim.Sequences?.data_items != null).ToArray();
            Duration = entry.Clip switch
            {
                ClipAnimation c when c.Rate > 0 => Math.Max(0, (c.EndTime - c.StartTime) / c.Rate),
                ClipAnimationList l => l.Duration,
                _ => 0,
            };
            Target = Classify();
            (_startPosition, _startRotation) = Mover(0);
        }

        /// <summary>The entry to hand to the renderer; <see cref="SetTime"/> moves it.</summary>
        public ClipMapEntry Entry { get; }

        public float Duration { get; }
        public ClipTarget Target { get; }

        /// <summary>Bones the clip poses, without the root.</summary>
        public HashSet<ushort> Bones =>
            _parts.SelectMany(p => p.Anim.BoneIds.data_items).Where(b => b.BoneId != 0 && b.Track is Position or Rotation).Select(b => b.BoneId).ToHashSet();

        public void SetTime(float time) =>
            Entry.PlayTime = Math.Max(0, Math.Min(time, Duration - 1e-3f)) + _nudge; // the end itself wraps to the start

        private ClipTarget Classify()
        {
            var tracks = _parts.SelectMany(p => p.Anim.BoneIds.data_items).ToList();
            var bones = Bones;
            var core = bones.Count(CoreBones.Contains);
            if (core >= 8)
                return ClipTarget.Body;
            if (tracks.Any(t => t.Track is 7 or 8))
                return ClipTarget.Camera;
            if (core > 0)
                return ClipTarget.Partial;
            if (tracks.Any(t => t.Track is 24 or 25 or 26))
                return ClipTarget.Face;
            if (tracks.Count > 0 && tracks.All(t => t.Track is 17 or 18))
                return ClipTarget.Texture;
            return ClipTarget.Object;
        }

        /// <summary>Movement of the whole actor since the clip started, in its own starting frame.</summary>
        public (Vector3 Position, Quaternion Rotation) RootMotion(float time)
        {
            var (position, rotation) = Mover(time);
            var inverse = Quaternion.Invert(_startRotation);
            return (inverse.Multiply(position - _startPosition), Quaternion.Normalize(inverse * rotation));
        }

        private (Vector3, Quaternion) Mover(float time)
        {
            var position = Vector3.Zero;
            var rotation = Quaternion.Identity;
            foreach (var part in _parts)
            {
                var frame = part.Anim.GetFramePosition(PartTime(part, time));
                var ids = part.Anim.BoneIds.data_items;
                for (var i = 0; i < ids.Length; i++)
                {
                    if (ids[i].Track == MoverPosition)
                        position += part.Anim.EvaluateVector4(frame, i, true).XYZ();
                    else if (ids[i].Track == MoverRotation)
                        rotation *= part.Anim.EvaluateQuaternion(frame, i, true);
                }
            }
            return (position, Quaternion.Normalize(rotation));
        }

        private float PartTime((Animation Anim, float Start, float End, float Rate) part, float time) =>
            Math.Min(part.Start + Math.Min(time, Math.Max(0, Duration - 1e-4f)) * part.Rate, part.End);

        /// <summary>
        /// Box around the skeleton's main bones (or the ones picked) through the clip (or its bind pose, without one), grown by
        /// <paramref name="margin"/> for the flesh around them. Bones the clip leaves alone are as in <paramref name="stance"/>.
        /// </summary>
        public static BoundingBox Bounds(Skeleton skeleton, ClipPlayer clip, float margin, int samples = 8, Func<Bone, bool> bones = null, ClipPlayer stance = null)
        {
            // Helpers (IK targets, prop attach points) can be far away.
            bones ??= b => b.Name?.StartsWith("SKEL_", StringComparison.OrdinalIgnoreCase) == true;
            var pose = skeleton.Clone();
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            for (var i = 0; i < (clip == null ? 1 : samples); i++)
            {
                foreach (var bone in pose.BonesSorted)
                {
                    bone.AnimRotation = bone.Rotation;
                    bone.AnimTranslation = bone.Translation;
                    bone.AnimScale = bone.Scale;
                }
                stance?.Pose(pose, 0);
                clip?.Pose(pose, clip.Duration * i / Math.Max(1, samples - 1));
                foreach (var bone in pose.BonesSorted)
                {
                    bone.UpdateAnimTransform();
                    if (!bones(bone))
                        continue;
                    var p = bone.AnimTransform.TranslationVector;
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
            }
            return min.X > max.X ? new BoundingBox(new Vector3(-1), new Vector3(1)) : new BoundingBox(min - margin, max + margin);
        }

        /// <summary>Sets the bones the clip moves, leaving their transforms to be computed.</summary>
        public void Pose(Skeleton skeleton, float time)
        {
            foreach (var part in _parts)
            {
                var frame = part.Anim.GetFramePosition(PartTime(part, time));
                var ids = part.Anim.BoneIds.data_items;
                for (var i = 0; i < ids.Length; i++)
                {
                    if (ids[i].Track > Rotation || !skeleton.BonesMap.TryGetValue(ids[i].BoneId, out var bone))
                        continue;
                    if (ids[i].Track == Position)
                        bone.AnimTranslation = part.Anim.EvaluateVector4(frame, i, true).XYZ();
                    else
                        bone.AnimRotation = part.Anim.EvaluateQuaternion(frame, i, true);
                }
            }
        }
    }
}
