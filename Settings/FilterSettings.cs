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


    }
}
