using System;
using System.Collections.Generic;

namespace XboxOwnershipFilter.Models
{
    /// <summary>
    /// What a detection run produced: the matchable ownership set, plus a row per
    /// entitlement so disagreements can be investigated against real field values.
    ///
    /// The detail exists because Microsoft's notion of an entitlement is broader than most
    /// people's notion of ownership. Games with Gold grants, demos, betas, and bundled items
    /// all produce entitlements, and the Xbox app's "owned and installable" filter shows a
    /// narrower set than this. Without the raw fields there is no way to tell which kind of
    /// disagreement you are looking at.
    /// </summary>
    public class DetectionResult
    {
        public OwnershipSet Set { get; set; } = new OwnershipSet();

        public List<DetectedEntry> Entries { get; } = new List<DetectedEntry>();

        /// <summary>Catalog facts keyed by Store product id, filled in during resolution.</summary>
        public Dictionary<string, CatalogFacts> FactsByProduct { get; }
            = new Dictionary<string, CatalogFacts>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Options the run was made with, recorded so the result can be explained.</summary>
        public DetectionOptions Options { get; set; } = new DetectionOptions();

        /// <summary>Pagination stopped at the safety cap, so entitlements are missing.</summary>
        public bool HitPageLimit { get; set; }

        /// <summary>Products whose catalog lookup failed outright, leaving no facts.</summary>
        public int CatalogFailures { get; set; }

        /// <summary>
        /// Whether this run saw everything it asked for. An incomplete run must never replace
        /// a previous good snapshot, because a transient network failure would otherwise turn
        /// into games silently reclassified as not owned.
        /// </summary>
        public bool IsComplete
        {
            get { return !HitPageLimit && CatalogFailures == 0; }
        }

        public Dictionary<OwnershipReason, int> CountByReason { get; }
            = new Dictionary<OwnershipReason, int>();

        /// <summary>Reason keyed by whatever identifier matched: package family name or title id.</summary>
        public Dictionary<string, string> ReasonByKey { get; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Library entries matched only via a different edition of the same title.</summary>
        public HashSet<string> EditionMatches { get; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// What the catalog said each library entry's title id is. Empty means the lookup
        /// found nothing, which is the difference between "you do not own this" and "this
        /// could not be checked".
        /// </summary>
        public Dictionary<string, string> LibraryTitleIdByPfn { get; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> LibraryLegacyIdsByPfn { get; }
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Library entries matched because you own add-ons for them.</summary>
        public HashSet<string> AddOnMatches { get; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public void Tally(OwnershipReason reason)
        {
            int n;
            CountByReason[reason] = CountByReason.TryGetValue(reason, out n) ? n + 1 : 1;
        }
    }

    public class CatalogFacts
    {
        public string PackageFamilyName { get; set; }
        public string XboxTitleId { get; set; }
        public string Title { get; set; }

        /// <summary>Demo, beta, trial, or preview. An entitlement, but not ownership.</summary>
        public bool IsDemo { get; set; }

        /// <summary>
        /// Per-SKU purchasability, keyed by SkuId. False means the SKU carries no Purchase
        /// action, so it can only be acquired through a grant. SkuId values are assigned per
        /// product and mean nothing across products, hence the per-product map.
        /// </summary>
        public Dictionary<string, bool> PurchasableSkus { get; }
            = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True when every SKU of this product lists at zero, so the game is free.</summary>
        public bool IsFree { get; set; }

        public bool PriceKnown { get; set; }

        /// <summary>Highest MSRP seen on a purchasable SKU. Zero across all of them means free.</summary>
        public decimal HighestMsrp { get; set; }

        public OwnershipReason Reason { get; set; }
        public string GrantedBy { get; set; }

        public bool HasPcBuild { get; set; }
        public bool HasConsoleBuild { get; set; }

        /// <summary>Whether this product counted as owned under the options in force.</summary>
        public bool Counts { get; set; }
    }

    public class DetectedEntry
    {
        public string ProductId { get; set; }
        public string ProductKind { get; set; }
        public string OwnershipType { get; set; }
        public string Status { get; set; }
        public string AcquiredDate { get; set; }
        public string EndDate { get; set; }
        public string PackageFamilyName { get; set; }
        public string XboxTitleId { get; set; }
        public string Title { get; set; }

        public bool IsDemo { get; set; }
        public string SkuId { get; set; }
        public string SkuType { get; set; }

        /// <summary>Held through a SKU that cannot be purchased: Gold, promo, or bundle.</summary>
        public bool IsLicenceGrant { get; set; }

        public OwnershipReason Reason { get; set; }

        /// <summary>Tag shared with the product that granted this, when there is one.</summary>
        public string GrantedBy { get; set; }

        /// <summary>Which builds the entitlement covers: PC, Console, or both.</summary>
        public string Platforms { get; set; }

        /// <summary>Whether this entitlement contributed to the ownership set.</summary>
        public bool CountedAsOwned { get; set; }

        /// <summary>Filled in by the caller: does this match an entry in the Playnite library.</summary>
        public bool InLibrary { get; set; }

        /// <summary>Filled in by the caller: the matching Playnite game name, if any.</summary>
        public string LibraryName { get; set; }
    }
}
