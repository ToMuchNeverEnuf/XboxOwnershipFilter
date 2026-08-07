using Playnite.SDK;
using System;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// Serves the last successful detection result from the local cache.
    ///
    /// This source never goes to the network. Detection is an explicit, user-triggered action
    /// that writes its result into the store; this class only reads it. Two reasons for that
    /// split: a library update should never block on an HTTP call, and a sign-in prompt
    /// appearing unbidden during a routine refresh would be obnoxious.
    ///
    /// It is also strictly additive. The manual list runs alongside it and wins, because a
    /// false negative hides a game the user owns while a false positive merely leaves a Game
    /// Pass title visible. Those costs are nowhere near symmetrical.
    /// </summary>
    public class EntitlementOwnershipSource : IOwnershipSource
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        private readonly OwnershipStore store;
        private readonly Func<bool> isEnabled;

        public EntitlementOwnershipSource(OwnershipStore store, Func<bool> isEnabled)
        {
            this.store = store;
            this.isEnabled = isEnabled;
        }

        public string DisplayName { get { return "Xbox account entitlements"; } }

        public bool IsAvailable
        {
            get
            {
                if (isEnabled != null && !isEnabled())
                {
                    return false;
                }

                var detected = store.State.Detected;
                return detected != null && detected.Count > 0;
            }
        }

        public OwnershipSet GetOwnedGameIds()
        {
            var detected = store.State.Detected;
            if (detected == null)
            {
                return new OwnershipSet();
            }

            var age = DateTime.UtcNow - store.State.LastDetectionUtc;
            if (age.TotalDays > 30)
            {
                logger.Info($"Cached detection is {age.TotalDays:0} days old.");
            }

            return detected;
        }
    }
}
