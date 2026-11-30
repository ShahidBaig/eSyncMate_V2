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
- [ ] Stage 0 (P0-00 ASN branches, P2-03 Amazon token) - not started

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

## Summary
(fill at the end)
