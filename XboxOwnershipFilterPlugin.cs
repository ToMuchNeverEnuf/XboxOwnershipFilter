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

        public override Guid Id { get; } = Guid.Parse("5c1e77b0-3a9f-4e2d-b6c4-8f01d2a7e3b5");

        public XboxOwnershipFilterPlugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = true };

            store = new OwnershipStore(GetPluginUserDataPath());
            settingsViewModel = new FilterSettingsViewModel(this);
            filterService = new LibraryFilterService(api, store, () => settingsViewModel.Settings);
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

            RunFilter(interactive: false);
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            // One entry only. Preview, action selection, and applying all live inside the
            // manager window, so extra menu items would just be redundant doors to it.
            yield return new MainMenuItem
            {
                // "@" places the item directly in Playnite's Extensions menu. Without it the
                // item lands in the main menu root, which is exactly as intrusive as it sounds.
                MenuSection = "@",
                Description = "Xbox Ownership Filter",
                Action = _ => OpenManager()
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
            window.Width = 860;
            window.Height = 640;
            window.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            window.WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
            window.ShowDialog();
        }

        public void ShowDryRun()
        {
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
