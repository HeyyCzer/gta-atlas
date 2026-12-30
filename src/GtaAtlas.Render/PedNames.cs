using System;
using System.Collections.Generic;

namespace GtaAtlas.Render
{
    /// <summary>
    /// File and dictionary names of ped components and props, built from the variation data (.ymt). Own version of what
    /// CodeWalker's <c>MCPVDrawblData</c> does, which leaves the component type unset for the first slot.
    /// </summary>
    public static class PedNames
    {
        public const int ComponentCount = 12;

        private static readonly string[] Components =
            ["head", "berd", "hair", "uppr", "lowr", "hand", "feet", "teef", "accs", "task", "decl", "jbib"];

        private static readonly string[] ComponentTitles =
            ["Head", "Mask", "Hair", "Torso", "Legs", "Bag", "Shoes", "Accessory", "Undershirt", "Armor", "Decal", "Top"];

        private static readonly string[] Anchors =
            ["head", "eyes", "ears", "mouth", "lhand", "rhand", "lwrist", "rwrist", "hip", "lfoot", "rfoot", "ph_l_hand", "ph_r_hand"];

        private static readonly string[] AnchorTitles =
            ["Hat", "Glasses", "Ears", "Mouth", "Left hand", "Right hand", "Watch", "Bracelet", "Hip", "Left foot", "Right foot", "Left hand prop", "Right hand prop"];

        private static readonly string[] Races = ["uni", "whi", "bla", "chi", "lat", "ara", "bal", "jam", "kor", "ita", "pak"];

        public static string Title(bool prop, int slot)
        {
            var titles = prop ? AnchorTitles : ComponentTitles;
            return slot >= 0 && slot < titles.Length ? titles[slot] : $"Slot {slot}";
        }

        /// <summary>Drawable name, e.g. "jbib_004_u"; <paramref name="propMask"/> is the drawable's <c>propMask</c>.</summary>
        public static string Component(int slot, int index, int propMask) => $"{Components[slot]}_{index:000}_{Suffix(propMask)}";

        /// <summary>The names to try for a drawable: the declared one, then the other skin suffixes (a few .ymt files declare the wrong one).</summary>
        public static IEnumerable<string> ComponentCandidates(int slot, int index, int propMask)
        {
            var declared = Suffix(propMask);
            yield return $"{Components[slot]}_{index:000}_{declared}";
            foreach (var other in "urm")
            {
                if (other != declared)
                    yield return $"{Components[slot]}_{index:000}_{other}";
            }
        }

        /// <summary>Texture name, e.g. "jbib_diff_004_a_uni"; <paramref name="race"/> is the texture's <c>texId</c>.</summary>
        public static string ComponentTexture(int slot, int index, int texture, int race) =>
            $"{Components[slot]}_diff_{index:000}_{Letter(texture)}_{(race >= 0 && race < Races.Length ? Races[race] : "whi")}";

        /// <summary>Prop drawable name, e.g. "p_head_004".</summary>
        public static string Prop(int anchor, int index) => $"p_{Anchor(anchor)}_{index:000}";

        /// <summary>Prop texture name, e.g. "p_head_diff_004_a".</summary>
        public static string PropTexture(int anchor, int index, int texture) => $"p_{Anchor(anchor)}_diff_{index:000}_{Letter(texture)}";

        /// <summary>
        /// Folder with a collection's prop files: "_p" goes right after the ped name
        /// (mp_m_freemode_01_mp_m_2023_02 → mp_m_freemode_01_p_mp_m_2023_02).
        /// </summary>
        public static string PropFolder(string ped, string collection) => string.Concat(ped, "_p", collection.AsSpan(ped.Length));

        private static string Anchor(int anchor) => anchor >= 0 && anchor < Anchors.Length ? Anchors[anchor] : "head";

        private static char Suffix(int propMask) => ((propMask >> 4) & 3) switch { 0 => 'u', 1 => 'r', _ => 'm' };

        private static char Letter(int texture) => (char)('a' + texture % 26);
    }
}
