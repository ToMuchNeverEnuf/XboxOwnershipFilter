using System;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// v1.0 ownership source: whatever the user has explicitly marked as owned.
    /// Always available, never fails, no network, no credentials.
    /// </summary>
    public class ManualOwnershipSource : IOwnershipSource
    {
        private readonly OwnershipStore store;

        public ManualOwnershipSource(OwnershipStore store)
        {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public string DisplayName => "Manual list";

        public bool IsAvailable => true;

        public OwnershipSet GetOwnedGameIds()
        {
            var set = new OwnershipSet();

            // The manual list stores whole GameIds as Playnite reports them, so console
            // entries arrive in CONSOLE_ form and get split back into title ids here.
            foreach (var gameId in store.State.OwnedGameIds)
            {
                var titleId = OwnershipSet.ExtractConsoleTitleId(gameId);
                if (titleId != null)
                {
                    set.ConsoleTitleIds.Add(titleId);
                }
                else
                {
                    set.ExactGameIds.Add(gameId);
                }
            }

            return set;
        }
    }
}
