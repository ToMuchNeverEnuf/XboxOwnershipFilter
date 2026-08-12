namespace XboxOwnershipFilter.Models
{
    /// <summary>
    /// Why an entitlement did or did not count as ownership.
    ///
    /// Microsoft's collections service reports everything your account has ever been granted
    /// under a single ownershipType, so the distinctions below are reconstructed from SKU
    /// purchasability, catalog pricing, and the tag groups that link bundle components back
    /// to the product that granted them.
    /// </summary>
    public enum OwnershipReason
    {
        /// <summary>Bought outright: the entitlement is for a SKU that can be purchased.</summary>
        Purchased = 0,

        /// <summary>Granted by something else you bought, such as a deluxe edition or season pass.</summary>
        BundleComponent = 1,

        /// <summary>The base game is free, so access does not depend on an entitlement.</summary>
        FreeToPlay = 2,

        /// <summary>Games with Gold, a promotion, or another giveaway. Not a purchase.</summary>
        LicenceGrant = 3,

        /// <summary>Demo, beta, trial, or preview build.</summary>
        Demo = 4,

        /// <summary>No entitlement at all, so the library entry came from Game Pass.</summary>
        GamePass = 5,

        /// <summary>
        /// You hold add-ons or an edition of this title. The base game itself produced no
        /// matching entitlement, but buying content for a game you do not have is not a
        /// thing that happens.
        /// </summary>
        AddOnOwner = 7,

        /// <summary>Entitlement exists but has lapsed or been withdrawn.</summary>
        Inactive = 6,

        /// <summary>
        /// No SKU of this product can be bought any more, so a withdrawn purchase and an old
        /// giveaway are indistinguishable. Counted as owned because old purchases vastly
        /// outnumber old giveaways, but labelled honestly so the ambiguity is visible.
        /// </summary>
        Delisted = 8
    }

    /// <summary>
    /// Which categories count as ownership on a detection run.
    ///
    /// These are choices rather than facts. Whether a Games with Gold title counts as "yours"
    /// is a judgement about what the library should show, not something the API can settle,
    /// so it belongs to the user rather than to this plugin.
    /// </summary>
    public class DetectionOptions
    {
        /// <summary>
        /// Bundle components. On by default: if you bought a deluxe edition, the pieces it
        /// granted are as bought as anything else.
        /// </summary>
        public bool CountBundleComponents { get; set; } = true;

        /// <summary>
        /// Free-to-play titles. On by default: a free game is permanently playable whether or
        /// not an entitlement exists, so hiding it as "Game Pass" is simply wrong.
        /// </summary>
        public bool CountFreeToPlay { get; set; } = true;

        /// <summary>
        /// Games with Gold and promotional grants. Off by default: these usually stop working
        /// when the subscription lapses, which is the distinction Microsoft's own console UI
        /// draws by listing them on a separate tab.
        /// </summary>
        public bool CountLicenceGrants { get; set; } = false;

        /// <summary>Demos, betas, and trials. Off by default.</summary>
        public bool CountDemos { get; set; } = false;

        /// <summary>
        /// Treat owning add-ons or another edition as owning the game itself. Off by default.
        ///
        /// The link is real: editions fragment badly, and owning the Imperial Edition plus
        /// five DLC packs of The Elder Scrolls Online produces no entitlement matching the
        /// library entry, while the add-ons still name their parent game. But the inference
        /// is not conclusive, because people also buy add-ons for games they only access
        /// through Game Pass, and defaulting this on would mark exactly those games owned.
        /// </summary>
        public bool CountAddOnOwnership { get; set; } = false;

        public DetectionOptions Clone()
        {
            return new DetectionOptions
            {
                CountBundleComponents = CountBundleComponents,
                CountFreeToPlay = CountFreeToPlay,
                CountLicenceGrants = CountLicenceGrants,
                CountDemos = CountDemos,
                CountAddOnOwnership = CountAddOnOwnership,
            };
        }
    }
}
