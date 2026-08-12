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

        /// <summary>
        /// Lets the view model refresh derived labels when a global toggle changes, since
        /// those depend on state that lives outside the row.
        /// </summary>
        public void Refresh(string propertyName)
        {
            OnPropertyChanged(propertyName);
        }

        public string GameId { get; set; }
        public string Name { get; set; }
        public string PlaytimeDisplay { get; set; }
        public double PlaytimeHours { get; set; }
        public bool IsHidden { get; set; }
        public bool IsConsoleOnly { get; set; }

        /// <summary>Detection found an entitlement matching this entry.</summary>
        public bool IsDetected { get; set; }

        private bool isVetoed;

        /// <summary>The user has explicitly said they do not own this, overriding detection.</summary>
        public bool IsVetoed
        {
            get { return isVetoed; }
            set
            {
                SetValue(ref isVetoed, value);
                OnPropertyChanged(nameof(Category));
                OnPropertyChanged(nameof(CategoryLabel));
                OnPropertyChanged(nameof(SourceLabel));
                OnPropertyChanged(nameof(ReasonLabel));
                OnPropertyChanged(nameof(EffectiveOwned));
            }
        }

        /// <summary>Whether the last detection run examined this entry at all.</summary>
        public bool WasEvaluated { get; set; }

        /// <summary>Why detection reached its verdict, when detection has an opinion.</summary>
        public string DetectedReason { get; set; }

        public string ReasonLabel
        {
            get
            {
                if (IsVetoed) { return "You said no"; }

                if (string.IsNullOrEmpty(DetectedReason))
                {
                    if (IsOwned) { return "Marked by you"; }
                    return WasEvaluated ? "No entitlement" : "Not checked yet";
                }

                switch (DetectedReason)
                {
                    case "Purchased": return "Bought";
                    case "BundleComponent": return "In a bundle";
                    case "FreeToPlay": return "Free to play";
                    case "AddOnOwner": return "You own add-ons";
                    case "LicenceGrant": return "Gold or promo";
                    case "Delisted": return "No longer sold";
                    case "Demo": return "Demo or trial";
                    case "Inactive": return "Expired";
                    default: return DetectedReason;
                }
            }
        }

        /// <summary>Whether detection results are being counted at all.</summary>
        public bool AutoDetectionOn { get; set; }

        /// <summary>
        /// What the filter will actually treat this entry as. The tickbox is the manual
        /// override; detection contributes on top of it. Showing only the manual answer here
        /// was misleading, because it made detected games look unowned.
        /// </summary>
        public bool EffectiveOwned
        {
            get { return IsOwned || (IsDetected && AutoDetectionOn && !IsVetoed); }
        }

        public PlayabilityCategory Category =>
            !EffectiveOwned ? PlayabilityCategory.NotOwned
            : IsConsoleOnly ? PlayabilityCategory.OwnedConsole
            : PlayabilityCategory.OwnedPc;

        public string CategoryLabel =>
            Category == PlayabilityCategory.OwnedPc ? "Owned and active"
            : Category == PlayabilityCategory.OwnedConsole ? "Console only"
            : "Not owned or Game Pass";

        public string SourceLabel
        {
            get
            {
                if (IsVetoed) { return "You said no"; }
                if (IsOwned && IsDetected) { return "Both"; }
                if (IsOwned) { return "You"; }
                if (IsDetected) { return AutoDetectionOn ? "Detected" : "Detected (off)"; }

                // A game with no entitlement and a game that arrived after the last run both
                // fail to match, and telling them apart is the difference between a verdict
                // and a gap.
                return WasEvaluated ? "Checked, no" : "Not checked";
            }
        }

        /// <summary>
        /// True only while the list is being populated. Without it, assigning IsOwned during
        /// load runs the same side effects as a user click, and loading a library where
        /// detection supplies the ownership silently vetoed every game in it.
        /// </summary>
        internal bool IsLoading { get; set; }

        public bool IsOwned
        {
            get => isOwned;
            set
            {
                SetValue(ref isOwned, value);

                if (IsLoading)
                {
                    return;
                }

                // The veto moves now rather than at save time. Unticking a detected game used
                // to leave EffectiveOwned true until the window was reopened, so the row kept
                // saying "owned" and the colour never changed.
                if (value)
                {
                    isVetoed = false;
                }
                else if (IsDetected)
                {
                    isVetoed = true;
                }

                OnPropertyChanged(nameof(IsVetoed));
                OnPropertyChanged(nameof(Category));
                OnPropertyChanged(nameof(CategoryLabel));
                OnPropertyChanged(nameof(SourceLabel));
                OnPropertyChanged(nameof(ReasonLabel));
                OnPropertyChanged(nameof(EffectiveOwned));
            }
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

        public ObservableCollection<GameRow> AllGames { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> VisibleGames { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> AllOwned { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> VisibleOwned { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> AllHidden { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<GameRow> VisibleHidden { get; } = new ObservableCollection<GameRow>();
        public ObservableCollection<ExclusionRow> AllExclusions { get; } = new ObservableCollection<ExclusionRow>();
        public ObservableCollection<ExclusionRow> VisibleExclusions { get; } = new ObservableCollection<ExclusionRow>();

        /// <summary>
        /// Exclude is absent unless the user has enabled it under Advanced. Everything else is
        /// reversible; Exclude deletes library entries, and that should not be reachable by
        /// idly opening a dropdown.
        /// </summary>
        public ObservableCollection<ActionChoice> AvailableActions { get; }
            = new ObservableCollection<ActionChoice>();

        private void BuildActionList()
        {
            var keep = new List<ActionChoice>
            {
                new ActionChoice { Value = FilterAction.Disabled,  Label = "Do nothing (disabled)" },
                new ActionChoice { Value = FilterAction.TagOnly,   Label = "Tag only, leave visible" },
                new ActionChoice { Value = FilterAction.Hide,      Label = "Hide" },
                new ActionChoice { Value = FilterAction.HideAndTag, Label = "Hide and tag" },
            };

            if (settings.AllowExclude)
            {
                keep.Add(new ActionChoice
                {
                    Value = FilterAction.Exclude,
                    Label = "Delete and exclude from reimport"
                });
            }

            AvailableActions.Clear();
            foreach (var choice in keep)
            {
                AvailableActions.Add(choice);
            }
        }

        public bool AllowExclude
        {
            get { return settings.AllowExclude; }
            set
            {
                settings.AllowExclude = value;
                plugin.SavePluginSettings(settings);

                // The dropdowns bind to the objects in AvailableActions, so rebuilding the
                // list leaves each selection pointing at an object no longer in it, which
                // renders as blank. Remember the chosen actions and re-select the equivalents
                // afterwards.
                var pc = OwnedPcChoice != null ? OwnedPcChoice.Value : FilterAction.Disabled;
                var console = OwnedConsoleChoice != null ? OwnedConsoleChoice.Value : FilterAction.Disabled;
                var notOwned = NotOwnedChoice != null ? NotOwnedChoice.Value : FilterAction.Disabled;

                BuildActionList();

                // Anything already set to Exclude has to fall back, or the setting would be
                // off while the behaviour stayed on.
                if (!value)
                {
                    if (pc == FilterAction.Exclude) { pc = FilterAction.Disabled; }
                    if (console == FilterAction.Exclude) { console = FilterAction.Disabled; }
                    if (notOwned == FilterAction.Exclude) { notOwned = FilterAction.Disabled; }
                }

                OwnedPcChoice = ChoiceFor(pc);
                OwnedConsoleChoice = ChoiceFor(console);
                NotOwnedChoice = ChoiceFor(notOwned);

                OnPropertyChanged();
                RaiseActionChanged();
            }
        }

        private ActionChoice ChoiceFor(FilterAction action)
        {
            return AvailableActions.FirstOrDefault(x => x.Value == action) ?? AvailableActions[0];
        }

        public string MarketCode
        {
            get { return settings.Market; }
            set
            {
                settings.Market = value;
                plugin.SavePluginSettings(settings);
                OnPropertyChanged();
            }
        }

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

        public bool UseAutoDetection
        {
            get { return settings.UseAutoDetection; }
            set
            {
                settings.UseAutoDetection = value;
                plugin.SavePluginSettings(settings);

                foreach (var row in AllGames)
                {
                    row.AutoDetectionOn = value;
                    row.Refresh(nameof(GameRow.Category));
                    row.Refresh(nameof(GameRow.CategoryLabel));
                    row.Refresh(nameof(GameRow.SourceLabel));
                    row.Refresh(nameof(GameRow.ReasonLabel));
                    row.Refresh(nameof(GameRow.EffectiveOwned));
                }

                OnPropertyChanged();
                OnPropertyChanged(nameof(SummaryText));
                OnPropertyChanged(nameof(CategoryHint));
                OnPropertyChanged(nameof(DetectionHint));
            }
        }

        /// <summary>
        /// Warns when the manual list looks like it was populated by an earlier version that
        /// wrote detection results into it. Those ticks mask detection entirely, so a user
        /// comparing the two would see nothing but agreement.
        /// </summary>
        public string ContaminationWarning
        {
            get
            {
                var both = AllGames.Count(g => g.IsOwned && g.IsDetected);
                var manualOnly = AllGames.Count(g => g.IsOwned && !g.IsDetected);

                if (both < 20 || both <= manualOnly * 2)
                {
                    return string.Empty;
                }

                return $"{both} games are ticked by hand and also detected. If you did not tick "
                       + "that many yourself, an earlier version wrote detection results into your "
                       + "manual list. Reset: Manual ticks will clear it without touching your library.";
            }
        }

        /// <summary>
        /// Explains an empty console category. Detection can know about hundreds of owned
        /// console titles while none appear here, because Playnite's Xbox plugin does not
        /// import console games unless that option is switched on. Without this the category
        /// looks broken rather than empty.
        /// </summary>
        public string ConsoleImportHint
        {
            get
            {
                var consoleOwned = store.State.Detected != null
                    ? store.State.Detected.ConsoleTitleIds.Count : 0;

                if (consoleOwned == 0 || AllGames.Any(g => g.IsConsoleOnly))
                {
                    return string.Empty;
                }

                return $"Detection found {consoleOwned} console title(s) you own, but none are in "
                       + "this library. Playnite's Xbox integration only imports console games "
                       + "when \"Import console games\" is enabled in its settings; until then "
                       + "the console category stays empty.";
            }
        }

        public string DetectionHint
        {
            get
            {
                var detected = store.State.Detected ?? new OwnershipSet();

                if (detected.Count == 0)
                {
                    return "No detection has been run yet. Use Extensions > Xbox Ownership Filter: detect owned games.";
                }

                var matched = AllGames.Count(g => g.IsDetected);

                return $"Detection knows of {detected.ExactGameIds.Count} PC and "
                       + $"{detected.ConsoleTitleIds.Count} console titles you own, "
                       + $"{matched} of which are in this library. "
                       + $"Last run {store.State.LastDetectionUtc.ToLocalTime():yyyy-MM-dd HH:mm}.";
            }
        }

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

        /// <summary>
        /// Column filters. "All" for each is the empty state; anything else narrows the list.
        /// Together with the search box these answer questions the flat list cannot, such as
        /// "show me only the console titles" or "only the ones I vetoed".
        /// </summary>
        public List<string> CategoryFilters { get; } = new List<string>
        {
            "All categories", "Owned and active", "Console only", "Not owned or Game Pass"
        };

        public List<string> SourceFilters { get; } = new List<string>
        {
            "All sources", "You", "Detected", "Both", "You said no", "Checked, no", "Not checked"
        };

        public List<string> ReasonFilters { get; } = new List<string>
        {
            "All reasons", "Bought", "In a bundle", "Free to play", "You own add-ons",
            "No longer sold", "Gold or promo", "Demo or trial", "Marked by you",
            "No entitlement", "Not checked yet"
        };

        private string categoryFilter = "All categories";
        private string sourceFilter = "All sources";
        private string reasonFilter = "All reasons";

        public string CategoryFilter
        {
            get { return categoryFilter; }
            set { SetValue(ref categoryFilter, value); ApplyLibraryFilter(); }
        }

        public string SourceFilter
        {
            get { return sourceFilter; }
            set { SetValue(ref sourceFilter, value); ApplyLibraryFilter(); }
        }

        public string ReasonFilter
        {
            get { return reasonFilter; }
            set { SetValue(ref reasonFilter, value); ApplyLibraryFilter(); }
        }

        public ICommand ClearFiltersCommand => new RelayCommand<object>(_ =>
        {
            categoryFilter = CategoryFilters[0];
            sourceFilter = SourceFilters[0];
            reasonFilter = ReasonFilters[0];
            librarySearch = string.Empty;

            OnPropertyChanged(nameof(CategoryFilter));
            OnPropertyChanged(nameof(SourceFilter));
            OnPropertyChanged(nameof(ReasonFilter));
            OnPropertyChanged(nameof(LibrarySearch));
            ApplyLibraryFilter();
        });

        public string FilterSummary
        {
            get
            {
                return VisibleGames.Count == AllGames.Count
                    ? $"{AllGames.Count} games"
                    : $"{VisibleGames.Count} of {AllGames.Count} games";
            }
        }

        private void ApplyLibraryFilter()
        {
            var q = librarySearch?.Trim();

            VisibleGames.Clear();

            foreach (var row in AllGames)
            {
                if (!string.IsNullOrEmpty(q)
                    && row.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (categoryFilter != CategoryFilters[0] && row.CategoryLabel != categoryFilter)
                {
                    continue;
                }

                if (sourceFilter != SourceFilters[0] && row.SourceLabel != sourceFilter)
                {
                    continue;
                }

                if (reasonFilter != ReasonFilters[0] && row.ReasonLabel != reasonFilter)
                {
                    continue;
                }

                VisibleGames.Add(row);
            }

            OnPropertyChanged(nameof(FilterSummary));
        }

        public string LibrarySearch
        {
            get => librarySearch;
            set { SetValue(ref librarySearch, value); ApplyLibraryFilter(); }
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
                    ? "Untick anything you only had via Game Pass, Games with Gold, or a demo. That choice sticks and survives future detection runs."
                    : $"{dropped} game(s) unticked and will stop being treated as owned when you save.";
            }
        }

        public string SummaryText =>
            $"{AllGames.Count} Xbox entries  |  {AllGames.Count(g => g.EffectiveOwned)} owned  |  " +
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

        /// <summary>
        /// Clears the "you said no" vetoes. Useful when re-testing detection, since a veto is
        /// deliberately sticky and would otherwise mask what detection actually returns.
        /// </summary>
        public ICommand OpenChangeLogCommand => new RelayCommand<object>(_ => plugin.OpenAuditLog());

        public ICommand OpenDetectionReportCommand => new RelayCommand<object>(_ => plugin.OpenDetectionReport());

        public ICommand OpenUnmatchedReportCommand => new RelayCommand<object>(_ => plugin.OpenUnmatchedReport());

        public ICommand SimulateCommand => new RelayCommand<object>(_ => plugin.SimulateFromCsv());

        public ICommand SignOutCommand => new RelayCommand<object>(_ => plugin.SignOut());

        public ICommand SignOutAndForgetCommand => new RelayCommand<object>(_ => plugin.SignOutAndForget());

        public ICommand OpenAdvancedCommand => new RelayCommand<System.Windows.Window>(
            owner => plugin.OpenAdvancedWindow(this, owner));

        public ICommand CloseAdvancedCommand => new RelayCommand<System.Windows.Window>(window =>
        {
            if (window != null)
            {
                window.Close();
            }
        });

        /// <summary>
        /// Clears everything the plugin remembers about ownership in one action. Separate from
        /// the individual resets because the combination is what someone wants when they have
        /// lost track of which of the three layers is producing a result.
        /// </summary>
        public ICommand ResetAllCommand => new RelayCommand<object>(_ =>
            Reset("Clear your vetoes, your manual ticks, and the detection result?",
                  () =>
                  {
                      store.State.NotOwnedOverride.Clear();
                      store.State.OwnedGameIds.Clear();
                      store.State.Detected = new OwnershipSet();
                      store.State.DetectedReasons.Clear();
                      store.State.EvaluatedGameIds.Clear();
                      store.State.LastDetectionUtc = DateTime.MinValue;
                  }));

        public ICommand ResetVetoesCommand => new RelayCommand<object>(_ =>
            Reset("Clear every \"you said no\" override?",
                  () => store.State.NotOwnedOverride.Clear()));

        public ICommand ResetManualCommand => new RelayCommand<object>(_ =>
            Reset("Clear every game you have manually ticked as owned?",
                  () => store.State.OwnedGameIds.Clear()));

        public ICommand ResetDetectionCommand => new RelayCommand<object>(_ =>
            Reset("Discard the cached detection result? You will need to run detection again.",
                  () =>
                  {
                      store.State.Detected = new OwnershipSet();
                      store.State.DetectedReasons.Clear();
                      store.State.EvaluatedGameIds.Clear();
                      store.State.LastDetectionUtc = DateTime.MinValue;
                  }));

        private void Reset(string question, Action mutate)
        {
            var answer = api.Dialogs.ShowMessage(
                question + "\n\nThis takes effect immediately and does not need Save. Your "
                + "library is not touched: nothing is hidden, unhidden, or deleted.",
                "Reset", System.Windows.MessageBoxButton.YesNo);

            if (answer != System.Windows.MessageBoxResult.Yes)
            {
                return;
            }

            mutate();
            store.Save();

            // Reload from the freshly written state, so the rows on screen match what was
            // saved rather than what was there a moment ago.
            LoadGames();
            LoadExclusions();
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(CategoryHint));
            OnPropertyChanged(nameof(DetectionHint));
            OnPropertyChanged(nameof(ContaminationWarning));
            OnPropertyChanged(nameof(ConsoleImportHint));
            OnPropertyChanged(nameof(OwnedTabHint));
        }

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

            BuildActionList();

            ActionChoice Pick(FilterAction a) =>
                AvailableActions.FirstOrDefault(x => x.Value == a) ?? AvailableActions[0];

            ownedPcChoice = Pick(settings.OwnedPcAction);
            ownedConsoleChoice = Pick(settings.OwnedConsoleAction);
            notOwnedChoice = Pick(settings.NotOwnedAction);
            selectedRestoreMode = RestoreModes[0];

            LoadGames();
            LoadExclusions();
        }

        private string LookupReason(string gameId)
        {
            if (string.IsNullOrEmpty(gameId))
            {
                return null;
            }

            string reason;
            var titleId = OwnershipSet.ExtractConsoleTitleId(gameId);
            var key = titleId ?? gameId;

            return store.State.DetectedReasons.TryGetValue(key, out reason) ? reason : null;
        }

        private void LoadGames()
        {
            var detected = store.State.Detected ?? new OwnershipSet();

            AllGames.Clear();
            AllOwned.Clear();
            AllHidden.Clear();

            foreach (var game in filter.GetXboxGames())
            {
                var hours = game.Playtime / 3600d;
                var row = new GameRow
                {
                    IsLoading = true,
                    GameId = game.GameId,
                    Name = game.Name,
                    IsHidden = game.Hidden,
                    IsConsoleOnly = LibraryFilterService.IsConsoleOnly(game),
                    IsDetected = detected.Matches(game.GameId),
                    IsVetoed = store.State.NotOwnedOverride.Contains(game.GameId ?? string.Empty),
                    DetectedReason = LookupReason(game.GameId),
                    WasEvaluated = store.State.EvaluatedGameIds.Contains(game.GameId ?? string.Empty),
                    AutoDetectionOn = settings.UseAutoDetection,
                    PlaytimeHours = hours,
                    PlaytimeDisplay = hours >= 1 ? $"{hours:0.#} h" : (game.Playtime > 0 ? "< 1 h" : "never"),
                    // Manual list only. Including detection here caused Save to write every
                    // detected title into the manual list, which permanently overrode later
                    // detection runs and made the two layers indistinguishable.
                    IsOwned = store.IsOwned(game.GameId)
                };

                // Loading is over; from here a change to IsOwned is a real user decision.
                row.IsLoading = false;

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

                if (row.EffectiveOwned)
                {
                    AllOwned.Add(row);
                }

                if (store.State.HiddenByPlugin.Contains(game.GameId ?? string.Empty))
                {
                    AllHidden.Add(row);
                }
            }

            ApplyLibraryFilter();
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

        /// <summary>
        /// Writes the tickboxes back.
        ///
        /// The veto is read from the row rather than derived from it. Deriving it (any
        /// unticked row that detection claims must be a veto) was wrong in the one case that
        /// matters: the tickbox reflects the manual list alone, so when detection is supplying
        /// the ownership every row looks unticked, and merely opening this window and pressing
        /// Save vetoed the entire library. A veto now exists only where the user made one.
        /// </summary>
        private void PersistOwnedList()
        {
            foreach (var row in AllGames)
            {
                if (row.IsOwned)
                {
                    store.MarkOwned(row.GameId);
                    store.State.NotOwnedOverride.Remove(row.GameId);
                }
                else
                {
                    store.UnmarkOwned(row.GameId);

                    if (row.IsVetoed)
                    {
                        store.State.NotOwnedOverride.Add(row.GameId);
                    }
                    else
                    {
                        store.State.NotOwnedOverride.Remove(row.GameId);
                    }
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
