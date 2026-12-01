using eSyncMate.Processor.Models;
using System.Data;
using System.Security.Claims;
using System.Linq;
using eSyncMate.DB.Entities;
using eSyncMate.DB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace eSyncMate.Processor.Managers
{
    public class FlowsManager
    {
        public static UsersClaimData GetCustomerNames(ClaimsIdentity claimsIdentity)
        {
            UsersClaimData userData = new UsersClaimData();

            var customerNameClaim = claimsIdentity.FindFirst("customerName")?.Value;

            if (!string.IsNullOrEmpty(customerNameClaim))
            {
                string[] valuesArray = customerNameClaim.Split(',').Select(id => $"'{id.Trim()}'").ToArray();
                userData.Flows = string.Join(",", valuesArray);
            }

            userData.UserType = claimsIdentity.FindFirst("userType")?.Value;

            return userData;
        }

        public static int GetUserId(ClaimsIdentity identity)
        {
            var l_UserIdStr = identity?.FindFirst("id")?.Value;
            return l_UserIdStr != null ? int.Parse(l_UserIdStr) : 0;
        }

        /// <summary>
        /// Save a flow and its route rows: the flow row, then per route ProcessUpdateDetail (Hangfire job, route Status /
        /// JobID, FlowHistory through Sp_LogAndUpdateRoute), then removed rows cleaned up - one transaction.
        /// Task 00011 [P4-08]: moved here unchanged from FlowsController.UpdateFlow, so the Flows screen and onboarding
        /// (activate / deactivate a flow) use the same code.
        /// </summary>
        public static FlowsResponseModel UpdateFlow(EditFlowDataModel flowModel, int userId, IConfiguration config, ILogger logger)
        {
            FlowsResponseModel l_Response = new();
            Result l_Result = new();
            DBConnector l_Connection = new DBConnector(CommonUtils.ConnectionString);
            bool l_Trans = false;
            try
            {
                Flows l_Flow = new();
                l_Flow.UseConnection(string.Empty, l_Connection);
                l_Trans = l_Connection.BeginTransaction();

                int l_UserIdVal = userId;

                if (flowModel.Id > 0)
                {
                    l_Flow.Id = flowModel.Id;
                    var l_GetResult = l_Flow.GetObject();
                    if (!l_GetResult.IsSuccess)
                    {
                        l_Result = Result.GetFailureResult();
                        l_Result.Description = $"Flow with ID {flowModel.Id} not found.";
                    }
                    else
                    {
                        PublicFunctions.CopyTo(flowModel, l_Flow);
                        l_Flow.ModifiedBy = flowModel.ModifiedBy ?? 0;
                        l_Flow.ModifiedDate = DateTime.Now;
                        l_Result = l_Flow.Modify();
                    }
                }
                else if (!l_Flow.ResolveIdByTitle(flowModel.Title))
                {
                    l_Result = Result.GetFailureResult();
                    l_Result.Description = $"Flow with Title '{flowModel.Title}' not found.";
                }
                else
                {
                    flowModel.Id = l_Flow.Id;
                    PublicFunctions.CopyTo(flowModel, l_Flow);
                    l_Flow.ModifiedBy = flowModel.ModifiedBy ?? 0;
                    l_Flow.ModifiedDate = DateTime.Now;
                    l_Result = l_Flow.Modify();
                }

                if (l_Result.IsSuccess && flowModel.FlowDetails != null)
                {
                    eSyncMate.DB.Entities.FlowDetails l_DetailEntity = new();
                    l_DetailEntity.UseConnection(string.Empty, l_Connection);
                    DataTable l_ExistingDT = new();
                    l_DetailEntity.GetList($"FlowId = {flowModel.Id} AND (Status IS NULL OR Status != 'DELETED')", "*", ref l_ExistingDT);

                    var l_ExistingRows = l_ExistingDT.AsEnumerable()
                        .Where(r => r["RouteId"] != DBNull.Value)
                        .ToDictionary(r => Convert.ToInt32(r["RouteId"]), r => r);

                    logger.LogInformation($"UpdateFlow [{flowModel.Id}]: Existing DB RouteIds=[{string.Join(",", l_ExistingRows.Keys)}], Incoming RouteIds=[{string.Join(",", flowModel.FlowDetails.Where(d => d.RouteId.HasValue).Select(d => d.RouteId.Value))}]");

                    foreach (var detailModel in flowModel.FlowDetails)
                    {
                        l_Result = FlowsManager.ProcessUpdateDetail(flowModel, detailModel, l_ExistingRows, l_Connection, l_UserIdVal, config);
                        if (!l_Result.IsSuccess) break;
                    }

                    // Soft-delete removed details: existing rows not present in the incoming payload
                    if (l_Result.IsSuccess)
                    {
                        var l_IncomingRouteIds = flowModel.FlowDetails
                            .Where(d => d.RouteId.HasValue)
                            .Select(d => d.RouteId.Value)
                            .ToHashSet();

                        var l_RemovedRouteIds = l_ExistingRows.Keys.Where(k => !l_IncomingRouteIds.Contains(k)).ToList();

                        if (l_RemovedRouteIds.Count > 0)
                        {
                            var l_RemovedDetailIds = l_RemovedRouteIds
                                .Select(k => Convert.ToInt64(l_ExistingRows[k]["Id"]))
                                .ToList();

                            string l_DetailIdsStr = string.Join(",", l_RemovedDetailIds);

                            // Remove RecurringJobs and update Routes for removed details
                            RouteEngine l_CleanupEngine = new RouteEngine(config);
                            foreach (int l_RmRouteId in l_RemovedRouteIds)
                            {
                                try
                                {
                                    Routes l_RmRoute = new();
                                    l_RmRoute.UseConnection(string.Empty, l_Connection);
                                    l_RmRoute.Id = l_RmRouteId;
                                    l_RmRoute.GetObject();

                                    // Remove RecurringJobs
                                    try { l_CleanupEngine.RemoveRouteJob(l_RmRoute); }
                                    catch (Exception rrEx)
                                    {
                                        logger.LogWarning($"UpdateFlow: Failed to remove RecurringJob for RouteId={l_RmRouteId}: {rrEx.Message}");
                                    }

                                    // Update Route: set InActive
                                    l_Connection.Execute($"UPDATE Routes SET Status = 'In-Active', JobID = NULL, ModifiedDate = GETDATE(), ModifiedBy = {l_UserIdVal} WHERE Id = {l_RmRouteId}");

                                    // Log removal to FlowHistory
                                    long l_RmDetailId = Convert.ToInt64(l_ExistingRows[l_RmRouteId]["Id"]);
                                    l_Connection.Execute($"INSERT INTO FlowHistory (FlowId, FlowDetailId, RouteId, UserId, FlowStatus, JobId, CreatedDate, CreatedBy) VALUES ({flowModel.Id}, {l_RmDetailId}, {l_RmRouteId}, {l_UserIdVal}, 'DELETED', '', GETDATE(), {l_UserIdVal})");

                                    logger.LogInformation($"UpdateFlow: Removed RouteId={l_RmRouteId} from Flow {flowModel.Id}. RecurringJobs removed, Route set to InActive.");
                                }
                                catch (Exception rmEx)
                                {
                                    logger.LogWarning($"UpdateFlow: Error cleaning up removed RouteId={l_RmRouteId}: {rmEx.Message}");
                                }
                            }

                            // Soft-delete removed flow details
                            l_Connection.Execute($"UPDATE FlowDetails SET Status = 'DELETED', ModifiedDate = GETDATE(), ModifiedBy = {l_UserIdVal} WHERE Id IN ({l_DetailIdsStr})");

                            logger.LogInformation($"Soft-deleted FlowDetails [{l_DetailIdsStr}] for Flow {flowModel.Id}. Removed routes: [{string.Join(",", l_RemovedRouteIds)}]");
                        }
                    }
                }

                if (l_Result.IsSuccess)
                {
                    l_Connection.CommitTransaction();
                    l_Response.Code = l_Result.Code;
                    l_Response.Message = l_Result.Description;
                    l_Response.Description = $"Flow {flowModel.Title} has been updated successfully!";
                }
                else
                {
                    if (l_Trans) l_Connection.RollbackTransaction();
                    l_Response.Code = (int)ResponseCodes.Error;
                    l_Response.Message = l_Result.Description ?? "Update failed. Check if the Flow ID exists.";
                }
            }
            catch (Exception ex)
            {
                if (l_Trans) l_Connection.RollbackTransaction();
                l_Response.Code = (int)ResponseCodes.Exception;
                l_Response.Message = ex.Message;
                l_Response.Description = ex.StackTrace;
            }
            return l_Response;
        }

        public static Result ProcessUpdateDetail(EditFlowDataModel flowModel, SaveFlowDetailsDataModel detailModel, Dictionary<int, DataRow> existingRows, DBConnector connection, int userId, IConfiguration config)
        {
            if (detailModel.RouteId == null) return Result.GetSuccessResult();

            int l_RouteId = detailModel.RouteId.Value;
            FlowDetails l_Row = new();
            l_Row.UseConnection(string.Empty, connection);

            if (existingRows.ContainsKey(l_RouteId))
            {
                DataRow l_ExistingRow = existingRows[l_RouteId];
                l_Row.Id = Convert.ToInt64(l_ExistingRow["Id"]);
                l_Row.FlowId = flowModel.Id;
                l_Row.RouteId = l_RouteId;
                l_Row.Status = detailModel.Status;
                l_Row.ModifiedDate = DateTime.Now;
                l_Row.ModifiedBy = flowModel.ModifiedBy ?? 0;
                l_Row.CreatedDate = Convert.ToDateTime(l_ExistingRow["CreatedDate"]);
                l_Row.CreatedBy = Convert.ToInt32(l_ExistingRow["CreatedBy"]);

                l_Row.In_Out = detailModel.In_Out;
                l_Row.FrequencyType = detailModel.FrequencyType;
                l_Row.StartDate = detailModel.StartDate;
                l_Row.EndDate = detailModel.EndDate != default(DateTime) && detailModel.EndDate.Year > 1900
                    ? detailModel.EndDate
                    : DateTime.Now.AddYears(5);
                l_Row.RepeatCount = detailModel.RepeatCount;
                l_Row.WeekDays = detailModel.WeekDays;
                l_Row.OnDay = detailModel.OnDay;
                l_Row.ExecutionTime = detailModel.ExecutionTime;
            }
            else
            {
                PublicFunctions.CopyTo(detailModel, l_Row);
                l_Row.FlowId = flowModel.Id;
                l_Row.CreatedDate = DateTime.Now;
                l_Row.CreatedBy = flowModel.ModifiedBy ?? 0;
                l_Row.ModifiedDate = DateTime.Now;
                l_Row.ModifiedBy = flowModel.ModifiedBy ?? 0;
                // Ensure no null fields that DB rejects
                l_Row.Status = l_Row.Status ?? "Active";
                l_Row.In_Out = l_Row.In_Out ?? "";
                l_Row.FrequencyType = l_Row.FrequencyType ?? "";
                l_Row.WeekDays = l_Row.WeekDays ?? "";
                l_Row.OnDay = l_Row.OnDay ?? "";
                l_Row.ExecutionTime = l_Row.ExecutionTime ?? "";
                if (l_Row.StartDate == default(DateTime)) l_Row.StartDate = new DateTime(1900, 1, 1);
                if (l_Row.EndDate == default(DateTime)) l_Row.EndDate = new DateTime(1900, 1, 1);
            }

            eSyncMate.DB.Entities.Routes l_RoutesEntity = new();
            l_RoutesEntity.UseConnection(string.Empty, connection);
            DataTable l_RoutesDT = new DataTable();
            l_RoutesEntity.GetList($"Id = {l_RouteId}", "*", ref l_RoutesDT);

            string l_OldJobId = null;
            string l_NewJobID = null;

            if (l_RoutesDT.Rows.Count > 0)
            {
                DataRow l_RouteRow = l_RoutesDT.Rows[0];
                string l_OldStatus = l_RouteRow["Status"]?.ToString();
                l_OldJobId = l_RouteRow["JobID"]?.ToString();
                l_NewJobID = l_OldJobId;

                RouteEngine l_Engine = new RouteEngine(config);
                string l_DetailStatus = (detailModel.Status ?? "active").ToLower();

                // Always remove existing RecurringJobs first
                Routes l_FullRoute = new();
                DBEntity.PopulateObjectFromRow(l_FullRoute, l_RoutesDT, l_RouteRow);
                try { l_Engine.RemoveRouteJob(l_FullRoute); } catch { }

                if (l_DetailStatus == "active")
                {
                    // Apply scheduling from flow detail to route
                    l_FullRoute.FrequencyType = detailModel.FrequencyType ?? l_FullRoute.FrequencyType;
                    l_FullRoute.RepeatCount = detailModel.RepeatCount > 0 ? detailModel.RepeatCount : l_FullRoute.RepeatCount;
                    l_FullRoute.WeekDays = detailModel.WeekDays ?? l_FullRoute.WeekDays;
                    l_FullRoute.OnDay = detailModel.OnDay ?? l_FullRoute.OnDay;
                    l_FullRoute.ExecutionTime = detailModel.ExecutionTime ?? l_FullRoute.ExecutionTime;

                    // Create RecurringJob and store returned job name as JobID
                    l_NewJobID = l_Engine.SetupRouteJob(l_FullRoute);
                }
                else
                {
                    // In-Active: ensure job is removed and clear JobID
                    l_NewJobID = null;
                }
            }

            if (l_Row.Id > 0)
            {
                return l_Row.UpdateWithRoute(userId, l_OldJobId, l_NewJobID);
            }
            else
            {
                return l_Row.SaveWithRoute(userId, l_OldJobId, l_NewJobID);
            }
        }
    }
}
