using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using XboxOwnershipFilter.Models;
using XboxOwnershipFilter.Services;
using XboxOwnershipFilter.Settings;

namespace XboxOwnershipFilter.ViewModels
{
    public class GameRow : ObservableObject
    {
        private bool isOwned;

        public string GameId { get; set; }
        public string Name { get; set; }
        public string PlaytimeDisplay { get; set; }
        public double PlaytimeHours { get; set; }
        public bool IsHidden { get; set; }
        public bool IsConsoleOnly { get; set; }

        public PlayabilityCategory Category =>
            !IsOwned ? PlayabilityCategory.NotOwned
            : IsConsoleOnly ? PlayabilityCategory.OwnedConsole
            : PlayabilityCategory.OwnedPc;

        public string CategoryLabel =>
            Category == PlayabilityCategory.OwnedPc ? "PC"
            : Category == PlayabilityCategory.OwnedConsole ? "Console only"
            : "Not owned";

        public bool IsOwned
        {
            get => isOwned;
            set { SetValue(ref isOwned, value); OnPropertyChanged(nameof(CategoryLabel)); }
        }
    }

    public class ExclusionRow : ObservableObject
    {
        private bool isSelected;

        public string GameId { get; set; }
        public string Name { get; set; }
        public string ExcludedOnDisplay { get; set; }
        public string PlaytimeDisplay { get; set; }

        public bool IsSelected { get => isSelected; set => SetValue(ref isSelected, value); }
    }

    /// <summary>
    /// Wraps <see cref="FilterAction"/> so the dropdown shows readable labels instead of
    /// raw enum names.
    /// </summary>
    public class ActionChoice
    {
        public FilterAction Value { get; set; }
        public string Label { get; set; }
        public override string ToString() => Label;
    }

    public class ManagerViewModel : ObservableObject
    {
        private readonly XboxOwnershipFilterPlugin plugin;
        private readonly IPlayniteAPI api;
        private readonly OwnershipStore store;
        private readonly LibraryFilterService filter;
        private readonly FilterSettings settings;

        private string librarySearch = string.Empty;
        private string ownedSearch = string.Empty;
        private string hiddenSearch = string.Empty;
        private string exclusionSearch = string.Empty;
        private ActionChoice selectedAction;

        public ObservableCollection<GameRow> AllGames { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> VisibleGames { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> AllOwned { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> VisibleOwned { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> AllHidden { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> VisibleHidden { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<ExclusionRow> AllExclusions { get; } = new ObservableCollection<ExclusionRow>();
        public ObservableCollection<ExclusionRow> VisibleExclusions { get; } = new ObservableCollection<ExclusionRow>();

        public List<ActionChoice> AvailableActions { get; } = new List<ActionChoice>
        {
            new ActionChoice { Value = FilterAction.Disabled,   Label = "Do nothing (disabled)" },
            new ActionChoice { Value = FilterAction.TagOnly,    Label = "Tag only, leave visible" },
            new ActionChoice { Value = FilterAction.Hide,        Label = "Hide" },
            new ActionChoice { Value = FilterAction.HideAndTag,  Label = "Hide and tag" },
            new ActionChoice { Value = FilterAction.Exclude,     Label = "Delete and exclude from reimport" }
        };

        private ActionChoice ownedPcChoice;
        private ActionChoice ownedConsoleChoice;
        private ActionChoice notOwnedChoice;

        public ActionChoice OwnedPcChoice
        {
            get => ownedPcChoice;
            set { SetValue(ref ownedPcChoice, value); RaiseActionChanged(); }
        }

        public ActionChoice OwnedConsoleChoice
        {
            get => ownedConsoleChoice;
            set { SetValue(ref ownedConsoleChoice, value); RaiseActionChanged(); }
        }

        public ActionChoice NotOwnedChoice
        {
            get => notOwnedChoice;
            set { SetValue(ref notOwnedChoice, value); RaiseActionChanged(); }
        }

        private void RaiseActionChanged()
        {
            OnPropertyChanged(nameof(ActionWarning));
            OnPropertyChanged(nameof(IsDestructiveAction));
        }

        public bool IsDestructiveAction =>
            OwnedPcChoice?.Value == FilterAction.Exclude
            || OwnedConsoleChoice?.Value == FilterAction.Exclude
            || NotOwnedChoice?.Value == FilterAction.Exclude;

        public string ActionWarning =>
            IsDestructiveAction
                ? "Warning: Exclude deletes those entries from your library. They can be restored from the Excluded games tab, playtime included, but only after an Xbox library refresh."
                : string.Empty;

        public string CategoryHint =>
            $"{AllGames.Count(g => g.Category == PlayabilityCategory.OwnedPc)} owned with a PC build, " +
            $"{AllGames.Count(g => g.Category == PlayabilityCategory.OwnedConsole)} owned console only, " +
            $"{AllGames.Count(g => g.Category == PlayabilityCategory.NotOwned)} not owned.";

        /// <summary>
        /// Header checkbox state for the exclusions grid. Null means a mixed selection, which
        /// keeps the box in its indeterminate state rather than lying about it.
        /// </summary>
        public bool? AllExclusionsSelected
        {
            get
            {
                if (AllExclusions.Count == 0) { return false; }
                if (AllExclusions.All(e => e.IsSelected)) { return true; }
                if (AllExclusions.All(e => !e.IsSelected)) { return false; }
                return null;
            }
            set
            {
                var target = value == true;
                foreach (var row in AllExclusions) { row.IsSelected = target; }
                OnPropertyChanged();
                OnPropertyChanged(nameof(SelectedExclusionCount));
            }
        }

        public int SelectedExclusionCount => AllExclusions.Count(e => e.IsSelected);

        public class RestoreChoice
        {
            public RestoreMode Value { get; set; }
            public string Label { get; set; }
            public override string ToString() => Label;
        }

        public List<RestoreChoice> RestoreModes { get; } = new List<RestoreChoice>
        {
            new RestoreChoice { Value = RestoreMode.MarkOwned,
                                Label = "Mark as owned (returns and stays visible)" },
            new RestoreChoice { Value = RestoreMode.HideInstead,
                                Label = "Keep unowned (returns, then gets hidden and tagged)" }
        };

        private RestoreChoice selectedRestoreMode;
        public RestoreChoice SelectedRestoreMode
        {
            get => selectedRestoreMode;
            set => SetValue(ref selectedRestoreMode, value);
        }

        public string LibrarySearch
        {
            get => librarySearch;
            set { SetValue(ref librarySearch, value); Refilter(AllGames, VisibleGames, value, g => g.Name); }
        }

        public string OwnedSearch
        {
            get => ownedSearch;
            set { SetValue(ref ownedSearch, value); Refilter(AllOwned, VisibleOwned, value, g => g.Name); }
        }

        public string HiddenSearch
        {
            get => hiddenSearch;
            set { SetValue(ref hiddenSearch, value); Refilter(AllHidden, VisibleHidden, value, g => g.Name); }
        }

        public string ExclusionSearch
        {
            get => exclusionSearch;
            set { SetValue(ref exclusionSearch, value); Refilter(AllExclusions, VisibleExclusions, value, e => e.Name); }
        }

        public string OwnedTabHint
        {
            get
            {
                var dropped = AllOwned.Count(r => !r.IsOwned);
                return dropped == 0
                    ? "Rows stay listed until you reopen this window, so you can untick several before saving."
                    : $"{dropped} game(s) unticked and will stop being treated as owned when you save.";
            }
        }

        public string SummaryText =>
            $"{AllGames.Count} Xbox entries  |  {AllGames.Count(g => g.IsOwned)} marked owned  |  " +
            $"{AllHidden.Count} hidden by this plugin  |  {AllExclusions.Count} excluded by this plugin";

        public ICommand SaveCommand => new RelayCommand<System.Windows.Window>(w =>
        {
            SaveAndApply();
            w?.Close();
        });

        public ICommand CancelCommand => new RelayCommand<System.Windows.Window>(w => w?.Close());

        public ICommand SelectAllVisibleCommand => new RelayCommand<object>(_ =>
        {
            foreach (var row in VisibleGames) { row.IsOwned = true; }
            OnPropertyChanged(nameof(SummaryText));
        });

        public ICommand SelectNoneVisibleCommand => new RelayCommand<object>(_ =>
        {
            foreach (var row in VisibleGames) { row.IsOwned = false; }
            OnPropertyChanged(nameof(SummaryText));
        });

        public ICommand SelectPlayedCommand => new RelayCommand<object>(_ =>
        {
            foreach (var row in VisibleGames.Where(g => g.PlaytimeHours >= 1)) { row.IsOwned = true; }
            OnPropertyChanged(nameof(SummaryText));
        });

        public ICommand UnmarkAllShownOwnedCommand => new RelayCommand<object>(_ =>
        {
            foreach (var row in VisibleOwned) { row.IsOwned = false; }
        });

        public ICommand RemarkAllShownOwnedCommand => new RelayCommand<object>(_ =>
        {
            foreach (var row in VisibleOwned) { row.IsOwned = true; }
        });

        public ICommand PreviewCommand => new RelayCommand<object>(_ =>
        {
            // Persist pending ticks first, otherwise the preview describes stale state.
            PersistOwnedList();
            CopyChoicesToSettings();
            plugin.ShowDryRun();
        });

        public ICommand RestoreSelectedCommand => new RelayCommand<object>(_ => RestoreSelected());

        public ManagerViewModel(
            XboxOwnershipFilterPlugin plugin,
            IPlayniteAPI api,
            OwnershipStore store,
            LibraryFilterService filter,
            FilterSettings settings)
        {
            this.plugin = plugin;
            this.api = api;
            this.store = store;
            this.filter = filter;
            this.settings = settings;

            ActionChoice Pick(FilterAction a) =>
                AvailableActions.FirstOrDefault(x => x.Value == a) ?? AvailableActions[0];

            ownedPcChoice = Pick(settings.OwnedPcAction);
            ownedConsoleChoice = Pick(settings.OwnedConsoleAction);
            notOwnedChoice = Pick(settings.NotOwnedAction);
            selectedRestoreMode = RestoreModes[0];

            LoadGames();
            LoadExclusions();
        }

        private void LoadGames()
        {
            AllGames.Clear();
            AllOwned.Clear();
            AllHidden.Clear();

            foreach (var game in filter.GetXboxGames())
            {
                var hours = game.Playtime / 3600d;
                var row = new GameRow
                {
                    GameId = game.GameId,
                    Name = game.Name,
                    IsHidden = game.Hidden,
                    IsConsoleOnly = LibraryFilterService.IsConsoleOnly(game),
                    PlaytimeHours = hours,
                    PlaytimeDisplay = hours >= 1 ? $"{hours:0.#} h" : (game.Playtime > 0 ? "< 1 h" : "never"),
                    IsOwned = store.IsOwned(game.GameId)
                };

                // Rows are shared between tabs on purpose: unticking a game in the Owned tab
                // updates it in the library tab too, since it is literally the same object.
                row.PropertyChanged += (s2, e2) =>
                {
                    if (e2.PropertyName == nameof(GameRow.IsOwned))
                    {
                        OnPropertyChanged(nameof(SummaryText));
                        OnPropertyChanged(nameof(OwnedTabHint));
                    }
                };

                AllGames.Add(row);

                if (row.IsOwned)
                {
                    AllOwned.Add(row);
                }

                if (store.State.HiddenByPlugin.Contains(game.GameId ?? string.Empty))
                {
                    AllHidden.Add(row);
                }
            }

            Refilter(AllGames, VisibleGames, librarySearch, g => g.Name);
            Refilter(AllOwned, VisibleOwned, ownedSearch, g => g.Name);
            Refilter(AllHidden, VisibleHidden, hiddenSearch, g => g.Name);
        }

        private void LoadExclusions()
        {
            AllExclusions.Clear();

            foreach (var record in store.State.ExcludedByPlugin.OrderBy(r => r.Name))
            {
                var hours = record.PlaytimeSeconds / 3600d;
                var row = new ExclusionRow
                {
                    GameId = record.GameId,
                    Name = record.Name,
                    ExcludedOnDisplay = record.ExcludedOn.ToString("yyyy-MM-dd"),
                    PlaytimeDisplay = hours >= 1 ? $"{hours:0.#} h" : "< 1 h"
                };

                row.PropertyChanged += (s2, e2) =>
                {
                    if (e2.PropertyName == nameof(ExclusionRow.IsSelected))
                    {
                        OnPropertyChanged(nameof(AllExclusionsSelected));
                        OnPropertyChanged(nameof(SelectedExclusionCount));
                    }
                };

                AllExclusions.Add(row);
            }

            Refilter(AllExclusions, VisibleExclusions, exclusionSearch, e => e.Name);
        }

        private static void Refilter<T>(
            ObservableCollection<T> source,
            ObservableCollection<T> target,
            string query,
            Func<T, string> selector)
        {
            target.Clear();
            var q = query?.Trim();

            foreach (var item in source.Where(i => string.IsNullOrEmpty(q)
                || selector(i).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                target.Add(item);
            }
        }

        private void PersistOwnedList()
        {
            foreach (var row in AllGames)
            {
                if (row.IsOwned)
                {
                    store.MarkOwned(row.GameId);
                }
                else
                {
                    store.UnmarkOwned(row.GameId);
                }
            }

            store.Save();
        }

        /// <summary>
        /// Saves the owned list and the chosen action, then runs a real pass so ticks made
        /// in this window take effect immediately rather than waiting for the next library
        /// update. Exclude gets a confirmation because it destroys data.
        /// </summary>
        private void CopyChoicesToSettings()
        {
            settings.OwnedPcAction = OwnedPcChoice?.Value ?? FilterAction.Disabled;
            settings.OwnedConsoleAction = OwnedConsoleChoice?.Value ?? FilterAction.Disabled;
            settings.NotOwnedAction = NotOwnedChoice?.Value ?? FilterAction.Disabled;
        }

        private void SaveAndApply()
        {
            if (IsDestructiveAction && settings.ConfirmBeforeExclude)
            {
                PersistOwnedList();
                CopyChoicesToSettings();
                filter.Trigger = "ManagerSave";
                var preview = filter.Apply(dryRun: true);

                var answer = api.Dialogs.ShowMessage(
                    $"This will delete {preview.ExcludeCount} Xbox entries and add them to " +
                    "Playnite's import exclusion list.\n\nThey stay restorable from the Excluded " +
                    "games tab, and their playtime is written back when the Xbox library " +
                    "reimports them. Continue?",
                    "Confirm exclusion",
                    System.Windows.MessageBoxButton.YesNo);

                if (answer != System.Windows.MessageBoxResult.Yes)
                {
                    return;
                }
            }

            try
            {
                PersistOwnedList();
                CopyChoicesToSettings();
                settings.HasCompletedFirstRun = true;
                plugin.SavePluginSettings(settings);

                filter.Trigger = "ManagerSave";
                var result = filter.Apply(dryRun: false);

                api.Dialogs.ShowMessage(
                    $"{result.Affected.Count} entries affected, {result.Restored.Count} restored.\n" +
                    $"Ledger now holds {store.State.ExcludedByPlugin.Count} excluded record(s).",
                    "Xbox Ownership Filter");
            }
            catch (Exception e)
            {
                // Previously this threw into the void and the user saw nothing at all.
                api.Dialogs.ShowErrorMessage(
                    $"The filter run failed: {e.Message}\n\nSee playnite.log for details.",
                    "Xbox Ownership Filter");
            }
        }

        private void RestoreSelected()
        {
            var selected = AllExclusions.Where(e => e.IsSelected).ToList();
            if (selected.Count == 0)
            {
                return;
            }

            var mode = SelectedRestoreMode?.Value ?? RestoreMode.MarkOwned;

            try
            {
                foreach (var row in selected)
                {
                    filter.RestoreExclusion(row.GameId, mode);
                }

                store.Save();
            }
            catch (Exception e)
            {
                api.Dialogs.ShowErrorMessage(
                    $"Restore failed: {e.Message}\n\nSee playnite.log for details.",
                    "Xbox Ownership Filter");
                return;
            }

            LoadExclusions();
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(AllExclusionsSelected));
            OnPropertyChanged(nameof(SelectedExclusionCount));

            api.Dialogs.ShowMessage(
                $"{selected.Count} game(s) removed from Playnite's import exclusion list.\n\n" +
                "IMPORTANT: they do not come back on their own. Run Library > Update Game Library " +
                "(or just the Xbox library) to have them reimported. Their saved playtime and " +
                "last-played date are written back automatically at that point.\n\n" +
                $"Mode: {SelectedRestoreMode?.Label}",
                "Restored");
        }
    }
}
