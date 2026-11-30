using eSyncMate.DB;
using eSyncMate.DB.Entities;
using eSyncMate.Processor.Models;
using Hangfire;
using System.Data;
using System.Diagnostics;

namespace eSyncMate.Processor.Managers
{
    public class RouteEngine
    {
        private readonly IConfiguration _config;

        // Configuration flag to switch between in-process and external process execution
        private bool UseExternalProcess => _config?.GetValue<bool>("RouteEngine:UseExternalProcess") ?? false;
        private string ExternalProcessPath
        {
            get
            {
                var configPath = _config?.GetValue<string>("RouteEngine:ExternalProcessPath") ?? "RouteWorker\\eSyncMate.RouteWorker.exe";

                // If it's a relative path, resolve it relative to the application directory
                if (!Path.IsPathRooted(configPath))
                {
                    var appDirectory = AppDomain.CurrentDomain.BaseDirectory;
                    return Path.Combine(appDirectory, configPath);
                }

                return configPath;
            }
        }

        public RouteEngine(IConfiguration config)
        {
            _config = config;
        }

        // Reads ApplicationSettings.TagValue on every call: 'RouteLockTimeoutMinutes_<TypeId>' for that
        // route type (e.g. RouteLockTimeoutMinutes_75 for the long Walmart bulk upload), else the global
        // 'RouteLockTimeoutMinutes'. Falls back to 60 if the rows are missing, invalid, or DB is unreachable.
        private static int GetRouteLockTimeoutMinutes(int routeTypeId)
        {
            foreach (string l_TagName in new[] { $"RouteLockTimeoutMinutes_{routeTypeId}", "RouteLockTimeoutMinutes" })
            {
                try
                {
                    DataTable dt = PublicFunctions.GetDataFromApplicationSettings(
                        l_TagName, CommonUtils.ConnectionString);

                    if (dt != null && dt.Rows.Count > 0
                        && int.TryParse(Convert.ToString(dt.Rows[0]["TagValue"]), out int mins)
                        && mins > 0)
                    {
                        return mins;
                    }
                }
                catch { /* try the next setting, then the default */ }
            }

            return 60;
        }

        /// <summary>
        /// Execute route using external console app process
        /// This provides process isolation and better resource management
        /// </summary>
        public void ExecuteExternal(int routeId)
        {
            ExecuteExternal(routeId, false);
        }

        // Task 00011 [P2-04]: testRun = run once although the route is In-Active (developer test run before activation).
        // The route keeps its Status, schedule and JobID; nothing is scheduled or removed.
        private void ExecuteExternal(int routeId, bool testRun)
        {
            Routes route = new Routes();
            string dbLockToken = null;
            var routeLock = new DB.Entities.RouteExecutionLock();

            try
            {
                route.UseConnection(CommonUtils.ConnectionString);
                route.Id = routeId;

                if (!route.GetObject().IsSuccess)
                {
                    return;
                }

                if (route.Status.ToUpper() == "IN-ACTIVE" && !testRun)
                {
                    this.RemoveRouteJob(route);
                    return;
                }

                if (testRun)
                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo, $"TEST RUN of route [{routeId}] (status {route.Status}) - started by a developer, the schedule is not changed.", "", 1);

                // DB-based lock: prevents re-dispatch if Processor restarts while RouteWorker is running
                routeLock.UseConnection(CommonUtils.ConnectionString);
                dbLockToken = routeLock.AcquireLock(route.CustomerName, route.TypeId, routeId, GetRouteLockTimeoutMinutes(route.TypeId));
                if (dbLockToken == null)
                {
                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo, $"Route [{routeId}] is already running (DB lock held), skipping.", "", 1);
                    return;
                }

                // ── HA TESTING MODE ────────────────────────────────────────────────
                // When RouteEngine:DryRunMode=true, skip spawning RouteWorker.exe and
                // just log start/end directly in the Processor. Avoids the cost of
                // launching a child .NET process every 5 minutes during HA testing.
                //if (_config?.GetValue<bool>("RouteEngine:DryRunMode") == true)
                //{
                //    long dryLogId = DB.Entities.RouteExecutionLogger.LogStart(
                //        CommonUtils.ConnectionString,
                //        route.Id, route.Name, route.TypeId, "RouteEngine.ExternalDryRun");
                //    route.SaveLog(Declarations.LogTypeEnum.Info,
                //        $"[RouteEngine] DryRunMode=true — skipping external process for route [{routeId}].", "", 1);
                //    Thread.Sleep(200);
                //    DB.Entities.RouteExecutionLogger.LogEnd(
                //        CommonUtils.ConnectionString, dryLogId, "Completed");
                //    return;
                //}

                // ========== FLOW-BASED INVENTORY COORDINATION (External) ==========
                if (InventoryRouteHelper.IsInventoryRoute(route.TypeId))
                {
                    var flowCoord = new DB.Entities.RouteAbortFlag();
                    flowCoord.UseConnection(CommonUtils.ConnectionString);
                    long flowId = flowCoord.GetFlowIdForRoute(routeId);

                    if (flowId > 0)
                    {
                        int[] inventoryTypeIds = InventoryRouteHelper.GetInventoryTypeIds();
                        bool othersRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, inventoryTypeIds);

                        if (othersRunning)
                        {
                            if (InventoryRouteHelper.IsFullFeedRoute(route.TypeId))
                            {
                                route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                    $"Route [{routeId}] (Full Feed) — other inventory routes in Flow [{flowId}] are running. Waiting.", "", 1);

                                int pollSeconds = 30;
                                int maxWaitSeconds = 30 * 60;
                                int elapsed = 0;

                                while (othersRunning && elapsed < maxWaitSeconds)
                                {
                                    Thread.Sleep(pollSeconds * 1000);
                                    elapsed += pollSeconds;
                                    othersRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, inventoryTypeIds);
                                }

                                if (othersRunning)
                                {
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] (Full Feed) — timed out after 30 minutes waiting. Skipping.", "", 1);
                                    return;
                                }

                                route.SaveLog(Declarations.LogTypeEnum.Info,
                                    $"Route [{routeId}] (Full Feed) — other routes finished after {elapsed}s. Proceeding.", "", 1);
                            }
                            else if (InventoryRouteHelper.IsUploadRoute(route.TypeId))
                            {
                                // Upload route — if a Full Feed is running, exit immediately (Full Feed has top priority).
                                // Otherwise, if a Differential is running, WAIT for it to finish, then proceed.
                                int[] fullFeedTypeIds = InventoryRouteHelper.GetFullFeedTypeIds();
                                bool fullFeedRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, fullFeedTypeIds);

                                if (fullFeedRunning)
                                {
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] (Upload) — a Full Feed is running in Flow [{flowId}]. Skipping.", "", 1);
                                    return;
                                }

                                int[] diffTypeIds = InventoryRouteHelper.GetDifferentialTypeIds();
                                bool diffRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, diffTypeIds);

                                if (diffRunning)
                                {
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] (Upload) — a Differential is running in Flow [{flowId}]. Waiting for it to complete.", "", 1);

                                    int pollSeconds = 30;
                                    int maxWaitSeconds = 30 * 60;
                                    int elapsed = 0;

                                    while (diffRunning && elapsed < maxWaitSeconds)
                                    {
                                        Thread.Sleep(pollSeconds * 1000);
                                        elapsed += pollSeconds;
                                        diffRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, diffTypeIds);
                                    }

                                    if (diffRunning)
                                    {
                                        route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                            $"Route [{routeId}] (Upload) — timed out after 30 minutes waiting for Differential. Skipping.", "", 1);
                                        return;
                                    }

                                    route.SaveLog(Declarations.LogTypeEnum.Info,
                                        $"Route [{routeId}] (Upload) — Differential finished after {elapsed}s. Proceeding.", "", 1);
                                }
                                else
                                {
                                    // Neither Full Feed nor Differential is running — only other uploads. Skip as before.
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] — another inventory route in Flow [{flowId}] is running. Skipping.", "", 1);
                                    return;
                                }
                            }
                            else
                            {
                                route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                    $"Route [{routeId}] — another inventory route in Flow [{flowId}] is running. Skipping.", "", 1);
                                return;
                            }
                        }
                    }
                }

                // Debug: Log paths
                var exePath = ExternalProcessPath;
                var workingDir = Path.GetDirectoryName(exePath) ?? Directory.GetCurrentDirectory();

                route.SaveLog(Declarations.LogTypeEnum.Info, $"Starting external process for route [{routeId}]. Path: {exePath}", "", 1);

                if (!File.Exists(exePath))
                {
                    var errorMsg = $"RouteWorker exe not found at: {exePath}";
                    route.SaveLog(Declarations.LogTypeEnum.Error, errorMsg, "", 1);
                    return;
                }

                // Spawn external process
                var processInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = testRun ? $"--routeId {routeId} --testRun" : $"--routeId {routeId}",
                    UseShellExecute = false,
                    CreateNoWindow = false,  // Show window for debugging
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = workingDir
                };


                using var process = Process.Start(processInfo);

                if (process != null)
                {

                    // Read output asynchronously
                    string output = process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();

                    process.WaitForExit();

                    if (!string.IsNullOrEmpty(error))
                        Console.WriteLine($"[DEBUG] ExecuteExternal - Error: {error}");

                    if (process.ExitCode != 0)
                    {
                        route.SaveLog(Declarations.LogTypeEnum.Error, $"External process failed for route [{routeId}]", $"Output: {output}\nError: {error}", 1);
                    }
                    else
                    {
                        route.SaveLog(Declarations.LogTypeEnum.Info, $"External process completed for route [{routeId}]", output, 1);
                    }
                }
                else
                {
                    route.SaveLog(Declarations.LogTypeEnum.Error, $"Failed to start external process for route [{routeId}]", "", 1);
                }
            }
            catch (Exception ex)
            {
                route.SaveLog(Declarations.LogTypeEnum.Exception, $"Error spawning external process for route [{routeId}]", ex.ToString(), 1);
            }
            finally
            {
                // Release DB lock
                if (!string.IsNullOrEmpty(dbLockToken))
                {
                    try { routeLock.ReleaseLock(dbLockToken); }
                    catch
                    {
                        try
                        {
                            var fallback = new DB.Entities.RouteExecutionLock();
                            fallback.UseConnection(CommonUtils.ConnectionString);
                            fallback.ReleaseLock(dbLockToken);
                        }
                        catch { /* stale lock cleanup will handle */ }
                    }
                }
            }
        }

        /// <summary>
        /// Task 00011 [P2-04]: run a route once although it is In-Active, for a developer testing a new customer before
        /// activation. Status, schedule and JobID stay as they are. Only for the onboarding API (Developer role).
        /// </summary>
        public void ExecuteTestRunWithNotification(int routeId, long notificationId)
        {
            try
            {
                ExecuteTestRun(routeId);
                eSyncMate.DB.Entities.Notifications.UpdateNotification(
                    CommonUtils.ConnectionString, notificationId, "COMPLETED", "Test run completed.");
            }
            catch (Exception ex)
            {
                eSyncMate.DB.Entities.Notifications.UpdateNotification(
                    CommonUtils.ConnectionString, notificationId, "FAILED", $"Test run failed: {ex.Message}");
            }
        }

        /// <summary>Task 00011 [P2-04]: one run of the route, also when it is In-Active (see ExecuteTestRunWithNotification).</summary>
        public void ExecuteTestRun(int routeId)
        {
            if (UseExternalProcess)
            {
                ExecuteExternal(routeId, true);
                return;
            }

            ExecuteInProcess(routeId, true);
        }

        public void ExecuteWithNotification(int routeId, long notificationId)
        {
            try
            {
                Execute(routeId);
                eSyncMate.DB.Entities.Notifications.UpdateNotification(
                    CommonUtils.ConnectionString, notificationId, "COMPLETED", "Route completed successfully.");
            }
            catch (Exception ex)
            {
                eSyncMate.DB.Entities.Notifications.UpdateNotification(
                    CommonUtils.ConnectionString, notificationId, "FAILED", $"Route failed: {ex.Message}");
            }
        }

        public void Execute(int routeId)
        {
            if (UseExternalProcess)
            {
                ExecuteExternal(routeId);
                return;
            }

            ExecuteInProcess(routeId, false);
        }

        private void ExecuteInProcess(int routeId, bool testRun)
        {
            Routes route = new Routes();
            string dbLockToken = null;
            long execLogId = 0;
            var routeLock = new DB.Entities.RouteExecutionLock();

            try
            {
                route.UseConnection(CommonUtils.ConnectionString);

                route.Id = routeId;
                if (!route.GetObject().IsSuccess)
                {
                    return;
                }
                if (route.Status.ToUpper() == "IN-ACTIVE" && !testRun)
                {
                    this.RemoveRouteJob(route);
                    return;
                }

                if (testRun)
                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo, $"TEST RUN of route [{routeId}] (status {route.Status}) - started by a developer, the schedule is not changed.", "", 1);

                // DB-based lock: cross-process self-lock for all routes
                routeLock.UseConnection(CommonUtils.ConnectionString);
                dbLockToken = routeLock.AcquireLock(route.CustomerName, route.TypeId, routeId, GetRouteLockTimeoutMinutes(route.TypeId));
                if (dbLockToken == null)
                {
                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo, $"Route [{routeId}] is already running (DB lock held), skipping.", "", 1);
                    return;
                }

                //execLogId = DB.Entities.RouteExecutionLogger.LogStart(
                //    CommonUtils.ConnectionString,
                //    route.Id, route.Name, route.TypeId, "InProcess");

                //// ── HA TESTING MODE ────────────────────────────────────────────────
                //// When RouteEngine:DryRunMode=true, skip actual dispatch (no partner APIs hit).
                //if (_config?.GetValue<bool>("RouteEngine:DryRunMode") == true)
                //{
                //    route.SaveLog(Declarations.LogTypeEnum.Info,
                //        $"[RouteEngine] DryRunMode=true — skipping dispatch for route [{routeId}].", "", 1);
                //    Thread.Sleep(200);
                //    DB.Entities.RouteExecutionLogger.LogEnd(
                //        CommonUtils.ConnectionString, execLogId, "Completed");
                //    return;
                //}

                // ========== FLOW-BASED INVENTORY COORDINATION ==========
                // For inventory routes only:
                // - Non-Full-Feed: SKIP if another inventory route in the same Flow is running
                // - Full Feed (TypeId=7): WAIT for other inventory routes to finish, then proceed
                if (InventoryRouteHelper.IsInventoryRoute(route.TypeId))
                {
                    var flowCoord = new DB.Entities.RouteAbortFlag();
                    flowCoord.UseConnection(CommonUtils.ConnectionString);
                    long flowId = flowCoord.GetFlowIdForRoute(routeId);

                    if (flowId > 0)
                    {
                        int[] inventoryTypeIds = InventoryRouteHelper.GetInventoryTypeIds();
                        bool othersRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, inventoryTypeIds);

                        if (othersRunning)
                        {
                            if (InventoryRouteHelper.IsFullFeedRoute(route.TypeId))
                            {
                                // Full Feed has PRIORITY — wait for others to finish
                                route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                    $"Route [{routeId}] (Full Feed) — other inventory routes in Flow [{flowId}] are running. Waiting for them to finish.", "", 1);

                                int pollSeconds = 30;
                                int maxWaitSeconds = 30 * 60; // 30 minutes
                                int elapsed = 0;

                                while (othersRunning && elapsed < maxWaitSeconds)
                                {
                                    Thread.Sleep(pollSeconds * 1000);
                                    elapsed += pollSeconds;
                                    othersRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, inventoryTypeIds);
                                }

                                if (othersRunning)
                                {
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] (Full Feed) — timed out after 30 minutes waiting. Skipping.", "", 1);
                                    return;
                                }

                                route.SaveLog(Declarations.LogTypeEnum.Info,
                                    $"Route [{routeId}] (Full Feed) — other routes finished after {elapsed}s. Proceeding.", "", 1);
                            }
                            else if (InventoryRouteHelper.IsUploadRoute(route.TypeId))
                            {
                                // Upload route — if a Full Feed is running, exit immediately (Full Feed has top priority).
                                // Otherwise, if a Differential is running, WAIT for it to finish, then proceed.
                                int[] fullFeedTypeIds = InventoryRouteHelper.GetFullFeedTypeIds();
                                bool fullFeedRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, fullFeedTypeIds);

                                if (fullFeedRunning)
                                {
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] (Upload) — a Full Feed is running in Flow [{flowId}]. Skipping.", "", 1);
                                    return;
                                }

                                int[] diffTypeIds = InventoryRouteHelper.GetDifferentialTypeIds();
                                bool diffRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, diffTypeIds);

                                if (diffRunning)
                                {
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] (Upload) — a Differential is running in Flow [{flowId}]. Waiting for it to complete.", "", 1);

                                    int pollSeconds = 30;
                                    int maxWaitSeconds = 30 * 60;
                                    int elapsed = 0;

                                    while (diffRunning && elapsed < maxWaitSeconds)
                                    {
                                        Thread.Sleep(pollSeconds * 1000);
                                        elapsed += pollSeconds;
                                        diffRunning = flowCoord.IsOtherFlowInventoryRouteRunning(flowId, routeId, diffTypeIds);
                                    }

                                    if (diffRunning)
                                    {
                                        route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                            $"Route [{routeId}] (Upload) — timed out after 30 minutes waiting for Differential. Skipping.", "", 1);
                                        return;
                                    }

                                    route.SaveLog(Declarations.LogTypeEnum.Info,
                                        $"Route [{routeId}] (Upload) — Differential finished after {elapsed}s. Proceeding.", "", 1);
                                }
                                else
                                {
                                    // Neither Full Feed nor Differential is running — only other uploads. Skip as before.
                                    route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                        $"Route [{routeId}] — another inventory route in Flow [{flowId}] is running. Skipping.", "", 1);
                                    return;
                                }
                            }
                            else
                            {
                                // Non-Full-Feed inventory route — SKIP
                                route.SaveLog(Declarations.LogTypeEnum.RouteInfo,
                                    $"Route [{routeId}] — another inventory route in Flow [{flowId}] is running. Skipping.", "", 1);
                                return;
                            }
                        }
                    }
                }

                if (route.TypeId == Convert.ToInt32(RouteTypesEnum.InventoryFeed))
                {
                    InventoryFeedRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.GetOrders))
                {
                    GetOrdersRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CreateOrder))
                {
                    CreateOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.GetOrderStatus))
                {
                    GetOrderStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ASN))
                {
                    ASNRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CreateInvoice))
                {
                    CreateInvoiceRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSFullInventoryFeed) || route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed))
                {
                    SCSFullInventoryFeedRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSPlaceOrder))
                {
                    SCSPlaceOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSOrderStatus))
                {
                    SCSOrderStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSASN))
                {
                    SCSASNRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSInvoice))
                {
                    SCSInvoiceRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ItemTypesReportRequest))
                {
                    ItemTypesReportRequest.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ItemTypesProcessing))
                {
                    ItemTypesProcessing.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ProductTypeAttributes))
                {
                    ProductTypeAttributes.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ProductCatalog))
                {
                    ProductCatalog.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ProductCatalogStatus))
                {
                    ProductCatalogStatus.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSItemPrices))
                {
                    SCSItemPrices.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSUpdateInventory))
                {
                    SCSUpdateInventory.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSGetOrders))
                {
                    SCSGetOrders.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CarrierLoadTender))
                {
                    CarrierLoadTenderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CarrierLoadTender990))
                {
                    CarrierLoadTenderAcknowledgmentRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CarrierLoadTender214))
                {
                    CarrierLoadTenderResponseRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CarrierLoadTender214X6))
                {
                    CarrierLoadTender214X6Route.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CLTAddressUpdate))
                {
                    CLTAddressUpdateRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.BulkUploadPrices))
                {
                    BulkUploadPricesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.BulkUploadOldPrices))
                {
                    BulkUploadOldPricesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ASNShipmentNotification))
                {
                    ASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSCancelOrder))
                {
                    SCSCancelOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.CancellationLines))
                {
                    CancellationLinesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.DeleteCustomerProductCatalog))
                {
                    DeleteCustomerProductCatalogRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartUploadInventory))
                {
                    WalmartUploadInventoryRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartBulkInventoryUpload))
                {
                    WalmartBulkUploadInventoryRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartBulkInventoryStatus))
                {
                    WalmartInventoryStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartGetOrders))
                {
                    WalmartGetOrdersRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartASNShipmentNotification))
                {
                    WalmartASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartCancellationLines))
                {
                    WalmartCancellationLinesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.DownloadItemsData))
                {
                    DownloadTargetItemsRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.TargetProductSync))
                {
                    TargetProductSyncRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartGetCancelledOrders))
                {
                    WalmartGetCancelledOrdersRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.WalmartSendCancellationsToERP))
                {
                    WalmartSendCancellationsToERPRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShopifyInventoryUpload))
                {
                    ShopifyInventoryUploadRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShopifyProductSync))
                {
                    ShopifyProductSyncRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShopifyGetOrders))
                {
                    ShopifyGetOrdersRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShopifyASNShipmentNotification))
                {
                    ShopifyASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShopifyCancellationLines))
                {
                    ShopifyCancellationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShopifyGetCancelledOrders))
                {
                    ShopifyGetCancelledOrdersRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSBulkItemPrices))
                {
                    SCSBulkItemPricesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.GetPurchaseOrder850))
                {
                    GetPurchaseOrder850Route.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.Download855FromFTP))
                {
                    Download855FromFTPRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.Download846FromFTP))
                {
                    Download846FromFTPRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.Download856FromFTP))
                {
                    Download856FromFTPRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.Download810FromFTP))
                {
                    Download810FromFTPRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.VeeqoUpdateProductsQTY))
                {
                    Task task = VeeqoUpdatedProductsQTYRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.VeeqoGetSO))
                {
                    Task task = VeeqoGetSORoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.VeeqoCreateNewProducts))
                {
                    Task task = VeeqoCreateNewProductsRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ShipStationUpdateSKUStocklevels))
                {
                    Task task = ShipStationUpdateSKUStocklevelsRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MacysInventoryUpload))
                {
                    MacysUpdateInventory.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MacysBulkItemPrices))
                {
                    MacysBulkItemPricesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MacysGetOrders))
                {
                    MacysGetOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MacysASNShipmentNotification))
                {
                    MacysASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MacysCancellationLines))
                {
                    MacysCancellationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.TargetPlusInventoryFeedWHSWise))
                {
                    TargetPlusInventoryFeedWHSWiseRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.AmazonInventoryUpload))
                {
                    AmazonUploadInventoryRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.AmazonGetOrders))
                {
                    AmazonGetOrdersRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.AmazonInventoryStatus))
                {
                    AmazonInventoryStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.AmazonASNShipmentNotification))
                {
                    AmazonASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesWHSWInventoryUpload))
                {
                    LowesUploadWarehouseWiseInventoryRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesWHSWInventoryStatus))
                {
                    LowesWHSWInventoryStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesInventoryUpload))
                {
                    LowesUpdateInventory.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesBulkItemPrices))
                {
                    LowesBulkItemPricesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesGetOrders))
                {
                    LowesGetOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesASNShipmentNotification))
                {
                    LowesASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesCancellationLines))
                {
                    LowesCancellationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesPriceImport))
                {
                    LowesPriceImportRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.LowesPriceImportStatus))
                {
                    LowesPriceImportStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.RepaintGetOrders))
                {
                    RepaintGetOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.RepaintCreateOrder))
                {
                    RepaintCreateOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.RepaintGenerate855))
                {
                    RepaintGenerate855Route.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.Download856FromShipStation))
                {
                    Download856FromShipStationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.GenerateEDI856ForRepaintRoute))
                {
                    GenerateEDI856ForRepaintRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.GenerateEDI810ForRepaintRoute))
                {
                    GenerateEDI810ForRepaintRoute.Execute(_config, route);
                }
                ////////Knot Api///
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotInventoryUpload))
                {
                    KnotUpdateInventory.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotBulkItemPrices))
                {
                    KnotBulkItemPricesRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotGetOrders))
                {
                    KnotGetOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotASNShipmentNotification))
                {
                    KnotASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotCancellationLines))
                {
                    KnotCancellationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotWHSWInventoryUpload))
                {
                    KnotStockImportRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotWHSWInventoryStatus))
                {
                    KnotStockImportStatusRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotPriceImport))
                {
                    KnotPriceImportRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.KnotPriceImportStatus))
                {
                    KnotPriceImportStatusRoute.Execute(_config, route);
                }

                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MichealInventoryUpload))
                {
                    MichealUpdateInventory.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MichealBulkItemPrices))
                {
                    MichealUpdatePrice.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MichealGetOrders))
                {
                    MichealGetOrderRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MichealASNShipmentNotification))
                {
                    MichealASNShipmentNotificationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.MichealCancellationLines))
                {
                    MichealCancellationRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.AmazonWHSWInventoryUpload))
                {
                    AmazonUploadWarehouseWiseInventoryRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.StaleLockCleanup))
                {
                    StaleLockCleanupRoute.Execute(_config, route);
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.ErrorOrderRetry))
                {
                    ErrorOrderRetryRoute.Execute(_config, route);
                }

                //DB.Entities.RouteExecutionLogger.LogEnd(
                //    CommonUtils.ConnectionString, execLogId, "Completed");
            }
            catch (Exception ex)
            {
                route.SaveLog(Declarations.LogTypeEnum.Exception, ex.Message, ex.ToString(), 1);

                //DB.Entities.RouteExecutionLogger.LogEnd(
                //    CommonUtils.ConnectionString, execLogId, "Error", ex.Message);
            }
            finally
            {
                // Release DB lock
                if (!string.IsNullOrEmpty(dbLockToken))
                {
                    try { routeLock.ReleaseLock(dbLockToken); }
                    catch
                    {
                        try
                        {
                            var fallback = new DB.Entities.RouteExecutionLock();
                            fallback.UseConnection(CommonUtils.ConnectionString);
                            fallback.ReleaseLock(dbLockToken);
                        }
                        catch { /* stale lock cleanup will handle */ }
                    }
                }
            }
        }

        public void Schedule(int routeId)
        {
            Routes route = new Routes();

            try
            {
                route.UseConnection(CommonUtils.ConnectionString);

                route.Id = routeId;
                if (!route.GetObject().IsSuccess)
                {
                    Console.WriteLine($"[ERROR] Invalid Route! [{routeId}]");
                    return;
                }

                this.SetupRouteJob(route);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] Schedule failed for route [{routeId}]: {ex.Message}");
            }
        }

        public string SetupRouteJob(Routes route)
        {

            RouteEngine l_Engine = this;

            if (route.FrequencyType == "Minutely")
            {
                RecurringJob.AddOrUpdate($"Route [{route.Id}]",() => l_Engine.Execute(route.Id),$"*/{route.RepeatCount} * * * *",TimeZoneInfo.Local);
            }
            else if (route.FrequencyType == "Hourly")
            {
                RecurringJob.AddOrUpdate($"Route [{route.Id}]",() => l_Engine.Execute(route.Id),$"0 */{route.RepeatCount} * * *",TimeZoneInfo.Local);
            }
            else if (route.FrequencyType == "Daily")
            {
                if (string.IsNullOrEmpty(route.ExecutionTime))
                {
                    RecurringJob.AddOrUpdate($"Route [{route.Id}]", () => l_Engine.Execute(route.Id), Cron.Daily, TimeZoneInfo.Local);
                }
                else
                {
                    foreach (string time in route.ExecutionTime.Split(","))
                    {
                        string[] split = time.Split(":");
                        RecurringJob.AddOrUpdate($"Route [{route.Id}] at [{time}]", () => l_Engine.Execute(route.Id), Cron.Daily(Convert.ToInt32(split[0]), Convert.ToInt32(split[1])), TimeZoneInfo.Local);
                    }
                }
            }
            else if (route.FrequencyType == "Weekly")
            {
                foreach (string weekday in route.WeekDays.Split(","))
                {
                    if (string.IsNullOrEmpty(route.ExecutionTime))
                    {
                        RecurringJob.AddOrUpdate($"Route [{route.Id}] on [{weekday}]", () => l_Engine.Execute(route.Id), Cron.Weekly(Enum.Parse<DayOfWeek>(weekday)), TimeZoneInfo.Local);
                    }
                    else
                    {
                        foreach (string time in route.ExecutionTime.Split(","))
                        {
                            string[] split = time.Split(":");
                            RecurringJob.AddOrUpdate($"Route [{route.Id}] on [{weekday}] at [{time}]", () => l_Engine.Execute(route.Id), Cron.Weekly(Enum.Parse<DayOfWeek>(weekday), Convert.ToInt32(split[0]), Convert.ToInt32(split[1])), TimeZoneInfo.Local);
                        }
                    }
                }
            }
            else if (route.FrequencyType == "Monthly")
            {
                foreach (string day in route.OnDay.Split(","))
                {
                    if (string.IsNullOrEmpty(route.ExecutionTime))
                    {
                        RecurringJob.AddOrUpdate($"Route [{route.Id}] on [{day}]", () => l_Engine.Execute(route.Id), Cron.Monthly(Convert.ToInt32(day)), TimeZoneInfo.Local);
                    }
                    else
                    {
                        foreach (string time in route.ExecutionTime.Split(","))
                        {
                            string[] split = time.Split(":");
                            RecurringJob.AddOrUpdate($"Route [{route.Id}] on [{day}] at [{time}]", () => l_Engine.Execute(route.Id), Cron.Monthly(Convert.ToInt32(day), Convert.ToInt32(split[0]), Convert.ToInt32(split[1])), TimeZoneInfo.Local);
                        }
                    }
                }
            }

            return $"Route [{route.Id}]";
        }

        public void RemoveRouteJob(Routes route)
        {
            if (route.FrequencyType == "Minutely")
            {
                RecurringJob.RemoveIfExists($"Route [{route.Id}]");
            }
            else if (route.FrequencyType == "Hourly")
            {
                RecurringJob.RemoveIfExists($"Route [{route.Id}]");
            }
            else if (route.FrequencyType == "Daily")
            {
                if (string.IsNullOrEmpty(route.ExecutionTime))
                {
                    RecurringJob.RemoveIfExists($"Route [{route.Id}]");
                }
                else
                {
                    foreach (string time in route.ExecutionTime.Split(","))
                    {
                        RecurringJob.RemoveIfExists($"Route [{route.Id}] at [{time}]");
                    }
                }
            }
            else if (route.FrequencyType == "Weekly")
            {
                foreach (string weekday in route.WeekDays.Split(","))
                {
                    if (string.IsNullOrEmpty(route.ExecutionTime))
                    {
                        RecurringJob.RemoveIfExists($"Route [{route.Id}] on [{weekday}]");
                    }
                    else
                    {
                        foreach (string time in route.ExecutionTime.Split(","))
                        {
                            RecurringJob.RemoveIfExists($"Route [{route.Id}] on [{weekday}] at [{time}]");
                        }
                    }
                }
            }
            else if (route.FrequencyType == "Monthly")
            {
                foreach (string day in route.OnDay.Split(","))
                {
                    if (string.IsNullOrEmpty(route.ExecutionTime))
                    {
                        RecurringJob.RemoveIfExists($"Route [{route.Id}] on [{day}]");
                    }
                    else
                    {
                        foreach (string time in route.ExecutionTime.Split(","))
                        {
                            RecurringJob.RemoveIfExists($"Route [{route.Id}] on [{day}] at [{time}]");
                        }
                    }
                }
            }
        }

        private void TriggerJob(Routes route)
        {

            RouteEngine l_Engine = this;

            if (route.FrequencyType == "Minutely")
            {
                RecurringJob.Trigger(route.JobID);
            }
            else if (route.FrequencyType == "Hourly")
            {
                RecurringJob.Trigger(route.JobID);
            }
        }


    }
}
