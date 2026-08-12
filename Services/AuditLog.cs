using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// Append-only CSV record of everything this plugin does to the library.
    ///
    /// This exists because a plugin that deletes and hides library entries while keeping its
    /// only record in a single mutable JSON file is one corrupted write away from being
    /// unable to explain, let alone undo, what it did. The audit log is never read by the
    /// plugin and never used to make decisions. It is written so that a human can answer
    /// "what happened to my library" without reverse-engineering it from file sizes.
    ///
    /// Rows are appended, never rewritten. The file rotates on size rather than being
    /// truncated, so history survives.
    /// </summary>
    public class AuditLog
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const long MaxBytes = 8 * 1024 * 1024;

        private const string Header =
            "TimestampUtc,RunId,Trigger,DryRun,Action,GameName,PlayniteId,XboxGameId," +
            "ConsoleTitleId,PcInstallable,Category,OwnedBy,StateBefore,StateAfter,PlaytimeHours";

        private readonly string path;
        private readonly object writeLock = new object();

        public AuditLog(string pluginUserDataPath)
        {
            path = Path.Combine(pluginUserDataPath, "audit.csv");
        }

        public string FilePath { get { return path; } }

        public static string NewRunId()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        /// <summary>
        /// One row per game whose state this plugin changed, or would change on a dry run.
        /// </summary>
        public void WriteGameRows(
            string runId,
            string trigger,
            bool dryRun,
            IEnumerable<AuditRow> rows)
        {
            var text = new StringBuilder();
            var stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

            foreach (var row in rows)
            {
                text.AppendLine(string.Join(",", new[]
                {
                    stamp,
                    runId,
                    Escape(trigger),
                    dryRun ? "yes" : "no",
                    Escape(row.Action),
                    Escape(row.GameName),
                    Escape(row.PlayniteId),
                    Escape(row.XboxGameId),
                    Escape(row.ConsoleTitleId),
                    row.PcInstallable ? "yes" : "no",
                    Escape(row.Category),
                    Escape(row.OwnedBy),
                    Escape(row.StateBefore),
                    Escape(row.StateAfter),
                    row.PlaytimeHours.ToString("0.#", CultureInfo.InvariantCulture),
                }));
            }

            Append(text.ToString());
        }

        /// <summary>
        /// A single summary row. Useful for runs that changed nothing, which would otherwise
        /// leave no trace that the pass happened at all.
        /// </summary>
        public void WriteSummary(string runId, string trigger, bool dryRun, string action, string note)
        {
            var stamp = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

            Append(string.Join(",", new[]
            {
                stamp, runId, Escape(trigger), dryRun ? "yes" : "no", Escape(action),
                Escape(note), "", "", "", "", "", "", "", "", "",
            }) + Environment.NewLine);
        }

        private void Append(string content)
        {
            if (string.IsNullOrEmpty(content))
            {
                return;
            }

            lock (writeLock)
            {
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    Rotate();

                    if (!File.Exists(path))
                    {
                        File.AppendAllText(path, Header + Environment.NewLine, Encoding.UTF8);
                    }

                    File.AppendAllText(path, content, Encoding.UTF8);
                }
                catch (Exception e)
                {
                    // Auditing must never break the operation it is recording.
                    logger.Error(e, "Failed to write audit log.");
                }
            }
        }

        private void Rotate()
        {
            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                if (new FileInfo(path).Length < MaxBytes)
                {
                    return;
                }

                var archived = path + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".csv";
                File.Move(path, archived);
                logger.Info($"Audit log rotated to {archived}.");
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to rotate audit log.");
            }
        }

        /// <summary>
        /// Writes one row per entitlement to detection.csv, overwriting the previous run.
        /// This is a snapshot rather than a history: it answers "why does the plugin think I
        /// own this", and only the latest answer is useful.
        /// </summary>
        public void WriteDetection(IEnumerable<DetectedEntry> entries)
        {
            var path2 = Path.Combine(Path.GetDirectoryName(path), "detection.csv");
            var text = new StringBuilder();

            text.AppendLine("ProductId,Title,ProductKind,OwnershipType,Status,AcquiredDate," +
                            "EndDate,PackageFamilyName,XboxTitleId,SkuId,SkuType,Reason,GrantedBy,Platforms," +
                            "CountedAsOwned,InLibrary,LibraryName");

            foreach (var e in entries)
            {
                text.AppendLine(string.Join(",", new[]
                {
                    Escape(e.ProductId), Escape(e.Title), Escape(e.ProductKind),
                    Escape(e.OwnershipType), Escape(e.Status), Escape(e.AcquiredDate),
                    Escape(e.EndDate), Escape(e.PackageFamilyName), Escape(e.XboxTitleId),
                    Escape(e.SkuId), Escape(e.SkuType),
                    Escape(e.Reason.ToString()), Escape(e.GrantedBy), Escape(e.Platforms),
                    e.CountedAsOwned ? "yes" : "no",
                    e.InLibrary ? "yes" : "no",
                    Escape(e.LibraryName),
                }));
            }

            try
            {
                File.WriteAllText(path2, text.ToString(), Encoding.UTF8);
                logger.Info($"Detection detail written to {path2}.");
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to write detection detail.");
            }
        }

        /// <summary>
        /// One row per library entry detection did not match, with the identifiers it tried.
        /// Answers the question the detection report cannot: not "what do I own" but "why is
        /// this particular game still showing as Game Pass".
        /// </summary>
        public void WriteUnmatched(IEnumerable<UnmatchedRow> rows)
        {
            var target = Path.Combine(Path.GetDirectoryName(path), "unmatched.csv");
            var text = new StringBuilder();

            text.AppendLine("GameName,PlayniteGameId,IdKind,LookedUpTitleId,LegacyProductIds,LookupResult,Note");

            foreach (var r in rows)
            {
                text.AppendLine(string.Join(",", new[]
                {
                    Escape(r.GameName), Escape(r.GameId), Escape(r.IdKind),
                    Escape(r.TitleId), Escape(r.LegacyIds), Escape(r.LookupResult), Escape(r.Note),
                }));
            }

            try
            {
                File.WriteAllText(target, text.ToString(), Encoding.UTF8);
                logger.Info($"Unmatched report written to {target}.");
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to write unmatched report.");
            }
        }

        public string UnmatchedFilePath
        {
            get { return Path.Combine(Path.GetDirectoryName(path), "unmatched.csv"); }
        }

        public string DetectionFilePath
        {
            get { return Path.Combine(Path.GetDirectoryName(path), "detection.csv"); }
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            // Game titles are external data and these files get opened in Excel. A title
            // beginning with = + - or @ would be interpreted as a formula there, which is a
            // classic injection vector; the apostrophe forces spreadsheet apps to read it as
            // text. CSV quoting alone does not prevent this.
            var first = value[0];
            if (first == '=' || first == '+' || first == '-' || first == '@')
            {
                value = "'" + value;
            }

            if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0)
            {
                return value;
            }

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }

    public class UnmatchedRow
    {
        public string GameName { get; set; }
        public string GameId { get; set; }
        public string IdKind { get; set; }
        public string TitleId { get; set; }
        public string LegacyIds { get; set; }
        public string LookupResult { get; set; }
        public string Note { get; set; }
    }

    public class AuditRow
    {
        public string Action { get; set; }
        public string GameName { get; set; }
        public string PlayniteId { get; set; }
        public string XboxGameId { get; set; }
        public string ConsoleTitleId { get; set; }
        public bool PcInstallable { get; set; }
        public string Category { get; set; }
        public string OwnedBy { get; set; }
        public string StateBefore { get; set; }
        public string StateAfter { get; set; }
        public double PlaytimeHours { get; set; }

        public static AuditRow From(Game game, PlayabilityCategory category, string ownedBy)
        {
            var consoleId = OwnershipSet.ExtractConsoleTitleId(game.GameId);

            return new AuditRow
            {
                GameName = game.Name,
                PlayniteId = game.Id.ToString(),
                XboxGameId = game.GameId,
                ConsoleTitleId = consoleId ?? string.Empty,
                PcInstallable = consoleId == null,
                Category = category.ToString(),
                OwnedBy = ownedBy,
                StateBefore = game.Hidden ? "Hidden" : "Visible",
                PlaytimeHours = game.Playtime / 3600d,
            };
        }
    }
}
