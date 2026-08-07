using System;
using System.Collections.Generic;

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

        public HashSet<string> GetOwnedGameIds()
        {
            return new HashSet<string>(store.State.OwnedGameIds, StringComparer.OrdinalIgnoreCase);
        }
    }
}
