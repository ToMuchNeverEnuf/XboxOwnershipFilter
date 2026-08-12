using Playnite.SDK.Data;
using System.Collections.Generic;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Settings
{
    public class FilterSettings : ObservableObject
    {
        public const string DefaultTagName = "Not owned (Xbox)";

        private FilterAction ownedPcAction = FilterAction.Disabled;
        private FilterAction ownedConsoleAction = FilterAction.Disabled;
        private FilterAction notOwnedAction = FilterAction.Disabled;
        private string tagName = DefaultTagName;
        private bool runOnLibraryUpdate = true;
        private bool confirmBeforeExclude = true;
        private bool hasCompletedFirstRun = false;
        private bool useAutoDetection = false;

        /// <summary>
        /// Games you own with a PC build. Usually left alone.
        /// </summary>
        public FilterAction OwnedPcAction { get => ownedPcAction; set => SetValue(ref ownedPcAction, value); }

        /// <summary>
        /// Games you own that are console only. Worth tagging rather than hiding, since they
        /// remain playable on a console even though they cannot be installed here.
        /// </summary>
        public FilterAction OwnedConsoleAction { get => ownedConsoleAction; set => SetValue(ref ownedConsoleAction, value); }

        /// <summary>
        /// Everything else in the Xbox library: played on Game Pass, never owned.
        /// </summary>
        public FilterAction NotOwnedAction { get => notOwnedAction; set => SetValue(ref notOwnedAction, value); }

        /// <summary>All three default to Disabled so a fresh install changes nothing.</summary>
        public FilterAction ActionFor(PlayabilityCategory category)
        {
            switch (category)
            {
                case PlayabilityCategory.OwnedPc: return OwnedPcAction;
                case PlayabilityCategory.OwnedConsole: return OwnedConsoleAction;
                default: return NotOwnedAction;
            }
        }

        [DontSerialize]
        public bool AnyDestructive =>
            OwnedPcAction == FilterAction.Exclude
            || OwnedConsoleAction == FilterAction.Exclude
            || NotOwnedAction == FilterAction.Exclude;

        public string TagName { get => tagName; set => SetValue(ref tagName, value); }

        public bool RunOnLibraryUpdate { get => runOnLibraryUpdate; set => SetValue(ref runOnLibraryUpdate, value); }

        public bool ConfirmBeforeExclude { get => confirmBeforeExclude; set => SetValue(ref confirmBeforeExclude, value); }

        public bool HasCompletedFirstRun { get => hasCompletedFirstRun; set => SetValue(ref hasCompletedFirstRun, value); }

        /// <summary>
        /// Whether the cached detection result counts toward ownership. Off by default: the
        /// user should opt in before an external service starts influencing what their
        /// library shows.
        /// </summary>
        public bool UseAutoDetection { get => useAutoDetection; set => SetValue(ref useAutoDetection, value); }

        /// <summary>Last-used detection choices, so the prompt remembers them.</summary>
        public DetectionOptions DetectionOptions { get; set; } = new DetectionOptions();

        /// <summary>
        /// Whether the one-time note about Playnite's Xbox import options has been dismissed.
        /// It matters because the plugin looks broken without it: console and uninstalled
        /// games are simply absent, which reads as detection missing them.
        /// </summary>
        public bool LibraryTipDismissed { get; set; } = false;

        private bool allowExclude = false;
        private string market = "US";

        /// <summary>
        /// Whether the destructive Exclude action can be selected at all.
        ///
        /// Off by default and hidden behind Advanced. Exclude deletes library entries, and
        /// while they can be restored, an action that removes games should not sit one click
        /// away from a dropdown someone is exploring for the first time.
        /// </summary>
        public bool AllowExclude { get => allowExclude; set => SetValue(ref allowExclude, value); }

        /// <summary>
        /// Store market for catalog lookups. Pricing and availability are region-specific, so
        /// a mismatched market can make owned games look unavailable, or misreport what is
        /// free to play.
        /// </summary>
        public string Market
        {
            get { return string.IsNullOrWhiteSpace(market) ? "US" : market.Trim().ToUpperInvariant(); }
            set { SetValue(ref market, value); }
        }


    }
}
