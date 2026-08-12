using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using XboxOwnershipFilter.Models;

namespace XboxOwnershipFilter.Services
{
    /// <summary>
    /// Runs the real classification engine against a CSV of manufactured or captured
    /// entitlements, with no sign-in, no network, and no changes to any state or library.
    ///
    /// This exists because the alternative is testing classification changes by signing in
    /// and running live detection against one person's actual account, which is slow, cannot
    /// produce edge cases that account does not happen to contain, and cannot be shared. A
    /// CSV of twelve rows can express a Gold grant, a delisted purchase, a bundle, and a
    /// trial in one file that anyone can edit and re-run in seconds.
    /// </summary>
    public static class DetectionSimulator
    {
        /// <summary>
        /// Input columns, one row per entitlement (a product with two SKUs is two rows):
        ///
        ///   ProductId, Title, SkuId, SkuType, Status, AcquiredDate, Tags,
        ///   PackageFamilyName, XboxTitleId, ThisSkuPurchasable, AnotherSkuPurchasable,
        ///   HighestMsrp, IsDemo
        ///
        /// Tags are semicolon separated. ThisSkuPurchasable / AnotherSkuPurchasable /
        /// IsDemo are true/false and may be left empty, meaning unknown. HighestMsrp empty
        /// means the catalog quoted no price.
        /// </summary>
        public static string Run(string inputPath, DetectionOptions options)
        {
            var rows = ReadCsv(inputPath);
            if (rows.Count < 2)
            {
                throw new InvalidDataException("The CSV needs a header row and at least one data row.");
            }

            var header = rows[0];
            var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Count; i++)
            {
                col[header[i].Trim()] = i;
            }

            foreach (var required in new[] { "ProductId", "SkuId", "SkuType", "Status" })
            {
                if (!col.ContainsKey(required))
                {
                    throw new InvalidDataException($"The CSV is missing the '{required}' column.");
                }
            }

            Func<List<string>, string, string> get = (row, name) =>
            {
                int index;
                return col.TryGetValue(name, out index) && index < row.Count
                    ? row[index].Trim()
                    : string.Empty;
            };

            var detection = new DetectionResult();
            detection.Options = options.Clone();
            var items = new List<XboxStoreClient.CollectionItem>();

            for (var r = 1; r < rows.Count; r++)
            {
                var row = rows[r];
                var productId = get(row, "ProductId");
                if (string.IsNullOrEmpty(productId))
                {
                    continue;
                }

                var item = new XboxStoreClient.CollectionItem
                {
                    productId = productId,
                    productKind = "Game",
                    ownershipType = "OwnedByBeneficiary",
                    status = get(row, "Status"),
                    acquiredDate = get(row, "AcquiredDate"),
                    endDate = string.Empty,
                    skuId = get(row, "SkuId"),
                    skuType = get(row, "SkuType"),
                    productTitleId = get(row, "XboxTitleId"),
                    tags = new List<string>(),
                };

                foreach (var tag in get(row, "Tags").Split(';'))
                {
                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        item.tags.Add(tag.Trim());
                    }
                }

                items.Add(item);

                // Facts merge across rows of the same product, exactly as multiple catalog
                // SKUs merge into one CatalogFacts in the live path.
                CatalogFacts facts;
                if (!detection.FactsByProduct.TryGetValue(productId, out facts))
                {
                    facts = new CatalogFacts();
                    detection.FactsByProduct[productId] = facts;
                }

                if (string.IsNullOrEmpty(facts.Title))
                {
                    facts.Title = get(row, "Title");
                }

                if (string.IsNullOrEmpty(facts.PackageFamilyName))
                {
                    facts.PackageFamilyName = get(row, "PackageFamilyName");
                }

                if (string.IsNullOrEmpty(facts.XboxTitleId) && !string.IsNullOrEmpty(get(row, "XboxTitleId")))
                {
                    facts.XboxTitleId = XboxStoreClient.NormalizeTitleId(get(row, "XboxTitleId"));
                }

                bool thisPurchasable;
                if (bool.TryParse(get(row, "ThisSkuPurchasable"), out thisPurchasable)
                    && !string.IsNullOrEmpty(item.skuId))
                {
                    facts.PurchasableSkus[item.skuId] = thisPurchasable;
                }

                bool otherPurchasable;
                if (bool.TryParse(get(row, "AnotherSkuPurchasable"), out otherPurchasable) && otherPurchasable)
                {
                    facts.PurchasableSkus["simulated-other-sku"] = true;
                }

                decimal msrp;
                if (decimal.TryParse(get(row, "HighestMsrp"), NumberStyles.Number,
                        CultureInfo.InvariantCulture, out msrp))
                {
                    facts.PriceKnown = true;
                    if (msrp > facts.HighestMsrp)
                    {
                        facts.HighestMsrp = msrp;
                    }
                }

                bool isDemo;
                if (bool.TryParse(get(row, "IsDemo"), out isDemo))
                {
                    facts.IsDemo = facts.IsDemo || isDemo;
                }
            }

            // Derived exactly as the live path derives it after all SKUs are seen.
            foreach (var facts in detection.FactsByProduct.Values)
            {
                facts.IsFree = facts.PriceKnown && facts.HighestMsrp == 0m;
            }

            // The same relevance rules the live path applies: Active status, Full SKU.
            var relevant = items.FindAll(i =>
                string.Equals(i.status, "Active", StringComparison.OrdinalIgnoreCase)
                && string.Equals(i.skuType, "Full", StringComparison.OrdinalIgnoreCase));

            XboxStoreClient.ClassifyEntitlements(items, relevant, options, detection);

            var output = Path.Combine(
                Path.GetDirectoryName(inputPath),
                Path.GetFileNameWithoutExtension(inputPath) + "-verdicts.csv");

            WriteVerdicts(detection, output);
            return output;
        }

        private static void WriteVerdicts(DetectionResult detection, string path)
        {
            var text = new StringBuilder();
            text.AppendLine("ProductId,Title,SkuId,SkuType,Status,AcquiredDate,Reason,GrantedBy,CountedAsOwned");

            foreach (var e in detection.Entries)
            {
                text.AppendLine(string.Join(",", new[]
                {
                    Escape(e.ProductId), Escape(e.Title), Escape(e.SkuId), Escape(e.SkuType),
                    Escape(e.Status), Escape(e.AcquiredDate),
                    Escape(e.Reason.ToString()), Escape(e.GrantedBy),
                    e.CountedAsOwned ? "yes" : "no",
                }));
            }

            File.WriteAllText(path, text.ToString(), Encoding.UTF8);
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var first = value[0];
            if (first == '=' || first == '+' || first == '-' || first == '@')
            {
                value = "'" + value;
            }

            if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0)
            {
                return value;
            }

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>Minimal RFC-ish CSV reader: quoted fields, escaped quotes, both newline styles.</summary>
        private static List<List<string>> ReadCsv(string path)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;
            var content = File.ReadAllText(path, Encoding.UTF8);

            for (var i = 0; i < content.Length; i++)
            {
                var c = content[i];

                if (inQuotes)
                {
                    if (c == '"' && i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        inQuotes = false;
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString());
                    field.Length = 0;
                }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i++;
                    }

                    row.Add(field.ToString());
                    field.Length = 0;

                    if (row.Count > 1 || row[0].Length > 0)
                    {
                        rows.Add(row);
                    }

                    row = new List<string>();
                }
                else
                {
                    field.Append(c);
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                if (row.Count > 1 || row[0].Length > 0)
                {
                    rows.Add(row);
                }
            }

            return rows;
        }
    }
}
