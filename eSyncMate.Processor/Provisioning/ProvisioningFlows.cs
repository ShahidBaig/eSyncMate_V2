using eSyncMate.Processor.Managers;
using eSyncMate.Processor.Models;
using System.Data;
using System.Data.SqlClient;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P4-08]: activate / deactivate the flows of a customer under onboarding with the Flows screen's own code
    /// (FlowsManager.UpdateFlow: Hangfire jobs, route Status / JobID, FlowHistory). Only flows the registry records for the
    /// customer. Activation needs the last connection check to have passed, unless forced.
    /// </summary>
    public static class ProvisioningFlows
    {
        public class Outcome
        {
            public bool Success { get; set; }
            public string Message { get; set; } = string.Empty;
            public List<string> Flows { get; set; } = new();
        }

        public static Outcome SetStatus(string connectionString, string erpCustomerId, string? flowItemKey, bool active, bool force, int userId, IConfiguration config, ILogger logger)
        {
            ProvisioningRegistry l_Registry = new(connectionString);
            ProvisionedCustomer? l_Customer = l_Registry.GetCustomer(erpCustomerId);
            string l_Action = active ? "Activate" : "Deactivate";
            int l_Run = l_Registry.StartRun(erpCustomerId, l_Action, l_Customer?.TemplateKey, l_Customer?.TemplateVersion, userId, l_Customer?.Id);
            Outcome l_Outcome = new();

            Outcome Done(bool success, string message)
            {
                l_Outcome.Success = success;
                l_Outcome.Message = message;
                l_Registry.FinishRun(l_Run, success ? ProvisioningRegistry.RunSuccess : ProvisioningRegistry.RunFailed, message);
                return l_Outcome;
            }

            if (l_Customer == null)
                return Done(false, $"{erpCustomerId} is not under onboarding.");

            List<ProvisionedObject> l_Flows = l_Registry.GetObjects(l_Customer.Id).Where(o => o.ObjectType == "Flow" && o.ObjectId != null
                && (string.IsNullOrWhiteSpace(flowItemKey) || o.ItemKey.Equals(flowItemKey, StringComparison.OrdinalIgnoreCase))).ToList();

            if (l_Flows.Count == 0)
                return Done(false, string.IsNullOrWhiteSpace(flowItemKey) ? "The customer has no flows." : $"Flow {flowItemKey} is not a flow of {erpCustomerId}.");

            if (active && !force && CheckRefusal(connectionString, erpCustomerId) is string l_Refusal)
                return Done(false, l_Refusal);

            foreach (ProvisionedObject l_Flow in l_Flows)
            {
                string l_Status = active ? "Active" : "In-Active";
                EditFlowDataModel? l_Model = Load(connectionString, l_Flow.ObjectId!.Value, l_Status, (_, _) => l_Status, userId);
                if (l_Model == null)
                    return Done(false, $"Flow {l_Flow.ObjectId} ({l_Flow.ItemKey}) no longer exists.");

                FlowsResponseModel l_Response = FlowsManager.UpdateFlow(l_Model, userId, config, logger);
                // updateFlow answers OperationCompleted (100) on success - the Flows screen checks the same (res.code === 100)
                if (l_Response.Code != (int)eSyncMate.DB.Declarations.SuccessCodes.OperationCompleted)
                    return Done(false, $"{l_Action} of \"{l_Model.Title}\" failed: {l_Response.Message}" + (l_Outcome.Flows.Count > 0 ? $" (done before: {string.Join(", ", l_Outcome.Flows)})" : ""));

                l_Outcome.Flows.Add(l_Model.Title);
            }

            return Done(true, $"{l_Action}d {l_Outcome.Flows.Count} flow(s){(active && force ? " (forced, without a passed check)" : "")}: {string.Join(", ", l_Outcome.Flows)}");
        }

        /// <summary>
        /// Task 00011: activate / deactivate ONE route of a flow (as one route row in the Flows screen's Edit dialog). The flow is
        /// sent with all its routes - UpdateFlow removes routes missing from the request - each keeping its own status; only the
        /// chosen route changes. The flow is Active while at least one of its routes is Active. Same check rule as for flows.
        /// </summary>
        public static Outcome SetRouteStatus(string connectionString, string erpCustomerId, string routeItemKey, bool active, bool force, int userId, IConfiguration config, ILogger logger)
        {
            ProvisioningRegistry l_Registry = new(connectionString);
            ProvisionedCustomer? l_Customer = l_Registry.GetCustomer(erpCustomerId);
            string l_Action = active ? "Activate" : "Deactivate";
            int l_Run = l_Registry.StartRun(erpCustomerId, l_Action, l_Customer?.TemplateKey, l_Customer?.TemplateVersion, userId, l_Customer?.Id);
            Outcome l_Outcome = new();

            Outcome Done(bool success, string message)
            {
                l_Outcome.Success = success;
                l_Outcome.Message = message;
                l_Registry.FinishRun(l_Run, success ? ProvisioningRegistry.RunSuccess : ProvisioningRegistry.RunFailed, message);
                return l_Outcome;
            }

            if (l_Customer == null)
                return Done(false, $"{erpCustomerId} is not under onboarding.");

            List<ProvisionedObject> l_Objects = l_Registry.GetObjects(l_Customer.Id);
            ProvisionedObject? l_Route = l_Objects.FirstOrDefault(o => o.ObjectType == "Route" && o.ObjectId != null && o.ItemKey.Equals(routeItemKey ?? "", StringComparison.OrdinalIgnoreCase));
            if (l_Route == null)
                return Done(false, $"Route {routeItemKey} is not a route of {erpCustomerId} under onboarding.");

            HashSet<long> l_CustomerFlows = l_Objects.Where(o => o.ObjectType == "Flow" && o.ObjectId != null).Select(o => (long)o.ObjectId!.Value).ToHashSet();
            long? l_FlowId = FlowOfRoute(connectionString, l_Route.ObjectId!.Value, l_CustomerFlows);
            if (l_FlowId == null)
                return Done(false, $"Route {routeItemKey} is in no flow of {erpCustomerId}.");

            if (active && !force && CheckRefusal(connectionString, erpCustomerId) is string l_Refusal)
                return Done(false, l_Refusal);

            int l_RouteId = Convert.ToInt32(l_Route.ObjectId!.Value);
            string l_New = active ? "Active" : "In-Active";
            EditFlowDataModel? l_Model = Load(connectionString, l_FlowId.Value, "In-Active",
                (id, own) => id == l_RouteId ? l_New : (own == "Active" ? "Active" : "In-Active"), userId);
            if (l_Model == null)
                return Done(false, $"Flow {l_FlowId} no longer exists.");

            l_Model.Status = l_Model.FlowDetails.Any(d => d.Status == "Active") ? "Active" : "In-Active";

            FlowsResponseModel l_Response = FlowsManager.UpdateFlow(l_Model, userId, config, logger);
            if (l_Response.Code != (int)eSyncMate.DB.Declarations.SuccessCodes.OperationCompleted)
                return Done(false, $"{l_Action} of route \"{RouteName(connectionString, l_Route)}\" failed: {l_Response.Message}");

            l_Outcome.Flows.Add(l_Model.Title);
            return Done(true, $"{l_Action}d route \"{RouteName(connectionString, l_Route)}\" in flow \"{l_Model.Title}\"{(active && force ? " (forced, without a passed check)" : "")}.");
        }

        private static string RouteName(string connectionString, ProvisionedObject route)
        {
            using SqlConnection l_Connection = new SqlConnection(connectionString);
            using SqlCommand l_Command = new SqlCommand("SELECT Name FROM dbo.Routes WHERE Id = @r", l_Connection);
            l_Command.Parameters.AddWithValue("@r", route.ObjectId ?? 0);
            l_Connection.Open();
            return l_Command.ExecuteScalar() as string ?? route.ItemKey;
        }

        // activation needs the last connection check of the customer to have passed (unless forced)
        private static string? CheckRefusal(string connectionString, string erpCustomerId)
        {
            string? l_LastCheck = Scalar(connectionString, "SELECT TOP 1 Result FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Action = 'Check' AND Result <> 'Running' ORDER BY Id DESC", erpCustomerId);
            if (l_LastCheck == ProvisioningRegistry.RunSuccess) return null;
            return l_LastCheck == null ? "Run the connection checks first (activation needs a passed check, or force)."
                                       : $"The last connection check did not pass ({l_LastCheck}); fix it and check again, or force.";
        }

        private static long? FlowOfRoute(string connectionString, long routeId, HashSet<long> customerFlows)
        {
            using SqlConnection l_Connection = new SqlConnection(connectionString);
            using SqlCommand l_Command = new SqlCommand("SELECT FlowId FROM dbo.FlowDetails WHERE RouteId = @r AND ISNULL(Status, '') <> 'DELETED'", l_Connection);
            l_Command.Parameters.AddWithValue("@r", routeId);
            l_Connection.Open();
            using SqlDataReader l_Reader = l_Command.ExecuteReader();
            while (l_Reader.Read())
            {
                long l_Flow = Convert.ToInt64(l_Reader[0]);
                if (customerFlows.Contains(l_Flow)) return l_Flow;
            }
            return null;
        }

        // the flow and its route rows as the Flows screen sends them; statusOf(routeId, its own status) gives each route's new status
        private static EditFlowDataModel? Load(string connectionString, long flowId, string status, Func<int, string, string> statusOf, int userId)
        {
            using SqlConnection l_Connection = new SqlConnection(connectionString);
            l_Connection.Open();

            DataTable l_Flow = new();
            using (SqlCommand l_Command = new SqlCommand("SELECT Id, CustomerID, Title, Description, SequenceNo, CreatedDate, CreatedBy FROM dbo.Flows WHERE Id = @id AND ISNULL(Status, '') <> 'DELETED'", l_Connection))
            {
                l_Command.Parameters.AddWithValue("@id", flowId);
                new SqlDataAdapter(l_Command).Fill(l_Flow);
            }
            if (l_Flow.Rows.Count == 0) return null;

            DataTable l_Details = new();
            using (SqlCommand l_Command = new SqlCommand(@"SELECT RouteId, ISNULL(Status, '') AS Status, In_Out, FrequencyType, StartDate, EndDate, RepeatCount, WeekDays, OnDay, ExecutionTime
                                                          FROM dbo.FlowDetails WHERE FlowId = @id AND ISNULL(Status, '') <> 'DELETED' AND RouteId IS NOT NULL ORDER BY Id", l_Connection))
            {
                l_Command.Parameters.AddWithValue("@id", flowId);
                new SqlDataAdapter(l_Command).Fill(l_Details);
            }

            DataRow f = l_Flow.Rows[0];
            return new EditFlowDataModel
            {
                Id = flowId,
                CustomerID = Convert.ToString(f["CustomerID"]) ?? string.Empty,
                Title = Convert.ToString(f["Title"]) ?? string.Empty,
                Description = Convert.ToString(f["Description"]) ?? string.Empty,
                SequenceNo = f["SequenceNo"] is DBNull ? 0 : Convert.ToInt32(f["SequenceNo"]),
                CreatedDate = f["CreatedDate"] as DateTime?,
                CreatedBy = f["CreatedBy"] is DBNull ? null : Convert.ToInt32(f["CreatedBy"]),
                Status = status,
                ModifiedBy = userId,
                FlowDetails = l_Details.Rows.Cast<DataRow>().Select(d => new SaveFlowDetailsDataModel
                {
                    RouteId = Convert.ToInt32(d["RouteId"]),
                    Status = statusOf(Convert.ToInt32(d["RouteId"]), Convert.ToString(d["Status"]) ?? string.Empty),
                    In_Out = d["In_Out"] as string,
                    FrequencyType = d["FrequencyType"] as string,
                    StartDate = d["StartDate"] is DBNull ? DateTime.Today : Convert.ToDateTime(d["StartDate"]),
                    EndDate = d["EndDate"] is DBNull ? DateTime.Today.AddYears(5) : Convert.ToDateTime(d["EndDate"]),
                    RepeatCount = d["RepeatCount"] is DBNull ? 0 : Convert.ToInt32(d["RepeatCount"]),
                    WeekDays = d["WeekDays"] as string,
                    OnDay = d["OnDay"] as string,
                    ExecutionTime = d["ExecutionTime"] as string
                }).ToList()
            };
        }

        private static string? Scalar(string connectionString, string sql, string erp)
        {
            using SqlConnection l_Connection = new SqlConnection(connectionString);
            using SqlCommand l_Command = new SqlCommand(sql, l_Connection);
            l_Command.Parameters.AddWithValue("@erp", erp);
            l_Connection.Open();
            return l_Command.ExecuteScalar() as string;
        }
    }
}
