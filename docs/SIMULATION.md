# Testing classification without an account

The manager window's Advanced section has a **Simulate from CSV** button. It runs the real
classification engine against rows you write by hand, with no sign-in, no network, and no
change to any state or library. The output is `<yourfile>-verdicts.csv` next to the input.

This is how to test a rule change in seconds instead of running live detection, and how to
reproduce someone else's bug: ask for the relevant rows of their detection.csv, translate
them into this format, and watch the engine reach the same wrong answer locally.

## Columns

One row per entitlement. A product with two SKUs is two rows.

| Column | Meaning |
| --- | --- |
| ProductId | Store product id. Rows sharing one merge their catalog facts. |
| Title | Display only. |
| SkuId | The SKU this entitlement is for. |
| SkuType | `Full` or `Trial`. Trials are excluded before classification. |
| Status | `Active`, `Expired`, or `Revoked`. Only Active counts. |
| AcquiredDate | ISO timestamp. Drives same-transaction bundle detection (5 minute window). |
| Tags | Semicolon separated. Shared tags group bundle candidates. |
| PackageFamilyName | What would match a Playnite PC entry. |
| XboxTitleId | Signed values are normalised, so `-129071` equals `4294838225`. |
| ThisSkuPurchasable | Whether this SKU carries a Purchase action. Empty means unknown. |
| AnotherSkuPurchasable | Whether any other SKU of the product is purchasable. `false` on every row of a product simulates a delisting. |
| HighestMsrp | Highest price on any purchasable SKU. `0` means free to play. Empty means no price quoted. |
| IsDemo | The catalog demo flag. |

## Expected verdicts for the sample file

| Row | Expected reason | Why |
| --- | --- | --- |
| SIM001 | Purchased | Purchasable SKU with a real price. |
| SIM002 | LicenceGrant | Licence-only SKU, product still on sale, no rescuing purchase. |
| SIM003 | Delisted | No SKU of the product can be bought any more. |
| SIM004 | Purchased | The bundle itself. |
| SIM005 | BundleComponent | Licence-only SKU acquired one second after a purchase. |
| SIM006 | LicenceGrant | Licence-only SKU with no purchase near its timestamp. |
| SIM007 | Inactive | Trial SKU, excluded before classification. |
| SIM008 | Demo | Catalog demo flag. |
| SIM009 | FreeToPlay | Purchasable SKU priced at zero. |
| SIM010 | Inactive | Expired status. |
| SIM011 | Purchased | No catalog facts at all; unknown resolves to owned. |
| SIM012 | Purchased | Also proves signed title id normalisation. |

Whether a reason **counts as owned** depends on the options chosen in the dialog before the
simulation, exactly as in live detection.
