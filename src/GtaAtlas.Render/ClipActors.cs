using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GtaAtlas.Render
{
    /// <summary>Guesses who or what a clip was made for from its names.</summary>
    public static partial class ClipActors
    {
        public const string Male = "mp_m_freemode_01";
        public const string Female = "mp_f_freemode_01";

        /// <summary>
        /// Model a cutscene or prop clip belongs to: those are named after it plus an instance and section number
        /// ("a_f_y_bevhills_05^4_dual-5" → a_f_y_bevhills_05).
        /// </summary>
        public static string ModelName(string clip) => Suffixes().Replace(clip.ToLowerInvariant(), "");

        /// <summary>
        /// Ped to play a body or face clip: the one it's named after, or its dictionary is for; for "creatures@..." dictionaries the animal whose own
        /// movement dictionary shares the longest path; else a freemode ped of the gender the names mention, or male.
        /// </summary>
        /// <param name="peds">Every ped's name and movement dictionary.</param>
        public static string Ped(string dict, string clip, IEnumerable<(string Name, string ClipDict)> peds)
        {
            dict = dict.ToLowerInvariant();
            clip = clip.ToLowerInvariant();
            var all = peds as ICollection<(string Name, string ClipDict)> ?? peds.ToList();
            var model = ModelName(clip);
            if (all.FirstOrDefault(p => p.Name.Equals(model, StringComparison.OrdinalIgnoreCase)).Name is { } named)
                return named.ToLowerInvariant();

            // "facials@p_m_zero@base", "move_p_m_one": the three main characters' old names.
            var character = MainCharacter().Match(dict);
            if (character.Success)
                return "player_" + character.Groups[1].Value;

            if (dict.StartsWith("creatures@"))
            {
                var path = dict.Split('@');
                var best = all
                    .Select(p => (p.Name, Shared: SharedParts(path, (p.ClipDict ?? "").ToLowerInvariant().Split('@'))))
                    .Where(p => p.Shared >= 2) // "creatures" and the animal
                    .OrderByDescending(p => p.Shared).ThenBy(p => p.Name.Length).ThenBy(p => p.Name, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (best.Name != null)
                    return best.Name.ToLowerInvariant();
            }
            return IsFemale(dict) || IsFemale(clip) ? Female : Male;
        }

        private static int SharedParts(string[] a, string[] b)
        {
            var n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n] && a[n].Length > 0)
                n++;
            return n;
        }

        private static bool IsFemale(string name) => FemaleWords().IsMatch(name);

        [GeneratedRegex(@"(\^\d+)?(_dual)?(-\d+)?$")]
        private static partial Regex Suffixes();

        [GeneratedRegex(@"(?<![a-z0-9])p_m_(zero|one|two)(?![a-z0-9])")]
        private static partial Regex MainCharacter();

        // "female", or an "f" standing alone: move_f@generic, anim@x@f@idle, dance_f.
        [GeneratedRegex(@"female|(?<![a-z0-9])f(?![a-z0-9])")]
        private static partial Regex FemaleWords();
    }
}
