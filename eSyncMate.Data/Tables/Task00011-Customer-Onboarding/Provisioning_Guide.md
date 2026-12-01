# Customer Onboarding Engine - developer guide (Task 00011)

How marketplace customers are set up from templates: the template format, how to release a new template version, the rules
the engine follows, and the adopt workflow. For the step-by-step of a new customer see `Runbook_Onboard_New_Customer.md`;
for taking over the existing customers see `Stage7_Adoption_Runbook.md`.

## 1. The parts

| Part | Where | What it does |
|---|---|---|
| Templates | `eSyncMate.Processor/Provisioning/Templates/*.json` | One file per marketplace + the shared block `erp-common.json` (SPARS side). Shipped with the API (content files) and read once at start-up |
| Loader / validator | `TemplateLoader.cs`, `TemplateValidator.cs` | Merge the includes, check every rule below (file and database) |
| Planner | `ProvisioningPlanner.cs` | Builds the **plan**: every row the template gives, with Create / Update / No change / Conflict (adopt: Matched / Create / Conflict / Extra). Writes nothing |
| Applier | `ProvisioningApplier.cs` | Carries out a plan in **one transaction** under the application lock `eSyncMate.Onboarding` (all or nothing) |
| Registry | tables `ProvisionedCustomers`, `ProvisionedObjects`, `ProvisioningRuns` (OB_08) | Which rows belong to which customer and template version; every action with its plan (secrets masked) |
| Checker | `ProvisioningChecker.cs` | Connection checks per customer (template `probes`) |
| Flows | `ProvisioningFlows.cs` + `FlowsManager.UpdateFlow` | Activate / deactivate through the same code as the Flows screen (Hangfire jobs) |
| API | `OnboardingController.cs`, `api/onboarding/*` (all POST) | Developers only (`[DeveloperOnly]`, table `DeveloperUsers`, OB_09) |
| Screens | `UI/src/app/onboarding/*` | List, new customer wizard, customer page, adopt view, help guide (Setup > Onboarding, developers only) |

## 2. Template format

```jsonc
{
  "key": "knot", "version": "1.0.0", "marketplaceCode": "KNOT",          // marketplaceCode = Customers.MarketplaceCode
  "displayName": "The Knot (Mirakl)", "description": "...",
  "include": ["erp-common"],                                            // blocks merged in by id (this template wins)
  "fields": [ { "key": "apiKey", "label": "API key", "type": "secret", "required": true, "help": "...", "pattern": "..." } ],
  "warehouses": { "table": "TargetPlusShipNodes", "targetLabel": "Ship node", "min": 1, "pattern": "...", "specialIds": [] },
  "customerSettings": { "knot.shopId": "{{shopId}}" },                  // CustomerSettings rows
  "connectors": [ { "id": "order", "name": "{{marketplaceLabel}} - Get Order", "connectorType": "Rest",
                    "copyFrom": null, "data": { "ConnectivityType": "Rest", "BaseUrl": "{{baseUrl}}", "Headers": [ ... ] } } ],
  "routes": [ { "id": "knotGetOrders", "name": "{{marketplaceLabel}} - Get Orders", "routeType": "KnotGetOrders",
                "source": { "party": "customer", "connector": "order" }, "destination": { "party": "eSyncMate", "connector": "dbGetOrders" },
                "partnerGroup": "customer-eSyncMate", "map": { "mode": "reuse", "name": "..." }, "group": "...",
                "schedule": { "frequency": "Minutely", "repeat": 10 }, "module": "orders", "optional": false } ],
  "flows": [ { "id": "orderProcessing", "title": "{{marketplaceLabel}} - Order Processing", "description": "...", "routes": ["knotGetOrders", "placeOrder"] } ],
  "probes": [ { "connector": "order", "kind": "miraklAccount" } ],
  "routeOverrides": { "placeOrder": { "map": { "name": "Knot Order Transformation" } } },   // change block routes
  "excludeRoutes": ["fetchCancellations"]                                                   // drop block routes
}
```

**Placeholders** `{{...}}`:
- built-in: `{{erpCustomerId}}`, `{{customerName}}`, `{{prefix}}`, `{{marketplaceLabel}}`;
- fields: `{{<field key>}}` - typed in the wizard;
- platform values come only through `copyFrom` (`platform.spars`, `platform.db`): the connector data is copied from the
  platform connector (ApplicationSettings `Onboarding.PlatformSparsConnectorId` / `Onboarding.PlatformDbConnectorId`; without
  them the most used fitting connector, with a warning). They are never typed in;
- runtime tokens of the route managers (`@CUSTOMERID@`, `@ROUTETYPEID@`, `@USERNO@`, `@BATCHID@`, ...) are left as they are.

**Allowed values**
- field types: `text`, `url`, `secret`, `number`, `bool`, `select` (a select needs `options`; a secret has no default);
- warehouses.table: `TargetPlusShipNodes`, `WalmartShipNodes`, `AmazonWarehouseMap`;
- party: `customer`, `eSyncMate`, `SPARS`; partnerGroup: `customer-eSyncMate`, `customer-SPARS`;
- routeType: a `RouteTypesEnum` NAME (never the number); frequency: `Minutely`, `Hourly`, `Daily`, `Weekly`, `Monthly`
  (Minutely / Hourly need `repeat` >= 1); map.mode: `reuse` (`copy` is not supported yet);
- probe kinds: `miraklAccount`, `walmartToken`, `amazonLwa`, `shopifyShop`, `targetSeller`, `sparsInventory`, `sql`.

**Validator rules** (test group `TemplateTests`, `ErpCommonTests`, `MarketplaceTemplateTests`; a misspelt property is an error):
version like `1.0.0`; marketplaceCode and displayName set; unique field keys / connector ids / route ids / route names;
every route in exactly one flow; every connector used by a route; every connector and route name holds a placeholder
(a second customer must get other names); **no secret value in a template** (secret-like properties, headers and parameters
must be placeholders); every placeholder known; against the database: route types, connector types, maps, stored procedures
and their parameters exist.

## 3. Releasing a new template version

1. Edit the JSON in `eSyncMate.Processor/Provisioning/Templates/` and raise `version`:
   patch (1.0.1) = text, schedule or value changes; minor (1.1.0) = new optional route / setting; major (2.0.0) = structure.
   The generator `tools/build_templates.py` made the first versions from the client export; do not run it again over edited
   templates unless the live configuration was exported again.
2. Test on dev: `dotnet run -c Release --project eSyncMate.Processor.Tests -- only TemplateTests ErpCommonTests MarketplaceTemplateTests PlannerTests ReApplyTests`.
3. Re-apply one dev customer of that template from its customer page: the plan shows exactly the rows that change.
4. Release the API (the templates go with it). The templates are read once at start-up: the API is restarted by the release.
5. At the client, per customer of that template: customer page > **Re-apply template** > read the plan > Apply. The
   registry then holds the new version. Routes keep their status, schedule and jobs.

## 4. Engine rules

- **Plan first, always.** Every write action (apply, re-apply, adopt) makes the plan, takes the lock, and **plans again under
  the lock**: if anything differs (another action finished in between), nothing is written ("make the plan again"). It stops
  on any error or conflict. The plan is logged (secrets masked) in `ProvisioningRuns`.
- **All or nothing.** One transaction, application lock `eSyncMate.Onboarding`, new ids as MAX+1 under the lock.
- **Nothing runs by itself.** Created routes are In-Active, without a Hangfire job; created flows and flow rows are In-Active.
  Exception (adopt only): a flow row created for an EXISTING route copies that route's status and schedule, so the Flows
  screen never shows a live route as In-Active (saving that flow there would switch the route off).
- **Activation** only from the customer page, per flow or all, through `FlowsManager.UpdateFlow` (same code and Hangfire jobs
  as the Flows screen). It needs a passed connection check; "Activate anyway" forces it and is logged.
- **Secrets**: stored encrypted (connector Data), never sent back to the screen, never written to the run log. A plan is
  refused if a secret value would show in it. A secret left blank in a re-apply keeps the stored value (keep marker).
- **Non-secret wizard values** (urls, seller / shop ids, feed time) are kept in `ProvisionedCustomers.FieldValues`; a
  re-apply that does not give a field takes them (the customer page sends none). Never a secret in that column.
- **Re-plan under the lock** and **Change keys / values** (customer page): a re-apply with only the typed values.
- **Adopted customers**: what is not given means "keep what the row has" - template fields and platform values become keep
  markers (shown `{{secret:keep:...}}`); warehouse rules only warn. So a re-apply never writes a default or the platform
  database connection string over the customer's own value. Rows to create get the real platform values.
- **Changed outside onboarding** (a field edited on a Setup screen) is reported and kept; the re-apply option
  "Also restore fields changed on the Setup screens" overwrites them with the template values.
- **No change wins over names**: a row whose recorded content equals the template is No change even when another row
  carries the template name (nothing is written).
- **Conflict**: a name or id used by a row that is not this customer's (or two candidates in an adopt). Nothing is written
  until it is solved.

## 5. Adopt workflow (existing customers)

Adopt matches the template to the customer's rows: routes by route type (two of one type = Conflict unless one has the
template name), connectors through the matched routes, flows by title or by the routes they hold, flow rows by flow + route,
customer / partner groups / ship nodes / settings by key. Matched rows are recorded (Origin `Adopted`) and **never changed**;
missing items are created (Origin `Created`); customer rows the template does not have are listed as Extra and left alone.
Differences of a matched row from the template are shown ("differs"), not fixed. Rollback: `OB_10_Adopt_Revert.sql`.

## 6. Scripts (task folder)

| Script | What |
|---|---|
| OB_01 ... OB_07 | Stage 2 database clean-up (marketplaces, carrier codes, SP_OrdersData by marketplace, feed tables, order field mappings, price rule setting, AmazonWarehouseMap default) - each with Verify / Revert |
| OB_08 | Provisioning registry tables, incl. `ProvisionedCustomers.FieldValues` (non-secret wizard values) (+ Verify / Revert, `OB_08_Onboarded_Customer_Check.sql`) |
| OB_09 | Developer role (`DeveloperUsers`) + `OB_09_Developer_Grant.sql` |
| OB_10 | Undo the adopt of one customer (dry run default) |
| OB_11 | Remove one customer onboarding created, before it went live (dry run default; refuses with active routes / flows or orders) |

All scripts: dry run by default (`@Apply = 0`), one transaction, safe to run again.

## 7. Test commands (dev only)

`dotnet run -c Release --project eSyncMate.Processor.Tests -- ...`
- `only <Group ...>` - test groups (list in `Program.cs`, `RunGroup`);
- `golden capture | compare [legacy]` - order / ASN SP outputs before and after a change;
- `demo create | remove` - SAFE demo customer ZZDEMO01 (Knot, fake key, every REST connector pointed at localhost:59999);
- `adopt-plan <ERP> <template> <label> [detail]`, `reapply-plan <ERP> <template> <label>` - read-only plans;
- `adopt-rehearsal adopt | revert` - adopt all live customers on dev with byte-identical checks, then roll back (snapshots in `bin/adopt-rehearsal`);
- `extract <ERP> <key>` - draft template from an existing customer; `connector-check <id>` - decrypted connector (masked).

The local API runs a real Hangfire server: never activate or test-run on dev a customer whose connectors reach real hosts
(dev holds copies of production keys) - use the safe demo.
