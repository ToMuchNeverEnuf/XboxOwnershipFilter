using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// Supplies the set of Xbox GameIds (package family names) the user genuinely owns.
    ///
    /// v1.0 ships only <see cref="ManualOwnershipSource"/>. If the Microsoft entitlement
    /// API turns out to be usable, a second implementation is added here and the manual
    /// list becomes an override layer on top of it. Manual overrides must always win, so
    /// that a false negative from Microsoft can never permanently bury a game the user owns.
    /// </summary>
    public interface IOwnershipSource
    {
        string DisplayName { get; }

        /// <summary>
        /// True if this source can currently produce data (authenticated, reachable, etc).
        /// A source that returns false is skipped entirely rather than treated as
        /// "user owns nothing", which would otherwise nuke the whole library.
        /// </summary>
        bool IsAvailable { get; }

        /// <summary>
        /// Returns the owned set, or null if the lookup failed. Null and empty mean very
        /// different things here: null is "no answer, do nothing", empty is "genuinely owns
        /// nothing". Callers must treat null as abort, or a single failed lookup would hide
        /// the user's entire library.
        /// </summary>
        OwnershipSet GetOwnedGameIds();
    }
}
