namespace XboxOwnershipFilter.Models
{
    /// <summary>
    /// How an Xbox library entry can actually be played, which is a more useful axis than
    /// plain ownership. Derived entirely from data Playnite already holds: the Xbox library
    /// plugin assigns a CONSOLE_ prefixed GameId only when a title lists console devices and
    /// no PC device, so the GameId form is itself the local-playability signal.
    ///
    /// Cloud streaming is deliberately not a category. Nothing in the Xbox or Store APIs
    /// exposes Cloud Gaming eligibility, and inventing the distinction would be worse than
    /// omitting it.
    /// </summary>
    public enum PlayabilityCategory
    {
        /// <summary>Owned, and a PC build exists. Installable on this machine.</summary>
        OwnedPc = 0,

        /// <summary>Owned, but console only. Playable on a console, possibly via streaming.</summary>
        OwnedConsole = 1,

        /// <summary>Not owned. Present in the library because it was played on Game Pass.</summary>
        NotOwned = 2
    }

    /// <summary>
    /// What the plugin does to an Xbox library entry that is not on the owned list.
    /// </summary>
    public enum FilterAction
    {
        /// <summary>
        /// Do nothing. Safe default on first install so nobody's library changes unannounced.
        /// </summary>
        Disabled = 0,

        /// <summary>
        /// Apply a tag only. Fully non-destructive; the user builds their own filter.
        /// </summary>
        TagOnly = 1,

        /// <summary>
        /// Set Hidden = true. Reversible, playtime and metadata preserved.
        /// </summary>
        Hide = 2,

        /// <summary>
        /// Hide and tag, so hidden entries remain findable in the filter panel.
        /// </summary>
        HideAndTag = 3,

        /// <summary>
        /// Delete from the database and add to Playnite's import exclusion list so the
        /// Xbox library plugin does not reimport it. Not cleanly reversible.
        /// </summary>
        Exclude = 4
    }
}
