# Task 00011 - Client release: run sheet

This folder holds **every database script the client needs for Task 00011**, in the order they are run. It goes
**straight to live** (no UAT), so follow the sheet exactly and stop at the first line that is not OK.

- Every script is **safe to run again**, and every change script starts as a **dry run** (`@Apply = 0`): it only
  shows a "Plan" grid. You change one line to `@Apply = 1` and run it again to apply.
- Every change script runs in **one transaction**: on any error nothing is written.
- Every step has a **Verify** script (all lines must say OK) and a **Revert** script (the undo).
- The files are unchanged copies of the task folder; `MANIFEST.md` lists them with their checksums.

## Before the day

| | What | Who |
|---|---|---|
| ☐ | Release window agreed (quiet hours: few orders / ASNs running) | You + client |
| ☐ | The new API (Processor **with** its RouteWorker folder) and UI builds are ready, from the same commit | Developer |
| ☐ | **Full backup** of the eSyncMate database right before Step01 (the pre-flight shows the last one) | Client DBA |
| ☐ | Nobody edits routes / connectors / flows on the Setup screens during the release | You |

## The steps (SSMS, connected to the client eSyncMate database)

| Step | Folder | Do | Must see |
|---|---|---|---|
| 0 | `Step00_PreFlight` | run `OB_00_PreFlight_Check.sql` | Verdict **ALL OK**. Any MISSING = **stop**. WARN = read it (backup, unknown customer) |
| 1 | `Step01_Marketplaces` | dry run -> `@Apply = 1` -> `_Verify` | 13 customers get their marketplace code; Verify all OK |
| 2 | `Step02_CarrierCodeMappings` | dry run -> apply -> `_Verify` | Verify: "216 combinations checked - ALL EQUAL" (same codes as the old procedure) |
| 3 | `Step03_SP_OrdersData` | dry run -> apply -> `_Verify` | Verify: every customer **SAME** (ASN rows identical to the old procedure) |
| 4 | `Step04_CustomerFeedTables` | dry run -> apply -> `_Verify` | Plan grid: no surprise in "View" / "Cleanup"; Verify all OK |
| 5 | `Step05_OrderFieldMappings` | dry run -> apply -> `_Verify` | Plan lists the customers that now get marketplace rows (AMA1006, WAL4001MPCA ...); Verify all OK |
| 6 | `Step06_CustomerSettings_Prices` | dry run -> apply -> `_Verify` | Same seller ids, same 4 auto-approve customers; the script **stops by itself** if any customer would change |
| 7 | `Step07_AmazonWarehouseMap` | dry run -> apply -> dry run again | second dry run: "not there" |
| 8 | `Step08_Provisioning_Registry` | dry run -> apply -> `_Verify` | Verify ALL OK, "0 customers" |
| 9 | `Step09_Developer_Role` | `OB_09_Developer_Role.sql` dry run -> apply -> `_Verify`; then `OB_09_Developer_Grant.sql` for each developer (set `@User`) | Verify ALL OK; the grant lists the user |
| 10 | `Step10_Platform_Settings_Optional` | set the two connector ids, dry run -> apply | optional - removes the "no ApplicationSettings" warnings in plans |
| 11 | `Step11_PostRelease_Check` | run `OB_99_PostRelease_Check.sql` | Verdict **ALL OK** |

**Then deploy, in this order:** 1. API (Processor + its `RouteWorker` folder), 2. UI. Restart the API site (the
templates are read at start). The scripts must be in **before** the API: the new code reads the new tables.

## Smoke test after the deployment (10 minutes)

| | Check | Expected |
|---|---|---|
| ☐ | Log in as a developer | menu Setup > **Onboarding** is there (others do not see it) |
| ☐ | Setup > Onboarding | list empty, 8 marketplace templates |
| ☐ | Adopt existing customer | the client's customers listed with a suggested template - **only look, adopt nothing** |
| ☐ | Orders screen: an order of a customer from the Step05 Plan list (e.g. AMA1006, WAL4001MPCA) | shipping fields shown (new, from Step05); Shopify has none, as before |
| ☐ | Next scheduled ASN run of 2 customers (Logs) | sent as before |
| ☐ | Inventory feed summary | every customer listed as before |
| ☐ | Hangfire dashboard | jobs as before, nothing failing new |

## If something goes wrong

| Problem | Fast fix | Full undo |
|---|---|---|
| ASNs wrong after Step03 | switch the old ASN code back on without a deployment: `INSERT INTO ApplicationSettings (TagName, TagValue, CreatedDate, CreatedUser) VALUES ('OrdersDataLegacyAsn', '1', GETDATE(), 1)` | `Step03 ... _Revert.sql` |
| A step's Verify is not OK | stop, do not go on, send the grids to the developer | that step's `_Revert.sql` |
| The new API misbehaves | redeploy the previous API / UI (the scripts are compatible with the old code: they only add) | revert scripts in **reverse** order Step09 -> Step01 (Step08 refuses while the registry holds rows) |

## After the release (separate days)

- **Stage 7 - adopt the existing customers**: `Stage7_Adoption_Runbook.md` (one customer per quiet window, plan first).
- **New customers**: `Runbook_Onboard_New_Customer.md`.
- `Tools_After_Release`: `OB_08_Onboarded_Customer_Check.sql` (look at one onboarded customer),
  `OB_10_Adopt_Revert.sql` (undo one adopt), `OB_11_Provisioned_Customer_Remove.sql` (remove a new customer before it went live).
- After one stable release: the developer removes the old per-customer branches of SP_OrdersData and the fallback setting.
