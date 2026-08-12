using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// Talks to Microsoft's Store collections and catalog services to find out what the user
    /// actually owns.
    ///
    /// The shape of this was established by direct probing rather than documentation, so the
    /// non-obvious parts are worth stating plainly:
    ///
    ///   - Authentication is a single Microsoft Account ticket from the legacy implicit flow.
    ///     No Xbox Live user token, no XSTS exchange, no relying party. The Xbox Live path
    ///     returns InvalidXToken against collections.
    ///   - The ticket goes in the request BODY, as beneficiaries[].identityValue. Sending it
    ///     as an Authorization header returns InvalidMsaTicketFormat. There is no
    ///     Authorization header on these calls at all.
    ///   - Only identity type "msa" is usable. "b2b" wants a partner service JWT, and every
    ///     other type is rejected as UnsupportedIdentityType.
    ///   - Collections lists purchases only. Game Pass is a subscription product of kind
    ///     "Pass", not a per-title grant, so there is no per-game flag to read. Ownership is
    ///     decided by set membership: present means owned, absent means it came from Game Pass.
    ///   - displaycatalog needs no authentication whatsoever.
    /// </summary>
    public class XboxStoreClient
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        // Legacy Xbox client id, a public identifier widely used by open-source Xbox auth
        // libraries. There is no client secret and there must never be one: a desktop plugin
        // has nowhere to hide it.
        private const string ClientId = "0000000048093EE3";
        private const string RedirectUri = "https://login.live.com/oauth20_desktop.srf";
        private const string Scope = "service::collections.mp.microsoft.com::MBI_SSL";

        private const string CollectionsUrl = "https://collections.mp.microsoft.com/v7.0/collections/query";
        private const string CatalogUrl = "https://displaycatalog.mp.microsoft.com/v7.0/products";

        private const int MaxPages = 40;
        private const int CatalogBatchSize = 20;

        private readonly IPlayniteAPI api;
        private readonly Func<string> getMarket;

        /// <summary>
        /// Held in memory only, never written to disk. The implicit flow issues no refresh
        /// token, and the ticket lasts roughly a day, so the cost of not persisting it is one
        /// silent webview round trip per session. That is a good trade: nothing on disk means
        /// nothing to steal.
        /// </summary>
        private string ticket;

        /// <summary>
        /// One client for the lifetime of the plugin. Creating an HttpClient per operation
        /// leaks sockets under repeated use and makes timeouts and retry behaviour impossible
        /// to configure in one place.
        /// </summary>
        private static readonly HttpClient http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent", "XboxOwnershipFilter/1.2 (Playnite extension)");
            return client;
        }

        /// <summary>
        /// Sends a request, honouring rate limiting rather than hammering through it.
        ///
        /// 429 with Retry-After is Microsoft explicitly asking for a pause; ignoring it risks
        /// the account being throttled harder. Server errors and timeouts back off
        /// exponentially. Client errors other than 429 are not retried, because a malformed
        /// request will fail identically the second time.
        ///
        /// The factory rebuilds the request each attempt: an HttpRequestMessage cannot be
        /// sent twice.
        /// </summary>
        private static async Task<HttpResponseMessage> SendWithRetryAsync(
            Func<HttpRequestMessage> factory, int maxAttempts = 4)
        {
            HttpResponseMessage response = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                TimeSpan wait;

                try
                {
                    if (response != null)
                    {
                        response.Dispose();
                    }

                    response = await http.SendAsync(factory()).ConfigureAwait(false);

                    if (response.IsSuccessStatusCode || attempt == maxAttempts)
                    {
                        return response;
                    }

                    var code = (int)response.StatusCode;
                    var retryable = code == 429 || code == 408 || code >= 500;

                    if (!retryable)
                    {
                        return response;
                    }

                    wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));

                    if (code == 429 && response.Headers.RetryAfter != null)
                    {
                        if (response.Headers.RetryAfter.Delta.HasValue)
                        {
                            wait = response.Headers.RetryAfter.Delta.Value;
                        }
                        else if (response.Headers.RetryAfter.Date.HasValue)
                        {
                            var until = response.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
                            if (until > TimeSpan.Zero)
                            {
                                wait = until;
                            }
                        }
                    }

                    if (wait > TimeSpan.FromSeconds(60))
                    {
                        wait = TimeSpan.FromSeconds(60);
                    }

                    logger.Warn($"HTTP {code}; retrying in {wait.TotalSeconds:0}s "
                                + $"(attempt {attempt} of {maxAttempts}).");
                }
                catch (Exception) when (attempt < maxAttempts)
                {
                    wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    logger.Warn($"Request failed; retrying in {wait.TotalSeconds:0}s "
                                + $"(attempt {attempt} of {maxAttempts}).");
                }

                await Task.Delay(wait).ConfigureAwait(false);
            }

            return response;
        }

        public XboxStoreClient(IPlayniteAPI api, Func<string> getMarket)
        {
            this.api = api;
            this.getMarket = getMarket;
        }

        /// <summary>
        /// Recognises the OAuth completion redirect structurally. Substring matching on
        /// "access_token=" would accept any page that happens to contain those characters;
        /// the token should only ever be read from Microsoft's own completion URL.
        /// </summary>
        private static bool IsAuthRedirect(string url)
        {
            Uri uri;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                return false;
            }

            return string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(uri.Host, "login.live.com", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(uri.AbsolutePath, "/oauth20_desktop.srf", StringComparison.OrdinalIgnoreCase)
                   && uri.Fragment.IndexOf("access_token=", StringComparison.Ordinal) >= 0;
        }

        private static HttpRequestMessage BuildCatalogRequest(string url)
        {
            var message = new HttpRequestMessage(HttpMethod.Get, url);
            message.Headers.TryAddWithoutValidation("MS-CV", Guid.NewGuid().ToString("N").Substring(0, 16));
            return message;
        }

        private string Market
        {
            get
            {
                var value = getMarket != null ? getMarket() : null;
                return string.IsNullOrWhiteSpace(value) ? "US" : value;
            }
        }

        public bool HasTicket { get { return !string.IsNullOrEmpty(ticket); } }

        public void ClearTicket()
        {
            ticket = null;
        }

        /// <summary>
        /// Microsoft's own sign-out endpoint for this client. Visiting it ends the session at
        /// Microsoft's end, which is what deleting local cookies alone cannot do: the account
        /// chooser keeps offering the account because the server still remembers it.
        /// </summary>
        public static string LogoutUrl
        {
            get
            {
                return "https://login.live.com/oauth20_logout.srf"
                       + "?client_id=" + Uri.EscapeDataString(ClientId)
                       + "&redirect_uri=" + Uri.EscapeDataString(RedirectUri);
            }
        }

        /// <summary>
        /// Signs in through Playnite's embedded browser. Doing it in the webview rather than
        /// the system browser also sidesteps a real problem: the implicit flow returns the
        /// ticket in the URL fragment, and the landing page's own script strips it from the
        /// address bar. The webview sees the navigation before that runs.
        ///
        /// The plugin never renders a credential form and never sees the password. It loads
        /// Microsoft's real sign-in page and reads one value off the resulting redirect.
        /// </summary>
        public bool Login(bool silentOnly)
        {
            var query = new List<string>
            {
                "client_id=" + Uri.EscapeDataString(ClientId),
                "response_type=token",
                "approval_prompt=auto",
                "scope=" + Uri.EscapeDataString(Scope),
                "redirect_uri=" + Uri.EscapeDataString(RedirectUri),
            };

            var authUrl = "https://login.live.com/oauth20_authorize.srf?" + string.Join("&", query);
            var captured = string.Empty;

            using (var signal = new System.Threading.ManualResetEventSlim(false))
            using (var view = api.WebViews.CreateView(490, 600))
            {
                view.LoadingChanged += (s, e) =>
                {
                    string url;
                    try
                    {
                        url = view.GetCurrentAddress();
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    if (IsAuthRedirect(url))
                    {
                        captured = url;
                        signal.Set();
                        view.Close();
                    }
                };

                view.Navigate(authUrl);

                if (silentOnly)
                {
                    // Cookies persist between sessions, so an already-signed-in account is
                    // usually redirected straight through without any interaction. Wait on a
                    // signal rather than sleeping in a loop: the redirect is normally under a
                    // second, and polling made the shortest case as slow as the longest.
                    if (!signal.Wait(TimeSpan.FromSeconds(12)))
                    {
                        logger.Info("Silent sign-in did not complete; interactive login needed.");
                        return false;
                    }
                }
                else
                {
                    view.OpenDialog();
                }
            }

            ticket = ExtractAccessToken(captured);

            if (string.IsNullOrEmpty(ticket))
            {
                logger.Warn("Sign-in produced no access token.");
                return false;
            }

            logger.Info("Store ticket acquired.");
            return true;
        }

        private static string ExtractAccessToken(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }

            var hash = url.IndexOf('#');
            var fragment = hash >= 0 ? url.Substring(hash + 1) : url;

            foreach (var pair in fragment.Split('&'))
            {
                var eq = pair.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                if (pair.Substring(0, eq) == "access_token")
                {
                    return Uri.UnescapeDataString(pair.Substring(eq + 1));
                }
            }

            return null;
        }

        /// <summary>
        /// Fetches every entitlement, then resolves the ones that could correspond to a
        /// library entry into Playnite-compatible identifiers.
        /// </summary>
        public async Task<DetectionResult> GetOwnedAsync(
            DetectionOptions options,
            IEnumerable<string> libraryPackageFamilyNames,
            Dictionary<string, string> titleIdCache,
            Action<string> progress)
        {
            if (!HasTicket)
            {
                throw new InvalidOperationException("Not signed in.");
            }

            options = options ?? new DetectionOptions();

            var detection = new DetectionResult();
            detection.Options = options.Clone();
            var result = detection.Set;

            // Created before fetching, because pagination records into it whether the page
            // limit was hit, which is part of deciding whether this run is complete.
            var items = await GetEntitlementsAsync(detection, progress).ConfigureAwait(false);

            // Only these kinds can plausibly be a game in the library. Consumables and passes
            // are filtered out; a Pass entitlement is the Game Pass subscription itself and
            // treating it as ownership would be exactly backwards.
            var relevant = items
                .Where(i => i != null
                    && !string.IsNullOrEmpty(i.productId)
                    && (i.productKind == "Game" || i.productKind == "Durable" || i.productKind == "Application")
                    // Only Active counts. Expired covers lapsed subscription grants, and
                    // Revoked covers refunds and withdrawn licences; testing turned up three
                    // revoked titles being reported as owned, which is plainly wrong.
                    && string.Equals(i.status, "Active", StringComparison.OrdinalIgnoreCase)
                    // Only Full SKUs count. A Trial entitlement is a real entitlement to a
                    // demo-grade SKU of the full product id, so counting by product id alone
                    // turns every trial ever launched into phantom ownership. Nine of them
                    // showed up in testing.
                    && string.Equals(i.skuType, "Full", StringComparison.OrdinalIgnoreCase))
                .ToList();

            logger.Info($"{items.Count} entitlements, {relevant.Count} of a kind that could be a game.");

            var productIds = relevant.Select(i => i.productId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await ResolveCatalogAsync(productIds, result, detection, progress).ConfigureAwait(false);

            var ownedTags = ClassifyEntitlements(items, relevant, options, detection);

            await MatchByTitleIdAsync(result, libraryPackageFamilyNames, titleIdCache, detection,
                                      ownedTags, options, progress)
                .ConfigureAwait(false);

            logger.Info($"Resolved {result.ExactGameIds.Count} package family name(s) and "
                        + $"{result.ConsoleTitleIds.Count} console title id(s).");

            return detection;
        }

        private async Task<List<CollectionItem>> GetEntitlementsAsync(DetectionResult detection, Action<string> progress)
        {
            var all = new List<CollectionItem>();
            string continuation = null;
            var page = 0;

            do
            {
                page++;
                if (progress != null)
                {
                    progress($"Reading entitlements, page {page}...");
                }

                var request = new CollectionsRequest
                {
                    maxPageSize = 100,
                    market = Market,
                    productTypes = new List<string> { "Game", "Durable", "Application", "Pass" },
                    continuationToken = continuation,
                    beneficiaries = new List<Beneficiary>
                    {
                        new Beneficiary
                        {
                            identitytype = "msa",
                            identityValue = ticket,
                            localTicketReference = "1",
                        }
                    },
                };

                // Serialized rather than hand-built, because continuation tokens contain
                // characters that must be escaped.
                var body = Serialization.ToJson(request);

                // Rebuilt per attempt because a request message cannot be sent twice, and
                // the retry helper may need several. The ticket stays in the body throughout;
                // it never appears in a URL where it could reach a log or an exception message.
                var response = await SendWithRetryAsync(() =>
                {
                    var message = new HttpRequestMessage(HttpMethod.Post, CollectionsUrl);
                    message.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    message.Headers.TryAddWithoutValidation("MS-CV", Guid.NewGuid().ToString("N").Substring(0, 16));
                    message.Headers.TryAddWithoutValidation("Accept-Language", "en-US");
                    return message;
                }).ConfigureAwait(false);

                if (response == null)
                {
                    throw new Exception("Collections query failed: no response.");
                }

                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    // Deliberately not logging the body: a failure response can echo
                    // request content, and the request contains the ticket.
                    throw new Exception($"Collections query failed with HTTP {(int)response.StatusCode}.");
                }

                var parsed = Serialization.FromJson<CollectionsResponse>(text);
                if (parsed == null)
                {
                    break;
                }

                if (parsed.items != null)
                {
                    all.AddRange(parsed.items);
                }

                continuation = parsed.continuationToken;
            }
            while (!string.IsNullOrEmpty(continuation) && page < MaxPages);
        


            if (page >= MaxPages)
            {
                detection.HitPageLimit = true;
                logger.Warn($"Stopped paging at {MaxPages} pages; results may be incomplete.");
            }

            return all;
        }

        /// <summary>
        /// Batch-resolves Store product ids into package family names and Xbox title ids.
        /// Needs no authentication, and bigIds accepts a comma-separated batch, so this is
        /// far cheaper than one request per game.
        /// </summary>
        private async Task ResolveCatalogAsync(List<string> productIds, OwnershipSet result,
            DetectionResult detection, Action<string> progress)
        {
            for (var offset = 0; offset < productIds.Count; offset += CatalogBatchSize)
            {
                var batch = productIds.Skip(offset).Take(CatalogBatchSize).ToList();

                if (progress != null)
                {
                    progress($"Resolving catalog entries {offset + 1} to "
                             + $"{Math.Min(offset + CatalogBatchSize, productIds.Count)} of {productIds.Count}...");
                }

                var url = CatalogUrl + "?bigIds=" + string.Join(",", batch)
                          + $"&market={Market}&languages=en-US&fieldsTemplate=details";

                string text;
                try
                {
                    var response = await SendWithRetryAsync(() => BuildCatalogRequest(url)).ConfigureAwait(false);
                    if (response == null || !response.IsSuccessStatusCode)
                    {
                        detection.CatalogFailures += batch.Count;
                        logger.Warn($"Catalog batch at offset {offset} failed"
                                    + (response != null ? $" (HTTP {(int)response.StatusCode})" : string.Empty) + ".");
                        continue;
                    }

                    text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // One bad batch should not abandon the rest, but the run must remember
                    // it is missing data, or a network blip becomes a persistent false
                    // negative the moment this snapshot replaces the previous one.
                    detection.CatalogFailures += batch.Count;
                    logger.Error(e, $"Catalog batch at offset {offset} failed.");
                    continue;
                }

                var parsed = Serialization.FromJson<CatalogResponse>(text);
                if (parsed == null || parsed.Products == null)
                {
                    continue;
                }

                foreach (var product in parsed.Products)
                {
                    HarvestProduct(product, result, detection);
                }

                // A single bad id can make the whole batch return short, and the service
                // gives no indication which one. Retry the stragglers individually rather
                // than silently losing them.
                if (parsed.Products.Count < batch.Count)
                {
                    var returned = new HashSet<string>(
                        parsed.Products.Select(pr => pr.ProductId), StringComparer.OrdinalIgnoreCase);
                    var missed = batch.Where(id => !returned.Contains(id)).ToList();

                    logger.Warn($"Catalog batch returned {parsed.Products.Count} of {batch.Count}; "
                                + $"retrying {missed.Count} individually.");

                    foreach (var id in missed)
                    {
                        await ResolveOneAsync(id, result, detection).ConfigureAwait(false);
                    }
                }
            }
        

        }


        /// <summary>
        /// The classification engine, separated from the network code so it can be run
        /// against manufactured data. Given raw entitlements and the catalog facts already
        /// gathered in <paramref name="detection"/>, it decides a reason for every item,
        /// fills the owned set, writes the per-entitlement report rows, and returns the tags
        /// carried by owned entitlements for the add-on matching pass.
        /// </summary>
        internal static HashSet<string> ClassifyEntitlements(
            List<CollectionItem> items,
            List<CollectionItem> relevant,
            DetectionOptions options,
            DetectionResult detection)
        {
            var result = detection.Set;

            // Tag groups link the pieces of a single purchase together: a deluxe edition and
            // everything it granted share a tag, and so do the episodes of a season pass. That
            // is how a bundle component can be told apart from a giveaway, since both arrive on
            // a SKU that cannot be bought on its own.
            var productsByTag = new Dictionary<string, List<CollectionItem>>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in relevant)
            {
                if (item.tags == null)
                {
                    continue;
                }

                foreach (var tag in item.tags)
                {
                    if (string.IsNullOrEmpty(tag))
                    {
                        continue;
                    }

                    List<CollectionItem> group;
                    if (!productsByTag.TryGetValue(tag, out group))
                    {
                        group = new List<CollectionItem>();
                        productsByTag[tag] = group;
                    }

                    group.Add(item);
                }
            }

            Func<CollectionItem, bool> isPurchasedSku = item =>
            {
                CatalogFacts f;
                if (!detection.FactsByProduct.TryGetValue(item.productId ?? string.Empty, out f))
                {
                    return true;   // unknown means treat as bought, never hide something paid for
                }

                // A giveaway is recognisable because the product is still on sale and the
                // user simply holds a different, unpurchasable SKU of it. When no SKU of the
                // product can be bought, the listing has been withdrawn, and a withdrawn
                // purchase looks exactly like a grant. Old purchases are far more common than
                // old giveaways, so this resolves to owned.
                var anyPurchasable = false;
                foreach (var pair in f.PurchasableSkus)
                {
                    if (pair.Value)
                    {
                        anyPurchasable = true;
                        break;
                    }
                }

                if (!anyPurchasable)
                {
                    return true;
                }

                bool purchasable;
                if (string.IsNullOrEmpty(item.skuId)
                    || !f.PurchasableSkus.TryGetValue(item.skuId, out purchasable))
                {
                    return true;
                }

                return purchasable;
            };

            // Everything bought, indexed by when. A bundle grants its contents in the same
            // transaction as the parent, and the parent does not necessarily carry the tag
            // that links the contents together, so timing is the more reliable signal.
            var purchaseTimes = new List<DateTime>();
            foreach (var item in relevant)
            {
                DateTime when;
                if (isPurchasedSku(item) && TryParseUtc(item.acquiredDate, out when))
                {
                    purchaseTimes.Add(when);
                }
            }

            result.ExactGameIds.Clear();
            result.ConsoleTitleIds.Clear();

            foreach (var item in relevant)
            {
                CatalogFacts facts;
                if (!detection.FactsByProduct.TryGetValue(item.productId ?? string.Empty, out facts))
                {
                    facts = new CatalogFacts();
                }

                OwnershipReason reason;
                string grantedBy = null;

                if (facts.IsDemo || string.Equals(item.skuType, "Trial", StringComparison.OrdinalIgnoreCase))
                {
                    reason = OwnershipReason.Demo;
                }
                else if (isPurchasedSku(item))
                {
                    // Purchasability is checked before price. A free-to-play game is bought
                    // for nothing rather than granted, so testing price first would relabel
                    // Games with Gold titles as free whenever their catalog entry happened to
                    // quote a zero.
                    //
                    // Delisted is split out rather than reported as Purchased: when no SKU of
                    // the product can be bought, ownership is being assumed, not proven, and
                    // the report should not claim more certainty than the data supports.
                    var anyKnown = false;
                    var anyPurchasable = false;

                    foreach (var pair in facts.PurchasableSkus)
                    {
                        anyKnown = true;
                        if (pair.Value)
                        {
                            anyPurchasable = true;
                            break;
                        }
                    }

                    reason = anyKnown && !anyPurchasable ? OwnershipReason.Delisted
                        : facts.IsFree ? OwnershipReason.FreeToPlay
                        : OwnershipReason.Purchased;
                }
                else
                {
                    // Not purchasable, and the product is still on sale. That makes it either
                    // part of something bought in the same transaction or a giveaway.
                    reason = OwnershipReason.LicenceGrant;

                    DateTime acquired;
                    if (TryParseUtc(item.acquiredDate, out acquired))
                    {
                        foreach (var purchase in purchaseTimes)
                        {
                            if (Math.Abs((acquired - purchase).TotalMinutes) <= 5)
                            {
                                reason = OwnershipReason.BundleComponent;
                                grantedBy = "same purchase";
                                break;
                            }
                        }
                    }

                    if (reason != OwnershipReason.BundleComponent && item.tags != null)
                    {
                        foreach (var tag in item.tags)
                        {
                            List<CollectionItem> group;
                            if (string.IsNullOrEmpty(tag) || !productsByTag.TryGetValue(tag, out group))
                            {
                                continue;
                            }

                            foreach (var sibling in group)
                            {
                                if (ReferenceEquals(sibling, item)
                                    || string.Equals(sibling.productId, item.productId, StringComparison.OrdinalIgnoreCase)
                                    || !isPurchasedSku(sibling))
                                {
                                    continue;
                                }

                                // Sharing a tag is not enough. A bundle grants its contents in
                                // one transaction, so the parts arrive within moments of each
                                // other. Buying a DLC years later for a game you already had
                                // through Games with Gold also shares a tag, and that must not
                                // turn the giveaway into a purchase.
                                if (!AcquiredTogether(item.acquiredDate, sibling.acquiredDate))
                                {
                                    continue;
                                }

                                reason = OwnershipReason.BundleComponent;
                                grantedBy = sibling.productId;
                                break;
                            }

                            if (reason == OwnershipReason.BundleComponent)
                            {
                                break;
                            }
                        }
                    }
                }

                facts.Reason = reason;
                facts.GrantedBy = grantedBy;

                var counts =
                    reason == OwnershipReason.Purchased
                    || reason == OwnershipReason.Delisted
                    || (reason == OwnershipReason.BundleComponent && options.CountBundleComponents)
                    || (reason == OwnershipReason.FreeToPlay && options.CountFreeToPlay)
                    || (reason == OwnershipReason.LicenceGrant && options.CountLicenceGrants)
                    || (reason == OwnershipReason.Demo && options.CountDemos);

                facts.Counts = counts;

                if (counts)
                {
                    if (!string.IsNullOrEmpty(facts.PackageFamilyName))
                    {
                        result.ExactGameIds.Add(facts.PackageFamilyName);
                        detection.ReasonByKey[facts.PackageFamilyName] = reason.ToString();
                    }

                    if (!string.IsNullOrEmpty(facts.XboxTitleId))
                    {
                        result.ConsoleTitleIds.Add(facts.XboxTitleId);
                        detection.ReasonByKey[facts.XboxTitleId] = reason.ToString();
                    }

                    var itemTitleId = NormalizeTitleId(item.productTitleId);
                    if (!string.IsNullOrEmpty(itemTitleId) && itemTitleId != "0")
                    {
                        result.ConsoleTitleIds.Add(itemTitleId);
                        detection.ReasonByKey[itemTitleId] = reason.ToString();
                    }
                }
            }

            // One row per entitlement, so any disagreement with the Xbox app can be checked
            // against the SKU, price, and tag group that produced the verdict.
            foreach (var item in items)
            {
                if (item == null)
                {
                    continue;
                }

                CatalogFacts facts;
                if (!detection.FactsByProduct.TryGetValue(item.productId ?? string.Empty, out facts))
                {
                    facts = new CatalogFacts();
                }

                var included = relevant.Contains(item);
                var reason = included ? facts.Reason : OwnershipReason.Inactive;
                detection.Tally(reason);

                detection.Entries.Add(new DetectedEntry
                {
                    ProductId = item.productId,
                    ProductKind = item.productKind,
                    OwnershipType = item.ownershipType,
                    Status = item.status,
                    AcquiredDate = item.acquiredDate,
                    EndDate = item.endDate,
                    SkuId = item.skuId,
                    SkuType = item.skuType,
                    Reason = reason,
                    GrantedBy = facts.GrantedBy,
                    Platforms = facts.HasPcBuild && facts.HasConsoleBuild ? "PC+Console"
                        : facts.HasPcBuild ? "PC"
                        : facts.HasConsoleBuild ? "Console"
                        : string.Empty,
                    IsDemo = facts.IsDemo,
                    IsLicenceGrant = reason == OwnershipReason.LicenceGrant,
                    PackageFamilyName = facts.PackageFamilyName,
                    XboxTitleId = !string.IsNullOrEmpty(facts.XboxTitleId)
                        ? facts.XboxTitleId
                        : NormalizeTitleId(item.productTitleId),
                    Title = facts.Title,
                    CountedAsOwned = included && facts.Counts,
                });
            }

            // Tags on entitlements that counted. These name the products those entitlements
            // relate to, including the parent game of an add-on.
            var ownedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in relevant)
            {
                CatalogFacts f;
                if (item.tags == null
                    || !detection.FactsByProduct.TryGetValue(item.productId ?? string.Empty, out f)
                    || !f.Counts)
                {
                    continue;
                }

                foreach (var tag in item.tags)
                {
                    if (!string.IsNullOrEmpty(tag))
                    {
                        ownedTags.Add(tag);
                    }
                }
            }

            return ownedTags;
        }

        /// <summary>
        /// Second pass for library entries that no entitlement matched by package family name.
        ///
        /// Editions are the problem this solves. Every edition of a game shares one
        /// XboxTitleId but has its own package family name, so owning "Tamriel Unlimited
        /// Imperial Edition" does not match a library entry imported as plain "The Elder
        /// Scrolls Online". Looking the library entry up by its package family name yields
        /// the title id, and that does match.
        ///
        /// Results are cached because the answer never changes and the lookup is one request
        /// per game with no batch endpoint.
        /// </summary>
        private async Task MatchByTitleIdAsync(
            OwnershipSet result,
            IEnumerable<string> libraryPackageFamilyNames,
            Dictionary<string, string> titleIdCache,
            DetectionResult detection,
            HashSet<string> ownedTags,
            DetectionOptions options,
            Action<string> progress)
        {
            if (libraryPackageFamilyNames == null)
            {
                return;
            }

            if (result.ConsoleTitleIds.Count == 0 && ownedTags.Count == 0)
            {
                return;
            }

            var cache = titleIdCache ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var pending = libraryPackageFamilyNames
                .Where(pfn => !string.IsNullOrEmpty(pfn)
                              && !pfn.StartsWith("CONSOLE_", StringComparison.OrdinalIgnoreCase)
                              && !result.ExactGameIds.Contains(pfn))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (pending.Count == 0)
            {
                return;
            }

            for (var i = 0; i < pending.Count; i++)
            {
                var pfn = pending[i];

                if (progress != null && i % 5 == 0)
                {
                    progress($"Checking editions, {i + 1} of {pending.Count}...");
                }

                // The cache holds "titleId|legacyId,legacyId". Failures are never cached,
                // because a stored failure would skip the lookup forever and no later fix
                // to the matching logic could ever reach that game.
                string cached;
                LibraryProductIds ids = null;

                // The delimiter doubles as a format version. Entries written before legacy
                // ids were captured hold a bare title id, and accepting those would look
                // like a cache hit while silently supplying no legacy ids at all, which is
                // exactly what stopped this matching route from ever running.
                if (cache.TryGetValue(pfn, out cached)
                    && !string.IsNullOrEmpty(cached)
                    && cached.IndexOf('|') >= 0)
                {
                    ids = new LibraryProductIds();
                    var parts = cached.Split('|');
                    ids.TitleId = parts[0];
                    if (parts.Length > 1 && parts[1].Length > 0)
                    {
                        ids.LegacyIds.AddRange(parts[1].Split(','));
                    }
                }
                else
                {
                    ids = await LookupProductIdsAsync(pfn).ConfigureAwait(false);

                    if (ids != null && (!string.IsNullOrEmpty(ids.TitleId) || ids.LegacyIds.Count > 0))
                    {
                        cache[pfn] = (ids.TitleId ?? string.Empty) + "|" + string.Join(",", ids.LegacyIds);
                    }
                }

                var titleId = ids != null ? ids.TitleId : null;
                detection.LibraryTitleIdByPfn[pfn] = titleId ?? string.Empty;

                if (ids != null && ids.LegacyIds.Count > 0)
                {
                    detection.LibraryLegacyIdsByPfn[pfn] = string.Join(" ", ids.LegacyIds);
                }

                // Route one: another edition of the same title.
                if (!string.IsNullOrEmpty(titleId) && result.ConsoleTitleIds.Contains(titleId))
                {
                    result.ExactGameIds.Add(pfn);
                    detection.EditionMatches.Add(pfn);

                    string inherited;
                    detection.ReasonByKey[pfn] = detection.ReasonByKey.TryGetValue(titleId, out inherited)
                        ? inherited
                        : OwnershipReason.Purchased.ToString();
                    continue;
                }

                // Route two: an add-on you own names this game as its parent. Entitlements
                // carry the parent's legacy product id as a tag.
                if (!options.CountAddOnOwnership || ids == null)
                {
                    continue;
                }

                foreach (var legacyId in ids.LegacyIds)
                {
                    if (!ownedTags.Contains(legacyId))
                    {
                        continue;
                    }

                    result.ExactGameIds.Add(pfn);
                    detection.AddOnMatches.Add(pfn);
                    detection.ReasonByKey[pfn] = OwnershipReason.AddOnOwner.ToString();
                    detection.Tally(OwnershipReason.AddOnOwner);
                    break;
                }
            }
        


            if (detection.EditionMatches.Count > 0)
            {
                logger.Info($"Matched {detection.EditionMatches.Count} library entrie(s) to an "
                            + "entitlement for a different edition of the same title.");
            }
        }

        private class LibraryProductIds
        {
            public string TitleId { get; set; }
            public List<string> LegacyIds { get; } = new List<string>();
        }

        private async Task<LibraryProductIds> LookupProductIdsAsync(string packageFamilyName)
        {
            try
            {
                var url = "https://displaycatalog.mp.microsoft.com/v7.0/products/lookup"
                          + $"?market={Market}&languages=en-US&alternateId=PackageFamilyName"
                          + $"&value={Uri.EscapeDataString(packageFamilyName)}&fieldsTemplate=details";
                var response = await SendWithRetryAsync(() => BuildCatalogRequest(url)).ConfigureAwait(false);
                if (response == null || !response.IsSuccessStatusCode)
                {
                    return null;
                }

                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var parsed = Serialization.FromJson<CatalogResponse>(text);

                if (parsed == null || parsed.Products == null || parsed.Products.Count == 0)
                {
                    return null;
                }

                var alts = parsed.Products[0].AlternateIds;
                if (alts == null)
                {
                    return null;
                }

                var ids = new LibraryProductIds();

                foreach (var alt in alts)
                {
                    if (alt == null || string.IsNullOrEmpty(alt.Value))
                    {
                        continue;
                    }

                    if (alt.IdType == "XboxTitleId")
                    {
                        ids.TitleId = NormalizeTitleId(alt.Value);
                    }
                    else if (alt.IdType != null
                             && alt.IdType.IndexOf("Legacy", StringComparison.OrdinalIgnoreCase) >= 0
                             && alt.IdType.IndexOf("ProductId", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // Entitlements carry these same identifiers as tags, which is how an
                        // add-on names the game it belongs to.
                        ids.LegacyIds.Add(alt.Value);
                    }
                }

                return ids;
            }
            catch (Exception e)
            {
                logger.Error(e, $"Edition lookup failed for {packageFamilyName}.");
                return null;
            }
        }

        private async Task ResolveOneAsync(string productId,
            OwnershipSet result, DetectionResult detection)
        {
            try
            {
                var url = CatalogUrl + "?bigIds=" + productId
                          + $"&market={Market}&languages=en-US&fieldsTemplate=details";
                var response = await SendWithRetryAsync(() => BuildCatalogRequest(url)).ConfigureAwait(false);
                if (response == null || !response.IsSuccessStatusCode)
                {
                    detection.CatalogFailures++;
                    logger.Warn($"Catalog lookup for {productId} failed"
                                + (response != null ? $" (HTTP {(int)response.StatusCode})" : string.Empty) + ".");
                    return;
                }

                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var parsed = Serialization.FromJson<CatalogResponse>(text);

                if (parsed == null || parsed.Products == null || parsed.Products.Count == 0)
                {
                    logger.Warn($"Catalog has no product for {productId}.");
                    return;
                }

                foreach (var product in parsed.Products)
                {
                    HarvestProduct(product, result, detection);
                }
            }
            catch (Exception e)
            {
                detection.CatalogFailures++;
                logger.Error(e, $"Catalog lookup for {productId} failed.");
            }
        }

        private static void HarvestProduct(CatalogProduct product, OwnershipSet result, DetectionResult detection)
        {
            if (product == null || string.IsNullOrEmpty(product.ProductId))
            {
                return;
            }

            var facts = new CatalogFacts();

            if (product.LocalizedProperties != null && product.LocalizedProperties.Count > 0)
            {
                facts.Title = product.LocalizedProperties[0].ProductTitle;
            }

            facts.IsDemo = (product.Properties != null && product.Properties.IsDemo)
                           || LooksLikeTrial(facts.Title);



            // Xbox title id lives in AlternateIds as an {IdType, Value} pair, not under
            // Properties, which is where it first looked like it should be.
            if (product.AlternateIds != null)
            {
                foreach (var alt in product.AlternateIds)
                {
                    if (alt != null && alt.IdType == "XboxTitleId" && !string.IsNullOrEmpty(alt.Value))
                    {
                        var normalized = NormalizeTitleId(alt.Value);
                        result.ConsoleTitleIds.Add(normalized);
                        facts.XboxTitleId = normalized;
                    }
                }
            }

            // PackageFamilyName hangs off a SKU and only exists for packaged PC titles.
            // Console-only purchases legitimately have none, which is what the title id
            // path above is for.
            if (product.DisplaySkuAvailabilities == null)
            {
                detection.FactsByProduct[product.ProductId] = facts;
                return;
            }

            foreach (var availability in product.DisplaySkuAvailabilities)
            {
                if (availability == null || availability.Sku == null)
                {
                    continue;
                }

                // A SKU with no Purchase action cannot be bought. It exists only to carry a
                // licence granted some other way: Games with Gold, a promotion, a bundle.
                // Entitlements pointing at such a SKU are not purchases, which is exactly the
                // distinction Microsoft's own console UI draws between "Owned games" and
                // "Games with Gold". The skuId itself carries no meaning across products,
                // ASTRONEER's 0011 is licence-only while Craftopia's 0011 is purchasable, so
                // the actions list is the only reliable signal.
                if (!string.IsNullOrEmpty(availability.Sku.SkuId))
                {
                    var purchasable = false;

                    if (availability.Availabilities != null)
                    {
                        foreach (var av in availability.Availabilities)
                        {
                            if (av == null)
                            {
                                continue;
                            }

                            if (av.Actions == null
                                || !av.Actions.Contains("Purchase", StringComparer.OrdinalIgnoreCase))
                            {
                                // Non-purchase availabilities routinely list at zero because
                                // they describe subscription or promotional access, so their
                                // prices say nothing about whether the game is free.
                                continue;
                            }

                            purchasable = true;

                            if (av.OrderManagementData == null || av.OrderManagementData.Price == null)
                            {
                                continue;
                            }

                            facts.PriceKnown = true;

                            var msrp = av.OrderManagementData.Price.MSRP;
                            if (msrp > facts.HighestMsrp)
                            {
                                facts.HighestMsrp = msrp;
                            }
                        }
                    }

                    facts.PurchasableSkus[availability.Sku.SkuId] = purchasable;
                }

                if (availability.Sku.Properties == null)
                {
                    continue;
                }

                var props = availability.Sku.Properties;

                if (!string.IsNullOrEmpty(props.PackageFamilyName))
                {
                    result.ExactGameIds.Add(props.PackageFamilyName);
                    if (string.IsNullOrEmpty(facts.PackageFamilyName))
                    {
                        facts.PackageFamilyName = props.PackageFamilyName;
                    }
                }

                if (props.Packages == null)
                {
                    continue;
                }

                foreach (var package in props.Packages)
                {
                    if (package == null)
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(package.PackageFamilyName))
                    {
                        result.ExactGameIds.Add(package.PackageFamilyName);
                        if (string.IsNullOrEmpty(facts.PackageFamilyName))
                        {
                            facts.PackageFamilyName = package.PackageFamilyName;
                        }
                    }

                    // A product can ship separate PC and console builds. Recording which
                    // platforms a SKU covers makes it possible to say why an entitlement did
                    // not match the library entry in front of you.
                    if (package.PlatformDependencies == null)
                    {
                        continue;
                    }

                    foreach (var dep in package.PlatformDependencies)
                    {
                        if (dep == null || string.IsNullOrEmpty(dep.PlatformName))
                        {
                            continue;
                        }

                        if (dep.PlatformName.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            facts.HasPcBuild = true;
                        }
                        else if (dep.PlatformName.IndexOf("Xbox", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            facts.HasConsoleBuild = true;
                        }
                    }
                }
            }

            // Free only when the catalog actually quoted a price and every purchasable SKU
            // sells for nothing. Deciding per availability marked paid games free, because a
            // single zero-priced entry is enough to be misleading.
            facts.IsFree = facts.PriceKnown && facts.HighestMsrp == 0m;

            detection.FactsByProduct[product.ProductId] = facts;
        }

        /// <summary>
        /// Xbox title ids are unsigned 32-bit, but the Store catalog serialises them as signed
        /// integers, so anything above 2^31 comes back negative. The Elder Scrolls Online is
        /// reported as -129071 where the real id is 4294838225. Playnite uses the unsigned
        /// form, so without this the two can never be compared.
        /// </summary>
        internal static string NormalizeTitleId(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            long parsed;
            if (!long.TryParse(value, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out parsed))
            {
                return value;
            }

            if (parsed < 0)
            {
                parsed += 4294967296L;
            }

            return parsed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static bool TryParseUtc(string value, out DateTime result)
        {
            return DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal
                | System.Globalization.DateTimeStyles.AssumeUniversal, out result);
        }

        /// <summary>
        /// Whether two entitlements arrived in the same transaction. A bundle grants
        /// everything at once, within a fraction of a second in practice; the window here is
        /// generous enough to absorb slow fulfilment without spanning separate purchases.
        /// </summary>
        private static bool AcquiredTogether(string first, string second)
        {
            DateTime a, b;

            if (!TryParseUtc(first, out a) || !TryParseUtc(second, out b))
            {
                // Without dates there is no evidence of a shared transaction, so decline
                // rather than assume. A missed bundle costs one tick; a wrong one hides a
                // giveaway inside the owned list where it is invisible.
                return false;
            }

            return Math.Abs((a - b).TotalMinutes) <= 5;
        }

        /// <summary>
        /// Fallback for products Microsoft has not flagged. Deliberately conservative: it
        /// matches only whole words at a boundary, so "Betrayal" or "Trials Fusion" are not
        /// caught by "beta" or "trial".
        /// </summary>
        private static bool LooksLikeTrial(string title)
        {
            if (string.IsNullOrEmpty(title))
            {
                return false;
            }

            var markers = new[] { " demo", " beta", " free trial", " open beta", " closed beta", " preview" };
            var lower = " " + title.ToLowerInvariant();

            foreach (var marker in markers)
            {
                if (lower.EndsWith(marker, StringComparison.Ordinal)
                    || lower.Contains(marker + " ")
                    || lower.Contains(marker + ":")
                    || lower.Contains(marker + "-"))
                {
                    return true;
                }
            }

            return false;
        }

        // ---------------------------------------------------------------- wire models
        // Property names match the JSON exactly, including the lowercase "identitytype",
        // which is how the service spells it.

        private class CollectionsRequest
        {
            public int maxPageSize { get; set; }
            public string market { get; set; }
            public List<string> productTypes { get; set; }
            public List<Beneficiary> beneficiaries { get; set; }
            public string continuationToken { get; set; }
        }

        private class Beneficiary
        {
            public string identitytype { get; set; }
            public string identityValue { get; set; }
            public string localTicketReference { get; set; }
        }

        private class CollectionsResponse
        {
            public string continuationToken { get; set; }
            public List<CollectionItem> items { get; set; }
        }

        public class CollectionItem
        {
            public string productId { get; set; }
            public string productKind { get; set; }
            public string productTitleId { get; set; }
            public string skuId { get; set; }
            public string skuType { get; set; }
            public List<string> tags { get; set; }
            public string ownershipType { get; set; }
            public string status { get; set; }
            public string startDate { get; set; }
            public string endDate { get; set; }
            public string acquiredDate { get; set; }
        }

        private class CatalogResponse
        {
            public List<CatalogProduct> Products { get; set; }
        }

        private class CatalogProduct
        {
            public string ProductId { get; set; }
            public List<AlternateId> AlternateIds { get; set; }
            public List<SkuAvailability> DisplaySkuAvailabilities { get; set; }
            public List<LocalizedProperty> LocalizedProperties { get; set; }
            public ProductProperties Properties { get; set; }
        }

        private class ProductProperties
        {
            public bool IsDemo { get; set; }
        }

        private class LocalizedProperty
        {
            public string ProductTitle { get; set; }
        }

        private class AlternateId
        {
            public string IdType { get; set; }
            public string Value { get; set; }
        }

        private class SkuAvailability
        {
            public Sku Sku { get; set; }
            public List<Availability> Availabilities { get; set; }
        }

        private class Availability
        {
            public List<string> Actions { get; set; }
            public OrderManagementData OrderManagementData { get; set; }
        }

        private class OrderManagementData
        {
            public PriceData Price { get; set; }
        }

        private class PriceData
        {
            public decimal ListPrice { get; set; }
            public decimal MSRP { get; set; }
        }

        private class Sku
        {
            public string SkuId { get; set; }
            public SkuProperties Properties { get; set; }
        }

        private class SkuProperties
        {
            public string PackageFamilyName { get; set; }
            public List<PackageInfo> Packages { get; set; }
        }

        private class PackageInfo
        {
            public string PackageFamilyName { get; set; }
            public List<PlatformDependency> PlatformDependencies { get; set; }
        }

        private class PlatformDependency
        {
            /// <summary>Windows.Desktop for PC builds, Windows.Xbox for console builds.</summary>
            public string PlatformName { get; set; }
        }
    }
}
