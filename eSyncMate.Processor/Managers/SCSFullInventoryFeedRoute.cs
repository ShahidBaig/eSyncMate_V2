using eSyncMate.DB;
using eSyncMate.DB.Entities;
using eSyncMate.Processor.Connections;
using eSyncMate.Processor.Models;
using Intercom.Core;
using Intercom.Data;
using JUST;
using Newtonsoft.Json;
using RestSharp;
using RestSharp.Authenticators.OAuth;
using RestSharp.Authenticators;
using System.Data;
using static eSyncMate.DB.Declarations;
using static eSyncMate.Processor.Models.SCSInventoryFeedModel;

namespace eSyncMate.Processor.Managers
{
    public class SCSFullInventoryFeedRoute
    {
        // A page SPARS does not answer properly (not HTTP 200, or no body) is asked for again this many times in a row,
        // waiting a little longer each time; then the run stops with an error instead of asking for ever.
        private const int MaxEmptyResponses = 5;
        private const int EmptyResponseWaitMs = 3000;

        // SPARS: Success false, Code 407 "No items are configured against provided Customer ID." - the customer has no
        // inventory feed in SPARS. The run is an error and nothing is acknowledged. Every other Success false stays as it was (and is logged).
        private const int SparsNoItemsConfiguredCode = 407;

        // SPARS uses the same Code 407 for a Differential feed with nothing changed since the last pull:
        // "No records exists for Differential-Feed of [WKE1000]". That is not an error: the run ends Completed with nothing to save.
        private const string SparsNoDifferentialRecordsText = "No records exist";

        public  static void Execute(IConfiguration config, Routes route)
        {
            int userNo = 1;
            string destinationData = string.Empty;
            string sourceData = string.Empty;
            string transformedData = string.Empty;
            SCSInventory l_SCSInventory = new SCSInventory();
            string Body = string.Empty;
            int TotalPages = 0;
            DataTable l_dataTable = new DataTable();
            DB.Entities.SCSInventoryFeed l_SCSInventoryFeed = new DB.Entities.SCSInventoryFeed();
            DataTable l_TempData = new DataTable();
            int l_CurrentPage = 0;
            bool l_Process = false;
            InventoryBatchWise l_InventoryBatchWise = new InventoryBatchWise();
            l_InventoryBatchWise.BatchID = Guid.NewGuid().ToString();
            DB.Entities.RouteExecutionLock l_RouteLock = new DB.Entities.RouteExecutionLock();

            try
            {
                ConnectorDataModel? l_SourceConnector = ConnectorDataModel.Deserialize(route.SourceConnectorObject.Data);
                ConnectorDataModel? l_DestinationConnector = ConnectorDataModel.Deserialize(route.DestinationConnectorObject.Data);

                // ========== CONNECTOR VALIDATION ==========
                if (l_SourceConnector == null)
                {
                    route.SaveLog(LogTypeEnum.Error, "Source Connector is not setup properly", string.Empty, userNo);
                    return;
                }

                if (l_DestinationConnector == null)
                {
                    route.SaveLog(LogTypeEnum.Error, "Destination Connector is not setup properly", string.Empty, userNo);
                    return;
                }

                // ========== CROSS-ROUTE CHECK ==========
                // Self-lock and same-route overlap already handled by RouteEngine/RouteWorker (Level 1)
                // Here we only CHECK if the other feed type is running for the same customer (Level 2)
                //
                // Full Feed running  ? Differential Feed skips (IsLocked check on Full TypeId)
                // Diff Feed running  ? Full Feed skips (IsLocked check on Diff TypeId)
                // Different customer ? no blocking (per-customer lock in RouteEngine)
                //
                l_RouteLock.UseConnection(l_DestinationConnector.ConnectionString);
                string customerID = l_DestinationConnector.CustomerID;

                if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSFullInventoryFeed))
                {
                    // Full Feed: check if Differential Feed is running for this customer
                    bool isDiffFeedRunning = l_RouteLock.IsLocked(
                        customerID,
                        Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed));

                    if (isDiffFeedRunning)
                    {
                        route.SaveLog(LogTypeEnum.RouteInfo, $"Differential Feed is running for customer [{customerID}], skipping Full Feed", string.Empty, userNo);
                        return;
                    }
                }
                else if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed))
                {
                    // Differential Feed: check if Full Feed is running for this customer
                    bool isFullFeedRunning = l_RouteLock.IsLocked(
                        customerID,
                        Convert.ToInt32(RouteTypesEnum.SCSFullInventoryFeed));

                    if (isFullFeedRunning)
                    {
                        route.SaveLog(LogTypeEnum.RouteInfo, $"Full Inventory Feed is running for customer [{customerID}], skipping Differential Feed", string.Empty, userNo);
                        return;
                    }
                }

                SCSFullInventoryFeedRoute.PrepareDataTableColumn(ref l_dataTable);

                route.SaveLog(LogTypeEnum.Info, $"Started executing route [{route.Id}]", string.Empty, userNo);

                if (l_SourceConnector.Parmeters != null)
                {
                    foreach (Models.Parameter l_Parameter in l_SourceConnector.Parmeters)
                    {
                        l_Parameter.Value = l_Parameter.Value.Replace("@CUSTOMERID@", route.SourcePartyObject.ERPCustomerID);
                    }
                }

                l_SCSInventoryFeed.UseConnection(l_DestinationConnector.ConnectionString);

                route.SaveLog(LogTypeEnum.Debug, $"SCSInventory GetObject Processing", string.Empty, userNo);
                
                l_InventoryBatchWise.StartDate = Convert.ToDateTime(DateTime.Now);
                l_InventoryBatchWise.Status = "Processing";
                l_InventoryBatchWise.RouteType = route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed)? "SCSDifferentialInventoryFeed" : "SCSFullInventoryFeed";
                l_InventoryBatchWise.CustomerID = l_DestinationConnector.CustomerID;

                l_SCSInventoryFeed.InsertInventoryBatchWise(l_InventoryBatchWise);

                string   l_LogTable = SCSInventoryFeed.GetLogTableName(l_DestinationConnector.ConnectionString, l_DestinationConnector.CustomerID);
                string[] l_LogCols  = !string.IsNullOrEmpty(l_LogTable)
                                       ? SCSInventoryFeed.GetLogTableColumns(l_DestinationConnector.ConnectionString, l_LogTable)
                                       : null;

                l_SCSInventoryFeed.GetViewList("CustomerID = " + PublicFunctions.FieldToParam(l_DestinationConnector.CustomerID, Declarations.FieldTypes.String), "*", ref l_TempData, "CurrentPage DESC");
                
                route.SaveLog(LogTypeEnum.Debug, $"SCSInventory GetObject Processed Successfully", string.Empty, userNo);

                if (l_TempData.Rows.Count > 0)
                {
                    l_CurrentPage = Convert.ToInt32(PublicFunctions.ConvertNull(l_TempData.Rows[0]["CurrentPage"], 0).ToString());
                    l_CurrentPage = l_CurrentPage + 1;
                    TotalPages = Convert.ToInt32(PublicFunctions.ConvertNull(l_TempData.Rows[0]["TotalPages"], 0).ToString());
                }
                else
                {
                    l_CurrentPage = 1;
                    TotalPages = 1;
                }

                l_TempData.Dispose();

                bool l_NoChanges = false;

                if (l_SourceConnector.ConnectivityType == ConnectorTypesEnum.Rest.ToString())
                {
                    int l_EmptyResponses = 0;
                    int l_PagesRead = 0, l_ItemsRead = 0;
                    bool l_Refused = false;

                    for (int i = l_CurrentPage; i <= TotalPages; i++)
                    {
                        int retryCount = 0;

                        getpage:
                        try
                        {
                            var data = new
                            {
                                CustomerID = l_SourceConnector.CustomerID,
                                PageNo = i
                            };

                            Body = JsonConvert.SerializeObject(data);

                            l_SCSInventory = GetSCSInventory(l_SourceConnector, route, Body, userNo, out string l_Failure);

                            if (l_SCSInventory == null)
                            {
                                l_EmptyResponses++;

                                if (l_EmptyResponses >= MaxEmptyResponses)
                                    throw new InvalidOperationException($"SPARS gave no inventory page {i} for [{l_SourceConnector.CustomerID}] in {MaxEmptyResponses} attempts. Last answer: {l_Failure}");

                                Thread.Sleep(EmptyResponseWaitMs * l_EmptyResponses);
                                i--;

                                continue;
                            }

                            l_EmptyResponses = 0;

                            if (!l_SCSInventory.Success && l_SCSInventory.Code == SparsNoItemsConfiguredCode)
                            {
                                // Differential feed, nothing changed: no data, no destination SP, no acknowledgement
                                if (route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed)
                                    && (l_SCSInventory.Message ?? string.Empty).Contains(SparsNoDifferentialRecordsText, StringComparison.OrdinalIgnoreCase))
                                {
                                    l_NoChanges = true;
                                    break;
                                }

                                // asking again cannot help, and the catch below must not retry it
                                l_Refused = true;

                                throw new InvalidOperationException($"SPARS has no inventory feed for [{l_SourceConnector.CustomerID}]: Code {l_SCSInventory.Code}, {l_SCSInventory.Message} Nothing was saved and nothing was acknowledged.");
                            }

                            TotalPages = l_SCSInventory.TotalPages;
                            l_dataTable.Rows.Clear();

                            if (l_SCSInventory.InventoryFeed != null)
                            {
                                var l_perItemJson = new List<string>();

                                foreach (var inventory in l_SCSInventory.InventoryFeed)
                                {
                                    DataRow row = l_dataTable.NewRow();

                                    row["CustomerID"] = inventory.CustomerID;
                                    row["ItemId"] = inventory.ItemId;
                                    row["CustomerItemCode"] = inventory.CustomerItemCode;
                                    row["ETA_Date"] = inventory.ETA_Date;
                                    row["ETA_Qty"] = inventory.ETA_Qty;
                                    row["Total_ATS"] = inventory.Total_ATS;
                                    row["ATS_L10"] = inventory.ATS_L10;
                                    row["ATS_L21"] = inventory.ATS_L21;
                                    row["ATS_L28"] = inventory.ATS_L28;
                                    row["ATS_L30"] = inventory.ATS_L30;
                                    row["ATS_L34"] = inventory.ATS_L34;
                                    row["ATS_L35"] = inventory.ATS_L35;
                                    row["ATS_L36"] = inventory.ATS_L36;
                                    row["ATS_L37"] = inventory.ATS_L37;
                                    row["ATS_L40"] = inventory.ATS_L40;
                                    row["ATS_L41"] = inventory.ATS_L41;
                                    row["ATS_L55"] = inventory.ATS_L55;
                                    row["ATS_L60"] = inventory.ATS_L60;
                                    row["ATS_L70"] = inventory.ATS_L70;
                                    row["ATS_L91"] = inventory.ATS_L91;
                                    row["ATS_L29"] = inventory.ATS_L29;
                                    row["ATS_L65"] = inventory.ATS_L65;
                                    row["ATS_L56"] = inventory.ATS_L56;
                                    row["ATS_L57"] = inventory.ATS_L57;

                                    row["CurrentPage"] = l_SCSInventory.CurrentPage;
                                    row["TotalPages"] = l_SCSInventory.TotalPages;

                                    l_dataTable.Rows.Add(row);
                                    l_perItemJson.Add(JsonConvert.SerializeObject(inventory));
                                }

                                route.SaveLog(LogTypeEnum.Debug, $"SCSInventory Bulk Insert Processing start...", string.Empty, userNo);

                                l_SCSInventoryFeed.CustomerID = l_DestinationConnector.CustomerID;
                                SCSInventoryFeed.BulkInsert(l_DestinationConnector.ConnectionString, "Temp_", l_dataTable);

                                // Log snapshot into per-customer log table
                                if (!string.IsNullOrEmpty(l_LogTable))
                                {
                                    SCSInventoryFeed.BulkInsertToLogTable(
                                        l_DestinationConnector.ConnectionString,
                                        l_LogTable,
                                        l_dataTable,
                                        l_InventoryBatchWise.BatchID,
                                        "DOWNLOAD",
                                        l_LogCols,
                                        "Updated");
                                }

                                // Insert per-item ERP JSON into customer-wise SCSInventoryFeedData table
                                SCSInventoryFeed.BulkInsertFeedData(
                                    l_DestinationConnector.ConnectionString,
                                    l_DestinationConnector.CustomerID,
                                    l_dataTable,
                                    l_InventoryBatchWise.BatchID,
                                    "ERP-RVD",
                                    l_perItemJson);

                                l_InventoryBatchWise.PageCount = i;
                                l_SCSInventoryFeed.UpdateInventoryBatchWisePageCount(l_InventoryBatchWise);

                                l_PagesRead++;
                                l_ItemsRead += l_dataTable.Rows.Count;

                                route.SaveLog(LogTypeEnum.Debug, $"SCSInventory Bulk Insert Processed...", string.Empty, userNo);

                                Thread.Sleep(500);
                            }
                        }
                        // once SPARS has failed MaxEmptyResponses times, or refused the customer, the error goes straight out: no more calls
                        catch (Exception) when (l_EmptyResponses < MaxEmptyResponses && !l_Refused)
                        {
                            if(retryCount <= 1)
                            {
                                retryCount++;
                                goto getpage;
                            }

                            throw;
                        }
                    }

                    // one line per run in the route log (Info / Debug lines are not saved)
                    if (l_NoChanges)
                        route.SaveLog(LogTypeEnum.RouteInfo, $"ERP inventory for [{l_SourceConnector.CustomerID}] batch [{l_InventoryBatchWise.BatchID}]: no inventory changes in SPARS since the last pull ({l_SCSInventory?.Message}). Nothing to save.", string.Empty, userNo);
                    else
                        route.SaveLog(LogTypeEnum.RouteInfo, $"ERP inventory for [{l_SourceConnector.CustomerID}] batch [{l_InventoryBatchWise.BatchID}]: {l_PagesRead} page(s) with {l_ItemsRead} item(s) received from SPARS.", string.Empty, userNo);
                }

                if (!l_NoChanges && l_DestinationConnector.ConnectivityType == ConnectorTypesEnum.SqlServer.ToString())
                {
                    DBConnector connection = new DBConnector(l_DestinationConnector.ConnectionString);
                    DataTable l_Data = new DataTable();

                    l_DestinationConnector.Command = l_DestinationConnector.Command.Replace("@CUSTOMERID@", l_DestinationConnector.CustomerID);
                    l_DestinationConnector.Command = l_DestinationConnector.Command.Replace("@BATCHID@", "'"+l_InventoryBatchWise.BatchID+"'");

                    if (l_DestinationConnector.CommandType == "SP")
                    {
                        l_Process = connection.Execute(l_DestinationConnector.Command);
                    }

                    if (l_Process)
                    {
                        route.SaveLog(LogTypeEnum.Debug, $"SCSInventoryACK Processing start...", string.Empty, userNo);

                        string sourceResponse = SendSCSInventoryACK(l_SourceConnector);
                        route.SaveData("JSON", 0, sourceResponse, userNo);

                        route.SaveLog(LogTypeEnum.Debug, $"SCSInventoryACK Processed.", string.Empty, userNo);
                    }
                }

                l_InventoryBatchWise.Status = "Completed";
                l_InventoryBatchWise.RouteType = route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed) ? "SCSDifferentialInventoryFeed" : "SCSFullInventoryFeed";
                l_InventoryBatchWise.FinishDate = DateTime.Now;

                l_SCSInventoryFeed.UpdateInventoryBatchWise(l_InventoryBatchWise);

                route.SaveLog(LogTypeEnum.Info, $"Completed execution of route [{route.Id}]", string.Empty, userNo);
            }
            catch (Exception ex)
            {
                l_InventoryBatchWise.FinishDate = DateTime.Now;
                l_InventoryBatchWise.Status = "Error";
                l_InventoryBatchWise.RouteType = route.TypeId == Convert.ToInt32(RouteTypesEnum.SCSDifferentialInventoryFeed) ? "SCSDifferentialInventoryFeed" : "SCSFullInventoryFeed";

                l_SCSInventoryFeed.UpdateInventoryBatchWise(l_InventoryBatchWise);

                route.SaveLog(LogTypeEnum.Exception, $"Error executing the route [{route.Id}]", ex.ToString(), userNo);
            }
            finally
            {
                // Lock release is handled by RouteEngine/RouteWorker (Level 1)
                l_dataTable.Dispose();
            }
        }

        // p_Failure: why no page came back (HTTP status / transport error + the start of the body); empty when it did
        private static SCSInventory GetSCSInventory(ConnectorDataModel sourceConnector, Routes route, string Body, int userNo, out string p_Failure, int retryCount = 0)
        {
            RestResponse sourceResponse = null;

            p_Failure = string.Empty;

            try
            {
                SCSInventory l_SCSInventory = null;
                string sourceData = string.Empty;

                route.SaveLog(LogTypeEnum.Debug, Body, string.Empty, userNo);

                sourceResponse = RestConnector.Execute(sourceConnector, Body).GetAwaiter().GetResult();

                if (sourceResponse.StatusCode == System.Net.HttpStatusCode.OK && sourceResponse.Content != null)
                {
                    sourceData = sourceResponse.Content;
                    l_SCSInventory = JsonConvert.DeserializeObject<SCSInventory>(sourceData);

                    route.SaveData("JSON", 0, sourceResponse.Content, userNo);

                    // A page without items is a valid answer (nothing changed, or the customer has no feed in SPARS),
                    // but it leaves no trace anywhere else: keep what SPARS said so an empty run can be explained
                    // (only item-less answers: a page with items is never logged here, whatever its Success flag says)
                    if (l_SCSInventory != null && (l_SCSInventory.InventoryFeed == null || l_SCSInventory.InventoryFeed.Count == 0))
                    {
                        route.SaveLog(LogTypeEnum.RouteInfo,
                            $"SPARS [{sourceConnector.Url}] answered request {Body} with Success {l_SCSInventory.Success}, Code {l_SCSInventory.Code}, {(l_SCSInventory.InventoryFeed?.Count ?? 0)} item(s) (CurrentPage {l_SCSInventory.CurrentPage}, TotalPages {l_SCSInventory.TotalPages}): {l_SCSInventory.Message}",
                            sourceData.Length > 2000 ? sourceData.Substring(0, 2000) + "..." : sourceData, userNo);
                    }
                }

                if (l_SCSInventory == null)
                {
                    string l_Content = sourceResponse.Content ?? string.Empty;

                    p_Failure = $"HTTP {(int)sourceResponse.StatusCode} {sourceResponse.StatusCode}"
                              + (string.IsNullOrEmpty(sourceResponse.ErrorMessage) ? string.Empty : $", {sourceResponse.ErrorMessage}")
                              + (l_Content.Length == 0 ? ", empty body" : $", body: {(l_Content.Length > 500 ? l_Content.Substring(0, 500) + "..." : l_Content)}");

                    // the answer used to be dropped: without it nobody can tell why the feed gets no page
                    route.SaveLog(LogTypeEnum.Error, $"SPARS [{sourceConnector.Url}] gave no inventory page for request {Body}: {p_Failure}", l_Content, userNo);
                }

                return l_SCSInventory;
            }
            catch (Exception ex)
            {
                // retryCount + 1: with retryCount++ the same value was passed on and the retries never ended
                if (retryCount <= 2)
                    return GetSCSInventory(sourceConnector, route, Body, userNo, out p_Failure, retryCount + 1);

                throw new Exception(sourceResponse?.Content ?? "", ex);
            }
        }

        private static DataTable PrepareDataTableColumn(ref DataTable p_DataTable)
        {
            p_DataTable.Columns.Add("CustomerID", typeof(string));
            p_DataTable.Columns.Add("ItemId", typeof(string));
            p_DataTable.Columns.Add("CustomerItemCode", typeof(string));
            p_DataTable.Columns.Add("ETA_Date", typeof(string));
            p_DataTable.Columns.Add("ETA_Qty", typeof(int));
            p_DataTable.Columns.Add("Total_ATS", typeof(int));
            p_DataTable.Columns.Add("ATS_L10", typeof(int));
            p_DataTable.Columns.Add("ATS_L21", typeof(int));
            p_DataTable.Columns.Add("ATS_L28", typeof(int));
            p_DataTable.Columns.Add("ATS_L30", typeof(int));
            p_DataTable.Columns.Add("ATS_L34", typeof(int));
            p_DataTable.Columns.Add("ATS_L35", typeof(int));
            p_DataTable.Columns.Add("ATS_L36", typeof(int));
            p_DataTable.Columns.Add("ATS_L37", typeof(int));
            p_DataTable.Columns.Add("ATS_L40", typeof(int));
            p_DataTable.Columns.Add("ATS_L41", typeof(int));
            p_DataTable.Columns.Add("ATS_L55", typeof(int));
            p_DataTable.Columns.Add("ATS_L60", typeof(int));
            p_DataTable.Columns.Add("ATS_L70", typeof(int));
            p_DataTable.Columns.Add("ATS_L91", typeof(int));
            p_DataTable.Columns.Add("ATS_L29", typeof(int));
            p_DataTable.Columns.Add("ATS_L65", typeof(int));
            p_DataTable.Columns.Add("ATS_L56", typeof(int));
            p_DataTable.Columns.Add("ATS_L57", typeof(int));
            p_DataTable.Columns.Add("CurrentPage", typeof(int));
            p_DataTable.Columns.Add("TotalPages", typeof(int));

            return p_DataTable;
        }

        private static string SendSCSInventoryACK(ConnectorDataModel connector)
        {
            connector.Url = "inventory-feed-acknowledgement";
            connector.Method = "Post";
            connector.Parmeters = new List<Models.Parameter>();

            connector.Parmeters.Add(new Models.Parameter() { Name = "p_CustomerId", Value = connector.CustomerID });

            RestResponse sourceResponse = RestConnector.Execute(connector, "").GetAwaiter().GetResult();

            return sourceResponse.Content ?? "";
        }
    }
}
