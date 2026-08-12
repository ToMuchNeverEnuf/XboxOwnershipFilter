using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using XboxOwnershipFilter.Models;
using XboxOwnershipFilter.Services;
using XboxOwnershipFilter.Settings;
using XboxOwnershipFilter.ViewModels;
using XboxOwnershipFilter.Views;

namespace XboxOwnershipFilter
{
    public class XboxOwnershipFilterPlugin : GenericPlugin
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const string MenuSection = "Xbox Ownership Filter";

        private readonly FilterSettingsViewModel settingsViewModel;
        private readonly OwnershipStore store;
        private readonly LibraryFilterService filterService;
        private readonly XboxStoreClient storeClient;
        private readonly AuditLog audit;

        public override Guid Id { get; } = Guid.Parse("9f2c1a44-6b3d-4c8e-a1f7-2d5e8b0c3a91");

        public XboxOwnershipFilterPlugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = true };

            store = new OwnershipStore(GetPluginUserDataPath());
            settingsViewModel = new FilterSettingsViewModel(this);
            audit = new AuditLog(GetPluginUserDataPath());
            filterService = new LibraryFilterService(api, store, () => settingsViewModel.Settings, audit);
            storeClient = new XboxStoreClient(api, () => settingsViewModel.Settings.Market);
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            var settings = settingsViewModel.Settings;

            // Runs regardless of the configured action: a game that was un-excluded should
            // get its playtime back as soon as it reappears, even if filtering is switched off.
            try
            {
                filterService.RestorePendingPlaytime();
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to restore pending playtime.");
            }

            if (!settings.RunOnLibraryUpdate)
            {
                return;
            }

            // Exclude is destructive. Never let it fire unattended on the first run,
            // before the user has had a chance to build an owned list.
            if (settings.AnyDestructive && !settings.HasCompletedFirstRun)
            {
                PlayniteApi.Notifications.Add(new NotificationMessage(
                    "xof-firstrun",
                    "Xbox Ownership Filter is set to Exclude but has not been run manually yet. " +
                    "Open its settings and review the preview before enabling automatic runs.",
                    NotificationType.Info));
                return;
            }

            filterService.Trigger = "LibraryUpdate";
            RunFilter(interactive: false);
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            // Two entries. Everything else, including the reports and the reset controls,
            // lives inside the manager window rather than cluttering the Extensions menu.
            yield return new MainMenuItem
            {
                // "@" places the item directly in Playnite's Extensions menu. Without it the
                // item lands in the main menu root, which is exactly as intrusive as it sounds.
                MenuSection = "@",
                Description = "Xbox Ownership Filter",
                Action = _ => OpenManager()
            };

            yield return new MainMenuItem
            {
                MenuSection = "@",
                Description = "Xbox Ownership Filter: detect owned games",
                Action = _ => RunDetection()
            };
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            var xboxGames = args.Games
                .Where(g => g.PluginId == LibraryFilterService.XboxLibraryId)
                .ToList();

            if (xboxGames.Count == 0)
            {
                yield break;
            }

            yield return new GameMenuItem
            {
                Description = xboxGames.Count == 1
                    ? "Mark as owned on Xbox"
                    : $"Mark {xboxGames.Count} games as owned on Xbox",
                MenuSection = MenuSection,
                Action = _ =>
                {
                    foreach (var game in xboxGames)
                    {
                        store.MarkOwned(game.GameId);
                    }

                    store.Save();
                    filterService.Apply(dryRun: false);
                }
            };

            yield return new GameMenuItem
            {
                Description = "Unmark as owned on Xbox",
                MenuSection = MenuSection,
                Action = _ =>
                {
                    foreach (var game in xboxGames)
                    {
                        store.UnmarkOwned(game.GameId);
                    }

                    store.Save();
                    filterService.Apply(dryRun: false);
                }
            };
        }

        public void OpenManager()
        {
            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = true,
                ShowCloseButton = true
            });

            window.Title = "Xbox Ownership Filter";
            window.Content = new ManagerView
            {
                DataContext = new ManagerViewModel(this, PlayniteApi, store, filterService, settingsViewModel.Settings)
            };
            window.Width = 1080;
            window.Height = 700;
            window.MinWidth = 900;
            window.MinHeight = 560;
            window.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
            window.ShowDialog();
        }

        /// <summary>
        /// Signs in if needed, then pulls the entitlement list and caches it. Runs on a
        /// background thread behind Playnite's progress dialog, because paging through
        /// entitlements and resolving the catalog takes several seconds.
        /// </summary>
        public void RunDetection()
        {
            var optionsVm = new DetectionOptionsViewModel
            {
                Options = settingsViewModel.Settings.DetectionOptions.Clone()
            };

            var optionsWindow = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });

            optionsWindow.Title = "Detect owned games";
            optionsWindow.Content = new DetectionOptionsView { DataContext = optionsVm };
            optionsWindow.Width = 560;
            optionsWindow.SizeToContent = System.Windows.SizeToContent.Height;
            optionsWindow.ResizeMode = System.Windows.ResizeMode.NoResize;
            optionsWindow.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            optionsWindow.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
            optionsWindow.ShowDialog();

            if (!optionsVm.Confirmed)
            {
                return;
            }

            settingsViewModel.Settings.DetectionOptions = optionsVm.Options;
            SavePluginSettings(settingsViewModel.Settings);

            if (!storeClient.HasTicket && !storeClient.Login(silentOnly: false))
            {
                PlayniteApi.Dialogs.ShowErrorMessage(
                    "Sign-in did not complete, so nothing was detected.",
                    "Xbox Ownership Filter");
                return;
            }

            DetectionResult detection = null;
            Exception failure = null;

            PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                try
                {
                    progress.Text = "Contacting Microsoft Store services...";
                    var libraryPfns = filterService.GetXboxGames()
                        .Select(g => g.GameId)
                        .Where(id => !string.IsNullOrEmpty(id))
                        .ToList();

                    detection = storeClient
                        .GetOwnedAsync(optionsVm.Options, libraryPfns, store.State.TitleIdByPfn,
                                       text => progress.Text = text)
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            new GlobalProgressOptions("Detecting owned Xbox games", false) { IsIndeterminate = true });

            if (failure != null)
            {
                logger.Error(failure, "Detection failed.");

                // The ticket may simply have expired; drop it so the next attempt signs in again.
                storeClient.ClearTicket();

                PlayniteApi.Dialogs.ShowErrorMessage(
                    $"Detection failed: {failure.Message}\n\nSee playnite.log for details.",
                    "Xbox Ownership Filter");
                return;
            }

            var detected = detection.Set;
            filterService.SaveDetection(detection);

            // Cross-reference against the actual library before reporting anything, so the
            // numbers describe this Playnite install rather than the Microsoft account.
            var xboxGames = filterService.GetXboxGames();
            var byGameId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in xboxGames)
            {
                if (!string.IsNullOrEmpty(game.GameId) && !byGameId.ContainsKey(game.GameId))
                {
                    byGameId[game.GameId] = game.Name;
                }
            }

            foreach (var entry in detection.Entries)
            {
                foreach (var pair in byGameId)
                {
                    var titleId = OwnershipSet.ExtractConsoleTitleId(pair.Key);
                    var hit = titleId != null
                        ? string.Equals(titleId, entry.XboxTitleId, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(pair.Key, entry.PackageFamilyName, StringComparison.OrdinalIgnoreCase);

                    if (hit)
                    {
                        entry.InLibrary = true;
                        entry.LibraryName = pair.Value;
                        break;
                    }
                }
            }

            audit.WriteDetection(detection.Entries);

            // Everything the run could not account for, with the identifiers it tried.
            var unmatched = new List<UnmatchedRow>();
            foreach (var game in xboxGames)
            {
                if (string.IsNullOrEmpty(game.GameId) || detected.Matches(game.GameId))
                {
                    continue;
                }

                var consoleTitleId = OwnershipSet.ExtractConsoleTitleId(game.GameId);
                string looked;
                var haveLookup = detection.LibraryTitleIdByPfn.TryGetValue(game.GameId, out looked);

                string legacyIds;
                if (!detection.LibraryLegacyIdsByPfn.TryGetValue(game.GameId, out legacyIds))
                {
                    legacyIds = string.Empty;
                }

                unmatched.Add(new UnmatchedRow
                {
                    GameName = game.Name,
                    GameId = game.GameId,
                    IdKind = consoleTitleId != null ? "Console title id" : "Package family name",
                    TitleId = consoleTitleId ?? looked,
                    LegacyIds = legacyIds,
                    LookupResult = consoleTitleId != null
                        ? "n/a"
                        : !haveLookup ? "not attempted"
                        : string.IsNullOrEmpty(looked) ? "catalog returned no title id"
                        : "title id found but you hold no entitlement for it",
                    Note = consoleTitleId != null
                        ? "No entitlement matched this console title id."
                        : "No entitlement matched this package family name.",
                });
            }

            audit.WriteUnmatched(unmatched);

            var matched = xboxGames.Count(g => detected.Matches(g.GameId));
            var settings = settingsViewModel.Settings;

            if (detection.EditionMatches.Count > 0)
            {
                logger.Info($"{detection.EditionMatches.Count} entrie(s) matched a different "
                            + "edition of a title you own.");
            }

            var summary =
                $"Your Microsoft account holds {detection.Entries.Count} entitlement(s).\n\n"
                + $"{matched} of your {xboxGames.Count} Xbox library entries matched. "
                + $"The remaining {xboxGames.Count - matched} appear to be Game Pass.\n\n"
                + "Entitlements are broader than purchases: Games with Gold grants, demos, and "
                + "bundled items all count. Open the detection report to see the ownership type "
                + "and status behind each match.\n\n"
                + "Your manual ticks are untouched. Detection only ever adds.";

            var vm = new DetectionResultViewModel
            {
                Headline = $"{matched} of your {xboxGames.Count} Xbox entries are owned.",
                Detail = $"Your Microsoft account holds {detection.Entries.Count} entitlement(s). "
                         + $"The remaining {xboxGames.Count - matched} library entries appear to be Game Pass.",
                Breakdown = BuildBreakdown(detection),
                Caveat = detection.CountByReason.ContainsKey(OwnershipReason.LicenceGrant)
                    ? "If any of these look wrong, tick or untick the game in the manager and that "
                      + "choice will stick through future runs. The detection report lists the SKU, "
                      + "price, and granting purchase behind every verdict."
                    : "The detection report lists the SKU, price, and granting purchase behind "
                      + "every verdict.",
            };

            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });

            window.Title = "Detection complete";
            window.Content = new DetectionResultView { DataContext = vm };
            window.Width = 560;
            window.SizeToContent = System.Windows.SizeToContent.Height;
            window.ResizeMode = System.Windows.ResizeMode.NoResize;
            window.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
            window.ShowDialog();

            if (vm.Choice == DetectionChoice.Later)
            {
                return;
            }

            // Any choice other than "later" is consent to count detection toward ownership.
            settings.UseAutoDetection = true;
            SavePluginSettings(settings);

            if (vm.Choice == DetectionChoice.Report)
            {
                OpenDetectionReport();
                return;
            }

            if (vm.Choice == DetectionChoice.Review)
            {
                OpenManager();
                return;
            }

            if (vm.Choice == DetectionChoice.Apply)
            {
                settings.NotOwnedAction = FilterAction.HideAndTag;
                settings.HasCompletedFirstRun = true;
                SavePluginSettings(settings);

                filterService.Trigger = "DetectionApply";
                RunFilter(interactive: true);
            }
        }

        /// <summary>
        /// Opens the CSV change log, or reports where it will be if nothing has run yet.
        /// </summary>
        private static string BuildBreakdown(DetectionResult detection)
        {
            var order = new[]
            {
                OwnershipReason.Purchased,
                OwnershipReason.BundleComponent,
                OwnershipReason.FreeToPlay,
                OwnershipReason.AddOnOwner,
                OwnershipReason.LicenceGrant,
                OwnershipReason.Demo,
                OwnershipReason.Inactive,
            };

            var labels = new Dictionary<OwnershipReason, string>
            {
                { OwnershipReason.Purchased, "Bought outright" },
                { OwnershipReason.BundleComponent, "Included in something you bought" },
                { OwnershipReason.FreeToPlay, "Free to play" },
                { OwnershipReason.AddOnOwner, "You own add-ons for it" },
                { OwnershipReason.LicenceGrant, "Games with Gold or promotional" },
                { OwnershipReason.Demo, "Demo, beta, or trial" },
                { OwnershipReason.Inactive, "Expired or revoked" },
            };

            var opts = detection.Options;
            var counted = new Dictionary<OwnershipReason, bool>
            {
                { OwnershipReason.Purchased, true },
                { OwnershipReason.BundleComponent, opts.CountBundleComponents },
                { OwnershipReason.FreeToPlay, opts.CountFreeToPlay },
                { OwnershipReason.AddOnOwner, opts.CountAddOnOwnership },
                { OwnershipReason.LicenceGrant, opts.CountLicenceGrants },
                { OwnershipReason.Demo, opts.CountDemos },
                { OwnershipReason.Inactive, false },
            };

            var lines = new List<string>();

            foreach (var reason in order)
            {
                int n;
                if (!detection.CountByReason.TryGetValue(reason, out n) || n == 0)
                {
                    continue;
                }

                lines.Add($"{n,5}  {labels[reason]}{(counted[reason] ? string.Empty : "  (not counted)")}");
            }

            return string.Join("\n", lines);
        }

        public void OpenAuditLog()
        {
            OpenReport(audit.FilePath,
                "Nothing has been logged yet. The log is written the first time the filter runs.");
        }

        public void OpenDetectionReport()
        {
            OpenReport(audit.DetectionFilePath,
                "No detection report yet. Run detection first.");
        }

        public void OpenUnmatchedReport()
        {
            OpenReport(audit.UnmatchedFilePath,
                "No unmatched report yet. Run detection first.");
        }

        private void OpenReport(string path, string missingMessage)
        {
            try
            {
                if (System.IO.File.Exists(path))
                {
                    System.Diagnostics.Process.Start(path);
                }
                else
                {
                    PlayniteApi.Dialogs.ShowMessage(
                        missingMessage + "\n\n" + path, "Xbox Ownership Filter");
                }
            }
            catch (Exception e)
            {
                logger.Error(e, $"Could not open {path}.");
                PlayniteApi.Dialogs.ShowErrorMessage(path, "Could not open the file");
            }
        }

        public void ShowDryRun()
        {
            filterService.Trigger = "Preview";
            var result = filterService.Apply(dryRun: true);
            PlayniteApi.Dialogs.ShowMessage(FormatResult(result), "Preview");
        }

        private void RunFilter(bool interactive)
        {
            var settings = settingsViewModel.Settings;

            if (settings.AnyDestructive && settings.ConfirmBeforeExclude && interactive)
            {
                var preview = filterService.Apply(dryRun: true);

                var answer = PlayniteApi.Dialogs.ShowMessage(
                    $"This will permanently remove {preview.ExcludeCount} Xbox entries from your library " +
                    "and add them to Playnite's import exclusion list.\n\n" +
                    "They can be restored later from the manager window, and their playtime and " +
                    "last-played date are written back automatically once the Xbox library " +
                    "reimports them.\n\nContinue?",
                    "Confirm exclusion",
                    System.Windows.MessageBoxButton.YesNo);

                if (answer != System.Windows.MessageBoxResult.Yes)
                {
                    return;
                }
            }

            try
            {
                var result = filterService.Apply(dryRun: false);

                if (!settings.HasCompletedFirstRun)
                {
                    settings.HasCompletedFirstRun = true;
                    SavePluginSettings(settings);
                }

                if (interactive)
                {
                    PlayniteApi.Dialogs.ShowMessage(FormatResult(result), "Done");
                }
                else
                {
                    logger.Info($"Filter pass affected {result.Affected.Count} games.");
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Filter pass failed.");

                if (interactive)
                {
                    PlayniteApi.Dialogs.ShowErrorMessage(e.Message, "Xbox Ownership Filter");
                }
            }
        }

        private static string FormatResult(FilterResult result)
        {
            var verb = result.WasDryRun ? "would be" : "were";

            string Count(PlayabilityCategory c) =>
                result.CountByCategory.TryGetValue(c, out var n) ? n.ToString() : "0";

            var text =
                $"{result.TotalXboxCount} Xbox entries.\n\n" +
                $"  owned, PC build   : {Count(PlayabilityCategory.OwnedPc)}\n" +
                $"  owned, console    : {Count(PlayabilityCategory.OwnedConsole)}\n" +
                $"  not owned         : {Count(PlayabilityCategory.NotOwned)}\n\n" +
                $"{result.Affected.Count} {verb} affected";

            if (result.ExcludeCount > 0)
            {
                text += $", of which {result.ExcludeCount} {verb} deleted";
            }

            text += ".\n";

            if (result.Restored.Count > 0)
            {
                text += $"{result.Restored.Count} {verb} restored.\n";
            }

            if (result.Affected.Count > 0)
            {
                text += "\n" + string.Join("\n", result.Affected.Take(25));

                if (result.Affected.Count > 25)
                {
                    text += $"\n... and {result.Affected.Count - 25} more.";
                }
            }

            return text;
        }

        public override ISettings GetSettings(bool firstRunSettings) => settingsViewModel;

        public override UserControl GetSettingsView(bool firstRunSettings) => new FilterSettingsView();
    }
}
