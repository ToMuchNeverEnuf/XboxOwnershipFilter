using System;
using System.Collections.Generic;

namespace XboxOwnershipFilter.Models
{
    /// <summary>
    /// Everything this plugin persists outside of user settings.
    /// Stored as plain JSON in the plugin's user data folder. Contains no credentials.
    /// </summary>
    public class ManagedState
    {
        /// <summary>
        /// Bumped whenever the shape of this state changes, so a future version can migrate
        /// deliberately instead of guessing from which fields happen to be null. History:
        /// 1 = manual list only; 2 = detection, vetoes, reasons, and the PFN cache.
        /// </summary>
        public int SchemaVersion { get; set; } = 2;

        /// <summary>
        /// Package family names (Playnite GameId for the Xbox library) the user has
        /// confirmed they actually own. Anything here is never touched.
        /// </summary>
        public HashSet<string> OwnedGameIds { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// GameIds this plugin set Hidden on. Used so we only ever unhide what we hid,
        /// and never clobber a game the user hid by hand for their own reasons.
        /// </summary>
        public HashSet<string> HiddenByPlugin { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// GameIds this plugin tagged.
        /// </summary>
        public HashSet<string> TaggedByPlugin { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Ledger of exclusions this plugin created. Playnite's ImportExclusionItem has no
        /// field for authorship, so without this we could not tell our exclusions apart from
        /// ones the user made manually, and "restore" would be unsafe.
        /// </summary>
        public List<ExcludedRecord> ExcludedByPlugin { get; set; } = new List<ExcludedRecord>();

        /// <summary>
        /// Records awaiting playtime restoration. When an exclusion is undone the game does
        /// not exist in the database yet; it reappears only after the Xbox library plugin
        /// reimports it, as a fresh entry. These records are held here until that entry shows
        /// up, at which point the saved playtime and last-played date are written back.
        /// </summary>
        public List<ExcludedRecord> PendingPlaytimeRestores { get; set; } = new List<ExcludedRecord>();

        /// <summary>
        /// GameIds the user wants kept in the library but not treated as owned. Under the
        /// Exclude action these are hidden and tagged instead of deleted. This exists so
        /// restoring an excluded game does not force a claim of ownership.
        /// </summary>
        public HashSet<string> NeverExclude { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Last successful automatic detection result. Cached so that library updates read
        /// from disk instead of hitting Microsoft's services on every refresh.
        /// </summary>
        public OwnershipSet Detected { get; set; } = new OwnershipSet();

        public DateTime LastDetectionUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Why detection reached its verdict for each GameId, so the manager can show it.
        /// </summary>
        public Dictionary<string, string> DetectedReasons { get; set; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Library entries the last detection run actually examined.
        ///
        /// Without this, a game with no entitlement is indistinguishable from a game that
        /// arrived after the last run: both simply fail to match. Recording what was looked at
        /// makes "checked, and you do not own it" a different answer from "never checked".
        /// </summary>
        public HashSet<string> EvaluatedGameIds { get; set; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// PackageFamilyName to XboxTitleId, learned from the catalog and kept so repeat runs
        /// do not pay for the same lookups twice.
        /// </summary>
        public Dictionary<string, string> TitleIdByPfn { get; set; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Games the user has explicitly said they do not own, overriding detection.
        ///
        /// Necessary because Microsoft's entitlement data cannot distinguish a purchase from
        /// a Games with Gold grant, a demo, or a promotional giveaway: they are byte for byte
        /// identical, all Active and all OwnedByBeneficiary. No amount of API work fixes that,
        /// so the user needs a way to say "no, not this one" that survives the next run.
        /// </summary>
        public HashSet<string> NotOwnedOverride { get; set; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// How a restored exclusion should be treated afterwards.
    /// </summary>
    public enum RestoreMode
    {
        /// <summary>Mark owned. The game returns and is never filtered again.</summary>
        MarkOwned = 0,

        /// <summary>
        /// Keep it out of the exclusion list but leave it unowned, so it gets hidden and
        /// tagged rather than deleted.
        /// </summary>
        HideInstead = 1
    }

    public class ExcludedRecord
    {
        public string GameId { get; set; }
        public string Name { get; set; }
        public DateTime ExcludedOn { get; set; }
        public long PlaytimeSeconds { get; set; }
        public DateTime? LastActivity { get; set; }
    }

    /// <summary>
    /// Result of a filter pass. Returned by dry runs so the user can preview
    /// before anything is committed.
    /// </summary>
    public class FilterResult
    {
        public bool WasDryRun { get; set; }
        public int ExcludeCount { get; set; }
        public Dictionary<PlayabilityCategory, int> CountByCategory { get; }
            = new Dictionary<PlayabilityCategory, int>();
        public List<string> Affected { get; } = new List<string>();
        public List<string> Restored { get; } = new List<string>();
        public int OwnedCount { get; set; }
        public int TotalXboxCount { get; set; }
    }
}
