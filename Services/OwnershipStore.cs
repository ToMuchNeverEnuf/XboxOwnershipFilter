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

                    var temp = statePath + ".tmp";
                    File.WriteAllText(temp, Serialization.ToJson(State, true));

                    if (File.Exists(statePath))
                    {
                        File.Delete(statePath);
                    }

                    File.Move(temp, statePath);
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
