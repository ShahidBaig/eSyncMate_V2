# Work Session: Task 00011 - Customer Onboarding Engine
**Date**: 2026-11-30
**Status**: In Progress (plan under review, no implementation yet)

## Objective
eTaskage task #00011 "Customer Onboarding Engine" (internal id 2061, project 2, due 2026-12-04, estimate 20 h).
Analyse the lead's two documents and produce one final development plan for review. Implement only after the user approves.

## Tasks
- [x] Branch SF-00011 created from main (main = production)
- [x] Lead's documents read (report + dev plan, 26 Nov 2026)
- [x] Lead's code findings re-checked on SF-00011
- [x] Development plan published for review
- [ ] User / lead answer the five decisions
- [x] Stage 0: P2-03 Amazon token done; P0-00 needs no change (client already has the branches)
- [x] Stage 1: P0-00..P0-04 done (decision sheet waits for the lead's sign-off)
- [x] Stage 2 (P1-01..P1-05 database clean-up) done on dev; OB_01..OB_06 not at the client yet
- [x] Stage 3 (P2-01..P2-05 C# clean-up) done on dev
- [x] Stage 4 (P3 templates: schema, loader, validator, extractor, erp-common, 8 templates) done on dev

## Progress Log

### Step 1: Branch and sources
- **What was done**: `git checkout -b SF-00011 main` (main at 30f93d6 "- baseline", committed by the user today).
  Task read through the eTaskage MCP endpoint (http://192.168.1.47:91/mcp, X-Api-Key header, key given by the user in chat -
  not stored in the repo). The task description holds two artifact links: the analysis report (MJf8zMZ1yK5iSBvQjgqASj) and
  the dev plan (Nw2je2jsTPSBSuiUoW4p4q).
- **Issues**: appsettings.json points at the client DB, so devsql.sh refuses; no DB check was possible this session.

### Step 2: Code check of the lead's findings
- Confirmed: SP_OrdersData 8 customer branches (no AMA1006 / WAL4001MPCA / WKE1000 in the repo copy); Target keys in 8
  Managers files + 2 RouteTestApp files; Amazon marketplace/seller IDs at the lines named; static AmazonConnector.Token and
  WalmartConnector.Token; Michaels "WAL4001MP" bug (MichealGetOrderRoute.cs:151); Knot price route type
  (KnotBulkItemPricesRoute.cs:71); OrderFieldMappings seed DELETE (64_...sql:51); PermissionMiddleware fails open;
  MatStepperModule imported; route types 68-85 in CommonUtils.cs.
- Wider than the lead says: In-Active early return exists in TWO places - RouteEngine.cs:331 (in-process) and :83
  (ExecuteExternal, also calls RemoveRouteJob). The forced test run must cover both.
- Not in this repo: `.claude/docs` folder, `D:\eSoftage_Projects\scripts\eSyncmateScripts`, `eSyncMate.Data/Tasks/`.
- Secrets: client DB password and SPARS consumer secret are in tracked files (3 appsettings.json, CommonUtils.cs,
  RouteTestApp) and, since the "baseline" commit, again in the 8 Shopify setup scripts. Already in the repo before.

### Step 3: Development plan
- Published (private): https://claude.ai/artifact/RdUPrGsGwambwteHEFadSY
  Source file was in the session scratchpad (task00011-dev-plan.html).
- Nine stages: 0 urgent (P0-00, P2-03), 1 discovery (P0 + RouteExecutionLog table at the client), 2 DB clean-up (P1),
  3 C# clean-up (P2), 4 templates (P3), 5 engine + API (P4), 6 screen (P5), 7 adopt (P6), 8 handover (P7).
- Five decisions for the user / lead: scope (20 h vs 53 dev-days), single branch SF-00011 vs per-sub-task branches,
  DB access + production copy for the golden baseline, script style (OB_NN + dry run / verify / revert), secrets in the repo.

### Step 4: Dev connections and task folder
- **Files changed (local only, never commit)**: RouteWorker / AlertWorker / RouteTestApp `appsettings.json` pointed at the dev DB
  (the user had already switched Processor `appsettings.json` and `CommonUtils.cs`). devsql.sh works again.
- **Task folder (user's decision)**: `eSyncMate.Data/Tables/Task00011-Customer-Onboarding/` holds the plan document
  (`Task00011_Development_Plan.html`, standalone copy of the artifact), `README.md` and, later, all scripts of the task
  (lead's names `OB_NN_*.sql` + `_Verify` + `_Revert`). This replaces the lead's `eSyncMate.Data/Tasks/OB/`.
- Plan artifact updated to version 2 with the folder decision.

### Step 5: Stage 0 - P2-03 Amazon token per customer, marketplace / seller id from the connector
- **Approved**: the user reviewed the plan and told me to implement, run SQL on the DBs, verify each step in the browser,
  then commit + push and go to the next step.
- **Files changed**: `Connections/AmazonConnector.cs` (token cache per client id + refresh token, `GetMarketplaceId`,
  `GetSellerId`, `IsSettingParameter`; static `Token` field removed), `Connections/RestConnector.cs` (uses the returned
  token; does not send the two setting parameters as query parameters), `Managers/AmazonGetOrdersRoute.cs`,
  `AmazonASNShipmentNotificationRoute.cs`, `AmazonUploadInventoryRoute.cs`, `AmazonUploadWarehouseWiseInventoryRoute.cs`.
- **Behaviour without the parameters**: unchanged (US marketplace; seller id = former literal / Sp_GetAmazonSellerId).
- **New**: `eSyncMate.Processor.Tests` (console test runner, not in the solution). `dotnet run -c Release --project
  eSyncMate.Processor.Tests` -> 14 checks PASS (fake Amazon server on localhost:5199; 40 parallel calls, 2 customers).
- **Builds**: Processor and RouteWorker Release build succeeded.
- **Browser (localhost:5015, user majid, API from the new build on :5000)**: login, Dashboard, Routes and Connectors
  screens load. No Amazon route was run (dev connectors hold real Amazon credentials).
- **Note**: the two upload-inventory routes have their own `GetToken` (no shared field) and were not changed there.

### Step 6: Stage 0 - P0-00 ASN branches: nothing to do
- Dev DB lacked branches for AMA1006 / WAL4001MPCA; I wrote + tested apply / verify / revert scripts on dev.
- The user then scripted the CLIENT procedure: it already has both branches. The user ran the client copy on dev
  ("sp must be same as the client DB"), so my patch is gone and the three scripts were deleted (not needed anywhere).
- Client copy saved as `eSyncMate.Data/Tables/Task00011-Customer-Onboarding/live/SP_OrdersData_client_2026-11-30.sql`.
- Findings for P1-02 (in the task README): `@p_OrderId` single order re-transmit only in the WKE1000 branch at the client;
  WAL4001MP runs the Target branch too (two result sets). Old dev definition kept in dev table ZDB_OB_P000_SP_OrdersData.
- **Rule from the user**: dev procedures must equal the client's; get the client copy before changing one.

### Step 7: Stage 1 - P0-01 live configuration export script
- **File**: `eSyncMate.Data/Tables/Task00011-Customer-Onboarding/OB_00_Export_Live_Config.sql` (read only, `@ErpCustomerID`
  optional). Nine result grids; no secret column is selected, header names only, secret-looking parameter values masked,
  encrypted connectors shown as ENCRYPTED.
- **Tested on dev**: no errors; 12 customers, 131 routes, 199 connector rows, 109 flow rows; secret scan of the output = 0.
- **Seen on dev**: 190 of 235 connectors are encrypted (their details need the C# extractor, P3-02); AMA1000 has no routes
  and no feed tables; table `AmazonWarehouseMap` does not exist on dev; Target customers use the Target (ELSE) ASN branch.
- **Open**: the user runs it at the client and gives me the grids (dev is only a copy of the structure, not of the setup).

### Step 8: Stage 1 - P0-02 client definitions into the repo and onto dev
- The user scripted 8 more live objects at the client into `eSyncMate.Data/Tables/Task00011-Customer-Onboarding/live/`
  (no USE statement, no secrets) and asked me to run them on dev.
- **Dev DB**: backup of the 8 dev definitions into `ZDB_OB_P002_DevDefinitions`; created empty `SCSInventoryFeedData_AMA1000`
  (the client view needs it); ran the 8 scripts through devsql.sh; compared again: all equal to the client (the two
  cleanup SPs differ only in a long-dash character inside PRINT messages).
- **Differences found** (dev was behind the client): seller ids of MOR4778 / AMA1006, WKE1000 in both cleanup lists,
  ShopifyProductSync branch in Sp_SCS_GetProductCatalog, AMA1000 table in the feed view.
- Checks: `EXEC Sp_GetAmazonSellerId 'AMA1006'` returns its seller id; the view returns rows.
- **Still open for P0-02**: the repo copies under `eSyncMate.Data/Procedures` / `Views` are not yet replaced by the live
  versions (decide with the user: overwrite them or keep `live/` as the reference).

### Step 9: Stage 1 - P0-01 client export received, P0-02 repo copies replaced, P0-03 decision sheet
- **P0-02**: the user said "overwrite the repo copies with client versions". Replaced `Procedures/SP_OrdersData.sql`,
  `Sp_ProductPrices.sql`, `Sp_ProductPricesFileHeaderColumn.sql`, `Sp_SCS_GetProductCatalog.sql`,
  `Views/VW_AllSCSInventoryFeedData.sql`; new files `Procedures/Sp_GetAmazonSellerId.sql`, `Sp_GetOrderFieldMappings.sql`,
  `Sp_NightlyCleanup_DeleteCustomerFeedData.sql`, `Sp_NightlyCleanup_DeleteCustomerLogTables.sql` (CREATE OR ALTER + header).
  `Procedures/64_Create_OrderFieldMappings.sql` (table + seed + SP deployment script) was left as it is.
- **P0-01**: the user ran the export at the client and pasted the nine grids. Saved as TSV in
  `Task00011-Customer-Onboarding/live-config/` (git-ignored). 13 customers (client has MOR4778; customer Ids differ from dev).
- **P0-03**: `P0-03_Decision_Sheet.md` written from the grids. Main points: Walmart live inventory is type 27 (not 75/76);
  Target 18 and 32 both live; Knot has no price / cancellation routes; Amazon has four order maps; AMA1006, WAL4001MPCA and
  WKE1000 have no OrderFieldMappings rows; AmazonWarehouseMap only for AMA1005; 187 of 235 connector rows encrypted.
- **Open**: lead's sign-off on the sheet; compare the four Amazon maps; P0-04 golden baseline (needs a production copy).

### Step 10: eTaskage comment + Stage 1 - P0-04 golden baseline
- **eTaskage**: progress comment posted on task #00011 (comment id 2875) with the plan link, what is done, the differences
  from the plan, the findings and the three decisions needed.
- **User's rule for the baseline**: dev may be refreshed from prod, but dev stays dev; never run anything that hits
  production; test on dev with mock data.
- **Files**: `eSyncMate.Processor.Tests/Golden.cs` (new), `Program.cs` (dispatch `golden capture|compare`),
  `eSyncMate.Processor.Tests/Golden/*.json` (13 baseline files).
- **How**: mock orders (ids from 99000000) for 13 customers inside a transaction, always rolled back; MOR4778 (not on dev)
  is inserted as a customer inside the same transaction. Outputs: SP_OrdersData ASN batch / single order B / single order C,
  order mode, Sp_GetOrderFieldMappings, Sp_GetAmazonSellerId.
- **Verified**: capture -> compare = NO DIFFERENCES; a changed value in a baseline file is reported as DIFFERENT; after the
  runs there are 0 mock orders / details / order data / customers on dev; the 14 Amazon token tests still pass.
- **Issues**: OrderData.Id is an identity on dev (insert without Id, OrderDataId masked in the baseline); Json.NET parsed
  date-like strings when reading the baseline (fixed with DateParseHandling.None); the running local API locked the build
  output (stopped it, PID 1884 - the local API is NOT running now).
- **Seen in the baseline**: single order calls return the whole batch for every customer except WKE1000 (the client's
  procedure ignores @p_OrderId there); WAL4001MP returns two result sets.

### Step 11: RouteExecutionLog step dropped; Stage 2 - P1-01 Marketplaces + Customers.MarketplaceCode
- **Correction**: my added step "create RouteExecutionLog at the client" was wrong - every call to RouteExecutionLogger
  (RouteEngine.cs, RouteWorker/Program.cs) is commented out, so the table would record nothing. Step dropped; plan artifact
  corrected (version 3). Run logging is decided with P2-04 (forced test run).
- **User**: "go with your recommendations ... go ahead" -> Stage 2 started on dev without waiting for the lead's sign-off.
- **SQL (task folder)**: `OB_01_Marketplaces.sql` + `_Verify` + `_Revert`. Table Marketplaces (Code, Name, ShipNodeTable,
  AsnShape, AutoApprovePrices, IsActive), 8 rows; column Customers.MarketplaceCode VARCHAR(30) NULL; backfill of 13 customers
  where empty. Dev: dry run, apply, verify, re-run (0 "will be"), revert, apply again. Dev has 12 customers with a code
  (MOR4778 does not exist on dev).
- **C#**: new `eSyncMate.DB/Entities/Marketplaces.cs` (GetCode, GetShipNodeTable; parameterised; returns null when the
  table / column is missing or the customer has no code); `ShipNodesController.DeriveSourceFromCustomer` uses it first and
  keeps the former "WALMART" text / WAL* rules as the fallback. The Customers entity / models were NOT changed (entity
  reads through VW_Customers; MarketplaceCode is written by the script now and by the provisioning engine later).
- **Tests**: 13 new checks in `eSyncMate.Processor.Tests` (27 in total, all PASS); `golden compare` = NO DIFFERENCES.
- **Browser (localhost:5015, new build)**: Warehouse Mapping screen loads; Add Ship Node for WAL4001MPCA / ZZT / TEST-OB-P101
  was saved into WalmartShipNodes with APIName WalmartAPI (checked in the DB); test row deleted afterwards.
- **Not done from the lead's P1-01**: MarketplaceCode on the customer models / Customers screen (deferred to P4/P5).
- The local API is running again on port 5000 (started for the browser check); stop it before the next build.

### Step 12: Stage 2 - P1-02 CarrierCodeMappings + SP_OrdersData ASN mode by marketplace
- **Design choice**: followed the lead (new table `CarrierCodeMappings`, marketplace rows + optional customer rows, columns
  VARCHAR and an explicit `MatchType` EQUALS / LIKE / DEFAULT so the comparison is the same as the old CASE). Found an
  existing hidden per-customer feature (`ShipCodeMappings`, `fn_ResolveShipCode`, ShipCodesController, hidden screen) and left
  it untouched; noted in the README for the lead.
- **Scripts** (task folder): `OB_02_CarrierCodeMappings.sql` (+Verify, +Revert), `OB_03_SP_OrdersData_ByMarketplace.sql`
  (+Verify, +Revert). OB_03 was generated from the client's live procedure (former chain kept verbatim inside
  `IF @l_UseLegacy = 1`); dry run uses SET NOEXEC ON so the procedure text is compiled but not executed.
- **Procedure**: shapes WALMART / MIRAKL_BASIC / KNOT / AMAZON+MICHAELS+SHOPIFY / TARGETPLUS (default, also for a customer
  without a code); carrier codes through `fn_ResolveCarrierCode`; `@p_OrderId` honoured in every shape; setting
  `OrdersDataLegacyAsn` or new optional parameter `@p_Legacy` selects the former branches.
- **Dev DB**: OB_02 and OB_03 applied (each: dry run, apply, verify, revert, apply again). Backups: `ZDB_OB_03_SP_OrdersData`.
- **Proof**: OB_02 verify = 216 combinations ALL EQUAL (binary compare with the old CASE). Golden: batch ASN output identical
  for all 13 customers; only differences = single order outputs (intended) and WAL4001MP result sets 2 -> 1 (intended).
  `golden compare legacy` (setting = 1) against the ORIGINAL client baseline = NO DIFFERENCES. New baseline captured;
  original kept in `Golden/legacy/`. Added mock customers ZZNEWAMZ (Amazon code only + one override row -> Amazon shape, OVR
  code) and ZZNOCODE (Target shape). OB_03 verify on real dev history (order status SHIPPED / ASNERROR): all SAME
  (AMA1005 184 rows, TAR6266P 46 + 33, MAC0149M 3, MIC1300MP 3, WAL4001MP 199 + the known second result set).
- **Tests**: 27 checks pass; golden compare + golden compare legacy = NO DIFFERENCES; nothing left on dev after the runs.
- **Browser**: API from the build on :5000, Orders screen loads. The ASN path itself cannot be shown in the browser without
  calling a live marketplace, so the proof is the golden compare and the verify script.
- **Not at the client yet**: OB_01, OB_02, OB_03 (user runs them, dry run first).

### Step 13: Stage 2 - P1-03 per-customer feed tables, feed view, nightly cleanup
- **Script**: `OB_04_CustomerFeedTables.sql` (+Verify, +Revert), generated from the client's cleanup procedures (their text kept,
  only the hard-coded `@Customers` VALUES list replaced by a SELECT from `fn_CustomerFeedTables()`).
- **Objects**: `fn_CustomerFeedTables()` = all customers (ids with letters / digits / _) UNION the data tables the view reads
  today (via sys.sql_expression_dependencies), so the view never loses a table and junk tables (`_Old`, `_NEW`, `_MOCKTEST`)
  are not picked up; `Sp_RebuildAllFeedDataView` (@p_Silent, @p_TablesInView OUTPUT); `Sp_EnsureCustomerFeedTables @p_CustomerID`
  (DDL of Shopify script 02; refuses ids with other characters and ids not in Customers).
- **Deviation from the lead's wording**: the view is built from customers' tables, not from every table named
  `SCSInventoryFeedData_%` (dev has five non-customer tables with that prefix).
- **Dev**: dry run (no "WILL BE" rows), apply, verify, revert, apply again. View rows 34342 before = after, 13 tables.
  Ensure tested for a new customer inside a rolled-back transaction (tables + 4 indexes created, view 14 tables, row visible
  through the view, bad ids refused with 51402 / 51403). Both cleanup procedures executed inside a transaction (13 data
  tables, 11 log tables processed, 0 failed) and rolled back: 34342 feed rows and 200025 log rows unchanged.
- **Issue fixed**: nested INSERT ... EXEC (error 8164) - the rebuild now returns its count through an OUTPUT parameter.
- **Tests**: 9 new checks (36 in total, all PASS); golden compare = NO DIFFERENCES. **Browser**: Inventory Feed Summary loads.
- Backups on dev: `ZDB_OB_04_Definitions`. Not at the client yet.

### Step 14: Stage 2 - P1-04 OrderFieldMappings marketplace defaults
- **Script**: `OB_05_OrderFieldMappings.sql` (+Verify, +Revert). Column `MarketplaceCode`, `CustomerID` NULL allowed, 21
  marketplace rows (values of script 64 per marketplace), `fn_OrderFieldMappingsFor(@p_CustomerID)`, new `Sp_GetOrderFieldMappings`.
- **C#**: `eSyncMate.DB/Entities/Orders.cs` - the order list query reads `dbo.fn_OrderFieldMappingsFor(P.ERPCustomerID)` when the
  function exists (`HasFieldMappingFunction`, positive result cached), former SQL otherwise.
- **Seed**: `eSyncMate.Data/Procedures/64_Create_OrderFieldMappings.sql` no longer deletes; inserts missing rows only.
- **Dev**: dry run (Plan 3: AMA1006 and WAL4001MPCA "CHANGES", all others unchanged), apply, verify (14 OK), revert, apply again.
  Revert first failed ("ALTER COLUMN CustomerID failed because one or more objects access this column") and rolled back; fixed by
  dropping / re-creating the index inside the revert. Code tested against the reverted DB too (old rule, tests skip cleanly).
- **Golden**: only `Sp_GetOrderFieldMappings` of AMA1006, WAL4001MPCA, ZZNEWAMZ changed (0 -> 3 rows); both baselines recaptured.
- **Tests**: 9 new checks (45 in total, all PASS). **Browser**: Orders screen, dev order 9900009 (WAL4001MPCA, had no mapping
  rows): the order dialog shows Ship Date 3/11/2025 = the payload value computed in SQL. Dialog closed without saving.
- Not at the client yet.

### Step 15: Stage 2 - P1-05 customer settings (Amazon seller id) and price auto-approve by marketplace
- **Finding**: the client's procedures differ from the lead's description. Sp_ProductPrices auto-approves four customers
  (MAC0149M, LOW2221MP, MIC1300MP, KNO8068); Sp_SCS_GetProductCatalog has no customer id / exclusion list. So: flag = 1 for
  MACYS, LOWES, MICHAELS, KNOT; no CustomerItemExclusions table.
- **Script**: `OB_06_CustomerSettings_PriceRule.sql` (+Verify, +Revert), generated from the client texts. `OB_01_Marketplaces.sql`
  seed corrected (three more flags).
- **Dev**: dry run (all customers "OK - same"), apply, verify (20 OK rows), revert, apply again. Revert failed once (comment with
  the word ALTER above the saved procedure; nothing changed) and was fixed to search backwards from the procedure name.
- **Tests**: 13 new checks (58 in total, all PASS): seller id from the setting / changed setting / fallback / new customer;
  Sp_ProductPrices former copy vs new on the same mock data for 7 cases; a new Knot customer is auto-approved by the flag.
  Golden compare + legacy = NO DIFFERENCES. **Browser**: Product Prices screen loads.
- **Stage 2 (P1-01..P1-05) complete on dev.** Nothing of OB_01..OB_06 is at the client.

### Step 16: Stage 3 - P2-01 Target credentials out of the code
- **Finding (dev, values masked)**: Target SEI connector 92 base URL `.../sellers/6802accd.../` with its own key / token;
  TAR6266P connector 31 `.../sellers/5d949496.../`. Hard-coded token in the code did not match either connector.
- **Files**: new `eSyncMate.DB/Entities/RouteLookup.cs`, `eSyncMate.Processor/Connections/TargetSellerApi.cs`; changed
  `SCSCancelOrderRoute.cs`, `ASNShipmentNotificationRoute.cs`; unused methods removed from Knot / Lowes / Macys / Micheal / Walmart
  ASN classes and SCSASNRoute; RouteTestApp `Program.cs` + `TargetPlusOAuthTest.cs` keys -> `<<SET_IN_PRODUCTION>>`.
- **Builds**: Processor, RouteWorker, RouteTestApp. **Tests**: 12 new (70 in total, all PASS): no key literal in the Processor
  source; fake Target server checks path / escaping / method / body / headers; dev: TAR6266PAH resolves to its own seller,
  MAC0149M and unknown customers to none.
- **Not done**: no live Target call (by rule). Key rotation is an ops action for the lead.

### Step 17: Stage 3 - P2-02 route lookup by customer + route type
- **Files**: `SCSGetOrdersRoute.cs`, `MichealGetOrderRoute.cs`, `WalmartGetOrdersRoute.cs`, `Controllers/OrdersController.cs`,
  `Controllers/CustomerProductCatalogController.cs`, `DownloadTargetItemsRoute.cs` (new public `BrandOf`).
- **Behaviour change (intended)**: ACKERROR re-process of a Michaels order now runs the Michaels retry (re-sends the order
  confirmation, same pattern as Walmart) instead of "No route configured".
- **Tests**: 12 new (82 in total, all PASS): brand parameter + fallback; Target routes by type = the former routes by name;
  Michaels route found; bulk price route by type = the two ApplicationSettings tags; ASN route type for all 12 dev customers =
  former SQL; SQL text in a customer id is a value; customer of order 9900009.
- **Builds**: Processor, RouteWorker. **Browser**: Orders screen loads on the new build. No re-process / price upload was clicked
  (they call live marketplaces).

### Step 18: Stage 3 - P2-04 test run of an In-Active route
- **Files**: `eSyncMate.Processor/Managers/RouteEngine.cs` (private `ExecuteExternal(id, testRun)` / `ExecuteInProcess(id, testRun)`,
  public `ExecuteTestRun`, `ExecuteTestRunWithNotification`), `eSyncMate.RouteWorker/Program.cs` (option `--testRun`).
- **Tests** (8 new, 90 in total, all PASS) on dev route 115 (Stale Lock Cleanup, In-Active): normal run does not run it; test run
  in process runs it and logs TEST RUN; Status / JobID / schedule unchanged; lock released (IsActive = 0); RouteWorker without
  `--testRun` skips, with `--testRun` runs; golden compare unchanged.
- First test attempt had two wrong checks (the normal path logs a Hangfire "JobStorage not initialized" message from
  RemoveRouteJob inside the test program; a released lock stays as a row with IsActive = 0). Fixed in the test, not the code.
- Browser: nothing to show yet (not on a screen until P4/P5). Proof is in the RouteLog rows of route 115.

### Step 19: Stage 3 - P2-05 small fixes (Stage 3 complete)
- **Files**: `KnotBulkItemPricesRoute.cs` (route type token), `eSyncMate.DB/Entities/SCSInventoryFeed.cs` (APIShipNode own rows only),
  `OB_07_AmazonWarehouseMap_Default.sql` + `_Revert` (task folder).
- **OB_07 test**: on dev the table does not exist, so the test created it inside a transaction (client DDL), applied (default
  dropped, insert without customer refused), applied again (nothing to do), reverted (default back), rolled back (dev unchanged).
- **Not fixed** (documented in the README): Walmart status route 76 reads a procedure branch that does not exist; bulk upload 75
  records the wrong route type name. Both In-Active; fix with the 75/76 decision.
- **Open check for the user at the client**: Amazon maps using TransAmazonWarehouseID (AmazonWarehouseMap has AMA1005 rows only).
- **Tests**: 4 new (94 in total, all PASS); golden compare unchanged. First version of the Knot test used FillSchema, which
  misreads the many-branch procedure; changed to the real result.
- **Stage 3 (P2-01, P2-02, P2-03, P2-04, P2-05) complete on dev.**

### Step 20: Stage 4 - P3-01 template format, loader and validator
- **Files**: new `eSyncMate.Processor/Provisioning/TemplateModels.cs`, `TemplateLoader.cs`, `TemplateValidator.cs`;
  `eSyncMate.Processor.csproj` (Provisioning/Templates/*.json copied to output and publish); 22 tests in the test runner.
- **Decisions**: placeholders {{...}} kept apart from the runtime tokens @...@; platform values (SPARS, DB) never typed in a
  template; unknown JSON properties are an error (a misspelt key would otherwise be silently lost).
- **Result**: 116 checks PASS, golden compare unchanged. Nothing uses the templates yet (P3-02 extractor, P3-03..11 templates next).

### Step 21: Stage 4 - P3-02 template extractor
- **Files**: new `eSyncMate.Processor/Provisioning/TemplateExtractor.cs`; test runner command `extract` + 17 tests
  (`Golden.TaskFolder()`); `.gitignore` (task folder `drafts/`).
- **Safety**: secrets -> fields / platform copy; final leak check refuses the draft if any decrypted value is in it. Tests
  compare every connector secret of AMA1006, WAL4001MPCA, WKE1000 against the draft (15 / 17 / 24 secrets, none found).
- **Fixes during the step**: JContainer for DescendantsAndSelf (build error); map note no longer treats the marketplace label as
  a customer name; the test ignores the description, which names the source customer on purpose.
- **Result**: 133 checks PASS, golden unchanged; drafts written locally for amazon, walmart, shopify (not committed).

### Step 22: P3-02 fix - lowercase headers leaked into two local drafts
- Comparing all 11 drafts showed the Target seller id / x-api-key / x-seller-token in the local (git-ignored) drafts of
  TAR6266P / TAR6266PAH: headers stored as name/value (lowercase) were missed by the extractor and its leak check.
- Deleted the drafts; fixed extractor + validator (no case, secret-like names, placeholders inside URLs, SPARS by AuthType,
  Realm not secret); tests extended to both Target customers. 147 PASS, golden unchanged. All drafts regenerated.

### Step 23: Stage 4 - P3-03 erp-common block
- **Files**: new `eSyncMate.Processor/Provisioning/Templates/erp-common.json`; `TemplateModels.cs` (`routeOverrides`),
  `TemplateLoader.cs` (applies them), `TemplateValidator.cs` (named procedure parameters, schedule placeholders); 14 tests.
- **How**: compared the SPARS routes in the drafts of all 11 customers (script in the scratchpad); 5 routes in the block,
  newest form (WKE1000) where they differ; full feed time as a field; ASN schedule / order map per template via overrides.
- **Result**: 161 checks PASS, golden unchanged, RouteWorker builds.

### Step 24: Stage 4 - P3-04..11 the eight marketplace templates (Stage 4 complete)
- **Files**: `eSyncMate.Processor/Provisioning/Templates/{amazon,walmart,target,lowes,macys,knot,michaels,shopify}.json`,
  generator `Task00011-Customer-Onboarding/tools/build_templates.py`; `excludeRoutes` (model + loader), validator: unused
  connector; 33 tests.
- **Sources**: client export (routes, statuses, schedules, flows) + dev drafts (connector structure) + erp-common.
- **Dev DB**: RouteTypes 81 ShopifyProductSync inserted (missing on dev, present at the client).
- **Check**: every client-Active route of the 8 reference customers is a required route of its template.
- **Result**: 194 checks PASS, golden unchanged.

### Step 25: Stage 5 - P4-01 provisioning registry
- **Files**: `OB_08_Provisioning_Registry.sql` + `_Verify` + `_Revert` (task folder), `eSyncMate.Processor/Provisioning/ProvisioningRegistry.cs`, 8 tests.
- **Dev DB**: OB_08 applied (tables empty). Script tested: dry run, apply, verify ALL OK, re-run skips, revert, apply again,
  revert refuses while a row exists.
- **Result**: 202 checks PASS, golden unchanged.

### Step 26: Stage 5 - P4-02 plan
- **Files**: `ProvisioningModels.cs`, `ProvisioningPlanner.cs`, `TemplateValidator.cs` (fixed names refused), templates regenerated
  (labels in every connector / route name, fixed flow order), `tools/build_templates.py`; 32 tests.
- **Issues**: null string values in rendering (skipped); SPARS consumer key of 3 characters was not masked by value -> mask by
  name too; extractor tests ignore the old names of drafts.
- **Result**: 234 checks PASS, golden unchanged. Nothing written to the database by a plan.

### Step 27: Stage 5 - P4-03 apply (2026-12-01)
- **Files**: `ProvisioningApplier.cs`; tests (18) + runner option `only <group>`.
- **Issue**: the first full background run was stopped by Claude Code (computer low on memory) before the apply tests; nothing
  was left on dev. Re-run with `-- only Apply`: 18 PASS; golden unchanged; dev has no ZZ test rows, registry empty.

### Step 28: Stage 5 - P4-04 re-apply (2026-12-01)
- **Files**: `ProvisioningPlanner.cs` (keep markers, changed-secret detection, registry before fields), `ProvisioningApplier.cs`
  (ReApply, keep markers filled from stored data), tests (23) + `demo create|remove` command.
- **Bugs found by the tests**: path "Data." in the secret comparison; keep-marker search on escaped JSON text. Fixed.
- **Result**: ReApply 23 PASS; Registry / Planner / Apply re-run PASS; golden unchanged.
- **Browser**: demo customer ZZKNOT01 created on dev (customer 15, routes 146-153), API started on :5000; the UI asks for a
  login - waiting for the user to log in.

### Step 29: P4-04 continued - browser check, edits outside onboarding, restore, check script (2026-12-01)
- User logged in to the local app (test login given in chat; not written here). Demo customer ZZDEMO01 created, checked on
  Customers / Routes / Connectors screens, connector 259 edited in the dialog (URL), stored encrypted with key untouched.
- New: plan `changedOutside` + warning; request `restoreChangedOutside`; applier connector merge where template values win
  (MergeConnectorData kept a blank Url, so the edit could not be undone from the screen nor by onboarding before).
- New script `OB_08_Onboarded_Customer_Check.sql` (reads only), tested on dev. Runner commands demo / plan-demo / connector-check.
- Mistake: built while the API was running -> build failed -> old test program ran the whole suite and removed the first demo
  customer (ZZKNOT01). Demo now uses ZZDEMO01; API stopped before builds; commands run only after "Build succeeded".
- Findings for the lead: header values shown in clear in the Edit Connector dialog; the dialog cannot empty Url / BaseUrl / ...
- Result: Registry / Plan / Apply / Re-apply 90 PASS, golden unchanged, dev clean (no ZZ rows, registry empty).

### Step 30: Stage 5 - P4-05 adopt (2026-12-01)
- **Files**: `ProvisioningPlanner.cs` (adopt mode, MatchForAdopt), `ProvisioningApplier.cs` (Adopt, Matched), `ProvisioningModels.cs`
  (Matched, Adopt, Extra), `TemplateModels.cs` (warehouses.specialIds), generator (amazon DEFAULT, stable connector order),
  amazon.json; 28 tests; runner `adopt-plan`.
- **First adopt plans on dev** found: Amazon DEFAULT ship node (special id), Macy's / Michaels without ship nodes (adopt warns),
  optional routes the customer has (taken), Walmart cancellation connectors without routes (matched by name if unused). All 11 now
  without conflict.
- **Result**: 118 PASS (5 groups) + template groups PASS, golden unchanged, dev clean.

### Step 31: Stage 5 - P4-06 connection checks (2026-12-01)
- **Files**: new `ProvisioningChecker.cs`; tests with a fake HTTP handler (`FakeHttp`), 32 checks.
- **No production call**: every request answered by the fake handler (17), Amazon endpoint and Shopify token replaced.
- **Found**: copied DB connection string is the old dev one (SQL check fails on dev, as it should) -> ApplicationSettings
  Onboarding.PlatformDbConnectorId or connector 23 on dev. Test output once printed the SPARS key inside the token URL (fake
  call only) -> test prints paths only now; SPARS key rotation added to the lead's list.
- **Result**: Check 32 PASS, golden unchanged, dev clean.

### Step 32: Stage 5 - P4-07 Developer role (2026-12-01)
- **Files**: OB_09 scripts (role, grant, verify, revert), `Provisioning/DeveloperAccess.cs` (IsDeveloper + [DeveloperOnly]),
  AuthenticationController (claim isDeveloper), UserController (deleteUser guard); 17 tests.
- **Dev DB**: OB_09 applied (full cycle), DeveloperUsers empty.
- **Result**: 17 PASS, golden unchanged, dev clean; app signs in and loads with the new API.

### Step 33: Stage 5 - P4-08 onboarding API (2026-12-01) - Stage 5 complete on dev
- **Files**: `Controllers/OnboardingController.cs`, `Provisioning/ProvisioningFlows.cs`, `Managers/FlowsManager.cs` (UpdateFlow moved
  from FlowsController unchanged), `Controllers/FlowsController.cs` (calls it); tests (24) with Hangfire.InMemory (test project only).
- **Issue**: updateFlow answers 100 (OperationCompleted), not 200 - the helper first treated success as failure; fixed (same rule
  as the Flows screen).
- **Browser**: Flows screen on the demo customer, In-Active save only (no activation on the screen: real Hangfire jobs would run).
- **Result**: 156 PASS (7 groups), golden unchanged, dev clean.

### Step 34: Stage 6 - P5-01 Onboarding page, service, guard, menu (2026-12-01)
- **Files**: UI services/onboarding.service.ts, guards/developer.guard.ts, services/api.service.ts (isDeveloper, menu item in
  getUserMenus), onboarding/onboarding.component.*, app-routing.module.ts, assets/translations/en.json + es.json.
- **Issues**: the top menu is page-header, not side-nav -> item added in ApiService.getUserMenus instead; translation files have
  duplicate keys -> keys inserted as text, not by rewriting the JSON.
- **Dev DB**: Developer role granted to user Majid (id 1) on dev - stays for P5-02..04.
- **Browser**: before / after the grant checked; page shows templates and a demo customer row.

### Step 35: Stage 6 - P5-02 new customer wizard (2026-12-01)
- **Files**: UI onboarding/onboarding-wizard/*, onboarding.component (New customer button, template cards), app-routing,
  translations (wizard texts en / es); Processor ProvisioningModels.cs (System.Text.Json ignore on Payload); 2 tests.
- **Browser**: full Knot run (created, checked in the DB, removed), KNO8068 conflict run (blocked). Six UI issues found and fixed.
- **Note**: the browser tool refuses to read token-like storage; the "what does the browser receive" check is a test instead.

## Summary
(fill at the end)

### Step 36: Stage 6 - P5-03 customer page (2026-12-01)
- **Files changed**: UI `onboarding/onboarding-customer/*` (new), `app-routing.module.ts` (route `edi/onboarding/customer/:erp`),
  `onboarding.component.*` (rows clickable), en/es texts (inserted as text); `OnboardingController.cs` (Customer header, more object
  columns, customer name); `ProvisioningPlanner.cs` (bare re-apply keeps own warehouses + optional routes); `eSyncMate.DB/DBConnector.cs`
  (retry limit 3); Tests `Program.cs` (CustomerPage group, safe demo, demo cleanup, Developer cleanup check).
- **What was done**: customer page with check, re-apply (plan then apply, restore option), flows activate / deactivate / force,
  test run, objects, history. Browser-verified on dev with a safe demo (REST connectors -> localhost:59999). Details in README.
- **Issues**: RouteWorker stack overflow on a failing DB login (infinite recursion in DBConnector) - fixed; Apply enabled with
  nothing to apply - fixed; Customer object without name - fixed; Developer test cleanup check broken by the real grant - fixed.
  Tests: Planner, ReApply, OnboardingApi, CustomerPage, Check, Developer, Apply all pass. Dev clean afterwards.

### Step 37: Stage 6 - P5-04 adopt view + help guide (2026-12-01)
- **Files changed**: UI `onboarding/onboarding-adopt/*`, `onboarding/onboarding-help-dialog/*` (new), `onboarding.component.*`
  (Adopt + Help buttons), `onboarding-customer.component.*` (Help), `onboarding.service.ts` (adoptCandidates), routing, en/es texts
  (`adopt` changed to "Adopt" - was unused); `OnboardingController.cs` (adoptCandidates); Tests (adopt candidates check).
- **What was done**: adopt view (candidates, suggested template/label, plan, review tick, adopt) and help guide; browser-verified
  (KNO8068 plan only; demo adopted for real then removed). Stage 6 (screens) complete on dev.
- **Issues**: help step labels ran into the text - fixed with a local style.

### Step 38: Stage 7 - adoption dev rehearsal + client runbook (2026-12-01)
- **Files changed**: `ProvisioningPlanner.cs` (keep rule for adopted customers, MirrorLiveRoutes, No change before name check,
  masked platform markers, changed-outside skips kept values), `ProvisioningApplier.cs` (flow / flow row status from the plan,
  adopt message), Tests `Program.cs` (AdoptLive group, adopt-rehearsal / reapply-plan / snapshot commands),
  `OB_10_Adopt_Revert.sql` (new), `Stage7_Adoption_Runbook.md` (new), README.
- **What was done**: adopt plans of all 11 dev customers (all adoptable, no conflict); full rehearsal adopt -> checks -> golden ->
  rollback, twice; dev left as the client (registry empty, golden NO DIFFERENCES).
- **Issues**: re-apply after adopt was unsafe (platform connection string, required fields, Lowe's name conflict) - fixed;
  adopt-created flow rows of live routes In-Active (Flows screen save would switch live routes off) - fixed; FOR JSON read in
  ~2000-char rows in the rehearsal snapshot - fixed (WKE1000 checked against the saved prefix after its rollback).
- **Left for the user**: the client part (runbook), MOR4778 plan at the client, the lead's decision on retiring extra routes.

### Step 39: Stage 8 - P7 documentation, rollback of new customers, hardening (2026-12-01)
- **Files changed**: `Provisioning_Guide.md`, `Runbook_Onboard_New_Customer.md`, `OB_11_Provisioned_Customer_Remove.sql` (new);
  `OB_08_Provisioning_Registry.sql` + Verify (FieldValues column - applied on dev), `OB_10` (AmazonWarehouseMap); Registry /
  Models / Planner / Applier (FieldValues, re-plan under the lock, re-apply message); controller (FieldValues in the header);
  UI customer page (Change keys / values) + help card + texts; Tests (RemoveProvisioned, race test, every-template bare re-apply,
  demo url, WalmartShipNodes clean-up); `ShopifyScripts/README.md` (replaced note); task README.
- **Issues found + fixed**: re-apply of wizard customers (Amazon / Macy's / Target) broken; plan-before-lock race; no way to change
  a key without the Setup > Connectors screen; misleading re-apply message; leftover test row. All tests pass; dev clean.
- **Open**: SP_OrdersData old branches after one stable release at the client; all client work (releases, adoption) is the user's.

### Step 40: full check after the API restart (2026-12-01)
- Memory: build servers shut down; the user closed Docker and the BizMate ng serve (available RAM 2.2 -> 5.9 GB).
- Build: DB, RouteWorker, Processor, Tests succeeded; UI type check clean.
- Tests: all 25 groups in 4 batches - ALL PASSED; golden compare normal + legacy - NO DIFFERENCES.
- Dev verify scripts: OB_01..OB_06 no problem rows; OB_08, OB_09 ALL OK.
- Browser (API restarted): list, wizard end to end (ZZWIZ01, fake key, localhost URL -> 36 Create; key encrypted + correct,
  registry values without the key, 8 routes In-Active without job), customer page, adopt view (11 candidates), help guide.
- OB_11 run as at the client on ZZWIZ01: dry run, then REMOVED, 0 rows left. Demo removed; dev clean (0 ZZ rows, registry
  empty, 0 recurring jobs). Nothing uncommitted except the dev connection settings.

### Step 41: pagination on every onboarding table + Cancel on the adopt plan (2026-12-01)
- User: "adopt: no pagination?", "pagination shows a scroll", "a mistaken Make adopt plan - how do I close it, does it do anything?"
- All 6 onboarding tables (list, wizard review, customer objects + history, adopt candidates + plan) now use MatTableDataSource +
  mat-paginator (10 per page, 5 / 10 / 25 / 100, first / last) like the Flows screen; paginators inside *ngIf attach via @ViewChild setters.
- Removed the 420px height limit of the .table-scroll wrappers (adopt, wizard) - it made 10 rows scroll; only sideways scroll stays.
- Adopt plan: Cancel button (closePlan: plan, tick, table cleared; also on template / label change). A plan only reads - one
  "Plan" line in the History; checked: KNO8068 still not registered after two screen plans.
- Browser: candidates 1-10 of 11, plan 1-10 / 11-20 of 50, Cancel closes, customer objects 1-10 of 36, history paged. Demo removed.

### Step 42: test customer ZZTEST01 onboarded on dev, all the way, in the browser (recorded) (2026-12-01)
- User: add one test customer on dev through onboarding "in all way", show it in the browser, make a video.
- New runner command `safe-point <ERP>` (ZZ customers only): every REST connector of the customer -> http://localhost:59999/.
- Wizard (Michaels): ZZTEST01 / "ZZ Test Michaels", fake keys, Base URL localhost, L10 -> ZZ-TEST-L10 -> plan -> 35 Create.
  Right after: safe-point (7 REST connectors incl. the SPARS copies -> localhost). Customer page: checks 0/3 (refused at
  localhost, dev SQL password); test run Fetch Full Inventory -> bell "Test run completed"; Activate Order Processing refused ->
  Activate anyway -> routes 148 / 152 Active, Hangfire recurring jobs */5 -> scheduled run at 16:30 logged the errors (nothing
  outside reached) -> Deactivate all -> 0 recurring jobs; Change keys: rotated headerApiKey -> plan 1 Update (Upload Inventory)
  -> applied, encrypted; Re-apply -> 0 Create, 0 Update, 35 No change. No key in any run log. GIF: ZZTEST01-onboarding.gif
  (browser Downloads, 50 frames).
- ZZTEST01 STAYS on dev (In-Active, connectors at localhost). Remove with OB_11 when no longer wanted.
- Found and fixed: Michaels had two key fields with the same label (Upload Inventory vs Orders / ASN) and Shopify two "Base URL"
  fields (baseUrl2 = Cancel Order only): labels + help, templates 1.0.1 (text only; ZZTEST01 re-apply to 1.0.1 = all No change);
  validator refuses duplicate labels (test); extractor numbers the label of a numbered field; wizard help texts no longer cover
  the next field (subscriptSizing dynamic); list paginator hidden when the list is empty. Golden compare unchanged.

### Step 43: customer page flows section redesigned (user: "Run now" like Flows, colored, friendlier) (2026-12-01)
- "Test run" -> **Run now** (orange outlined pill as on the Flows screen, play_circle, spinner + "Running..." while it runs);
  Activate = green pill, Deactivate = red outlined pill (also Activate all / Deactivate all); flow cards with a green (Active)
  or grey (In-Active) left edge + icon and "x / y routes active"; schedule chips with a clock; "job" -> "scheduled" chip.
  Texts en / es; help guide and runbook say "Run now". Browser-checked on ZZTEST01 (safe-pointed): run now, forced activate
  (green edge, 2 / 2, scheduled chips) and deactivate. Wizard credentials overlap (user screenshot was before the earlier fix)
  re-checked: help texts push the next row down.

### Step 44: list page and adopt view made friendlier (user: "check the adopt view and list page UI") (2026-12-01)
- List: Flows column (active / all, green / grey dot; API customers returns Flows + ActiveFlows), "x.y.z available" when the
  template is newer than the customer's version (re-apply hint), arrow + hover + tooltip on rows, template cards with orange
  top edge, lift on hover and "+ New customer".
- Adopt: hint "Click a customer to plan its adoption", arrow / radio mark per row, selected row clearly marked (on the cells:
  the table paints over a row colour), form card with orange edge "Adopt <ERP> · <CODE> · routes / flows", scrolls into view,
  wider Template field, green Adopt button. Browser-checked (MIC1300MP plan only, Cancel); no real customer adopted.

### Step 45: customer page Objects and History made readable (user: "check objects and history UI") (2026-12-01)
- Objects: filter chips by type with counts (All 35 · Customer · Partner group · Connector · Route · Flow · Flow row · Ship node),
  coloured type chips with icons, "-" for rows without a status (connectors), Status / Origin / version as chips.
- History: icon + colour per action (Plan, Apply, Re-apply, Adopt, Check, Run now, Activate, Deactivate); "TestRun" shows as
  "Run now"; the API summary now reads "Run now: ... queued" (was "Test run of"). Lookups in maps, no template functions.
- Browser-checked on ZZTEST01 (Route filter -> 8 of 8; history icons). OnboardingApi + CustomerPage tests pass.

### Step 46: final client release folder + rehearsal (user: one folder of scripts to execute at the client; release not now - go live direct, no UAT) (2026-12-01)
- `ClientRelease/` (built by `tools/build_release.py`, never edited by hand): Step00 pre-flight -> Step01..09 (apply / verify /
  revert per step) -> Step10 optional platform settings -> Step11 post-release check; Tools_After_Release (OB_08 check, OB_10,
  OB_11); README = Release_RunSheet.md (order, what to see, deploy order, smoke test, rollback); MANIFEST.md with SHA-256.
  Test `ReleaseFolder`: every copy equals its source, every OB script is in, nothing extra.
- New: OB_00_PreFlight_Check (generated from the templates: 54 route types, 9 connector types, 9 maps, 10 procedures; base
  tables; SQL version / compatibility >= 130; last full backup; customers unknown to OB_01), OB_12_Onboarding_Platform_Settings
  (optional), OB_99_PostRelease_Check.
- Audit: no new ship-node tables (existing ones used; Marketplaces.ShipNodeTable only names them); per-customer data of the new
  tables is filled by the scripts themselves; all 13 client customers (export 2026-11-30) are in OB_01 (AMA1000 and MOR4778
  only at the client - added AMA1000 to the Stage 7 runbook; dev is older than the client).
- Rehearsal on dev in release order (dry run -> apply -> verify, twice) - found and fixed:
  1. **Customers made by onboarding got NO inventory feed tables** (Sp_EnsureCustomerFeedTables was never called) -> first
     inventory feed of a new customer would fail at go-live. Apply / re-apply of a provisioned customer now runs it in the same
     transaction; OB_11 drops the two tables and rebuilds the view; tests assert both; ZZTEST01 got its tables.
  2. OB_06 stopped on a NEW Michaels customer (old fixed list vs marketplace rule): guard limited to the 13 customers the old rule
     knew; new customers "follow their marketplace" (verify the same).
  3. OB_08 from scratch tested in a throw-away database (created, verified ALL OK, dropped); plan wording on a fresh database.
- Full suite (4 batches) ALL PASSED; golden NO DIFFERENCES; dev clean (only ZZTEST01 and its feed tables).

### Step 47: pre-flight run AT THE CLIENT by the user (read only) (2026-12-01)
- OB_00_PreFlight_Check on the client database ESYNCMATE: Verdict **ALL OK** - SQL Server 14.0.3540.1 (2017), compatibility 140,
  full backup 2026-12-01 04:55, all 22 base tables, all 54 route types / 9 connector types / 9 maps / 10 procedures the templates
  use, all 13 customers with routes known to OB_01.
- Open: user to run the 2-line check (Marketplaces table / Customers.MarketplaceCode column) - a pasted "SELECT * FROM Marketplaces"
  showed OB_01's 8 rows but the pasted Customers had no MarketplaceCode column; expected at the client: no / no.
- The user pasted SELECT * FROM Customers with live Target OAuth secrets / tokens: told to treat them as exposed and rotate.
- No merge, no release yet (user decides).
- Resolved: the user ran ONLY the read-only pre-flight at the client; the pasted Marketplaces rows came from dev. The client
  database has no Task 00011 script applied - original state, ready for release day.

### Step 48: customer page buttons + Run now only for Active routes (2026-12-01)
- **Files changed**: UI onboarding-customer.component.html/.scss, onboarding-help-dialog.component.html, assets/translations/en.json, es.json
- Re-apply template = blue (#2563eb), Change keys / values = purple (#7c3aed): tinted, solid on hover, grey when disabled.
- Run now disabled (greyed, not clickable) while the route is not Active, tooltip "Route is In-Active: activate it first to use
  Run now." - same rule as the Flows screen (view-flow-dialog). Hint + help guide texts updated (en/es). tsc OK; checked on
  ZZTEST01 (all In-Active -> all Run now greyed). Safe order for a new customer is now: Check connections -> activate one flow
  -> Run now on its active routes.
- Overview document: customer page + Change keys screenshots replaced; Run now row, caption and safe-order text updated.

### Step 49: activate / deactivate ONE route on the customer page (2026-12-01)
- **Files changed**: Provisioning/ProvisioningFlows.cs (SetRouteStatus, CheckRefusal, FlowOfRoute; Load keeps each route's own status),
  Controllers/OnboardingController.cs (POST activateRoute / deactivateRoute, RouteItemKey), Tests Program.cs (OnboardingApiTests +10 checks),
  UI services/onboarding.service.ts, onboarding-customer.component.ts/.html/.scss, help dialog, en/es texts.
- Route buttons send the whole flow to FlowsManager.UpdateFlow (it removes routes missing from the request), only the chosen route
  changes; flow = Active while one route is Active. Same check rule / force offer, logged as Activate / Deactivate (the
  CK_ProvisioningRuns_Action constraint is unchanged - no DB change, ClientRelease unchanged).
- Flow buttons as before; a partly active flow shows "Partly active" (amber) and both Activate (the rest) and Deactivate (all).
- Tests: OnboardingApiTests, CustomerPageTests, TestRunTests ALL PASSED. Browser (Claude in Chrome) on ZZTEST01 (safe-pointed again
  first): route on (forced) -> Partly active 1/3 + Run now enabled only there -> Run now queued -> flow Activate -> 3/3 -> one route
  off -> 2/3 -> flow Deactivate -> all In-Active, no JobID. GIF onboarding_per_route_activate.gif (browser downloads).

### Step 50: RELEASE - merged to main, Release11 built (2026-12-02)
- User: "go ahead with the release".
- Final tests on dev: 3 batches = 484 PASS, 0 FAIL (all groups); `golden compare` = NO DIFFERENCES. Dev left clean (only ZZTEST01, 0 active routes).
- `main` fast-forwarded to SF-00011 and pushed: 30f93d6..489ff26.
- Local dev appsettings / CommonUtils.cs stashed for the build and restored afterwards (never committed).
- `D:\Deployment\BIZMATE\Release11`: `api` (462 files; SetRouteStatus / activateRoute / ExecuteTestRun in both api and api\RouteWorker
  Processor.dll; appsettings x3 + web.config identical to Release10), `ui` (base href /eSyncMate, web.config DisableCache, onboarding in bundle),
  `eSyncMate\api.zip` (76 MB), `eSyncMate\ui.zip` (2.4 MB), `eSyncMate\scripts` = ClientRelease Step00..Step11 + runbooks, `README_Release11.txt`.
- Only fill at the client: Step09 `@User` (who gets the Developer role). Step10 optional.
- Client part (user): backup -> Step00 -> Step01..Step11 each Verify OK -> API (with RouteWorker) -> UI -> smoke test, watch first runs.
