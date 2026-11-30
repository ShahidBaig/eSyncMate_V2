# Work Session: Task 00008 - 2FA session on refresh, forced password change, Change Password for regular users
**Date**: 2026-11-26
**Status**: In Progress (report delivered, waiting for review before implementation)

## Objective
Client e-mail ("eSyncMage Bug"): (1) user Jason Chen with 2FA is logged out when the browser is refreshed;
(2) checkbox on Add User to force a password change at first login; (3) regular users have no Change Password option.
The user asked for an HTML report with images first; implementation only after review.

## Tasks
- [x] Investigate the three points in code
- [x] Screenshots from the local site (http://localhost:5015, signed in as Majid): user menu, Add User form
- [x] Report (HTML, private artifact + local copy)
- [ ] Review by the user / lead, client answers
- [ ] Implementation, local test against the dev DB, Release10

## Progress Log

### Step 1: Investigation and report
- **Point 1 cause**: `UI/src/app/services/api.service.ts:249-250` `verifyMFADirect` posts `VerifyMFA` without `withCredentials`; `AuthInterceptor.ts:93-96` skips public URLs (Login, VerifyMFA, RefreshToken) so it does not add them. UI and API are different origins (ems.safavieh.com vs :8085), so the browser drops the `jwt` refresh cookie set by `VerifyMFA` (`AuthenticationController.cs:572`). After a refresh `auth.initializer.ts` calls `RefreshToken` with no cookie -> login. Non-2FA login sets `withCredentials: true` itself (`api.service.ts:25`). Fix: one line.
- **Point 2**: not built. Proposal: `Users.MustChangePassword BIT NOT NULL DEFAULT 0` (+ VW_Users), checkbox on Add / Edit User (default checked on Add; auto-checked when an admin sets a password in Edit), flag returned by Login / VerifyMFA and as a token claim, a guard that sends the user to Change Password, UpdatePassword clears it. Open questions for the client: default checked? apply to existing users?
- **Point 3 cause**: `page-header.component.html:98` `*ngIf="isAdminUser"`; `page-header.component.ts:64-78` true only for SuperAdmin or roles with the Users / Roles screen. Also `/change-password` route guard commented out (`app-routing.module.ts:66`). Fix: show for every signed-in user, restore the guard.
- **Security findings (same controller, not asked by the client)**: A) `Login` returns the user's MFA secret on every login (lines 157-167) and `VerifyMFA` (527-574) verifies the code against the secret sent by the browser + a User ID, without a password-step check or a comparison with the stored secret -> 2FA / password bypass with only a User ID (critical). B) `AuthenticateUser` (98) and `UpdatePassword` (413) concatenate user input into SQL (critical). C) `AuthenticationController` has no `[Authorize]` and Program.cs no fallback policy -> `registerUser` and `UpdatePassword` callable anonymously (high).
- **Report**: https://claude.ai/artifact/UCpWAZg2DsQSRoP54E4xqf (private); local copy `D:\Deployment\BIZMATE\Task00008\Task00008_Report.html`; source in the session scratchpad.
- **Notes**: the user pasted the dev DB connection string with password in chat; not used, not written anywhere. No code changed for this task yet.

### Step 2: Implemented all points + security fixes; DB script run on dev; tested in Chrome
- **Decisions (user: "go with your recommendation")**: checkbox checked by default for new users; existing users not forced; an admin who sets a new password in Edit User ticks it automatically.
- **DB** (`eSyncMate.Data/Tables/Task00008-User-Access/`): `T8_01_Add_MustChangePassword.sql` (Users.MustChangePassword BIT NOT NULL DEFAULT 0 + column in the LIVE VW_Users after U.[MFASecret]), `T8_02_Verify.sql`, `T8_99_Revert.sql`. Run on the DEV DB (dry run, apply, verify OK). Repo definitions `Tables/Users.sql`, `Views/VW_Users.sql` updated.
- **API**: `AuthenticationController.cs` - `[Authorize]` on the controller, `[AllowAnonymous]` on Login / VerifyMFA / RefreshToken / Logout; all user lookups and updates parameterised (`QueryUsers`, `ExecuteUsers`); Login for a 2FA user returns a 5-minute `mfaToken` ticket (signed with a key derived from the JWT key, audience `esyncmate-mfa-pending`, so it is never a valid access token) instead of the secret; VerifyMFA takes `{MfaToken, Code}` and checks the code against the STORED secret; `CompleteLogin` issues token + refresh cookie + `mustChangePassword`; token claim `mustChangePassword`; RefreshToken re-reads the user from the DB (blocked / deleted users get no new session); UpdatePassword uses the signed-in user from the token, checks 8-15 chars and new != old, clears the flag, returns a fresh session; registerUser only for SuperAdmin or a role with Add on `edi/users`, saves MustChangePassword, CreatedBy from the token. `PermissionMiddleware.cs`: a token with mustChangePassword=true may only call UpdatePassword (403 otherwise). Models: `LoginModel`, `UserModel` (UserDataModel, UpdateUserDataModel), entity `Users.cs` (MustChangePassword after MFASecret - inside the insert/update column range, so the DB script must run first).
- **UI**: `api.service.ts` (VerifyMFA withCredentials, `mustChangePassword()`, `firstAllowedRoute()`, token field), `models.ts`, `login.component.ts` (ticket instead of secret, redirect to Change Password), `guards/authentication.guard.ts` and `authorization.guard.ts` (forced redirect; not signed in -> /login), `app-routing.module.ts` (guard on /change-password), `change-password` (forced mode: notice, no Close, saves the new session, goes to the first allowed page; userID from the token), `page-header.component.html` (Change Password for everyone), `register` (checkbox + hint, default checked), `edit-users-dialog` (checkbox, auto-tick on password change), translations en/es (3 keys).
- **Tests (local API restarted from bin\Release, UI on :5015, dev DB)**: curl - registerUser / UpdatePassword without sign-in 401; SQL text as User ID refused; VerifyMFA with own secret or forged ticket refused. Chrome - test users `t8.user` (Id 19, Operator, must change) and `t8.mfa` (Id 20, Operator, 2FA) created via Add User / Edit User; t8.user: forced page, direct navigation and reload redirected, other API 403, password changed -> dashboard, menu shows Change Password; t8.mfa: QR setup, the USER scanned the QR with an authenticator app and entered the code, then a full reload kept the session (point 1 fixed). Test passwords are in the session scratchpad file `task00008-test-users.txt` (dev only).
- **Report updated** (version 2 with results and 4 new screenshots): https://claude.ai/artifact/UCpWAZg2DsQSRoP54E4xqf ; local copy `D:\Deployment\BIZMATE\Task00008\Task00008_Report.html`.
- **Open**: not committed; Release10 (API + UI + T8_01 at the client BEFORE the API) waits for the user. Majid was signed out in the local browser by the tests.

### Step 3: eTaskage comment + 2FA checkbox on Add User
- Progress comment posted on task #00008 in eTaskage (http://192.168.1.47:90/eTaskage/projects/2/board?task=2051), Comments tab, plain text, as Saif.
- User's finding: Add User had no "Enable Two-Factor Authentication (MFA)" (only Edit User had it), and `registerUser` ignored MFAEnabled.
- Fix (tagged Task 00008): `register.component.ts/html` (checkbox `mfaEnabled`, default off, hint `enableMfaHint` en/es), `AuthenticationController.RegisterUser` saves `l_Users.MFAEnabled`.
- Test (local, dev DB): Majid created `t8.mfa2` (Id 21, Operator) with 2FA + forced password change ticked -> DB MFAEnabled 1, MustChangePassword 1; its login answers requiresMfa + requiresSetup + QR, no secret, no token. My API test started the setup, so MFASecret of t8.mfa2 was cleared again (QR shows at its next login).
- Note: a user who starts the QR setup but does not finish gets the code screen without a QR at the next login (secret already stored); an admin's "Reset MFA" clears it. Existing behaviour, not changed.

### Step 4: 2FA setup that is not finished no longer blocks the user
- **Gap (user agreed)**: Login stored the new 2FA secret immediately; a user who left the QR setup got only the code screen next time and needed an admin's Reset MFA.
- **Fix (`AuthenticationController.cs`, tagged Task 00008)**: on the first setup the new secret is NOT stored; it travels in the signed sign-in ticket (claim `mfaSetup`, 10-minute ticket instead of 5; the browser already has it in the QR image). VerifyMFA uses the stored secret, or for a first setup the ticket's secret, and stores it only after the first correct code (`... AND ISNULL(MFASecret,'') = ''`). No DB or UI change.
- **Test (local API, dev DB, user t8.mfa2)**: first login -> QR, DB secret EMPTY; login again -> new QR, still EMPTY; old QR's code with the new sign-in -> refused; latest QR's code -> verified + session, DB secret SET; next login -> code only, no secret in the ticket; wrong code refused; t8.mfa (already set up) unchanged. t8.mfa2 secret cleared again afterwards for a phone test.
- **Note**: users already stuck with a stored but never-used secret (from before this fix) still need Reset MFA once.
- Not committed yet (also the Add User 2FA checkbox of step 3).
- **Shown in Chrome (user watching)**: Majid signed out; t8.mfa2 first sign-in -> QR; page left without a code -> DB "nothing saved"; second sign-in -> QR again with a different image; the user scanned it with the phone and entered the code -> signed in, Change Password forced screen (user must change password), DB "secret saved" only now. Screenshots in the Chrome screenshot folder (-26 first QR, -27 second QR, -28 forced Change Password).

### Step 5: Committed + pushed, eTaskage updated
- Commit `172c307` (Add User 2FA checkbox + secret stored after the first correct code), pushed; origin = local.
- Second comment posted on task #00008 in eTaskage ("Update 26 Nov 2026 - two more changes"); the task now shows 2 comments.

### Step 6: Release10 published (user restored the client connection settings)
- Checked: Processor / RouteWorker / AlertWorker `appsettings.json` and `CommonUtils.cs` equal the committed client values.
- `dotnet publish ... -o D:\Deployment\BIZMATE\Release10\api` (435 files, settings + web.config identical to Release9; Task 00008, route fixes and deleteUser present in `api` and `api\RouteWorker`); `npx ng build --base-href /eSyncMate` (base href OK, prod API URL in the bundle, no localhost, new code present).
- Package `D:\Deployment\BIZMATE\Release10\eSyncMate\`: api.zip (77.5 MB), ui.zip (2.4 MB), scripts\T8_01/T8_02/T8_99, README_Release10.txt (order: T8_01 first, then API + UI together).
- Contains everything since Release9 up to commit 172c307 (route CustomerName keep, Flow schedule sync, hand cursors, Task 00008).
- The local API is no longer running (stopped for the publish).

### Step 7: Release10 database step done at the CLIENT (user's report)
- T8_01 dry run: plan "will be added" for both; apply: After OK / OK; T8_02: both columns OK; 16 users listed, all MustChangePassword 0 (Tanveer, Id 2, not listed: DELETED, hidden by VW_Users). Next: deploy api.zip + ui.zip together.
- **Release10 api.zip + ui.zip deployed at the client** (user's report, 2026-11-26). Post-deployment checks (refresh with 2FA, Add User boxes, Change Password for regular users) not yet confirmed.

### Step 8: After the deployment users had to refresh - index.html no-cache rule for the next release
- User: after deploying Release10 a browser refresh was needed to see the new UI (client users too). Cause: the UI `web.config` has no cache rule; the hashed .js/.css change per build, but index.html (which names them) can come from the browser cache.
- Told the user: every client user refreshes once (Ctrl+F5) - especially 2FA users, since an old UI cannot finish the new 2FA sign-in.
- Fix for Release11: `UI/src/web.config` - `<location path="index.html">` with `clientCache cacheControlMode="DisableCache"` (Cache-Control: no-cache, browser revalidates, 304 when unchanged). Valid XML; web.config is copied into the build (angular.json assets). Not tested on IIS (no local site); check after deployment with the response header of /eSyncMate/. Not committed.

### Step 9: Macy's (MAC0149M) - no orders since 11/23 (investigation, no code change)
- **What was done**: read-only checks on the client DB (user in SSMS). Last Macy's order 4822268066-A (Id 784476) 11/23 15:15;
  normal volume 10-30/day, dropped from 11/20, zero from 11/24. Route 47 Active (Minutely 5, JobID 192360) but has no rows in
  RouteLog / RouteData on the client; RouteExecutionLog table does not exist there. OrderData of 784476 shows our route
  accepted the order on Macy's and the ASN was accepted 11/24, so the Macy's API connection works.
- **Decisions**: no change made. The user e-mailed the client to check the Macy's portal (we have no access).
- **Open**: Hangfire "Route [47]" last/next execution; if stale, re-activate route 47 from the Macy's Flow route row.

### Step 10 (2026-11-30): WKE1000 orders refused by SPARS - item lists e-mailed to the client
- **What was done**: query over Orders (status ERROR) + latest OrderData 'ERP-ERROR' found 42 orders / 31 items not set up in
  SPARS, plus 1 order (175408, item WEVIV03KB2NA1) refused as "exclusive item for other customer(s)". Two private artifact
  pages with ready-to-copy e-mails; the user sent both e-mails.
- **Open**: Re-Process the orders after the client sets up / allows the items; re-run the query to see what is still blocked.
