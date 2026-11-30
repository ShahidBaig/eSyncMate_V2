# Task 00011 [P0-03] "One code" decision sheet

Source: `OB_00_Export_Live_Config.sql`, run by the user at the client on 2026-11-30 (13 customers, 154 routes,
235 connector rows, 140 flow rows). The grids are in `live-config/` on the developer machine (not in Git).

**Status: draft for the lead's sign-off.** "Keep" = live today (Active at the client). "Retire" = configured but
In-Active everywhere; retiring only means it is left out of the template, nothing is deleted.

## 1. Route types per marketplace

Every customer has the shared ERP routes 7 (full feed), 8 (differential feed), 9 (Place Order) and 11 (Get ASN).

| Marketplace | Customers | Keep (live) | Retire (In-Active everywhere) | Optional module (not live for all) |
|---|---|---|---|---|
| Amazon | AMA1005, AMA1000, AMA1006, MOR4778 | 49 Get Orders, 50 Inventory Status, 51 ASN, 62 WHSW Inventory | 48 Inventory (single feed; only AMA1005 has it) | none |
| Walmart | WAL4001MP, WAL4001MPCA | 27 Upload Inventory, 28 Get Orders, 29 ASN, 78 Get Cancelled Orders, 79 Send Cancellations to ERP | 24 Get Cancellation | 75 / 76 Bulk Inventory + Status: created for US on 2026-10-13, still In-Active |
| Target Plus | TAR6266P, TAR6266PAH | 13, 14, 15, 16, 17 (catalogue), 18 Item Prices, 20 Get Orders, 21 / 22 Promo Prices, 23 ASN, 24 Get Cancellation, 25 Cancel Lines, 31 Items Data, 32 Bulk Prices, 38 WHSW Inventory, 77 Product Sync | 19 Inventory, 26 Delete Catalogue | none |
| Lowe's | LOW2221MP | 45 Get Orders, 46 ASN, 24 Get Cancellation, 64 / 65 WHSW Inventory + Status, 66 / 67 Price Import + Status | 43 Inventory, 44 Prices | 47 Cancel Lines (In-Active, not in a flow) |
| Knot | KNO8068 | 54 Get Orders, 55 ASN, 68 / 69 WHSW Inventory + Status | 52 Inventory | Prices (70 / 71) and cancellations (24, 56) are not configured at all |
| Macy's | MAC0149M | 33 Inventory, 35 Get Orders, 36 ASN, 37 Cancel Lines, 24 Get Cancellation | none | 34 Prices (In-Active) |
| Michaels | MIC1300MP | 57 Inventory, 58 Prices, 59 Get Orders, 60 ASN | none | Cancellations (24, 61) are not configured |
| Shopify | WKE1000 | 80 Inventory, 81 Product Sync, 82 Get Orders, 83 ASN | none | 24, 79, 84, 85 (cancellations): In-Active until the client confirms |

### Where the live setup differs from the lead's plan (template catalogue)

| Point in the plan | Live at the client | Proposal |
|---|---|---|
| Walmart inventory: keep 75 / 76 (bulk), retire 27 | 27 is the live one for both customers; 75 / 76 exist for US only and are In-Active | Template uses 27. 75 / 76 become an optional module until they are switched on. |
| Target prices: keep 32, retire 18 | Both 18 and 32 are Active for both customers | Keep both until someone confirms 18 can go. |
| Knot: 56 cancel lines, 70 / 71 price import | None of them is configured | Leave them out of the Knot template (or add as optional modules after a decision). |
| Amazon: AMA1000 "only once it has routes" | AMA1000 has 8 routes, all Active | AMA1000 is a normal Amazon customer; adopt it with the others. |
| Shopify: 79 send cancellations to ERP | Present but In-Active, and it uses route type 79 "WalmartSendCancellationsToERP" | Keep as optional module; the route type is shared by Walmart and Shopify. |

## 2. Order transformation maps (Place Order)

| Marketplace | Customer | Map |
|---|---|---|
| Amazon | AMA1005 | 6 Amazon Order Transformation |
| Amazon | AMA1000 | 9 Amazon Pacific Rugs Order Transformation |
| Amazon | MOR4778 | 10 Amazon MoreNbest Order Transformation |
| Amazon | AMA1006 | 11 Amazon Master Wavers Of America Order Transformation |
| Walmart | WAL4001MP, WAL4001MPCA | 3 Walmart Order Transformation (shared) |
| Target Plus | TAR6266P, TAR6266PAH | 1 Order Transformation (shared) |
| Lowe's | LOW2221MP | 5 |
| Knot | KNO8068 | 7 |
| Macy's | MAC0149M | 4 |
| Michaels | MIC1300MP | 8 |
| Shopify | WKE1000 | 12 |

- **Amazon has four maps, one per customer.** The decision "one map per marketplace with a customer override" needs
  the four maps compared first (`Maps.Map` text). If they are equal apart from the customer id, map 6 becomes the
  marketplace map; otherwise each stays as an override.
- Other maps on routes: Target ASN (type 23) uses map 2 "Shipment Transformation"; Walmart route 79 uses map 3.

## 3. Findings to fix or decide before templates are written

1. **Order field mappings are missing for three live customers**: AMA1006, WAL4001MPCA and WKE1000 have no rows in
   `OrderFieldMappings` (the other customers of the same marketplaces have them). Michaels has one row only.
   P1-04 (marketplace defaults) closes this; until then these customers get no warehouse / ship date enrichment.
2. **Amazon warehouse map**: `AmazonWarehouseMap` has rows for AMA1005 only (15). AMA1000, AMA1006 and MOR4778 have
   none. To check in code what the three other customers lose.
3. **Macy's and Michaels have no warehouse mapping rows** (they use the single inventory upload). The wizard's
   warehouse step must allow "none" for these templates.
4. **Walmart Canada has one ship node** (L91); Walmart US has 15.
5. **Two Target SEI routes point at the other Target customer**: routes 72 "Target SEI - Download Items Data" and
   152 "Target SEI - Sync Products To Catalog Prices" have destination party TAR6266P (not TAR6266PAH). Their
   connectors are the SEI ones, so this may be harmless, but it must be checked before adoption.
6. **76 of 134 Active routes have an End Date in the past** (some from 2024) and still run. So the End Date is not
   enforced for running jobs. The template should not copy these dates; the engine sets a far End Date.
7. **Source / destination party is inconsistent** for the same job between customers (for example "Fetch ASN from ERP":
   eSyncMate -> SPARS for Amazon, SPARS -> eSyncMate for Knot, Target and Walmart; Walmart "Fetch Cancellations" has the
   customer as destination). Adoption must match routes by route type and connectors, not by party.
8. **Connector type labels are unreliable** (29 Amazon / Knot / Michaels connectors carry the type "LOWES"; " ASNs" with
   a leading space exists). Templates should set the type per connector; adoption must not match on it.
9. **Partner groups differ per customer**: AMA1000 and MOR4778 have only "<id> - eSyncMate"; Knot, Lowe's, Macy's,
   Michaels, Target and Walmart have only "<id> - SPARS"; AMA1005, AMA1006 and WKE1000 have both. The plan creates
   both for every new customer; adoption has to accept either.
10. **SQL command styles differ** for the same procedure (named parameters, positional parameters, and unquoted
    tokens such as `EXEC SP_GETSCSASN @CUSTOMERID@` on Walmart Canada). The templates use the named, quoted form.
11. **One flow row differs from its route**: flow "Target - Products Download", route 40 "Target - Download Items Data":
    flow 06:00, route 04:00.
12. **Encrypted connectors**: 187 of 235 connector rows are encrypted and could not be read by SQL (all of Amazon
    AMA1005 / AMA1000 / MOR4778, Knot, Lowe's, Macy's, Michaels, Target). Their URLs, commands and parameters come
    from the C# extractor (P3-02). Readable today: AMA1006, WAL4001MPCA and WKE1000, the best reference customers.
13. **MOR4778**: Get Orders and Place Order are In-Active (inventory and ASN are Active).
14. Routes not in any flow: only the In-Active legacy ones, plus Walmart "Fetch Cancellations" (both customers).

## 4. Reference customer per template

| Template | Reference customer | Why |
|---|---|---|
| amazon | AMA1006 | 11 of 14 connectors readable; newest setup |
| walmart | WAL4001MPCA (CA), WAL4001MP (US) | 15 of 17 connectors readable on CA |
| shopify | WKE1000 | 18 of 19 readable; the setup scripts 01-19 exist |
| knot, lowes, macys, michaels, targetplus | the only customer(s) | all encrypted: need the extractor |
