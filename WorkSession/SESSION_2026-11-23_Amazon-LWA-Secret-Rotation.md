# Work Session: Amazon LWA client secret rotation - where it is stored
**Date**: 2026-11-23
**Status**: In Progress

## Objective
Amazon e-mail: the LWA client secret of application `amzn1.sp.solution.5981b776-7570-4815-8455-4b0637d8d4ab`
expires on 2026-12-05 14:20 UTC. Find where eSyncMate stores it and give the user a report on what to update.

## Tasks
- [x] Trace in the code where the Amazon secret is read
- [x] Report (private artifact) with find query, update by screen, update by SQL with backup + revert, check
- [ ] User runs the find query on eSyncmate_Dev and on the client DB (real connector list)
- [ ] Rotation in the Amazon Developer Console, then update of the connectors, then Test Run of Amazon - Get Orders

## Progress Log

### Step 1: Where the secret is stored
- **Files changed**: none (read only)
- **What was done**: the secret is in `Connectors.Data` (JSON), key `ConsumerSecret`. `ConsumerKey` = LWA client id,
  `Realm` = application id, `TokenSecret` = refresh token. Read in `RestConnector.cs` (AuthType `AmazonGetToken`,
  via `AmazonConnector.GetApiToken`) and directly from the destination connector in `AmazonUploadInventoryRoute.cs`
  and `AmazonUploadWarehouseWiseInventoryRoute.cs`. Not on `Customers`, not in `IntegrationTokens`, not in
  `appsettings.json`. Each Amazon connector has its own copy. `RouteTestApp/Program.cs` has its own hardcoded
  Amazon credentials.
- **Issues**: the dev DB was not reachable from this machine (appsettings is on the client values, the mssql tool
  points at the old address), so connector ids / names were NOT looked up. Nothing was run.

### Step 2: Report
- **Files changed**: none in the repo. Report: private artifact https://claude.ai/artifact/W5LfoySSRvVfTyHtWJhirC
- **What was done**: read-only find query (connectors + routes, shows only the last 4 characters of the secret),
  way A (Setup > Connectors > Edit > Consumer Secret; works for encrypted rows; blank sensitive fields keep the
  stored value), way B (SQL for plain rows: backup table `ZDB_AMZ_Connectors`, stop conditions, revert), check
  (Test Run Amazon - Get Orders, then one inventory upload).
- **Decisions**: the SQL is only inside the report, not saved in the repo; the real secret must never be saved in
  a script. The SQL has not been run anywhere yet.

### Step 3: Looked up eSyncmate_Dev (read-only; the user gave the dev connection in chat)
- **Files changed**: none in the repo; report republished (version 2) with the dev list.
- **What was done**: sqlcmd query + decrypt of the encrypted Amazon connectors (only Realm and last 4 characters
  of the secret printed). Result: NO connector in dev uses the application from the e-mail (...8d4ab).
  - App `...07a0a770-791f-46e9-ac94-a7555ec239d1`: connectors 120 Amazon - Get Orders, 126 Amazon - Create ASN,
    128 Amazon - Upload Inventory, 162 Amazon - Get Status Feed (routes 88, 91, 87 + 99, 108), and the copies
    182, 188, 190, 192 (Amazon_AMA1000, no routes). All encrypted.
  - App `...6147773f-682c-4e2f-b318-a4460b517a4c`: connectors 201, 207, 209, 211 (Amazon MWA, routes 119, 122,
    123, 124). Plain JSON.
  - All Amazon routes in dev are In-Active.
- **Decisions**: nothing to change in dev for this e-mail. On the client the user identifies the connectors by the
  Realm field on the Edit Connector screen (Realm is not masked) - client DB not looked at.

### Step 4: Customers per connector group, report highlighted (version 3)
- **What was done**: read from dev (VW_Routes, Customers): app ...c239d1 = customer AMA1005 (Amazon Seller
  Central, connectors 120/126/128/162) and AMA1000 (Amazon Pacific Rugs, connectors 182/188/190/192, no routes);
  app ...517a4c = customer AMA1006 (Amazon Master Weavers of America, connectors 201/207/209/211).
  Report now has one coloured block per customer with the connectors to open and the Consumer Secret field
  highlighted.
- **Open**: which customer the e-mail's application (...8d4ab) belongs to - not in dev; to be read from the
  Realm field on the client.

### Step 5: Client database list (query run by the user, output pasted), report version 4
- **Client connectors that hold an Amazon secret**:
  - AMA1005 Amazon Home Trends: 120 Get Orders, 126 Create ASN, 128 Upload Inventory, 162 Get Status Feed (encrypted)
  - AMA1000 Amazon Pacific Rugs: 182 Get Orders, 192 Create ASN, 189 Upload Inventory, 191 Get Status Feed (encrypted)
  - MOR4778 Amazon MoreNbest: 196 Get Orders, 206 Create ASN, 203 Upload Inventory, 205 Get Status Feed (encrypted)
  - AMA1006 Master Weavers of America: 214, 220, 222, 224 (plain), app ...517a4c = NOT the e-mail's application
- **Open**: the Realm of the three encrypted customers (read on the screen from connectors 120, 182, 196) decides
  which of them use the e-mail's application ...8d4ab. Client routes are Active (live).

### Step 6: Realm read by the user on the client screen - no customer matches the e-mail (report version 7)
- AMA1005 (connector 128): `...07a0a770-791f-46e9-ac94-a7555ec239d1`
- AMA1000 (connector 182): `...13f94f3c-4e99-4377-bc4f-5f7c78b23669`
- MOR4778 (connector 196): `...48bff382-4c50-4476-8d0b-22baffc4a39f`
- AMA1006 (query, plain): `...6147773f-682c-4e2f-b318-a4460b517a4c`
- **Result**: the e-mail's application `...5981b776-7570-4815-8455-4b0637d8d4ab` is used by no Amazon customer on
  the client or in dev. No connector is changed for this e-mail. Only one connector per customer was read; the
  other three are expected to hold the same Realm (true in dev), not checked on the client.
- **Open**: who uses application ...8d4ab (Developer Console shows its name) - the user / lead to find out.

## Summary
(open)
