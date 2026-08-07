using System;
using System.Collections.Generic;

namespace XboxOwnershipFilter.Models
{
    /// <summary>
    /// The set of games an ownership source believes the user owns.
    ///
    /// This cannot be a plain set of GameIds, because Playnite's Xbox library uses two
    /// different GameId forms:
    ///
    ///   PC titles      -> the package family name, e.g. Microsoft.SpartaUWP_8wekyb3d8bbwe
    ///   console titles -> CONSOLE_{titleId}_{mediaItemType}, e.g. CONSOLE_1313671128_Xbox360Game
    ///
    /// Microsoft's catalog gives us package family names and Xbox title ids, but not the
    /// media item type, so the console form cannot be reconstructed exactly. Console
    /// matching therefore happens on the title id embedded in the GameId rather than on the
    /// whole string.
    /// </summary>
    public class OwnershipSet
    {
        private const string ConsolePrefix = "CONSOLE_";

        /// <summary>Package family names, matched exactly.</summary>
        public HashSet<string> ExactGameIds { get; set; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Xbox title ids, matched against the middle segment of a CONSOLE_ GameId.</summary>
        public HashSet<string> ConsoleTitleIds { get; set; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public int Count { get { return ExactGameIds.Count + ConsoleTitleIds.Count; } }

        /// <summary>
        /// Pulls the title id out of a CONSOLE_ GameId. Returns null for anything else.
        /// </summary>
        public static string ExtractConsoleTitleId(string gameId)
        {
            if (string.IsNullOrEmpty(gameId)
                || !gameId.StartsWith(ConsolePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var rest = gameId.Substring(ConsolePrefix.Length);
            var underscore = rest.IndexOf('_');
            return underscore > 0 ? rest.Substring(0, underscore) : rest;
        }

        public bool Matches(string gameId)
        {
            if (string.IsNullOrEmpty(gameId))
            {
                return false;
            }

            var titleId = ExtractConsoleTitleId(gameId);
            if (titleId != null)
            {
                return ConsoleTitleIds.Contains(titleId);
            }

            return ExactGameIds.Contains(gameId);
        }

        public void UnionWith(OwnershipSet other)
        {
            if (other == null)
            {
                return;
            }

            ExactGameIds.UnionWith(other.ExactGameIds);
            ConsoleTitleIds.UnionWith(other.ConsoleTitleIds);
        }

        /// <summary>
        /// Rebuilds the sets with case-insensitive comparers, which JSON deserialization
        /// silently discards.
        /// </summary>
        public void Normalize()
        {
            ExactGameIds = new HashSet<string>(
                ExactGameIds ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
            ConsoleTitleIds = new HashSet<string>(
                ConsoleTitleIds ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
        }
    }
}
