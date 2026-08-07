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

        /// <summary>
        /// Held in memory only, never written to disk. The implicit flow issues no refresh
        /// token, and the ticket lasts roughly a day, so the cost of not persisting it is one
        /// silent webview round trip per session. That is a good trade: nothing on disk means
        /// nothing to steal.
        /// </summary>
        private string ticket;

        public XboxStoreClient(IPlayniteAPI api)
        {
            this.api = api;
        }

        public bool HasTicket { get { return !string.IsNullOrEmpty(ticket); } }

        public void ClearTicket()
        {
            ticket = null;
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

                    if (!string.IsNullOrEmpty(url) && url.IndexOf("access_token=", StringComparison.Ordinal) >= 0)
                    {
                        captured = url;
                        view.Close();
                    }
                };

                view.Navigate(authUrl);

                if (silentOnly)
                {
                    // Cookies persist between sessions, so an already-signed-in account is
                    // usually redirected straight through without any interaction. Give that
                    // a moment to happen before deciding a prompt is required.
                    for (var i = 0; i < 40 && string.IsNullOrEmpty(captured); i++)
                    {
                        System.Threading.Thread.Sleep(250);
                    }

                    if (string.IsNullOrEmpty(captured))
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
        public async Task<OwnershipSet> GetOwnedAsync(Action<string> progress)
        {
            if (!HasTicket)
            {
                throw new InvalidOperationException("Not signed in.");
            }

            var items = await GetEntitlementsAsync(progress).ConfigureAwait(false);
            var result = new OwnershipSet();

            // Only these kinds can plausibly be a game in the library. Consumables and passes
            // are filtered out; a Pass entitlement is the Game Pass subscription itself and
            // treating it as ownership would be exactly backwards.
            var relevant = items
                .Where(i => i != null
                    && !string.IsNullOrEmpty(i.productId)
                    && (i.productKind == "Game" || i.productKind == "Durable" || i.productKind == "Application"))
                .ToList();

            logger.Info($"{items.Count} entitlements, {relevant.Count} of a kind that could be a game.");

            // Collections returns productTitleId directly for many items, which is the Xbox
            // title id used in the CONSOLE_ GameId form. Taking it from here avoids a catalog
            // round trip entirely.
            foreach (var item in relevant)
            {
                if (!string.IsNullOrEmpty(item.productTitleId) && item.productTitleId != "0")
                {
                    result.ConsoleTitleIds.Add(item.productTitleId);
                }
            }

            var productIds = relevant.Select(i => i.productId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await ResolveCatalogAsync(productIds, result, progress).ConfigureAwait(false);

            logger.Info($"Resolved {result.ExactGameIds.Count} package family name(s) and "
                        + $"{result.ConsoleTitleIds.Count} console title id(s).");

            return result;
        }

        private async Task<List<CollectionItem>> GetEntitlementsAsync(Action<string> progress)
        {
            var all = new List<CollectionItem>();
            string continuation = null;
            var page = 0;

            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(90);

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
                        market = "US",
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

                    var message = new HttpRequestMessage(HttpMethod.Post, CollectionsUrl);
                    message.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    message.Headers.TryAddWithoutValidation("MS-CV", Guid.NewGuid().ToString("N").Substring(0, 16));
                    message.Headers.TryAddWithoutValidation("Accept-Language", "en-US");

                    var response = await http.SendAsync(message).ConfigureAwait(false);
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
            }

            if (page >= MaxPages)
            {
                logger.Warn($"Stopped paging at {MaxPages} pages; results may be incomplete.");
            }

            return all;
        }

        /// <summary>
        /// Batch-resolves Store product ids into package family names and Xbox title ids.
        /// Needs no authentication, and bigIds accepts a comma-separated batch, so this is
        /// far cheaper than one request per game.
        /// </summary>
        private async Task ResolveCatalogAsync(List<string> productIds, OwnershipSet result, Action<string> progress)
        {
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(60);

                for (var offset = 0; offset < productIds.Count; offset += CatalogBatchSize)
                {
                    var batch = productIds.Skip(offset).Take(CatalogBatchSize).ToList();

                    if (progress != null)
                    {
                        progress($"Resolving catalog entries {offset + 1} to "
                                 + $"{Math.Min(offset + CatalogBatchSize, productIds.Count)} of {productIds.Count}...");
                    }

                    var url = CatalogUrl + "?bigIds=" + string.Join(",", batch)
                              + "&market=US&languages=en-US&fieldsTemplate=details";

                    string text;
                    try
                    {
                        var message = new HttpRequestMessage(HttpMethod.Get, url);
                        message.Headers.TryAddWithoutValidation("MS-CV", Guid.NewGuid().ToString("N").Substring(0, 16));

                        var response = await http.SendAsync(message).ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            logger.Warn($"Catalog batch at offset {offset} returned HTTP {(int)response.StatusCode}.");
                            continue;
                        }

                        text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        // One bad batch should not abandon the rest.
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
                        HarvestProduct(product, result);
                    }
                }
            }
        }

        private static void HarvestProduct(CatalogProduct product, OwnershipSet result)
        {
            if (product == null)
            {
                return;
            }

            // Xbox title id lives in AlternateIds as an {IdType, Value} pair, not under
            // Properties, which is where it first looked like it should be.
            if (product.AlternateIds != null)
            {
                foreach (var alt in product.AlternateIds)
                {
                    if (alt != null && alt.IdType == "XboxTitleId" && !string.IsNullOrEmpty(alt.Value))
                    {
                        result.ConsoleTitleIds.Add(alt.Value);
                    }
                }
            }

            // PackageFamilyName hangs off a SKU and only exists for packaged PC titles.
            // Console-only purchases legitimately have none, which is what the title id
            // path above is for.
            if (product.DisplaySkuAvailabilities == null)
            {
                return;
            }

            foreach (var availability in product.DisplaySkuAvailabilities)
            {
                if (availability == null || availability.Sku == null || availability.Sku.Properties == null)
                {
                    continue;
                }

                var props = availability.Sku.Properties;

                if (!string.IsNullOrEmpty(props.PackageFamilyName))
                {
                    result.ExactGameIds.Add(props.PackageFamilyName);
                }

                if (props.Packages == null)
                {
                    continue;
                }

                foreach (var package in props.Packages)
                {
                    if (package != null && !string.IsNullOrEmpty(package.PackageFamilyName))
                    {
                        result.ExactGameIds.Add(package.PackageFamilyName);
                    }
                }
            }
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
            public string ownershipType { get; set; }
            public string status { get; set; }
            public string endDate { get; set; }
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
        }

        private class AlternateId
        {
            public string IdType { get; set; }
            public string Value { get; set; }
        }

        private class SkuAvailability
        {
            public Sku Sku { get; set; }
        }

        private class Sku
        {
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
        }
    }
}
