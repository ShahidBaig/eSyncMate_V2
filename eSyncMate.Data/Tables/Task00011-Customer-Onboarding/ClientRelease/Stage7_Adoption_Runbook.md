# Task 00011 - Stage 7: adopt the existing customers at the client (runbook)

Rehearsed on dev on 2026-12-01 (dev = copy of the client database). Every step at the client is done by you, in a quiet
window, one customer at a time. Nothing in this runbook activates, deactivates or reschedules a route.

## 0. Before the first customer (once)

1. The client runs the release with Stages 2-6: scripts OB_01 ... OB_09 (dry run, apply, verify each, in order), then the API
   and the UI. The release must also hold the `DBConnector` retry fix (P5-03).
2. Grant the Developer role to the person who adopts: `OB_09_Developer_Grant.sql`.
3. Optional, removes two warnings in every plan: set `ApplicationSettings`
   `Onboarding.PlatformSparsConnectorId` and `Onboarding.PlatformDbConnectorId` (on dev the plan falls back to connectors 6 and 23).
   For an adopt they change nothing: an adopted customer keeps its own SPARS keys and database connection.
4. From the plan: Macy's order stop (orders stopped 11/23) and the open Shopify orders are cleared first.
5. Keep `OB_10_Adopt_Revert.sql` at hand (the rollback, see 3.).

## 1. Order and what the plan should show

The order is the plan's. The counts are the dev rehearsal. **Dev is older than the client** (client export of 2026-11-30:
AMA1006 has 3 flows at the client but none on dev, WAL4001MP 12 routes instead of 8), so the plans at the client WILL differ -
read every Create, Extra and Conflict before adopting, and send the plan to the developer when it differs from this table.

| # | Customer | Template | Label | Matched | Create | Extra (left alone) |
|---|---|---|---|---|---|---|
| 1 | WKE1000 | shopify | Shopify | 50 | 2: route "Shopify - Sync Products" + its flow row | - |
| 2 | KNO8068 | knot | Knot | 50 | - | route 94 "Knot - Upload Inventory" |
| 3 | LOW2221MP | lowes | Lowes | 65 | - | routes 77, 78, 84 |
| 4 | MAC0149M | macys | Macys | 40 | - | route 46 "Macys - Upload Bulk Item Prices" |
| 5 | MIC1300MP | michaels | Michaels | 34 | - | - |
| 6 | WAL4001MP | walmart | Walmart | 48 | 5: partner group "WAL4001MP - eSyncMate", routes "Get Cancelled Orders" + "Send Cancellations to ERP" (route types 75 / 76) + their flow rows | route 42 "Walmart - Fetch Cancellations from ERP" |
| 7 | WAL4001MPCA | walmart | Walmart CA | 35 | 5: the same for Walmart CA | route 132 |
| 8 | AMA1005 | amazon | Amazon | 53 | - | route 87 "Amazon - Upload Inventory" |
| 9 | AMA1006 | amazon | Amazon MWA | 42 | 11: the 3 flows (Inventory Sync, Order Processing, Shipment & ASN) and their 8 flow rows | - |
| 10 | MOR4778 | amazon | (check) | - | - | not on dev: plan it at the client and send me the result before adopting |
| 10b | AMA1000 | amazon | (check) | - | - | not on dev (Amazon Pacific Rugs, 8 routes / 3 flows at the client): plan it at the client and send me the result before adopting |
| 11 | TAR6266P | target | Target | 94 | 1: flow row "Products Creation / Sync Products To Catalog Prices" | route 24 "Target - Upload Inventory" |
| 12 | TAR6266PAH | target | Target SEI | 94 | 1: the same for Target SEI | route 63 "Target SEI - Upload Inventory" |

Notes:
- **Created routes are In-Active and have no job.** Walmart's route types 75 / 76 are known to be broken: do NOT activate those two
  routes until they are fixed.
- **Created flow rows of existing routes copy that route's status and schedule** (AMA1006: its live routes stay live; the new
  flows show Active when they hold active routes). Nothing is scheduled by the adopt; the routes keep their own jobs.
- "differs from the template" on a Matched row is information only - the adopt never changes an existing row.
- Extra routes are not touched. Deactivating old route variants ("retire") is a separate decision of the lead, done afterwards
  from the Flows screen.

## 2. Per customer

1. Setup > Onboarding > **Adopt existing customer** > click the customer. Template and label are filled in; check them against the table.
2. **Make adopt plan**. It must say "Can be adopted". Compare the counts, every Create and every Extra with the table.
   Any Conflict or error: stop and send me the plan (it is in the History of the run).
3. Tick "I reviewed the plan", click **Adopt**. The customer page opens with mode **Adopted**.
4. On the customer page: do NOT click Re-apply, Activate or Deactivate. Compare the flows / routes with the Flows screen:
   statuses and schedules are unchanged.
5. Watch 48 hours: inventory batches, orders, ASNs, cancellations - as before the adopt. Then the next customer.

## 3. Rollback (one customer)

`OB_10_Adopt_Revert.sql`: set `@ERPCustomerID`, run (dry run: lists every row - DELETE for what the adopt made, keep for the
customer's own rows), then `@Apply = 1`. Rows the adopt created are deleted, the customer's own rows are not touched, the
registry entry goes, the history stays. It refuses when a route the adopt created was switched on (deactivate it first).

## 4. What the dev rehearsal proved (2026-12-01)

For all 11 customers on dev: adopt -> every existing row (routes, connectors, flows, flow rows, partner groups, ship nodes,
settings, customer) **byte-identical** afterwards -> a re-apply plan right after is **all No change** -> registry Adopted with
every object -> golden compare (normal and legacy) **NO DIFFERENCES** -> OB_10 rollback of all 11 -> every row **exactly as
before** (twice). Command: `dotnet run -c Release --project eSyncMate.Processor.Tests -- adopt-rehearsal adopt | revert`.
