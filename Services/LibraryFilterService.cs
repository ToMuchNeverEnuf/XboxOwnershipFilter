using Playnite;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using XboxOwnershipFilter.Models;
using XboxOwnershipFilter.Settings;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// All library mutation lives here. Every query is anchored on
    /// <see cref="XboxLibraryId"/>, so entries belonging to Steam, GOG, Epic, Humble,
    /// Ubisoft, Battle.net, itch, or any other library are structurally unreachable by
    /// this code. That is the core safety property of the plugin and it should not be
    /// weakened by any future change.
    /// </summary>
    public class LibraryFilterService
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        /// <summary>
        /// Plugin GUID of Playnite's built-in Xbox library, taken from its source.
        /// </summary>
        public static readonly Guid XboxLibraryId = Guid.Parse("7e4fbb5e-2ae3-48d4-8ba0-6b30e7a4e287");

        private readonly IPlayniteAPI api;
        private readonly OwnershipStore store;
        private readonly Func<FilterSettings> getSettings;
        private readonly AuditLog audit;

        /// <summary>Set by callers so the audit log records what triggered a pass.</summary>
        public string Trigger { get; set; }

        public LibraryFilterService(IPlayniteAPI api, OwnershipStore store,
            Func<FilterSettings> getSettings, AuditLog audit)
        {
            this.api = api;
            this.store = store;
            this.getSettings = getSettings;
            this.audit = audit;
            Trigger = "Unknown";
        }

        public List<Game> GetXboxGames()
        {
            return api.Database.Games
                .Where(g => g.PluginId == XboxLibraryId)
                .OrderByDescending(g => g.Playtime)
                .ThenBy(g => g.Name)
                .ToList();
        }

        /// <summary>
        /// Runs a full pass. With <paramref name="dryRun"/> true nothing is written and the
        /// result describes exactly what would change.
        /// </summary>

        /// <summary>
        /// True when Playnite recorded this entry as console only. The Xbox library plugin
        /// assigns the CONSOLE_ prefix exactly when a title reports console devices and no PC
        /// device, so the GameId form is itself a reliable local-playability signal that costs
        /// nothing to read.
        /// </summary>
        public static bool IsConsoleOnly(Game game)
        {
            return game.GameId?.StartsWith("CONSOLE_", StringComparison.OrdinalIgnoreCase) == true;
        }

        public static PlayabilityCategory Classify(Game game, OwnershipSet owned, HashSet<string> notOwnedOverride)
        {
            // The user's veto beats every source. A false positive the user has corrected
            // must not come back on the next detection run.
            if (notOwnedOverride != null && !string.IsNullOrEmpty(game.GameId)
                && notOwnedOverride.Contains(game.GameId))
            {
                return PlayabilityCategory.NotOwned;
            }

            if (string.IsNullOrEmpty(game.GameId) || owned == null || !owned.Matches(game.GameId))
            {
                return PlayabilityCategory.NotOwned;
            }

            return IsConsoleOnly(game) ? PlayabilityCategory.OwnedConsole : PlayabilityCategory.OwnedPc;
        }

        /// <summary>
        /// Runs a full pass. With <paramref name="dryRun"/> true nothing is written and the
        /// result describes what would change.
        ///
        /// This computes the desired end state for every entry and then reconciles, rather
        /// than applying actions blindly. That way a game whose category action changes from
        /// Hide back to Disabled gets unhidden on the next pass instead of being stranded.
        /// </summary>
        public FilterResult Apply(bool dryRun)
        {
            var settings = getSettings();
            var result = new FilterResult { WasDryRun = dryRun };

            var owned = new OwnershipSet();
            foreach (var source in BuildSources())
            {
                if (!source.IsAvailable)
                {
                    continue;
                }

                var ids = source.GetOwnedGameIds();
                if (ids == null)
                {
                    // Null means the lookup failed, which is very different from "owns
                    // nothing". Treating it as the latter would hide the entire library.
                    logger.Warn($"Ownership source '{source.DisplayName}' failed. Aborting pass.");
                    return result;
                }

                owned.UnionWith(ids);
            }

            if (!dryRun)
            {
                RestorePendingPlaytime();
            }

            var xboxGames = GetXboxGames();
            result.TotalXboxCount = xboxGames.Count;

            var toHide = new List<Game>();
            var toTag = new List<Game>();
            var toExclude = new List<Game>();
            var auditRows = new List<AuditRow>();
            var runId = AuditLog.NewRunId();

            var manual = new ManualOwnershipSource(store).GetOwnedGameIds();
            var detected = store.State.Detected ?? new OwnershipSet();

            foreach (var game in xboxGames)
            {
                if (string.IsNullOrEmpty(game.GameId))
                {
                    continue;
                }

                var category = Classify(game, owned, store.State.NotOwnedOverride);

                var vetoed = store.State.NotOwnedOverride.Contains(game.GameId);
                var inManual = manual.Matches(game.GameId);
                var inDetected = detected.Matches(game.GameId);
                var ownedBy = vetoed ? "UserSaysNo"
                    : inManual && inDetected ? "Both"
                    : inManual ? "Manual"
                    : inDetected ? "Detected"
                    : "None";
                result.CountByCategory[category] =
                    result.CountByCategory.TryGetValue(category, out var c) ? c + 1 : 1;

                var decided = settings.ActionFor(category);
                var row = AuditRow.From(game, category, ownedBy);
                row.Action = decided.ToString();

                switch (decided)
                {
                    case FilterAction.TagOnly:
                        toTag.Add(game);
                        row.StateAfter = game.Hidden ? "Hidden+Tagged" : "Visible+Tagged";
                        auditRows.Add(row);
                        break;
                    case FilterAction.Hide:
                        toHide.Add(game);
                        row.StateAfter = "Hidden";
                        auditRows.Add(row);
                        break;
                    case FilterAction.HideAndTag:
                        toHide.Add(game);
                        toTag.Add(game);
                        row.StateAfter = "Hidden+Tagged";
                        auditRows.Add(row);
                        break;
                    case FilterAction.Exclude:
                        // Entries restored as "keep unowned" are marked, never deleted.
                        if (store.State.NeverExclude.Contains(game.GameId))
                        {
                            toHide.Add(game);
                            toTag.Add(game);
                            row.Action = "ExcludeExempt";
                            row.StateAfter = "Hidden+Tagged";
                        }
                        else
                        {
                            toExclude.Add(game);
                            row.StateAfter = "Deleted+Excluded";
                        }

                        auditRows.Add(row);
                        break;
                }
            }

            result.OwnedCount = result.CountByCategory.Where(kv => kv.Key != PlayabilityCategory.NotOwned)
                                                     .Sum(kv => kv.Value);
            result.ExcludeCount = toExclude.Count;
            result.Affected.AddRange(toHide.Concat(toTag).Concat(toExclude)
                .Select(g => g.Name).Distinct());

            var hideIds = new HashSet<string>(toHide.Select(g => g.GameId), StringComparer.OrdinalIgnoreCase);
            var tagIds = new HashSet<string>(toTag.Select(g => g.GameId), StringComparer.OrdinalIgnoreCase);

            // Anything this plugin previously marked that is no longer scheduled for that
            // mark gets undone. Games the user hid by hand are untouched, because only our
            // own ledger is consulted.
            var toRestore = xboxGames.Where(g =>
                !string.IsNullOrEmpty(g.GameId)
                && ((store.State.HiddenByPlugin.Contains(g.GameId) && !hideIds.Contains(g.GameId))
                    || (store.State.TaggedByPlugin.Contains(g.GameId) && !tagIds.Contains(g.GameId))))
                .ToList();

            result.Restored.AddRange(toRestore.Select(g => g.Name));

            foreach (var game in toRestore)
            {
                var row = AuditRow.From(game, Classify(game, owned, store.State.NotOwnedOverride), "Restore");
                row.Action = "Restore";
                row.StateAfter = "Visible";
                auditRows.Add(row);
            }

            if (auditRows.Count > 0)
            {
                audit.WriteGameRows(runId, Trigger, dryRun, auditRows);
            }
            else
            {
                audit.WriteSummary(runId, Trigger, dryRun, "NoChange",
                    $"{xboxGames.Count} entries examined, nothing to change");
            }

            if (dryRun)
            {
                return result;
            }

            using (api.Database.Games.BufferedUpdate())
            {
                Restore(toRestore, hideIds, tagIds);
                ApplyMarks(toHide, hide: true, tag: false);
                ApplyMarks(toTag, hide: false, tag: true);
                ApplyExclusions(toExclude);
            }

            store.Save();
            return result;
        }

        /// <summary>
        /// Detection first, manual list last. Both are unioned, so ordering does not change
        /// the outcome, but the intent is worth recording: the manual list is the override
        /// layer and nothing the API says can remove an entry from it.
        /// </summary>
        private List<IOwnershipSource> BuildSources()
        {
            return new List<IOwnershipSource>
            {
                new EntitlementOwnershipSource(store, () => getSettings().UseAutoDetection),
                new ManualOwnershipSource(store),
            };
        }

        /// <summary>
        /// Undoes marks this plugin previously applied to games that are now known owned.
        /// Only touches GameIds recorded in our own ledger, so a game the user hid by hand
        /// stays hidden.
        /// </summary>

        /// <summary>
        /// Undoes marks this plugin applied that are no longer wanted. Only GameIds recorded
        /// in our own ledger are touched, so a game the user hid by hand stays hidden.
        /// </summary>
        private void Restore(List<Game> games, HashSet<string> keepHidden, HashSet<string> keepTagged)
        {
            if (games.Count == 0)
            {
                return;
            }

            var tag = GetOrCreateTag(createIfMissing: false);
            var changed = new List<Game>();

            foreach (var game in games)
            {
                var touched = false;

                if (store.State.HiddenByPlugin.Contains(game.GameId) && !keepHidden.Contains(game.GameId))
                {
                    if (game.Hidden)
                    {
                        game.Hidden = false;
                        touched = true;
                    }

                    store.State.HiddenByPlugin.Remove(game.GameId);
                }

                if (store.State.TaggedByPlugin.Contains(game.GameId) && !keepTagged.Contains(game.GameId))
                {
                    if (tag != null && game.TagIds != null && game.TagIds.Contains(tag.Id))
                    {
                        game.TagIds.Remove(tag.Id);
                        touched = true;
                    }

                    store.State.TaggedByPlugin.Remove(game.GameId);
                }

                if (touched)
                {
                    changed.Add(game);
                }
            }

            if (changed.Count > 0)
            {
                api.Database.Games.Update(changed);
            }
        }

        private void ApplyMarks(List<Game> games, bool hide, bool tag)
        {
            var tagObj = tag ? GetOrCreateTag(createIfMissing: true) : null;
            var changed = new List<Game>();

            foreach (var game in games)
            {
                var touched = false;

                if (hide && !game.Hidden)
                {
                    game.Hidden = true;
                    store.State.HiddenByPlugin.Add(game.GameId);
                    touched = true;
                }
                else if (hide)
                {
                    // Already hidden, possibly by us on a previous pass. Record it either way
                    // so a later restore behaves predictably.
                    store.State.HiddenByPlugin.Add(game.GameId);
                }

                if (tagObj != null)
                {
                    if (game.TagIds == null)
                    {
                        game.TagIds = new List<Guid>();
                    }

                    if (!game.TagIds.Contains(tagObj.Id))
                    {
                        game.TagIds.Add(tagObj.Id);
                        touched = true;
                    }

                    store.State.TaggedByPlugin.Add(game.GameId);
                }

                if (touched)
                {
                    changed.Add(game);
                }
            }

            if (changed.Count > 0)
            {
                api.Database.Games.Update(changed);
            }
        }

        /// <summary>
        /// Deletes the entries and registers them in Playnite's import exclusion list so the
        /// Xbox library plugin does not bring them straight back on the next refresh.
        /// Every deletion is written to our own ledger first so it stays restorable.
        /// </summary>
        private void ApplyExclusions(List<Game> games)
        {
            if (games.Count == 0)
            {
                return;
            }

            // Two Xbox entries can in principle carry the same package family name. The
            // exclusion Id is derived from GameId, so duplicates would make the second Add
            // throw "item already exists" and abort the whole pass partway through.
            var unique = games
                .GroupBy(g => g.GameId, StringComparer.OrdinalIgnoreCase)
                .Select(grp => grp.First())
                .ToList();

            if (unique.Count != games.Count)
            {
                logger.Warn($"Collapsed {games.Count - unique.Count} duplicate GameId(s) before excluding.");
            }

            foreach (var game in unique)
            {
                store.RecordExclusion(new ExcludedRecord
                {
                    GameId = game.GameId,
                    Name = game.Name,
                    ExcludedOn = DateTime.Now,
                    PlaytimeSeconds = (long)game.Playtime,
                    LastActivity = game.LastActivity
                });
            }

            // Write the ledger before destroying anything. If this throws, nothing has been
            // deleted yet and the user loses nothing.
            store.Save();
            logger.Info($"Exclusion ledger written with {store.State.ExcludedByPlugin.Count} total record(s).");

            // The invariant: never delete a library entry whose protection against reimport
            // was not successfully established and verified. Removing an unprotected entry
            // means the next Xbox library refresh brings it back, and a later pass deletes it
            // again, silently, forever. Only games whose exclusion is confirmed get removed;
            // the rest are left alone and reported.
            var protectedGames = new List<Game>();

            using (api.Database.ImportExclusions.BufferedUpdate())
            {
                foreach (var game in unique)
                {
                    var item = new ImportExclusionItem(game.GameId, game.Name, XboxLibraryId, "Xbox");

                    if (api.Database.ImportExclusions.ContainsItem(item.Id))
                    {
                        protectedGames.Add(game);
                        continue;
                    }

                    try
                    {
                        api.Database.ImportExclusions.Add(item);

                        if (api.Database.ImportExclusions.ContainsItem(item.Id))
                        {
                            protectedGames.Add(game);
                        }
                        else
                        {
                            logger.Error($"Exclusion for '{game.Name}' ({game.GameId}) did not "
                                         + "persist; leaving the game in the library.");
                        }
                    }
                    catch (Exception e)
                    {
                        logger.Error(e, $"Could not add import exclusion for '{game.Name}' "
                                        + $"({game.GameId}); leaving the game in the library.");
                    }
                }
            }

            logger.Info($"Established {protectedGames.Count} import exclusion(s) of {unique.Count} candidate(s).");

            if (protectedGames.Count < unique.Count)
            {
                api.Dialogs.ShowErrorMessage(
                    $"{unique.Count - protectedGames.Count} game(s) could not be protected against "
                    + "reimport and were NOT removed. See the log for details.",
                    "Xbox Ownership Filter");
            }

            if (protectedGames.Count > 0)
            {
                api.Database.Games.Remove(protectedGames);
                logger.Info($"Removed {protectedGames.Count} Xbox entries from the library.");
            }
        }

        /// <summary>
        /// Removes an exclusion and marks the game owned in one step. Doing only the first
        /// half would be useless: the next pass would immediately re-exclude it.
        /// </summary>
        public void RestoreExclusion(string gameId, RestoreMode mode)
        {
            var record = store.FindExclusion(gameId);
            if (record == null)
            {
                logger.Warn($"No exclusion ledger entry for {gameId}; nothing to restore.");
                return;
            }

            var exclusionId = ImportExclusionItem.GetId(gameId, XboxLibraryId);
            if (api.Database.ImportExclusions.ContainsItem(exclusionId))
            {
                api.Database.ImportExclusions.Remove(exclusionId);
                logger.Info($"Removed import exclusion for '{record.Name}'.");
            }
            else
            {
                logger.Warn($"'{record.Name}' was not in Playnite's import exclusion list.");
            }

            if (mode == RestoreMode.MarkOwned)
            {
                store.MarkOwned(gameId);
                store.State.NeverExclude.Remove(gameId);
            }
            else
            {
                // Kept but not claimed as owned: hidden and tagged on the next pass.
                store.State.NeverExclude.Add(gameId);
                store.UnmarkOwned(gameId);
            }

            // Queue the playtime for write-back. The entry does not exist yet, so this has
            // to wait until the Xbox plugin reimports it on the next library refresh.
            if (!store.State.PendingPlaytimeRestores.Any(
                    r => string.Equals(r.GameId, gameId, StringComparison.OrdinalIgnoreCase)))
            {
                store.State.PendingPlaytimeRestores.Add(record);
            }

            store.ForgetExclusion(gameId);
            store.Save();
        }

        /// <summary>
        /// Writes saved playtime and last-played dates back onto entries that have reappeared
        /// after being un-excluded. Takes whichever playtime is larger, because the Xbox
        /// plugin also pulls its own figure from Microsoft's stats service and that one may be
        /// more current than what we stored.
        /// </summary>
        public int RestorePendingPlaytime()
        {
            var pending = store.State.PendingPlaytimeRestores;
            if (pending.Count == 0)
            {
                return 0;
            }

            var byId = api.Database.Games
                .Where(g => g.PluginId == XboxLibraryId && !string.IsNullOrEmpty(g.GameId))
                .GroupBy(g => g.GameId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var updated = new List<Game>();
            var done = new List<ExcludedRecord>();

            foreach (var record in pending)
            {
                if (record.GameId == null || !byId.TryGetValue(record.GameId, out var game))
                {
                    continue;
                }

                var saved = record.PlaytimeSeconds > 0 ? (ulong)record.PlaytimeSeconds : 0UL;
                var touched = false;

                if (saved > game.Playtime)
                {
                    game.Playtime = saved;
                    touched = true;
                }

                if (record.LastActivity.HasValue
                    && (!game.LastActivity.HasValue || record.LastActivity > game.LastActivity))
                {
                    game.LastActivity = record.LastActivity;
                    touched = true;
                }

                if (touched)
                {
                    updated.Add(game);
                }

                done.Add(record);
            }

            if (updated.Count > 0)
            {
                api.Database.Games.Update(updated);
                logger.Info($"Restored playtime for {updated.Count} reimported game(s).");
            }

            if (done.Count > 0)
            {
                foreach (var record in done)
                {
                    pending.Remove(record);
                }

                store.Save();
            }

            return updated.Count;
        }

        /// <summary>
        /// Records a detection result. Purely additive: this never touches the manual list.
        /// </summary>
        public void SaveDetection(DetectionResult result)
        {
            if (result == null || result.Set == null)
            {
                return;
            }

            // A run that lost data must not replace a good snapshot. The bias everywhere else
            // is that unknown means owned, but a missing catalog record is not unknown at
            // classification time, it is absent, and absence reads as "not owned" to every
            // later filtering pass.
            if (!result.IsComplete && store.State.Detected != null && store.State.Detected.Count > 0)
            {
                logger.Warn($"Detection incomplete ({result.CatalogFailures} catalog failure(s)"
                            + (result.HitPageLimit ? ", page limit hit" : string.Empty)
                            + "); keeping the previous snapshot.");
                return;
            }

            var detected = result.Set;

            store.State.DetectedReasons = new Dictionary<string, string>(
                result.ReasonByKey, StringComparer.OrdinalIgnoreCase);

            // Everything in the library at the moment of the run was examined, whether or not
            // it matched. That is what makes a later "no entitlement" answer trustworthy.
            store.State.EvaluatedGameIds = new HashSet<string>(
                GetXboxGames().Select(g => g.GameId).Where(id => !string.IsNullOrEmpty(id)),
                StringComparer.OrdinalIgnoreCase);

            store.State.Detected = detected;
            store.State.LastDetectionUtc = DateTime.UtcNow;
            store.Save();

            audit.WriteSummary(AuditLog.NewRunId(), "Detection", false, "Detected",
                $"{detected.ExactGameIds.Count} PC and {detected.ConsoleTitleIds.Count} console titles");

            logger.Info($"Detection saved: {detected.ExactGameIds.Count} package family name(s), "
                        + $"{detected.ConsoleTitleIds.Count} console title id(s).");
        }

        private Tag GetOrCreateTag(bool createIfMissing)
        {
            var name = getSettings().TagName;
            if (string.IsNullOrEmpty(name))
            {
                name = FilterSettings.DefaultTagName;
            }

            var existing = api.Database.Tags
                .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

            if (existing != null || !createIfMissing)
            {
                return existing;
            }

            return api.Database.Tags.Add(name);
        }
    }
}
