# Runbook - onboard a new marketplace customer (Task 00011)

Who: a developer (Developer role, `OB_09_Developer_Grant.sql`). Where: Setup > Onboarding. Takes about 30 minutes plus the
checks with SPARS and the marketplace. Nothing runs until step 6.

## 1. Before you start (SPARS and the marketplace)

| What | Why / how it shows |
|---|---|
| The customer account (ERP customer id) exists in SPARS, with the warehouses that will feed the marketplace | Orders are placed in SPARS under this id; ASNs and cancellations come back for it |
| SPARS inventory feed is set up for the customer | The check `sparsInventory` fails with "not configured" (HTTP 407) until it is |
| The items / SKUs the customer sells exist in SPARS for it | Orders with unknown items are refused by SPARS (they stay in eSyncMate with the error) |
| Carrier codes of the marketplace are mapped (`CarrierCodeMappings`, OB_02) | ASNs need the marketplace's carrier code |
| The marketplace account and its API credentials (key / token / client id + secret / shop id ...) | Typed in step 3; the check of the marketplace proves them |
| Which warehouse (WHSID) feeds which marketplace ship node / location | Typed in step 4 |

## 2. Create the customer (wizard)

Setup > Onboarding > **New customer** (or click a template card):
1. **Marketplace**: the template.
2. **Customer**: ERP customer id (as in SPARS, upper case) and the label every route / flow name starts with (e.g. "Knot").
3. **Credentials**: the marketplace keys and urls. Stored encrypted, never shown again, cleared from the screen afterwards.
4. **Warehouses**: WHSID -> ship node / location.
5. **Modules**: tick the optional routes the customer needs (e.g. cancellations).
6. **Review** = the plan. Every row is listed. Any **Conflict** (a name or id already used) or error blocks creating:
   fix the input (usually the label or the ERP id) and go back.
7. **Create**: everything in one go (all or nothing). Routes and flows are **In-Active**, without jobs.

## 3. Check (customer page)

The customer page opens (or: Onboarding list > click the customer).
1. **Check connections**: one line per check (marketplace account / token / shop, SPARS feed, database). Fix what fails:
   a wrong key or value -> **Change keys / values** on the customer page: type only what changes (an empty key keeps the
   stored one) > **Show the plan** (it lists exactly the connectors that get the new value) > **Apply**. Do not edit the
   connectors in Setup > Connectors for this. SPARS 407 -> SPARS feed set-up (section 1).
2. Run the check again until all pass.

## 4. Run now (one route at a time)

**Run now** (orange button on each route) runs the route once NOW, also while it is In-Active (status and schedule stay). The result is in the bell
and in Logs. These runs are real: they read from and write to SPARS and the marketplace. Recommended order:

| Order | Route | Effect | Look at |
|---|---|---|---|
| 1 | Fetch Full Inventory from ERP | reads SPARS into eSyncMate only | Logs; Inventory feed summary |
| 2 | Get Orders | imports open marketplace orders into eSyncMate (not into SPARS yet) | Orders: status NEW |
| 3 | Upload (Warehouse-Wise) Inventory | **sends quantities to the marketplace** - only when the customer is ready to sell | Logs; marketplace portal |
| 4 | Place Orders in ERP | **creates the orders in SPARS** | Orders: SYNCED + SPARS order no. |
| 5 | Fetch ASN / Send ASN, cancellations | only when a real shipment / cancellation exists | Orders, Logs |

## 5. Activate

Flows and routes on the customer page: **Activate** per flow (recommended: Inventory first, then Order Processing, then
Shipment & ASN) or **Activate all**. Activation needs a passed check; "Activate anyway" forces it and is logged in the History.
Activation makes the Hangfire jobs exactly like the Flows screen. Watch the first runs in Logs and the bell.

## 6. Rollback

| Situation | Do |
|---|---|
| Something runs wrong after activation | **Deactivate** the flow (or all) on the customer page: jobs removed, routes In-Active. Fix, check, activate again |
| The customer was created wrong and never went live (no orders) | Deactivate all, then `OB_11_Provisioned_Customer_Remove.sql` with the ERP id: dry run, then `@Apply = 1`. Everything onboarding created is deleted (also test-run logs and feed batches); the history stays. It refuses while a route or flow is Active, or when the customer has orders |
| The customer has orders | Never delete: deactivate it and leave the rows |

## 7. Later changes

- New template version (developer guide, section 3): customer page > **Re-apply template** > read the plan > Apply.
  Keys, warehouses, the values typed in the wizard and the optional routes the customer has stay.
- New marketplace key (rotation): customer page > **Change keys / values** > plan > Apply. Routes keep status, schedule and jobs.
- A field changed by hand on a Setup screen is kept by a re-apply; tick "Also restore fields changed on the Setup screens"
  to put the template values back.
