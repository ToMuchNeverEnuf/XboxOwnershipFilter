using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// Reads and writes <see cref="ManagedState"/> to disk. Writes go through a temp file
    /// and a move so a crash mid-write cannot leave a truncated ledger, which for the
    /// Exclude action would mean orphaned exclusions the user can no longer restore.
    /// </summary>
    public class OwnershipStore
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly string statePath;
        private readonly object writeLock = new object();

        public ManagedState State { get; private set; }

        public OwnershipStore(string pluginUserDataPath)
        {
            statePath = Path.Combine(pluginUserDataPath, "ownership.json");
            Load();
        }

        private void Load()
        {
            try
            {
                if (File.Exists(statePath))
                {
                    State = Serialization.FromJsonFile<ManagedState>(statePath) ?? new ManagedState();
                    NormalizeComparers();
                    return;
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to load ownership state. Backing up and starting fresh.");
                TryBackupCorruptFile();
            }

            State = new ManagedState();
        }

        /// <summary>
        /// JSON deserialization rebuilds each HashSet with the default ordinal comparer,
        /// silently discarding the case-insensitive comparer declared on the field
        /// initializer. Package family names are normally case-stable, but relying on that
        /// would make ownership lookups fail intermittently and inexplicably, so the sets
        /// are rebuilt with the intended comparer on every load.
        /// </summary>
        private void NormalizeComparers()
        {
            State.OwnedGameIds = new HashSet<string>(
                State.OwnedGameIds ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
            State.HiddenByPlugin = new HashSet<string>(
                State.HiddenByPlugin ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
            State.TaggedByPlugin = new HashSet<string>(
                State.TaggedByPlugin ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);

            if (State.ExcludedByPlugin == null)
            {
                State.ExcludedByPlugin = new List<ExcludedRecord>();
            }

            if (State.PendingPlaytimeRestores == null)
            {
                State.PendingPlaytimeRestores = new List<ExcludedRecord>();
            }

            State.NeverExclude = new HashSet<string>(
                State.NeverExclude ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);

            // Loading older state is currently additive-only, so stamping the version is the
            // whole migration. The switch gets real cases the first time a field changes
            // meaning rather than merely appearing.
            if (State.SchemaVersion < 2)
            {
                State.SchemaVersion = 2;
            }

            State.NotOwnedOverride = new HashSet<string>(
                State.NotOwnedOverride ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);

            State.DetectedReasons = new Dictionary<string, string>(
                State.DetectedReasons ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);

            State.EvaluatedGameIds = new HashSet<string>(
                State.EvaluatedGameIds ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);

            State.TitleIdByPfn = new Dictionary<string, string>(
                State.TitleIdByPfn ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);

            if (State.Detected == null)
            {
                State.Detected = new OwnershipSet();
            }

            State.Detected.Normalize();
        }

        private void TryBackupCorruptFile()
        {
            try
            {
                if (File.Exists(statePath))
                {
                    var backup = statePath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                    File.Move(statePath, backup);
                    logger.Warn($"Corrupt state moved to {backup}.");
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Could not back up corrupt state file.");
            }
        }

        public void Save()
        {
            lock (writeLock)
            {
                try
                {
                    var dir = Path.GetDirectoryName(statePath);
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    var json = Serialization.ToJson(State, true);

                    // Refuse to silently replace a substantial ledger with a near-empty one.
                    // A state that collapses to almost nothing is far more likely to be a bug
                    // than a real user action, and the ledger is the only record of what was
                    // hidden or deleted. Back it up rather than overwrite it blindly.
                    if (File.Exists(statePath))
                    {
                        var existing = new FileInfo(statePath).Length;
                        if (existing > 512 && json.Length * 4 < existing)
                        {
                            var rescue = statePath + ".shrink-" + DateTime.Now.ToString("yyyyMMddHHmmss") + ".bak";
                            File.Copy(statePath, rescue, true);
                            logger.Warn($"State shrank from {existing} to {json.Length} bytes; "
                                        + $"previous version preserved at {rescue}.");
                        }
                    }

                    RollBackup();

                    var temp = statePath + ".tmp";
                    File.WriteAllText(temp, json);

                    // File.Replace swaps atomically at the filesystem level. The old
                    // delete-then-move left a window where a crash meant no state file at
                    // all, which for this plugin is the difference between "restore from
                    // backup" and "which games did I have hidden again?"
                    if (File.Exists(statePath))
                    {
                        File.Replace(temp, statePath, null);
                    }
                    else
                    {
                        File.Move(temp, statePath);
                    }
                }
                catch (Exception e)
                {
                    // Deliberately rethrown. A silent failure here means the exclusion ledger
                    // is lost, and a lost ledger means excluded games cannot be restored.
                    // A visible error is far better than quietly destroying the only record.
                    logger.Error(e, $"Failed to save ownership state to {statePath}.");
                    throw new Exception($"Could not write {statePath}: {e.Message}", e);
                }
            }
        }

        /// <summary>
        /// Keeps a short rolling history of the ledger. Cheap insurance: the file is small,
        /// and losing it means losing the ability to undo anything the plugin did.
        /// </summary>
        private void RollBackup()
        {
            try
            {
                if (!File.Exists(statePath))
                {
                    return;
                }

                for (var i = 4; i >= 1; i--)
                {
                    var older = statePath + $".bak{i + 1}";
                    var newer = statePath + $".bak{i}";

                    if (File.Exists(newer))
                    {
                        File.Copy(newer, older, true);
                    }
                }

                File.Copy(statePath, statePath + ".bak1", true);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to roll ownership backups.");
            }
        }

        public bool IsOwned(string gameId)
        {
            return !string.IsNullOrEmpty(gameId) && State.OwnedGameIds.Contains(gameId);
        }

        public void MarkOwned(string gameId)
        {
            if (string.IsNullOrEmpty(gameId))
            {
                return;
            }

            State.OwnedGameIds.Add(gameId);
        }

        public void UnmarkOwned(string gameId)
        {
            if (!string.IsNullOrEmpty(gameId))
            {
                State.OwnedGameIds.Remove(gameId);
            }
        }

        public void RecordExclusion(ExcludedRecord record)
        {
            if (record?.GameId == null)
            {
                return;
            }

            if (!State.ExcludedByPlugin.Any(r => string.Equals(r.GameId, record.GameId, StringComparison.OrdinalIgnoreCase)))
            {
                State.ExcludedByPlugin.Add(record);
            }
        }

        public ExcludedRecord FindExclusion(string gameId)
        {
            return State.ExcludedByPlugin
                .FirstOrDefault(r => string.Equals(r.GameId, gameId, StringComparison.OrdinalIgnoreCase));
        }

        public void ForgetExclusion(string gameId)
        {
            State.ExcludedByPlugin.RemoveAll(
                r => string.Equals(r.GameId, gameId, StringComparison.OrdinalIgnoreCase));
        }
    }
}
