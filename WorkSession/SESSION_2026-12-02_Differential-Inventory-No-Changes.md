# Work Session: Differential inventory "no changes" logged as error
**Date**: 2026-12-02
**Status**: Completed (in main, not yet released)

## Objective
Route 158 "Shopify - Fetch Differential Inventory from ERP" (WKE1000) showed "Error executing the route [158]" at 12/02/2026 05:45 AM.

## Cause
- SPARS answered `Success false, Code 407, "No records exists for Differential-Feed of [WKE1000]"`: nothing changed since the last pull.
- Task 00006 (commit fdc2836) made every Code 407 an error, because the only 407 known then was
  "No items are configured against provided Customer ID" (customer has no feed in SPARS).
- SPARS uses the same 407 for "differential, nothing changed", so a normal empty run was reported as an error.
- No data impact: nothing to save or send.

## Progress Log
### Step 1: Fix
- **Files changed**: `eSyncMate.Processor/Managers/SCSFullInventoryFeedRoute.cs`
- **What was done**: Code 407 on a Differential route (route type SCSDifferentialInventoryFeed) whose message contains
  "No records exist" -> stop reading pages, RouteInfo log "no inventory changes in SPARS since the last pull",
  skip the destination SP and the acknowledgement, batch Completed. Any other 407 (and 407 on a Full feed) stays an error.
- **Build**: Processor and RouteWorker Release build, 0 errors. No automated test drives this route.
- **Release**: user decision - not today (client peak hours); goes out with the next release.

### Step 2 (2026-12-03): Release12 built
- `D:\Deployment\BIZMATE\Release12` from main 2cdd804: api.zip (462 files) + README_Release12.txt. API only. Not deployed yet.

### Step 3 (2026-12-03): Lowe's ASN 400 "invoiceReference must match [0-9a-zA-Z_-]*"
- Order 798082 (LOW2221MP, PO 422120195-A) in Asn Error: Mirakl refused shipments[0].invoiceReference.
- Cause: `LowesASNShipmentNotificationRoute` sends the SPARS TrackingNo as invoice_reference; that tracking number holds
  a character Mirakl does not allow (exact value not seen yet - client site not reachable from home).
- **Files changed**: `eSyncMate.Processor/Managers/LowesASNShipmentNotificationRoute.cs` - new `ToInvoiceReference()` keeps only
  0-9 a-z A-Z _ - (both the route and the Re-Transmit path); tracking_number unchanged. Build 0 errors.
- After deployment: Re-Process order 798082. Not in Release12 (built before this fix) - goes into Release13.

### Step 4 (2026-12-03): Release12 confirmed, Release13 built
- User deployed Release12 on 12/03 after 2 AM; route 158 has no exceptions after that (the 12 AM / 2 AM errors show line 193 = old code).
- Lowe's order 798082 tracking was "6003 7038 1083" (spaces) - confirmed by query.
- `D:\Deployment\BIZMATE\Release13` from main 93cd103: api.zip (462 files, both fixes in api and api\RouteWorker DLLs,
  config identical to Release12) + README_Release13.txt. Not deployed yet.
- Metropolitan Warehouse & Delivery -> sent to Lowe's as FDEG (SP_OrdersData ELSE branch): waiting for Majid, not implemented.

### Step 5 (2026-12-04): Release13 deployed, checks, eTaskage
- Release12 + Release13 deployed at the client. Route 158: last exception 12/03 02:00 AM (old code), none after.
- Order 798082: Re-Process -> SYNCED (grid "Shipped" = VW_Orders.DisplayStatus from quantities). Route 82 (*/25) ran 12:50 PM ET and sent
  invoice_reference "600370381083" - no 400. Lowe's answered shipment_errors "order status must be 'SHIPPING' but it is 'SHIPPED'" =
  already shipped in the Lowe's portal. Majid to confirm.
- Found, not changed: Lowes ASN route logs "ASN Created" on any HTTP 200 even with shipment_errors; carrier FDEG for Metropolitan.
- eTaskage task #6 (id 1885): comments 2942 (Release12/13) and 2943 (798082 follow-up).

### Step 6 (2026-12-04): all 11 Lowe's orders with the invoiceReference error
- All LOW2221MP (Metropolitan tracking numbers with spaces). Resent 03:00 client time: 796482 + 797844 accepted; 792369, 793266, 794465,
  797507, 798082 already SHIPPED in the Lowe's portal. Still ASNERROR (to Re-Process): 787559, 787733, 787938, 788314.
- Open for Majid: tracking on the 5 portal-shipped POs; Lowe's carrier code for Metropolitan (all sent as FDEG).
- eTaskage #6 comment 2944.

### Step 7 (2026-12-04): last 4 orders reprocessed, portal check, eTaskage #13
- 787559, 787733, 787938, 788314 were outside the default From Date (11/27); Re-Processed in the browser on user's go -> SYNCED, waiting for route 82.
- Lowe's portal (user screenshot) for 422120195-A: shipped by hand 12/03 11:21 AM, carrier Metropolitan, tracking 6003 7038 1083.
- Carrier correction (portal for 796482/797844 + Metropolitan mapping in SP_OrdersData): ON HOLD per Majid.
- eTaskage #13 "Bug Lowes" (id 2096): comment 2946 with the full Lowe's summary.

### Step 8 (2026-12-04): Amazon AMA1000 (Pacific Rugs) ASN errors - credentials, not code
- 5 orders in Asn Error: 799949, 800305, 801143, 802072, 802073. AMA1000 ASNs fine up to 12/02 (0 errors); AMA1005/AMA1006 fine on 12/03.
- 12/03 07:50-08:50: "The LWA secret token you provided has expired" (AMA1000 client secret expired).
- Credentials updated between 08:50 and 12:50 -> from 12:50 every ASN: InvalidInput "Value 'amzn1.swa.A2MYQVBOMVK2ZL' at 'merchantId'
  failed to satisfy ^[a-zA-Z0-9]{1,50}$". merchantId is not in our request (body = marketplaceId + packageDetail); Amazon derives it from the token.
- Connectors 182 (Get Orders, works) and 192 (Create ASN) have identical credentials (user compared).
- Plan: Re-Process 802073 and read its files after the next run (grid "Shipped" after Re-Process = quantities, not proof);
  if still failing -> Majid gets a new refresh token for app ...13f94f3c from the Pacific Rugs seller account, put in Token Secret of
  connectors 182, 189, 191, 192 only; if still failing -> Amazon SP-API support case. Afterwards rotate the client secret (it was pasted in chat).
- No code change.
- 12/04 09:41 ET: user ran the UPDATE at the client -> 4 AMA1000 orders set to SHIPPED (111-2716442-2184200, 112-4932301-9090660,
  112-1845817-0136231, 114-8363922-8561824). Their ASN never reached Amazon: tracking to be confirmed by hand in Seller Central.
  799949 (112-6702159-7506619) not in the list - still Asn Error. Refresh token from Majid still pending.

### Step 9 (2026-12-04): AMA1000 inventory upload silent since 12/03 ~12:15 + logging fix on main
- Upload batches per Amazon customer since 12/01: AMA1005 / AMA1006 / MOR4778 every upload with items; AMA1000 12/02 62/69,
  12/03 1/68 (only 12:01, 36,418 items), 12/04 0/26 - but every batch "Completed".
- Route log (Upload Warehouse-Wise Inventory): "Response status code does not indicate success: 400." once per chunk = Amazon
  createFeedDocument 400 (EnsureSuccessStatusCode dropped Amazon's body). Ship nodes fine (L10..L70 + DEFAULT). Get Orders works.
  Likely the same cause as the ASN merchantId error (seller resolved from the token as amzn1.swa.A2MYQVBOMVK2ZL).
- **Files changed**: new `eSyncMate.Processor/Managers/AmazonApiException.cs` (EnsureSuccess keeps HTTP status + Amazon's answer,
  max 2000 chars, never the request); `AmazonUploadWarehouseWiseInventoryRoute.cs` + `AmazonUploadInventoryRoute.cs`: token /
  createFeedDocument / createFeed use it, route log details = Amazon's answer, refused document upload logged, ProcessItems returns
  bool, run summary "x of y chunks were not sent" (Error log), all chunks failed -> batch Error (was Completed). Item statuses,
  chunking, pauses unchanged. `eSyncMate.Processor.Tests/Program.cs`: AmazonApiErrorTests (6 PASS) + AmazonTokenTests still PASS.
- Builds: Processor + RouteWorker Release, 0 errors. Not run against Amazon (dev connectors hold live credentials). Not released (next = Release14).
- 12/04 ~10:15 ET: user updated the AMA1000 refresh token -> upload batch (220,000 items) sending again, items SYNCED from 10:22.
  Open: feed ids for the batch, ASN test with Re-Process of 799949, client secret rotation.
- Feed check: batch 9ac310d4 (12/04 10:20) got 13 feed ids from Amazon (NEW, status route to complete them).

### Step 10 (2026-12-04): Release14 built
- `D:\Deployment\BIZMATE\Release14` from main bb4503f (dev config stashed and popped): api 462 files, eSyncMate\api.zip 76.1 MB,
  README_Release14.txt. AmazonApiException in both api and api\RouteWorker eSyncMate.Processor.dll; appsettings x3 + web.config
  identical to Release13. API only. Not deployed yet.
