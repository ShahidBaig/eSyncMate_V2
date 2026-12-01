# Task 00011 - Customer Onboarding Engine

eTaskage task #00011. Working branch: `SF-00011` (from `main`).

## Documents
- `Task00011_Development_Plan.html` - the final development plan (open in a browser).
  Online copy: https://claude.ai/artifact/RdUPrGsGwambwteHEFadSY
- Lead's analysis report: https://claude.ai/artifact/MJf8zMZ1yK5iSBvQjgqASj
- Lead's dev plan: https://claude.ai/artifact/Nw2je2jsTPSBSuiUoW4p4q

## Results
- `P0-03_Decision_Sheet.md` - which route types are live per marketplace (keep / retire), maps, and 14 findings from the
  client export. Draft for the lead's sign-off.
- `live/` - client definitions of 9 procedures / view. The repo copies under `eSyncMate.Data/Procedures` and `Views`
  were replaced by these on 2026-11-30 (4 of them are new files).

## Golden baseline (P0-04)
`eSyncMate.Processor.Tests` has two commands (run from the repo root, dev database only):

    dotnet run -c Release --project eSyncMate.Processor.Tests -- golden capture
    dotnet run -c Release --project eSyncMate.Processor.Tests -- golden compare

- Mock orders for all 13 customers (every ERP ship method, a partly shipped order, an already sent order, a new order)
  are inserted inside a transaction, the procedures are called, and the transaction is always rolled back.
- Captured per customer: `SP_OrdersData` ASN mode (batch and single order), `SP_OrdersData` order mode,
  `Sp_GetOrderFieldMappings`, and `Sp_GetAmazonSellerId` for the Amazon customers.
- Baseline files: `eSyncMate.Processor.Tests/Golden/<customer>.json` (taken 2026-11-30 from the client's procedure
  definitions on dev). Every task marked "golden" in the plan must end with `golden compare` = NO DIFFERENCES, or each
  difference explained.
- It refuses to run when `appsettings.json` does not point at the dev database.
- Stop the local API first: a running `eSyncMate.Processor.exe` locks the build output.
- `golden compare legacy` runs the same with the setting `OrdersDataLegacyAsn` = 1 (inside the transaction only) against
  `Golden/legacy/` = the baseline of the client's former procedure. It proves the fallback switch.
- Since P1-02 the baseline in `Golden/` is the marketplace version. Compared with `Golden/legacy/` it differs only in the two
  intended points (single order re-transmit returns that order only; WAL4001MP has one result set). It also holds two
  customers that exist nowhere: `ZZNEWAMZ` (new Amazon customer with one carrier override row) and `ZZNOCODE` (no marketplace code).
- Not covered yet: `Sp_SCS_GetProductCatalog` and the upload payload builders (they need inventory mock data; added
  with the task that changes them).

## Scripts
All SQL scripts of this task go in this folder.

| Script | Sub-task | What it does | State |
|---|---|---|---|
| `OB_00_Export_Live_Config.sql` | P0-01 | Read only. Nine grids: customers, partner groups, routes, route types per customer, connectors, flows, warehouse mapping, order field mappings, per-customer tables. Selects no secret. | Run at the client by the user 2026-11-30. Grids in `live-config/` (local only, git-ignored). |
| `OB_01_Marketplaces.sql` (+ `_Verify`, `_Revert`) | P1-01 | Creates table `Marketplaces` (8 rows), adds `Customers.MarketplaceCode` and fills it for the 13 known customers. Only adds; re-runnable; dry run by default. | Applied on dev 2026-11-30 (apply, verify, revert, apply again). NOT run at the client yet: run it there before the API of this branch is deployed (the API also works without it and then keeps the old rule). |
| `OB_02_CarrierCodeMappings.sql` (+ `_Verify`, `_Revert`) | P1-02 | Table `CarrierCodeMappings` (46 rows = today's CASE expressions per marketplace) and function `fn_ResolveCarrierCode`. Changes no behaviour on its own. The verify compares the table with the old CASE logic for 216 combinations. | Applied on dev 2026-11-30 (ALL EQUAL). Not at the client yet. |
| `OB_03_SP_OrdersData_ByMarketplace.sql` (+ `_Verify`, `_Revert`) | P1-02 | `SP_OrdersData` ASN mode by marketplace. Keeps the former customer-id branches inside (setting `OrdersDataLegacyAsn` = 1 switches back). New optional parameter `@p_Legacy`. The verify calls old and new mode on the real data and compares. | Applied on dev 2026-11-30. Not at the client yet. Needs OB_01 and OB_02 first. |
| `OB_04_CustomerFeedTables.sql` (+ `_Verify`, `_Revert`) | P1-03 | `fn_CustomerFeedTables`, `Sp_RebuildAllFeedDataView`, `Sp_EnsureCustomerFeedTables`; both nightly cleanup procedures take their customer list from the function (same logic, same 7 days). The view never loses a table. Creates / empties no table. | Applied on dev 2026-11-30 (view rows 34342 before and after; cleanup run inside a rolled-back transaction). Not at the client yet. Independent of OB_01..03. |
| `OB_05_OrderFieldMappings.sql` (+ `_Verify`, `_Revert`) | P1-04 | `OrderFieldMappings.MarketplaceCode`, `CustomerID` may be NULL (= marketplace row), 21 marketplace rows, `fn_OrderFieldMappingsFor`, `Sp_GetOrderFieldMappings` through it. Customers with own rows are unchanged. **Intended change: a customer without own rows gets its marketplace's rows** (at the client: AMA1006 and WAL4001MPCA; WKE1000 stays without, Shopify has no rows). | Applied on dev 2026-11-30. Not at the client yet. Needs OB_01. The API works with and without it. |
| `OB_06_CustomerSettings_PriceRule.sql` (+ `_Verify`, `_Revert`) | P1-05 | Table `CustomerSettings` with the four Amazon seller ids (`amazon.sellerId`); `Sp_GetAmazonSellerId` reads it first (literals stay as fallback). `Sp_ProductPrices`: auto-approve by `Marketplaces.AutoApprovePrices` (MACYS, LOWES, MICHAELS, KNOT) in place of the list of four customer ids. Stops when a customer would change. | Applied on dev 2026-11-30. Not at the client yet. Needs OB_01. |
| `OB_07_AmazonWarehouseMap_Default.sql` (+ `_Revert`) | P2-05 | Drops the default `'AMA1005'` of `AmazonWarehouseMap.CustomerID` (a row must name its customer). No row changed. The dry run doubles as the check. | Tested on dev inside a rolled-back transaction (the table does not exist on dev). Not at the client yet. Independent. |
| `OB_08_Provisioning_Registry.sql` (+ `_Verify`, `_Revert`) | P4-01 | Creates ProvisionedCustomers, ProvisionedObjects, ProvisioningRuns (the onboarding engine's record of what it created / adopted, and its run log). Adds only. Revert refuses while the tables hold rows. | Applied on dev 2026-11-30 (dry run, apply, verify ALL OK, re-run, revert, apply again, refusal with rows). Not at the client. Independent. |
| `OB_08_Onboarded_Customer_Check.sql` | P4-04 | Reads only. For one customer: registry entry, every owned object (row exists? status / job, connector stored encrypted?), rows NOT owned by onboarding, last 20 runs. | Tested on dev on a fresh demo customer: 36 of 36 "row exists", 0 not encrypted. |
| `OB_09_Developer_Role.sql` (+ `_Verify`, `_Revert`) and `OB_09_Developer_Grant.sql` | P4-07 | Table DeveloperUsers (the Developer role, not a row of Roles); the grant script GRANT / REMOVE of one user by login or e-mail (dry run first; refuses unknown, ambiguous, not Active). | Applied on dev 2026-12-01 (full cycle, verify ALL OK); nobody granted yet. Independent. |

Naming (sub-task numbers are the lead's):

| File | Purpose |
|---|---|
| `OB_NN_<name>.sql` | Apply. Re-runnable. Starts with `@Apply = 0` (dry run); makes a backup where it changes data. |
| `OB_NN_<name>_Verify.sql` | Read only. Shows whether the change is in place. |
| `OB_NN_<name>_Revert.sql` | Undo, where an undo is possible. |

Rules:
- Run on the dev database first; at the client only through SSMS, dry run first.
- A script never changes a route's Status, schedule or JobID and never deletes live rows.
- No passwords, keys or tokens in any script.

## SP_OrdersData: client = dev (2026-11-30)

Rule (user, 2026-11-30): the dev database must have the same procedures as the client. Before changing a procedure,
get the client's live copy and bring dev to it first.

`live/SP_OrdersData_client_2026-11-30.sql` is the client's live procedure (scripted by the user in SSMS). The user ran
it on dev the same day, so dev and client are identical now.

Result for P0-00 (ASN branches of AMA1006 and WAL4001MPCA): **nothing to do**. The client already has an own branch for
both; only the old dev copy and the repo copy lacked them. No script was needed, so none is kept here.

Findings in the live procedure, for P1-02 (generic ASN mode):
- Single order re-transmit (`@p_OrderId`) exists only in the WKE1000 branch. The C# ASN routes pass `@p_OrderId`
  (`ExecuteSingle`), so Re-Transmit ASN for one order only works for Shopify. Repo script 75 (all branches) was never
  run at the client. P1-02 has to add it for every marketplace.
- The WAL4001MP branch is `IF ... END` followed by a new `IF` for WAL4001MPCA, so for WAL4001MP the Target branch at the
  end runs too (a second result set that nobody reads). P1-02 removes this.
- The repo file `eSyncMate.Data/Procedures/SP_OrdersData.sql` is not what is live (P0-02 replaces it).

The dev definition from before the sync (with `@p_OrderId` in every branch) is saved on the dev database in
`ZDB_OB_P000_SP_OrdersData` (row 1), for reference when writing P1-02.

## Client definitions brought to dev (P0-02, 2026-11-30)

The user scripted these live objects at the client into `live/`; I ran them on dev the same day. Dev now equals the client
for all of them (compared text against text after the run).

| Object | Dev before | What the client copy changed on dev |
|---|---|---|
| `SP_OrdersData` | different | see the section above (run by the user) |
| `Sp_GetAmazonSellerId` | different | seller ids of MOR4778 and AMA1006 added (dev had fewer) |
| `Sp_GetOrderFieldMappings` | same logic | header only |
| `Sp_NightlyCleanup_DeleteCustomerFeedData` | different | WKE1000 added to the customer list |
| `Sp_NightlyCleanup_DeleteCustomerLogTables` | different | WKE1000 added to the customer list |
| `Sp_ProductPricesFileHeaderColumn` | same | nothing |
| `Sp_ProductPrices` | same | nothing |
| `Sp_SCS_GetProductCatalog` | different | `ShopifyProductSync` branch added (Task 00006) |
| `VW_AllSCSInventoryFeedData` | different | `SCSInventoryFeedData_AMA1000` is part of the view at the client |

Notes:
- The client view reads `SCSInventoryFeedData_AMA1000`, which did not exist on dev. I created it empty on dev
  (same columns as `_AMA1005`) so the view could be altered.
- The dev definitions from before the run are saved on dev in `ZDB_OB_P002_DevDefinitions`.
- The two cleanup procedures print messages with a long dash; on dev that one character may be stored differently
  (file encoding). It only affects the text of PRINT messages.
- Still hard-coded per customer at the client, as the lead's report says: the customer lists in both cleanup procedures,
  the UNION in the view, and the seller ids in `Sp_GetAmazonSellerId` (four Amazon customers).

## P1-02 notes (2026-11-30)

- **Deployment order at the client**: OB_01 -> OB_02 -> OB_03, each as dry run first, each followed by its verify script.
  OB_03's verify is the acceptance test there: every customer must show SAME.
- **Switch back without a deployment**: ApplicationSettings tag `OrdersDataLegacyAsn` = `1`.
- **Intended differences**: (1) single order re-transmit (`@p_OrderId`) now returns that order only for every marketplace
  (before only Shopify); (2) WAL4001MP returns one result set.
- **Existing "ShipCodes Mapping" feature**: the database already has `ShipCodeMappings`, `fn_ResolveShipCode`, a view, an
  entity, `ShipCodesController` and a hidden screen (scripts 74 / 77 hide the menu). It maps per CUSTOMER and the client's
  procedure does not use it. P1-02 follows the lead's design (new table per MARKETPLACE with customer overrides) and does not
  touch it. To decide with the lead: point the hidden screen at `CarrierCodeMappings` and drop `ShipCodeMappings`, so there
  is one mechanism.
- The repo file `eSyncMate.Data/Procedures/SP_OrdersData.sql` still holds the client's live (customer-id) definition; it
  is replaced by the marketplace version when OB_03 is deployed at the client.

## P1-04 notes (2026-11-30)

- Two readers of the mappings: `Sp_GetOrderFieldMappings` (saving the fields) and the order list query in
  `eSyncMate.DB/Entities/Orders.cs` (showing them). Both use `fn_OrderFieldMappingsFor`. The C# query checks once whether the
  function exists and keeps the former customer-only SQL when it does not, so the API can be deployed before or after OB_05.
- Rule: a customer with at least one active own row gets ONLY its own rows; otherwise the active rows of its marketplace.
  To keep a customer without any fields, give it no marketplace code or tell the developer (there is no opt-out row yet).
- `eSyncMate.Data/Procedures/64_Create_OrderFieldMappings.sql`: the seed no longer starts with `DELETE FROM`; it inserts
  missing rows only (a re-run on dev inserted 0 rows and removed none).
- The revert has to drop and re-create the index `IX_OrderFieldMappings_Customer_Field` to make `CustomerID` NOT NULL again
  (SQL Server refuses otherwise; found and fixed while testing the revert on dev).
- Both golden baselines were captured again: the only change is `Sp_GetOrderFieldMappings` for AMA1006, WAL4001MPCA and the
  mock customer ZZNEWAMZ (0 -> 3 rows). `Golden/legacy/` therefore no longer equals the client's original mappings for these
  two customers; its `SP_OrdersData` outputs are unchanged.

## P1-05 notes (2026-11-30)

- **The live procedures differ from the lead's description** (which came from the stale repo copies):
  - `Sp_ProductPrices` auto-approves FOUR customers (MAC0149M, LOW2221MP, MIC1300MP, KNO8068), not Macy's only. So the
    flag `AutoApprovePrices` is 1 for MACYS, LOWES, MICHAELS and KNOT (`OB_01_Marketplaces.sql` seed corrected; OB_06 sets it
    where OB_01 was applied with the first seed).
  - `Sp_SCS_GetProductCatalog` has no customer id and no excluded-SKU list at the client. Its only odd filter is one item code
    in the `AmazonInventoryUpload` branch (route type 48, In-Active everywhere). So `CustomerItemExclusions` was not created.
- Seller id precedence in code: connector parameter `sellerId` (P2-03) -> `Sp_GetAmazonSellerId` (setting -> literal).
- Proof for `Sp_ProductPrices`: the saved former definition and the new one run on the same mock rows for seven cases
  (four auto-approve customers, three normal ones, including the "Item ID is missing" refusal): same result row and same
  rows in `SCS_ProductPrices`, `CustomerProductCatalogPrices` and `Temp_SCS_ProductPrices`. In `eSyncMate.Processor.Tests`.
- The revert first failed on dev (and changed nothing): a comment above the saved `Sp_GetAmazonSellerId` contains the word
  ALTER. The revert now looks for the CREATE right before the procedure name. The reverts of OB_03 / OB_04 / OB_05 use a
  simpler search with a guard that stops when the header is not where expected; they passed on dev with the client's texts.

## Stage 2 (P1) is complete on dev

Deployment order at the client (all dry run first, each followed by its verify script):
`OB_01` -> `OB_02` -> `OB_03` (ASN by marketplace) ; `OB_04` (independent) ; `OB_05` and `OB_06` (need `OB_01`).
Then the API of this branch. The API also runs when none of them is applied.

## Stage 3 - P2-01 Target credentials (2026-11-30)

- **Confirmed on dev**: TAR6266PAH (Target SEI) has its own seller account; its Get Orders connector carries another seller id,
  API key and seller token than TAR6266P. The code used TAR6266P's values (and a seller token that is not even the one in
  TAR6266P's connector) for every customer. So cancellations and the order-screen ASN re-send of Target SEI orders went to
  the wrong seller.
- **New**: `eSyncMate.DB/Entities/RouteLookup.cs` (route of a customer by route type; customer of an order) and
  `eSyncMate.Processor/Connections/TargetSellerApi.cs` (GET order / POST bulk_fulfillments_create through the connector of the
  customer's Target Get Orders route, type 20; headers or OAuth as the connector says, via `RestConnector`).
- **Changed**:
  - `SCSCancelOrderRoute`: Target is read only when a cancelled line has no API line number, with the customer's connector.
    Before it was called on every successful cancel for EVERY customer (Lowe's, Macy's, ... too). A line that cannot be
    resolved is logged and skipped instead of failing the whole order.
  - `ASNShipmentNotificationRoute.ExecuteShipment` (Orders screen, "process order for shipment"): the order's customer and its
    connector; the order number is quoted in the SQL. A customer without a Target connector gets a clear message.
  - Removed the never-called copies of `ExecuteShipment / CreateShipment / GetOrdersData / GetASNData` in the Knot, Lowe's,
    Macy's, Michaels and Walmart ASN classes and in `SCSASNRoute`.
  - `RouteTestApp`: the key and token replaced by `<<SET_IN_PRODUCTION>>`.
- **Still needed (ops)**: the Target API key and seller token are in the Git history; rotate them with Target.
- Not tested against Target itself (that would call the live marketplace). Proof: a fake Target server (path, method, body,
  headers) and the dev connectors (each Target customer resolves to its own seller).

## Stage 3 - P2-02 routes by customer + route type (2026-11-30)

- `SCSGetOrders.ExecuteSingle` (Orders screen, re-process an ACKERROR order): finds the customer's Target Get Orders route by
  type 20, not by a route name per customer id.
- `MichealGetOrderRoute.ExecuteSingle`: by type 59. The former check asked for the Walmart id WAL4001MP (copy-paste), so it never
  worked. `OrdersController.ReprocessOrder` now sends a Michaels customer there (before, every non-Walmart customer went to the
  Target code and got "No route configured"). The Michaels retry re-sends the order confirmation, exactly like the Walmart one.
- `OrdersController` ASN re-send: the ASN route type is looked up with parameters (before: SQL built from the customer text).
- `WalmartGetOrdersRoute.IsWalmartCustomer`: the WAL4001MP shortcut removed (the route-type check covers it).
- `CustomerProductCatalogController.processCustomerProductPricesData` (portal price upload): the customer's bulk price route
  (type 32). The two ApplicationSettings tags stay as the fallback; on dev both point at the same routes as the lookup.
- `DownloadTargetItemsRoute`: brand from parameter `brand` of the route's source connector; without it the former rule
  (TAR6266PAH = SEI, others = Safavieh). To use it for a new Target brand: add the parameter on the connector in
  Setup > Connectors. No data change is needed for the two existing customers.
- Remaining customer-id literals in the Processor: only these two documented fallbacks and comments.

## Stage 3 - P2-04 test run of an In-Active route (2026-11-30)

- `RouteEngine.ExecuteTestRun(routeId)` and `ExecuteTestRunWithNotification(routeId, notificationId)`: run a route once although
  it is In-Active. Both engine paths are covered (in process, and the RouteWorker process with the new argument `--testRun`).
  The route keeps its Status, schedule and JobID; nothing is scheduled or removed. The run is logged as
  "TEST RUN of route [id] ... started by a developer".
- The normal paths are unchanged: `Execute(int)`, `ExecuteExternal(int)` and `ExecuteWithNotification(int, long)` keep their
  signatures (Hangfire jobs already stored for them still match) and still skip an In-Active route.
- Not reachable from any screen yet. It is exposed later only through the onboarding API for the Developer role (P4-07 / P4-08).
  The Flows "Test Run" button is unchanged.
- Tested on dev with route 115 "System - Stale Lock Cleanup" (In-Active, works in the database only). Note: each test run
  of the test program cleans stale route locks (older than 60 minutes) on the dev database.

## Stage 3 - P2-05 small fixes (2026-11-30)

- `KnotBulkItemPricesRoute`: asked `Sp_SCS_GetProductCatalog` for the INVENTORY branch (copy-paste). Now the price branch
  `KnotBulkItemPrices`, which returns every column the route reads (checked on dev). No live impact today: Knot has no route of
  this type at the client.
- `SCSInventoryFeed.APIShipNode`: Walmart ship nodes of the customer only. Rows without a customer were sent for every Walmart
  customer; there are none at the client or on dev.
- `OB_07_AmazonWarehouseMap_Default.sql`: see the script list.
- **Not fixed - needs a decision**: `WalmartInventoryStatusRoute` (route type 76) asks `Sp_SCS_GetProductCatalog` for the branch
  `WalmartBulkInventoryStatus`, which does not exist at the client. So the route can never find a feed. It is In-Active (only for
  WAL4001MP). Also, the bulk upload (75) records its batches as `WalmartUploadInventory`, the name of the live per-item route 27.
  Fix the two together when 75 / 76 are switched on (template decision, P0-03 sheet).
- **To check at the client** (one query; the Amazon order maps there may differ from dev):
  `SELECT Id, Name FROM Maps WHERE Map LIKE '%TransAmazonWarehouseID%'`
  If the maps of AMA1000, AMA1006 or MOR4778 use it, their orders get an empty warehouse, because `AmazonWarehouseMap` has rows
  for AMA1005 only.

## Stage 3 (P2) is complete on dev

## Stage 4 - P3-01 template format, loader and validator (2026-11-30)

Code in `eSyncMate.Processor/Provisioning/` (no screen, no database change; nothing calls it yet):

- `TemplateModels.cs` - one JSON file per marketplace: fields the developer enters (text / url / secret / number / bool / select),
  warehouse mapping table, CustomerSettings rows, connectors, routes (route type by RouteTypesEnum name, source / destination
  party + connector, partner group, map, schedule, module, optional), flows, connection probes.
  Placeholders `{{name}}`: built-in (erpCustomerId, customerName, prefix, marketplaceLabel), the template's fields, and platform
  values (SPARS URL / keys, eSyncMate DB) that are copied from the platform connectors, never typed. Runtime tokens such as
  `@CUSTOMERID@` stay as they are.
- `TemplateLoader.cs` - reads `Provisioning/Templates/*.json` next to the application (copied at build and publish), merges the
  blocks in "include" (e.g. erp-common; same id = the template's item wins), cached, `Reload()`. Refuses: a misspelt property,
  two files with one key, a missing include, an include loop.
- `TemplateValidator.cs` - returns every problem: missing / duplicate ids, unknown route type, connector, party, partner group,
  frequency, a route in no flow or in two flows, unknown placeholder, a fixed secret in connector data or a long fixed header
  value, a secret field with a default. With a connection string also: route types in RouteTypes, connector types in
  ConnectorTypes, maps in Maps, procedures of the connector commands exist.
- Tests: 22 (116 in total, all PASS); golden compare unchanged.

## Stage 4 - P3-02 template extractor (2026-11-30)

`eSyncMate.Processor/Provisioning/TemplateExtractor.cs` drafts a template from an existing customer (routes by
Routes.CustomerName, their connectors, flows, CustomerSettings, ship-node table of the marketplace). Run on the developer's
machine against dev:

    dotnet run -c Release --project eSyncMate.Processor.Tests -- extract <ERPCustomerID> <templateKey> [outFile]

- Writes `drafts/<templateKey>.draft.json` in this folder (git-ignored), prints notes and the validator result.
- Connector data is decrypted to read it; nothing secret is written: ConsumerKey / Secret, Token(s), Password, Realm,
  ConnectionString and header values of 16+ characters become `secret` fields; Username, seller / shop / store / account / brand
  parameters and CustomerSettings values become text fields without a default; BaseUrl becomes a `url` field with the value as
  default. Same value = same field. Database connectors -> `copyFrom platform.db`, SPARS-side connectors -> `copyFrom platform.spars`
  (their keys and URL removed). The customer id, name and route-name label become `{{erpCustomerId}}`, `{{customerName}}`,
  `{{marketplaceLabel}}`.
- Last check before returning: if any decrypted secret value is found in the JSON, the draft is refused and nothing is written.
- A draft is input for P3-03..11, not a finished template (e.g. version 0.1.0, routes in no flow are reported).
- Dev results: AMA1006 14 connectors / 8 routes / no flows on dev; WAL4001MPCA 14 / 8 / 3 flows (SCS cancel route in no flow);
  WKE1000 19 / 11 / 4 flows. Dev only: WKE1000 connector 247 (route 143 Send Cancellation to Portal) points at the devshop-we test
  shop while the other Shopify connectors point at esyncmate-dev-store.
- Tests: 17 (133 in total, all PASS); golden compare unchanged.

### P3-02 fix (2026-11-30): headers in lowercase leaked into local drafts

- Found while comparing the drafts of all 11 customers: the Target connectors store headers as `name` / `value` (lowercase);
  the extractor and its leak check only looked at `Name` / `Value`. The drafts of TAR6266P and TAR6266PAH (git-ignored, never
  committed or sent) held the Target seller id, x-api-key and x-seller-token. Deleted; all drafts regenerated with the fix.
- Fix: property names compared without case everywhere (extractor, leak check, validator); headers handled on every connector
  (also those copied from the platform); any header / parameter / property with a secret-like name (key, token, secret,
  password, signature, credential, bearer, authorization) becomes a secret field; values that became fields are replaced inside
  other texts too (Target URLs contain the seller id -> `https://api.target.com/.../sellers/{{headerXSellerId}}/`);
  SPARS connectors recognised by `AuthType = SPARSGetToken` (not by the route's party: route 18 "Target - Request Item Types
  Report" names SPARS as source but calls the Target API - reported as a note). Realm is not a secret (it is the host name).
- Tests: TAR6266P and TAR6266PAH added (50 secrets each, none in the draft), validator checks for lowercase headers, secret
  parameters and deeper secret-like names. 147 checks PASS.
- These dev Target values are copies of the client's (dev was refreshed from production). They appeared only in this
  developer session; they are part of the Target key rotation already open for the lead.

## Stage 4 - P3-03 erp-common block (2026-11-30)

`eSyncMate.Processor/Provisioning/Templates/erp-common.json` - the SPARS side every marketplace shares, built by comparing the
drafts of all 11 customers on dev:

| Route id | Route type | Direction | Schedule (default) | In use at |
|---|---|---|---|---|
| fullInventory | SCSFullInventoryFeed | SPARS -> eSyncMate | Daily at `{{erpFullFeedTime}}` (field, default 06:00) | 11 of 11 |
| differentialInventory | SCSDifferentialInventoryFeed | SPARS -> eSyncMate | every 15 min | 11 of 11 |
| placeOrder | SCSPlaceOrder | eSyncMate -> SPARS | every 5 min (order map set by the template) | 11 of 11 |
| fetchAsn | SCSASN | eSyncMate -> SPARS | every 20 min | 11 of 11 |
| fetchCancellations | SCSCancelOrder (optional) | eSyncMate -> SPARS | every 30 min | 5 of 11 |

Choices where the customers differ (the newest form, WKE1000, live since 2026-11-25, is used):

- Procedure calls with named parameters (`EXEC SP_InsertSCSInventoryFeed @p_CustomerID = '@CUSTOMERID@', @p_BatchID = @BATCHID@`);
  9 older customers pass them by position - same procedures, same result. The validator now checks that every named
  parameter exists on the procedure.
- `SP_OrdersData` gets the customer id written in at creation (`'{{erpCustomerId}}'`): SCSPlaceOrderRoute does not replace
  `@CUSTOMERID@` in the command; the tokens it and the ASN routes replace (`@DATATYPE@`, `@ORDERSTATUS@`, `@ORDERDATASTATUS@`) stay.
- SPARS connectors: type SPARS, Method GET for the feeds (AMA1006 on dev uses POST for the full feed - an outlier).
  All connectors are `copyFrom` the platform: no URL or key in the block.
- Full feed time is a field, because each customer has its own time today (05:10 .. 06:45) so the feeds do not run together.
- Groups: Inventory / Orders / ASNs (majority). ASN schedule differs today (every 3 hours for Macy's, Target, Walmart;
  20-25 min for the others): a template changes it with `routeOverrides`.
- Not in the block: `WalmartSendCancellationsToERP` (Shopify only) and the Target product routes - marketplace templates.

New in the loader: `routeOverrides` - a template changes properties of a block route by id (only what it gives; arrays replaced,
misspelt property or unknown route refused), e.g. `"placeOrder": { "map": { "name": "Knot Order Transformation" } }`.
Flows are not in the block: each marketplace template puts the block routes in its own flows.

Tests: 14 (161 in total, all PASS); golden unchanged. The block is copied to the Processor output (`Provisioning/Templates`).

## Stage 4 - P3-04..11 the eight marketplace templates (2026-11-30)

`eSyncMate.Processor/Provisioning/Templates/<key>.json`, generated by `tools/build_templates.py` (run it again after new drafts):

| Template | Built from | Routes (own + block) | Flows | Fields | Left out (In-Active at the client, in no flow) |
|---|---|---|---|---|---|
| amazon | AMA1006 | 8 | 3 | 6 | block fetchCancellations excluded |
| walmart | WAL4001MP | 9 | 3 | 4 | 75 / 76 bulk upload + status (broken, see P2-05), block fetchCancellations excluded |
| target | TAR6266P | 21 (1 optional) | 8 | 5 | 19 SCSUpdateInventory |
| lowes | LOW2221MP | 11 | 5 | 3 | 43, 44, 47 (old upload, prices, cancellation lines) |
| macys | MAC0149M | 9 | 4 | 5 | 34 bulk prices |
| knot | KNO8068 | 8 | 3 | 3 | 52 old upload, block fetchCancellations excluded |
| michaels | MIC1300MP | 8 | 4 | 4 | block fetchCancellations excluded |
| shopify | WKE1000 | 12 (4 optional) | 4 | 5 | - |

How a template is made:
- WHICH routes, their schedules, Active (required) / In-Active (optional) and the flows come from the client export
  (`live-config/3_Routes.tsv`, `6_Flows.tsv`). Every route Active at the reference customer is a required route of the template.
- The connector structure (with secrets already turned into fields) comes from the dev draft of the same customer.
- The five SPARS routes come from erp-common; `routeOverrides` carries the customer's order map, ASN / differential schedule
  and whether fetchCancellations is used; `excludeRoutes` (new) drops a block route the marketplace does not use.
- Routes that are only at the client were built from the client connector rows (structure only, no secrets):
  Walmart 78 Get Cancelled Orders (Walmart API connector cloned with Url `orders`), Walmart 79 Send Cancellations to ERP
  (`Sp_GetWalmartOrdersToCancelInERP`, SPARS `Cancel_Order`), Shopify 81 Sync Products (same connectors as the upload, like at the client).
- Validator: a marketplace template may not have a connector that no route uses.

Dev change: `RouteTypes` row 81 `ShopifyProductSync` added on dev (as `ShopifyScripts/2026-11-24_Product-Sync/PS_02` did at the
client; dev's procedure already had the branch). Dev still lacks RouteTypes 73, 75, 76 (not used by any template).

Tests: 33 (194 in total, all PASS); golden unchanged.

## Stage 5 - P4-01 provisioning registry (2026-11-30)

- `OB_08_Provisioning_Registry.sql`: ProvisionedCustomers (ERP id unique, template key + version, mode Provisioned / Adopted,
  prefix, label), ProvisionedObjects (template item key -> table + Id, origin Created / Adopted, content hash; item key unique
  per customer), ProvisioningRuns (action, result, summary, plan with secrets masked, error, user). On dev, empty.
- `eSyncMate.Processor/Provisioning/ProvisioningRegistry.cs`: reads / writes the registry. Customer and object writes take the
  caller's connection + transaction (they commit or roll back with the apply); the run log uses its own connection so a failed
  apply keeps its run row. `Hash()` = SHA-256 of the canonical JSON (property order ignored) for "No change" detection.
- Tests: 8 (202 in total, all PASS); golden unchanged.

## Stage 5 - P4-02 plan (2026-11-30)

`ProvisioningPlanner.Plan(request)` (`eSyncMate.Processor/Provisioning/ProvisioningPlanner.cs`, models in `ProvisioningModels.cs`)
lists every object of a new customer with Create / Update / No change / Conflict. Reads only.

- Request: template key, ERP id, marketplace label (first part of every name), optional customer name / prefix / marketplace
  text, field values (secrets included), warehouses (WHSID -> ship node), optional routes, start / end date.
- Checks (errors stop the apply): template valid against the database; ERP id `^[A-Z][A-Z0-9]{2,19}$`; label given; every
  required field, its format (pattern, url, number, bool, select); unknown values; warehouses (minimum, an `ATS_<WHSID>` column in
  SCSInventoryFeed, no duplicates, ship-node pattern); optional routes exist; names fit their columns and are unique; a new Amazon
  customer needs CustomerSettings (OB_06).
- Objects: customer, partner group(s), connectors, routes, flows + flow rows, ship nodes, customer settings.
- Action: in the registry for this customer -> No change / Update by content hash (row gone -> Create); not in the registry but
  the name / key exists -> Conflict (to be adopted, P4-05); else Create. A plan with an error or a Conflict cannot be applied.
- SPARS and database connectors are copied from platform connectors: ApplicationSettings `Onboarding.PlatformSparsConnectorId` /
  `Onboarding.PlatformDbConnectorId`, else the most used fitting connector (a warning names it). Only the connection is copied.
- Secrets: in the payload only. The plan shown / logged has `{{secret:<name>}}` - masked by value AND by property / header name
  (the SPARS consumer key on dev is 3 characters). The hash leaves secrets out (a new key is not a change); a final check refuses
  the plan if a secret value would appear in it.

Found and fixed while testing the plan with all eight templates:
- Connector and route names of Lowe's, Michaels, Target and Knot were fixed text ("LOWES WHSW Inventory Get Data",
  "LOWES - Upload Warehouse-Wise Inventory"): a second customer would collide with the first. The generator now puts
  `{{marketplaceLabel}}` in front of every connector name and as the first part of every route name; the validator refuses a
  fixed connector / route name in a marketplace template.
- The generator's flow order changed between runs (Python set order): now fixed (SequenceNo, then flow id).

Tests: 32 (234 in total, all PASS); every template plans a new customer with only Create; golden unchanged.

## Stage 5 - P4-03 apply (2026-12-01)

`ProvisioningApplier.Apply(request, userNo)` (`eSyncMate.Processor/Provisioning/ProvisioningApplier.cs`):

- Plans first; a plan with errors or a Conflict is not applied (run logged as Failed / Conflict).
- ONE transaction for everything + application lock `eSyncMate.Onboarding` (two applies wait for each other). Ids of the tables
  without IDENTITY (Customers, PartnerGroups, Connectors, Routes) = MAX(Id) + 1 under that lock.
- Connectors saved encrypted (`ENC:`). Routes, flows and flow rows In-Active, no JobID, no Hangfire call. Registry rows
  (customer + one per object with its content hash) in the same transaction.
- Update (re-apply): never changes Status, schedule, dates or JobID; a blank secret keeps the stored value (MergeConnectorData).
- Any failure rolls back everything; the run log keeps it.

Tested on dev (test customers ZZKNOT01..03, removed afterwards; dev holds no test rows):
a failure after 12 objects leaves nothing; a new Knot customer = 36 objects, 8 routes In-Active and all visible in VW_Routes,
3 flows / 8 flow rows In-Active, ship node, every connector encrypted with the key inside; run log without the secret; plan
again = 36 No change; apply again writes nothing; two applies at the same time both succeed with different ids; the existing
KNO8068 is refused as Conflict. Test runner: `-- only Apply` runs one test group (the full run is heavy on memory).

## Stage 5 - P4-04 re-apply (2026-12-01)

`ProvisioningApplier.ReApply(request, userNo)`: for a customer under onboarding only (else refused and logged).

- A secret field left blank keeps the stored value: the planner puts a keep marker in the payload (masked like the secret, so
  the hash does not change); the applier replaces it with the stored value at the same place - inside Headers / Parmeters the
  pair is matched by Name. A NEW connector (added by a newer template version) must get its secrets: refused otherwise.
- A secret that IS given and differs from the stored one makes that connector an Update ("new value for <field>"), although
  the hash leaves secrets out.
- Never changed on Update: route Status, schedule, dates, JobID; flow row Status and schedule; flow Status.
- Registry: customer and changed objects get the new template version.

Tested on dev with a real upgrade (ZZKNOT01, removed afterwards): 1.0.0 applied; route activated by hand (Active, JobID,
every 7) like the Flows screen does; version 1.1.0 (other connector URL, route group and schedule) planned and applied WITHOUT
the secret: exactly 3 Updates (connector, route, flow row), the key kept, URL and group new, Status / JobID / every 7 / flow
Active unchanged, registry 1.1.0, plan again all No change; a new key B -> the 4 connectors holding it Update, key B stored;
version 1.2.0 adding a connector -> refused without the secret, with it only 3 Creates; another template / a customer not under
onboarding refused; a new customer still must give its secrets. 23 tests.

Found by these tests and fixed: the secret comparison used the JSON path from the payload ("Data.ConsumerSecret") instead
of the connector data, so every SPARS / database connector looked changed; the keep-marker search looked at JSON text, where
its control character is escaped, so a new connector without its secret was not refused.

Test runner: `-- demo create` / `-- demo remove` make / remove ZZKNOT01 to look at in the browser.

### P4-04 continued: edits outside onboarding, restore, browser check (2026-12-01)

- The plan now compares the real rows with the template: per object `changedOutside` lists the fields edited outside
  onboarding (connectors: every non-secret field incl. name, headers / parameters without their values; routes: name, type,
  connectors, map, group, partner group - never Status / schedule / job), plus a warning. Such edits are left as they are,
  unless the request sets `restoreChangedOutside` (re-apply only): then those rows are Update "restore the template values".
- The applier's connector update no longer uses `EncryptionHelper.MergeConnectorData`: the template's values win, also an
  EMPTY one; properties the template does not set are kept; secrets left blank are kept through their keep markers.
- Browser check on dev (demo customer ZZDEMO01, removed afterwards): Customers, Routes (8 In-Active routes, the route dialog
  resolves parties, connectors and partner group) and Connectors screens show it; the connector dialog decrypts the
  onboarding-encrypted data (proof the API uses the same key); a URL changed in the dialog is stored encrypted with the key
  untouched; the plan reported "changed outside: Url"; `demo restore` (re-apply with restore) put the template URL back; the
  dialog shows the restored connector.
- Test runner commands (dev only): `demo create | restore | remove` (ZZDEMO01 - never used by the tests), `plan-demo`,
  `connector-check <id> [<expected secret>]` (stored encrypted?, plain fields, secrets as EMPTY / set / = expected - never
  a value).
- Tests: 9 more in the re-apply group (32); Registry / Plan / Apply / Re-apply 90 PASS; golden unchanged.

Found on the existing Setup screen (NOT changed here - for the lead):
1. The Edit Connector dialog shows header and parameter VALUES in clear text (the API masks only top-level fields such as
   ConsumerSecret). On the Mirakl connectors (Lowe's, Knot, Macy's, Michaels) that is the API key, visible to every user
   with the Setup menu.
2. The Edit Connector dialog cannot empty Url, BaseUrl, Host, Command, AuthType or Username: `MergeConnectorData` treats a
   blank value of these "sensitive" fields as "keep the stored value", so the screen says "updated" and keeps the old value.

Lesson from this step: the API locks the build output - stop it before a build, and run nothing unless the build said
"Build succeeded" (a failed build once ran the old test program, whose tests removed the first demo customer; nothing else
was touched, dev was clean afterwards).

## Stage 5 - P4-05 adopt (2026-12-01)

`ProvisioningApplier.Adopt(request, userNo)` / `ProvisioningPlanner.Plan(request, adopt: true)`: takes an EXISTING customer
(made by hand) under its template. Nothing is deleted, nothing that exists is changed.

- Matching (names of old customers differ from the template, so not by name): routes by route type (two of one type =
  ambiguous unless one has the template name); connectors through the matched routes (a connector no route uses yet: by name,
  when no route of another customer uses it); flows by title, else the flow holding most of its matched routes; flow rows by
  flow + route; customer, partner groups, ship nodes, settings by key.
- Result per object: **Matched** (recorded in the registry, Origin Adopted, not changed), **Create** (missing: created
  In-Active), **Conflict** (ambiguous: the adopt is refused). Rows the template does not have are listed as **Extra** and left.
- Optional routes are taken when the customer has a route of that type. No field is needed for rows that exist; a row that
  must be created and needs a secret is refused. Warehouse rules only warn (the customer works as it is); without warehouses
  given, the customer's own ship-node rows are adopted.
- After the adopt a normal plan shows No change; the old names show as "changed outside onboarding" (re-apply leaves them,
  `restoreChangedOutside` would rename them to the template names).
- New template option `warehouses.specialIds`: ids valid without an ATS column - Amazon `DEFAULT` (the default location,
  AmazonUploadWarehouseWiseInventoryRoute), set by the generator for the amazon template.

Adopt plans of all 11 customers on dev (read only) - all without conflict:

| Customer | Matched | Create | Extra (left as they are) |
|---|---|---|---|
| AMA1005 | 53 | 0 | route 87 Upload Inventory (In-Active) |
| AMA1006 | 42 | 11 (its 3 flows + 8 flow rows: no flows on dev) | - |
| WAL4001MP / CA | 48 / 35 | 5 each (routes 78 / 79 + flow rows + eSyncMate partner group: client-only on dev) | route 42 / 132 Fetch Cancellations (In-Active) |
| TAR6266P / AH | 94 each | 1 flow row each | route 24 / 63 Upload Inventory (In-Active) |
| LOW2221MP | 65 | 0 | routes 77, 78, 84 (In-Active) |
| MAC0149M | 40 | 0 | route 46 Bulk Item Prices (In-Active) |
| KNO8068 | 50 | 0 | route 94 Upload Inventory (In-Active) |
| MIC1300MP | 34 | 0 | - |
| WKE1000 | 50 | 2 (route 81 Sync Products + flow row: client-only on dev) | - |

Tested on dev with a legacy-style customer (ZZKNOT01 made from the template, registry dropped, a route and its connector
renamed, the route Active with a job, one route deleted, an extra route added; removed afterwards): two routes of one type ->
refused; adopt: renamed rows Matched and NOT changed (names, Active, job, key), the deleted route created In-Active on the
existing connector, the extra route untouched and not recorded, registry Adopted / origins Adopted + Created; plan afterwards
all No change with the names reported; adopt again / unknown customer refused. Runner: `-- adopt-plan <ERP> <template> <label> [detail]`.
Tests: 28; registry / plan / apply / re-apply / adopt 118 PASS; template groups PASS; golden unchanged; dev has no test rows.

## Stage 5 - P4-06 connection checks (2026-12-01)

`ProvisioningChecker.CheckAsync(erp, userNo)` (`eSyncMate.Processor/Provisioning/ProvisioningChecker.cs`): for a customer under
onboarding, with ITS stored connectors (from the registry); the template's probes plus an SQL check:

| Check | Request (reads only) | Passes when |
|---|---|---|
| miraklAccount (Lowe's, Knot, Macy's, Michaels) | GET `{BaseUrl}/api/account`, the connector's Authorization header | the shop comes back (name, id) |
| walmartToken | POST `{BaseUrl}token`, Basic client id/secret, WM_SVC.NAME, WM_MARKET, grant_type=client_credentials (as WalmartConnector) | a token |
| amazonLwa | POST the LWA endpoint, refresh token (TokenSecret), client id/secret, application id (Realm) (as AmazonConnector) | a token |
| shopifyShop | POST `{BaseUrl}graphql.json` `{ shop { name } }` with the token ShopifyConnector gives | the shop |
| targetSeller | GET `{BaseUrl}orders?per_page=1` with the connector headers | HTTP 200 |
| sparsInventory | SPARS token (as SCSConnector), then page 1 of the customer's full inventory feed (as the route; nothing acknowledged) | Success; **Code 407 = "not configured in SPARS"** (SPARS must set up the customer's items) |
| sql | the database of the SQL connectors opens; every procedure the connectors call exists | both |

Results show what was found or the HTTP answer (200 characters), with every key / token / password masked; the run is logged
(`Check`, Success only when all pass). Nothing is changed anywhere.

Tested WITHOUT any real call (17 requests, all answered by a fake HTTP handler; Amazon endpoint and Shopify token replaced):
test customers for Knot, Walmart, Amazon, Shopify and Target made on dev (removed afterwards); each request checked (URL,
method, auth headers, body); Mirakl 200 / 401 (key masked in the answer); SPARS 407 and a feed with pages; Walmart token;
Amazon invalid_grant; Shopify shop; Target 200; results and run log free of secrets. 32 tests.

Found on dev by the SQL check: the database connectors onboarding copies (from the most used SQL connector, 23) hold the OLD dev
connection string (the dev password was changed later), so they do not open on dev. Set ApplicationSettings
`Onboarding.PlatformDbConnectorId` to a connector with the right connection, or update connector 23 on dev; at the client the
copied connection is the live one.

Note: in one test run the recorded SPARS token URL (it carries the SPARS key, as SPARS requires) was printed in the developer's
own test output; the request went to the fake handler only, nothing was sent or stored. The test now prints paths only.

## Stage 5 - P4-07 Developer role (2026-12-01)

- Not a row of Roles (a user has ONE role there, and the Role / User screens and APIs change it): table `DeveloperUsers`,
  changed only by `OB_09_Developer_Grant.sql`. A developer = listed AND Active.
- `DeveloperAccess.IsDeveloper` (database, 30-second cache) and `[DeveloperOnly]` filter for the onboarding API (P4-08):
  401 without a signed-in user, 403 for everyone else (also SuperAdmin / Admin). It asks the database, so a removed developer
  is refused with the same token.
- Login: claim `isDeveloper` (for the Onboarding menu, P5); a problem reading it never stops a login.
- `api/User/deleteUser` refuses a developer ("remove the role first"); the role / user APIs never see the table.
- Tests (17, two test users, removed afterwards): grant script dry run / grant by e-mail / again / In-Active / unknown,
  a listed but In-Active user is no developer, filter 200 / 403 / 401, deleteUser refused then allowed after REMOVE, token
  claim true / false (real token builder, test signing key). Browser: the app still signs in and loads data with the new API
  (the token itself is not readable from the browser tool - by design).
- To use onboarding on dev later: grant yourself with OB_09_Developer_Grant.sql (@User = your login, @Action = 'GRANT').

## Stage 5 - P4-08 onboarding API (2026-12-01) - Stage 5 (M1) complete on dev

`eSyncMate.Processor/Controllers/OnboardingController.cs` - `api/onboarding`, all POST, `[Authorize]` + `[DeveloperOnly]`:

| Call | Body | Does |
|---|---|---|
| `templates` | - | the 8 templates: fields (secret fields without default), warehouses, routes, flows, checks |
| `plan` | `{ request, adopt }` | the plan (logged as Plan) |
| `apply` / `reapply` / `adopt` | the request | P4-03 / P4-04 / P4-05 |
| `check` | `{ erpCustomerId }` | P4-06 connection checks |
| `testRun` | `{ erpCustomerId, routeItemKey or routeId }` | one route of THIS customer once, also In-Active (RouteEngine.ExecuteTestRunWithNotification via Hangfire; bell notification) |
| `activate` / `deactivate` | `{ erpCustomerId, flowItemKey (empty = all), force }` | the customer's flows On / Off - activation needs a passed `check` unless `force` (logged) |
| `customers` / `customer` / `runs` | - / `{ erpCustomerId }` | registry list; objects with their rows (no connector data); run log |

- Activation reuses the Flows screen's code: `FlowsController.UpdateFlow`'s body moved UNCHANGED into `FlowsManager.UpdateFlow`
  (107 of 107 lines compared, only user id / logger / config passed in); the controller calls it. Success = code 100
  (OperationCompleted), as the Flows screen checks.
- Tests (24): the full flow through the controller on dev with Hangfire IN-MEMORY storage (no server - no job ever runs) and the
  fake network for checks: templates, plan, apply, customers, customer, activate refused before a check, check, activate (8
  recurring jobs, routes Active with JobID, FlowHistory), the Flows screen's updateFlow on the moved code, deactivate (no job
  left), test run queued (route stays In-Active), another customer's route refused, re-apply, adopt refused, every action in
  the run log without the key. 7 onboarding groups 156 PASS; golden unchanged.
- Browser (demo customer ZZDEMO01, removed afterwards): Flows screen lists its 3 onboarded flows, the edit dialog shows the 4
  routes with the template schedules, saving a description (In-Active) works through the moved code - routes stay In-Active
  without job.
- To use the API on dev: grant the Developer role (OB_09_Developer_Grant.sql). On dev, set ApplicationSettings
  `Onboarding.PlatformDbConnectorId` (the copied DB connection of connector 23 has the old dev password; a re-apply copies it).

## Stage 6 - P5-01 Onboarding page, service, guard, menu (2026-12-01)

UI (Angular 16, standalone components like the other screens):
- `services/onboarding.service.ts` - every `api/onboarding` call (POST).
- `guards/developer.guard.ts` - signed in, no forced password change, token claim `isDeveloper`; else to the dashboard. The
  normal AuthorizationGuard (menu permissions) does not apply: the role is not a menu permission. The API decides anyway.
- `ApiService.isDeveloper()`; `ApiService.getUserMenus()` adds **Setup > Onboarding** for a developer (every menu - top menu,
  side menu, search - reads it); not a row of Menus / RoleMenus. The permission middleware does not touch `api/onboarding`
  (no menu has that prefix), so `[DeveloperOnly]` alone decides.
- `onboarding/onboarding.component` (route `edi/onboarding`): customers under onboarding (template, version, mode, objects,
  last action / result / date) and the 8 templates (routes, flows, values). New customer / adopt / customer page come with P5-02..04.
- Texts in `assets/translations/en.json` / `es.json` (nav.onboarding, module.onboarding, onboarding.*), added as text (the files
  have duplicate keys; rewriting them as JSON would move lines).

Browser on dev: before the grant no Onboarding menu and `/edi/onboarding` goes to the dashboard; user Majid granted the
Developer role on dev (OB_09_Developer_Grant.sql, dry run first; STAYS granted for the next steps - remove with @Action = 'REMOVE');
after a new sign-in Setup > Onboarding shows; the page lists the templates and a demo customer (removed afterwards). Type check
(`tsc -p tsconfig.app.json --noEmit`) clean.

## Stage 6 - P5-02 new customer wizard (2026-12-01)

`onboarding/onboarding-wizard` (route `edi/onboarding/new`, DeveloperGuard; "New customer" button and template cards on the list):
1 Marketplace (template; `?template=` preselects and goes to step 2) - 2 Customer (ERP id upper-cased, label, optional name /
marketplace text) - 3 Credentials (built from the template fields: text / url / number / select / bool / secret with show-hide;
patterns from the template) - 4 Warehouses (WHSID -> ship node rows, minimum, no duplicates, upper-cased) - 5 Modules (required
routes fixed, optional ones to tick; names and schedules previewed) - 6 Review (= `plan`: counts, errors, warnings, every object;
conflicts first; Create only when it can be applied) - 7 Create (= `apply`; keys cleared from the form afterwards and when the
page closes).

Checked in the browser on dev: a Knot customer (ZZDEMO01, fake key) through all 7 steps - empty key blocked, `l21` -> L21,
05:40 full feed time, review 37 Create, created; database: 37 rows, 8 routes In-Active without job, every connector encrypted,
the key stored is the one typed, full feed route Daily 05:40; removed afterwards. The existing KNO8068: review 11 Create /
25 Conflict, "Cannot be created", Next disabled (only a plan was made).

Fixed after the first browser run: a preselected template stayed on step 1; disabled buttons looked enabled; "New customer"
button not styled; module "Asn" -> "ASN"; the long plan table pushed the buttons off screen (now scrolls); the Credentials step
lost its tick after the keys were cleared.
Also: the plan's payload is ignored by BOTH serializers now (`[JsonIgnore]` Newtonsoft + System.Text.Json); new test: the plan
serialized with the API's MVC Newtonsoft settings and with System.Text.Json holds no payload and no key.


## Stage 6 - P5-03 customer page (2026-12-01)

`onboarding/onboarding-customer` (route `edi/onboarding/customer/:erp`, DeveloperGuard; rows on the list page open it):
- header from the registry (label, template + version, mode Provisioned / Adopted, objects) - `customer` now returns it as `Customer`;
- **Check connections** - one line per check (ok / failed + detail, secrets masked);
- **Re-apply template** - plan first (sends only template / id / label: the API keeps the customer's own warehouses and the
  optional routes it has), then Apply; "Also restore fields changed on the Setup screens" re-plans with `restoreChangedOutside`;
  Apply only when the plan has a Create / Update (changed-outside fields on No change rows are only shown);
- **Flows and routes** - each flow with its routes (schedule, status, job); Activate / Deactivate per flow and all; an activation
  refused for a failed check offers "Activate anyway (logged)" in the page (no browser dialog); **Test run** per route;
- **Objects owned by onboarding** (type, name #id, status, origin, template version, row still there) and **History** (runs).

Planner: a re-apply with no optional routes given keeps the optional routes the customer already has (before: they were planned
away). Test `CustomerPage`: Shopify ZZPAGESHOP with one optional route + warehouse -> bare plan all No change, keeps both, adds none.

**Safe demo** (`demo create`): every REST connector of ZZDEMO01 is pointed at `http://localhost:59999/` right after it is made, so
checks, test runs and activated routes of the demo can never call SPARS or a marketplace (dev holds production keys).
`demo remove` also deletes what test runs / activations leave (RouteLog, RouteData, Notifications, FlowHistory, batch rows).

Checked in the browser on dev (ZZDEMO01): checks 0/3 (localhost refused, SQL login - known dev connector 23); Activate refused ->
Activate anyway -> flow + 4 routes Active with jobs -> Deactivate -> In-Active, 0 recurring jobs left in Hangfire; test run ->
notification "Test run completed", route stays In-Active; re-apply plan 36 No change with BaseUrl "changed outside" on the 8
pointed connectors, Apply disabled; with restore 8 Update, Apply enabled (not applied); history lists every step. Removed after:
0 ZZ rows, 0 logs / notifications / recurring jobs.

**Bug found and fixed (core, not onboarding): `DBConnector.OpenConnection` called itself on every SqlException without a limit**
(the limit was commented out). A wrong / rotated DB password in a connector made the RouteWorker recurse until a stack overflow:
the process hung for minutes, the route logged nothing, the test-run notification stayed RUNNING. Now: 3 retries, then the
SqlException is thrown and the route logs "Login failed ..." (worker done in ~1 s). Affects every route at the client after the
next release - only in the failure case.

Other fixes: Customer object had no name in the objects list; Developer test expected an empty DeveloperUsers table (a real
developer is granted on dev now) - it checks only its own test users.

## Stage 6 - P5-04 adopt view + help guide (2026-12-01) - Stage 6 complete on dev

`onboarding/onboarding-adopt` (route `edi/onboarding/adopt`, `?erp=` preselects; "Adopt existing customer" on the list):
customers NOT under onboarding that have routes (new API `adoptCandidates`: routes active / all, flows, suggested template
by `marketplaceCode` = `Customers.MarketplaceCode`, suggested label = most used "[Label] - ..." prefix of its route names) ->
template + label -> **Make adopt plan** (counts Matched / Create / Conflict, Extra list, errors, warnings, every item with the
existing row and what differs from the template) -> tick "I reviewed the plan" -> **Adopt** -> opens the customer page.

`onboarding/onboarding-help-dialog`: Help Guide (style and download of the other help dialogs): how it works, the screens, new
customer steps, what the plan shows (Create / Update / No change / Matched / Conflict / Extra), customer page actions, adopt,
safety rules. Help button on the list, customer and adopt pages.

Checked in the browser on dev: candidates (11, templates suggested correctly); KNO8068 plan only: 50 Matched, 1 Extra (route 94
"Knot - Upload Inventory" not in the template), can be adopted, differences listed (not adopted). Adoption for real on the safe
demo (ZZDEMO01 made, then its registry rows deleted so it looks hand-made): 36 Matched -> Adopt -> customer page, mode Adopted;
database: 36 objects origin Adopted, 0 routes Active, connector 251 unchanged (BaseUrl still localhost). Removed after: dev clean.
Fixed in the browser: help step labels ran into their text. Test: `adopt candidates` in OnboardingApi.

## Stage 7 - P6 adoption: dev rehearsal + client runbook (2026-12-01)

The client part (adopt in quiet windows, 48 h watch per customer) is done by the user: `Stage7_Adoption_Runbook.md`.
Dev rehearsal of all 11 customers on dev (MOR4778 is not on dev): adopt -> existing rows byte-identical -> re-apply plan all
No change -> golden compare (normal + legacy) NO DIFFERENCES -> rollback with OB_10 -> every row exactly as before (twice).
Command: `adopt-rehearsal adopt | revert` (snapshots in `eSyncMate.Processor.Tests/bin/adopt-rehearsal`); also
`reapply-plan <ERP> <template> <label>` and `adopt-rehearsal snapshot <ERP> <file>`.

Found by the rehearsal and fixed:
1. **Re-apply of an adopted customer would have overwritten its own values**: every SPARS / ERP connector got an Update "new value
   for platform.db.ConnectionString" (the platform connector's connection string instead of the customer's), Macy's / Michaels
   got errors (shop_id required, warehouses) and Parmeters overwritten. Rule now: for an ADOPTED customer (adopt and every later
   re-apply) what is not given means "keep what the row has" - template fields and the values copied from the platform
   connectors become keep markers (shown as `{{secret:keep:platform.db.ConnectionString}}`); warehouse rules only warn. Rows
   to CREATE get the real platform values. Provisioned customers are unchanged.
2. **Re-apply conflict on Lowe's** (`route.lowesPriceImport`: the template name is carried by the customer's extra route 78):
   an item whose recorded content is unchanged is now No change before any name check - nothing is written, the name does not matter.
3. **Adopt-created flow rows of LIVE routes were In-Active** (AMA1006: 3 flows / 8 rows for routes that are live at the client).
   Saving such a flow on the Flows screen (Sp_LogAndUpdateRoute) would have switched the live routes off. Now a flow row the
   adopt creates for an existing route copies that route's status and schedule; a new flow holding an active route is Active.
   The route itself is never touched, nothing is scheduled. Test `AdoptLive` (Active route every 7 min -> row Active / 7 min,
   route byte-identical incl. ModifiedDate and job).
4. New script **OB_10_Adopt_Revert.sql** (rollback of one adopt; dry run default; refuses when a route the adopt made was
   switched on or a connector it made is used elsewhere); tested in `AdoptLive` and on all 11 customers.
5. The adopt result message no longer says "Routes and flows are In-Active" (adopt: existing rows recorded unchanged).

## Stage 8 - P7 hardening and handover (2026-12-01)

Documents: **`Provisioning_Guide.md`** (parts, template format and allowed values, validator rules, releasing a template
version, engine rules, adopt workflow, scripts, test commands) and **`Runbook_Onboard_New_Customer.md`** (SPARS and
marketplace prerequisites, wizard, checks, test runs in a safe order, activation, rollback, later changes). The Shopify
setup scripts are marked as replaced for new customers (`ShopifyScripts/README.md`).

New / fixed while writing them:
1. **OB_11_Provisioned_Customer_Remove.sql** - rollback of a NEW customer that never went live (dry run default; deletes
   everything onboarding created incl. test-run logs / feed batches; refuses with active routes / flows, orders, or a connector
   used by another customer; adopted customers go to OB_10). Test `RemoveProvisioned`. OB_10 / OB_11 also clean
   `AmazonWarehouseMap` when the table exists.
2. **Re-apply from the customer page failed for wizard customers of Amazon, Macy's and Target** ("is required" + Updates): the
   non-secret wizard values were not kept. Now in `ProvisionedCustomers.FieldValues` (OB_08: new column, added on an existing
   registry; Verify checks it) and used by a re-apply that does not give them. Test: every template, wizard customer -> bare
   re-apply = all No change (8 / 8).
3. **Plan made before the lock**: another onboarding action finishing in between could have been missed. The applier now plans
   again under the lock and writes nothing if anything differs ("make the plan again"). Test with a row made between plan and lock.
4. **Change keys / values** on the customer page (a re-apply with only the typed values; empty key = keep): browser-checked on the
   safe demo - new key -> plan 4 Update "new value for headerAuthorization" -> applied, 4 connectors hold it encrypted, URLs
   still localhost -> original key put back the same way; no key in any run log. Help guide has the card.
5. Re-apply message no longer says "Routes and flows are In-Active" (re-apply keeps status, schedule and jobs).
6. Safe demo: the marketplace url is localhost from the start (stored with the values, so a key change keeps it there).
7. Test clean-ups also delete WalmartShipNodes rows (one ZZ row was left on dev by an earlier run; removed).

Still open by the plan: remove the old SP_OrdersData customer branches and the fallback setting **after one stable release**
at the client (not before).

## Client release folder (2026-12-01)

`ClientRelease/` holds every database script the client runs, in order (Step00 pre-flight ... Step11 post-release check), with
`README.md` = the run sheet and `MANIFEST.md` (SHA-256 per file). It is BUILT, never edited: change the task-folder script,
then `python tools/build_release.py`; the test `ReleaseFolder` fails when a copy differs. Rehearsed on dev in release order.
Not released yet: go-live directly (no UAT) when the team decides.
