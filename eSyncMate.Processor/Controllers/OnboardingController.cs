using eSyncMate.DB.Entities;
using eSyncMate.Processor.Managers;
using eSyncMate.Processor.Models;
using eSyncMate.Processor.Provisioning;
using Hangfire;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using System.Data;
using System.Data.SqlClient;
using System.Security.Claims;

namespace eSyncMate.Processor.Controllers
{
    /// <summary>
    /// Task 00011 [P4-08]: customer onboarding API - developers only ([DeveloperOnly]: 401 / 403 for anyone else).
    /// All calls are POST (the proxy in front of the API blocks PUT / DELETE). Answers never hold a secret: plans and
    /// check results are masked by the engine; nothing here returns connector data.
    /// </summary>
    [Route("api/onboarding")]
    [ApiController]
    [Authorize(AuthenticationSchemes = Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)]
    [DeveloperOnly]
    public class OnboardingController : ControllerBase
    {
        private readonly ILogger<OnboardingController> _logger;
        private readonly IConfiguration _config;

        public OnboardingController(ILogger<OnboardingController> logger, IConfiguration config)
        {
            _logger = logger;
            _config = config;
        }

        public class Answer
        {
            public int Code { get; set; } = (int)ResponseCodes.Success;
            public string Message { get; set; } = string.Empty;
            public object? Data { get; set; }
        }

        public class CustomerRequest
        {
            public string ERPCustomerID { get; set; } = string.Empty;
        }

        public class PlanRequest
        {
            public ProvisioningRequest Request { get; set; } = new();
            public bool Adopt { get; set; }
        }

        public class TestRunRequest
        {
            public string ERPCustomerID { get; set; } = string.Empty;

            /// <summary>route.&lt;id&gt; of the template, or the route's Id.</summary>
            public string? RouteItemKey { get; set; }
            public int? RouteId { get; set; }
        }

        public class FlowStatusRequest
        {
            public string ERPCustomerID { get; set; } = string.Empty;

            /// <summary>flow.&lt;id&gt;; empty = every flow of the customer.</summary>
            public string? FlowItemKey { get; set; }

            /// <summary>Task 00011: one route of a flow (route.&lt;key&gt;) for activateRoute / deactivateRoute.</summary>
            public string? RouteItemKey { get; set; }

            /// <summary>Activate without a passed connection check (logged).</summary>
            public bool Force { get; set; }
        }

        private int UserNo => FlowsManager.GetUserId(User.Identity as ClaimsIdentity);

        /// <summary>Tests only: makes the connection checker (a fake network; tests never reach a marketplace or SPARS).</summary>
        public static Func<ProvisioningChecker>? CheckerFactory { get; set; }

        private static Answer Fail(string message, int code = (int)ResponseCodes.Error) => new() { Code = code, Message = message };

        // ---------------------------------------------------------------- templates

        /// <summary>The marketplace templates with what a developer has to enter (secret fields never carry a default).</summary>
        [HttpPost("templates")]
        public Answer Templates()
        {
            try
            {
                return new Answer
                {
                    Data = TemplateLoader.Marketplaces().Select(t => new
                    {
                        t.Key, t.Version, t.MarketplaceCode, t.DisplayName, t.Description,
                        Fields = t.Fields.Select(f => new { f.Key, f.Label, f.Type, f.Required, Default = f.Type == TemplateField.TypeSecret ? null : f.Default, f.Help, f.Pattern, f.Options }),
                        t.Warehouses,
                        Routes = t.Routes.Select(r => new { r.Id, r.Name, r.RouteType, r.Module, r.Group, r.Optional, r.Schedule }),
                        Flows = t.Flows.Select(f => new { f.Id, f.Title, f.Routes }),
                        Checks = t.Probes.Select(p => p.Kind)
                    }).ToList()
                };
            }
            catch (InvalidDataException ex)
            {
                _logger.LogError(ex, "Onboarding templates cannot be read");
                return Fail("The templates cannot be read: " + ex.Message, (int)ResponseCodes.Exception);
            }
        }

        // ---------------------------------------------------------------- plan / apply / re-apply / adopt

        [HttpPost("plan")]
        public Answer Plan([FromBody] PlanRequest body)
        {
            ProvisioningPlan l_Plan = new ProvisioningPlanner(CommonUtils.ConnectionString, CommonUtils.EncryptionKey).Plan(body.Request, body.Adopt);
            ProvisioningRegistry l_Registry = new(CommonUtils.ConnectionString);
            int l_Run = l_Registry.StartRun(l_Plan.ERPCustomerID, "Plan", l_Plan.TemplateKey, l_Plan.TemplateVersion, UserNo);
            l_Registry.FinishRun(l_Run, l_Plan.CanApply ? ProvisioningRegistry.RunSuccess : (l_Plan.Errors.Count > 0 ? ProvisioningRegistry.RunFailed : ProvisioningRegistry.RunConflict),
                (body.Adopt ? "Adopt plan: " : "Plan: ") + l_Plan.Summary, JsonConvert.SerializeObject(l_Plan));
            return new Answer { Code = l_Plan.CanApply ? (int)ResponseCodes.Success : (int)ResponseCodes.Error, Message = l_Plan.Summary, Data = l_Plan };
        }

        [HttpPost("apply")]
        public Answer Apply([FromBody] ProvisioningRequest request) => Result(new ProvisioningApplier(CommonUtils.ConnectionString, CommonUtils.EncryptionKey).Apply(request, UserNo));

        [HttpPost("reapply")]
        public Answer ReApply([FromBody] ProvisioningRequest request) => Result(new ProvisioningApplier(CommonUtils.ConnectionString, CommonUtils.EncryptionKey).ReApply(request, UserNo));

        [HttpPost("adopt")]
        public Answer Adopt([FromBody] ProvisioningRequest request) => Result(new ProvisioningApplier(CommonUtils.ConnectionString, CommonUtils.EncryptionKey).Adopt(request, UserNo));

        private Answer Result(ProvisioningApplyResult result)
        {
            _logger.LogInformation("Onboarding {ERP}: {Message} (run {Run}, user {User})", result.Plan.ERPCustomerID, result.Message, result.RunId, UserNo);
            return new Answer { Code = result.Success ? (int)ResponseCodes.Success : (int)ResponseCodes.Error, Message = result.Message, Data = result };
        }

        // ---------------------------------------------------------------- checks, test run, flows

        [HttpPost("check")]
        public async Task<Answer> Check([FromBody] CustomerRequest body)
        {
            ProvisioningChecker l_Checker = CheckerFactory?.Invoke() ?? new ProvisioningChecker(CommonUtils.ConnectionString, CommonUtils.EncryptionKey);
            List<ProvisioningCheckResult> l_Results = await l_Checker.CheckAsync(body.ERPCustomerID, UserNo);
            if (l_Results.Count == 0) return Fail($"{body.ERPCustomerID} is not under onboarding.");
            return new Answer { Code = l_Results.All(r => r.Ok) ? (int)ResponseCodes.Success : (int)ResponseCodes.Error,
                                Message = $"{l_Results.Count(r => r.Ok)} of {l_Results.Count} checks passed", Data = l_Results };
        }

        /// <summary>Runs ONE route of the customer once, also when it is In-Active (RouteEngine.ExecuteTestRun); Status and schedule stay.</summary>
        [HttpPost("testRun")]
        public Answer TestRun([FromBody] TestRunRequest body)
        {
            ProvisioningRegistry l_Registry = new(CommonUtils.ConnectionString);
            ProvisionedCustomer? l_Customer = l_Registry.GetCustomer(body.ERPCustomerID);
            if (l_Customer == null) return Fail($"{body.ERPCustomerID} is not under onboarding.");

            ProvisionedObject? l_Route = l_Registry.GetObjects(l_Customer.Id).FirstOrDefault(o => o.ObjectType == "Route" && o.ObjectId != null
                && ((!string.IsNullOrWhiteSpace(body.RouteItemKey) && o.ItemKey.Equals(body.RouteItemKey, StringComparison.OrdinalIgnoreCase)) || (body.RouteId != null && o.ObjectId == body.RouteId)));
            if (l_Route == null) return Fail("That route is not a route of this customer under onboarding.");

            int l_Run = l_Registry.StartRun(body.ERPCustomerID, "TestRun", l_Customer.TemplateKey, l_Customer.TemplateVersion, UserNo, l_Customer.Id);
            Routes l_Row = new();
            l_Row.UseConnection(CommonUtils.ConnectionString);
            l_Row.Id = l_Route.ObjectId!.Value;
            if (!l_Row.GetObject().IsSuccess)
            {
                l_Registry.FinishRun(l_Run, ProvisioningRegistry.RunFailed, $"Route {l_Route.ObjectId} no longer exists.");
                return Fail($"Route {l_Route.ObjectId} no longer exists.");
            }

            long l_Notification = Notifications.CreateNotification(CommonUtils.ConnectionString, UserNo, l_Row.Id, l_Row.Name ?? $"Route #{l_Row.Id}", "TEST_RUN", "RUNNING", $"'{l_Row.Name}' is running (test run)...");
            RouteEngine l_Engine = new RouteEngine(_config);
            int l_RouteId = l_Row.Id;
            string l_JobId = BackgroundJob.Enqueue(() => l_Engine.ExecuteTestRunWithNotification(l_RouteId, l_Notification));

            string l_Message = $"Run now: \"{l_Row.Name}\" ({l_Row.Status}) queued; see the bell / Logs for the result.";
            l_Registry.FinishRun(l_Run, ProvisioningRegistry.RunSuccess, l_Message + $" Job {l_JobId}.");
            return new Answer { Message = l_Message, Data = new { RouteId = l_RouteId, NotificationId = l_Notification, JobId = l_JobId } };
        }

        [HttpPost("activate")]
        public Answer Activate([FromBody] FlowStatusRequest body) => Flows(body, true);

        [HttpPost("deactivate")]
        public Answer Deactivate([FromBody] FlowStatusRequest body) => Flows(body, false);

        [HttpPost("activateRoute")]
        public Answer ActivateRoute([FromBody] FlowStatusRequest body) => OneRoute(body, true);

        [HttpPost("deactivateRoute")]
        public Answer DeactivateRoute([FromBody] FlowStatusRequest body) => OneRoute(body, false);

        // Task 00011: one route only; the other routes of its flow keep their status
        private Answer OneRoute(FlowStatusRequest body, bool active)
        {
            if (string.IsNullOrWhiteSpace(body.RouteItemKey)) return Fail("No route given.");
            ProvisioningFlows.Outcome l_Outcome = ProvisioningFlows.SetRouteStatus(CommonUtils.ConnectionString, body.ERPCustomerID, body.RouteItemKey, active, body.Force, UserNo, _config, _logger);
            return new Answer { Code = l_Outcome.Success ? (int)ResponseCodes.Success : (int)ResponseCodes.Error, Message = l_Outcome.Message, Data = l_Outcome.Flows };
        }

        private Answer Flows(FlowStatusRequest body, bool active)
        {
            ProvisioningFlows.Outcome l_Outcome = ProvisioningFlows.SetStatus(CommonUtils.ConnectionString, body.ERPCustomerID, body.FlowItemKey, active, body.Force, UserNo, _config, _logger);
            return new Answer { Code = l_Outcome.Success ? (int)ResponseCodes.Success : (int)ResponseCodes.Error, Message = l_Outcome.Message, Data = l_Outcome.Flows };
        }

        // ---------------------------------------------------------------- what is there

        /// <summary>Customers under onboarding (provisioned and adopted) with their last run.</summary>
        [HttpPost("customers")]
        public Answer Customers() => new()
        {
            Data = Rows(@"SELECT P.ERPCustomerID, P.TemplateKey, P.TemplateVersion, P.Mode, P.MarketplaceLabel, P.CreatedDate, P.ModifiedDate,
                                 (SELECT COUNT(*) FROM dbo.ProvisionedObjects O WHERE O.ProvisionedCustomerId = P.Id) AS Objects,
                                 (SELECT COUNT(*) FROM dbo.Flows F WHERE F.CustomerID = P.ERPCustomerID AND ISNULL(F.Status, '') <> 'DELETED') AS Flows,
                                 (SELECT COUNT(*) FROM dbo.Flows F WHERE F.CustomerID = P.ERPCustomerID AND F.Status = 'Active') AS ActiveFlows,
                                 R.Action AS LastAction, R.Result AS LastResult, R.StartedDate AS LastRunDate
                          FROM dbo.ProvisionedCustomers P
                               OUTER APPLY (SELECT TOP 1 Action, Result, StartedDate FROM dbo.ProvisioningRuns X WHERE X.ERPCustomerID = P.ERPCustomerID ORDER BY X.Id DESC) R
                          ORDER BY P.ERPCustomerID")
        };

        /// <summary>
        /// Task 00011 [P5-04]: existing customers NOT under onboarding that have routes - what can be adopted. Suggests the template
        /// (template marketplaceCode = Customers.MarketplaceCode) and the label (the most used "[Label] - ..." prefix of its route names).
        /// </summary>
        [HttpPost("adoptCandidates")]
        public Answer AdoptCandidates()
        {
            List<Dictionary<string, object?>> l_Customers = Rows(@"SELECT C.ERPCustomerID, C.Name, C.MarketplaceCode, COUNT(R.Id) AS Routes,
                                                                          SUM(CASE WHEN R.Status = 'Active' THEN 1 ELSE 0 END) AS ActiveRoutes,
                                                                          (SELECT COUNT(*) FROM dbo.Flows F WHERE F.CustomerID = C.ERPCustomerID AND ISNULL(F.Status, '') <> 'DELETED') AS Flows
                                                                   FROM dbo.Customers C
                                                                        JOIN dbo.Routes R ON R.CustomerName = C.ERPCustomerID AND ISNULL(R.Status, '') <> 'DELETED'
                                                                   WHERE NOT EXISTS (SELECT 1 FROM dbo.ProvisionedCustomers P WHERE P.ERPCustomerID = C.ERPCustomerID)
                                                                   GROUP BY C.ERPCustomerID, C.Name, C.MarketplaceCode
                                                                   ORDER BY C.ERPCustomerID");
            List<Dictionary<string, object?>> l_Names = Rows("SELECT CustomerName, Name FROM dbo.Routes WHERE ISNULL(Status, '') <> 'DELETED' AND CustomerName IS NOT NULL");
            List<MarketplaceTemplate> l_Templates = TemplateLoader.Marketplaces().ToList();

            foreach (Dictionary<string, object?> l_Customer in l_Customers)
            {
                string l_Erp = Convert.ToString(l_Customer["ERPCustomerID"]) ?? string.Empty;
                string l_Code = Convert.ToString(l_Customer["MarketplaceCode"]) ?? string.Empty;
                l_Customer["TemplateKey"] = l_Templates.FirstOrDefault(t => string.Equals(t.MarketplaceCode, l_Code, StringComparison.OrdinalIgnoreCase))?.Key;
                l_Customer["Label"] = l_Names.Where(r => string.Equals(Convert.ToString(r["CustomerName"]), l_Erp, StringComparison.OrdinalIgnoreCase))
                                             .Select(r => Convert.ToString(r["Name"]) ?? string.Empty).Where(n => n.Contains(" - "))
                                             .GroupBy(n => n.Substring(0, n.IndexOf(" - ", StringComparison.Ordinal)).Trim())
                                             .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? l_Erp;
            }

            return new Answer { Data = l_Customers };
        }

        /// <summary>One customer: every owned object with its row (exists, name, status, job), never connector data.</summary>
        [HttpPost("customer")]
        public Answer Customer([FromBody] CustomerRequest body) => new()
        {
            Data = new
            {
                Customer = Rows(@"SELECT P.ERPCustomerID, P.CustomerId, P.TemplateKey, P.TemplateVersion, P.Mode, P.Prefix, P.MarketplaceLabel, P.FieldValues, P.CreatedDate, P.ModifiedDate,
                                         C.Name AS CustomerName, C.MarketplaceCode
                                  FROM dbo.ProvisionedCustomers P LEFT JOIN dbo.Customers C ON C.Id = P.CustomerId WHERE P.ERPCustomerID = @erp", body.ERPCustomerID).FirstOrDefault(),
                Objects = Rows(@"SELECT O.ItemKey, O.ObjectType, O.ObjectTable, O.ObjectId, O.TemplateVersion, O.Origin,
                                        COALESCE(CU.Name, CN.Name, R.Name, F.Title, TS.WHSID + ' -> ' + TS.ShipNode, WS.WHSID + ' -> ' + WS.ShipNode, CS.SettingKey, PG.Description) AS Name,
                                        COALESCE(R.Status, F.Status, FD.Status) AS Status, R.JobID, R.FrequencyType, R.RepeatCount, R.ExecutionTime, R.TypeId,
                                        FD.FlowId AS DetailFlowId, FD.RouteId AS DetailRouteId,
                                        CASE WHEN COALESCE(CU.Id, PG.Id, CN.Id, R.Id, F.Id, FD.Id, TS.ID, WS.ID, CS.Id) IS NULL THEN 0 ELSE 1 END AS RowExists
                                 FROM dbo.ProvisionedObjects O
                                      JOIN dbo.ProvisionedCustomers P ON P.Id = O.ProvisionedCustomerId
                                      LEFT JOIN dbo.Customers CU ON O.ObjectTable = 'Customers' AND CU.Id = O.ObjectId
                                      LEFT JOIN dbo.PartnerGroups PG ON O.ObjectTable = 'PartnerGroups' AND PG.Id = O.ObjectId
                                      LEFT JOIN dbo.Connectors CN ON O.ObjectTable = 'Connectors' AND CN.Id = O.ObjectId
                                      LEFT JOIN dbo.Routes R ON O.ObjectTable = 'Routes' AND R.Id = O.ObjectId
                                      LEFT JOIN dbo.Flows F ON O.ObjectTable = 'Flows' AND F.Id = O.ObjectId
                                      LEFT JOIN dbo.FlowDetails FD ON O.ObjectTable = 'FlowDetails' AND FD.Id = O.ObjectId
                                      LEFT JOIN dbo.TargetPlusShipNodes TS ON O.ObjectTable = 'TargetPlusShipNodes' AND TS.ID = O.ObjectId
                                      LEFT JOIN dbo.WalmartShipNodes WS ON O.ObjectTable = 'WalmartShipNodes' AND WS.ID = O.ObjectId
                                      LEFT JOIN dbo.CustomerSettings CS ON O.ObjectTable = 'CustomerSettings' AND CS.Id = O.ObjectId
                                 WHERE P.ERPCustomerID = @erp ORDER BY O.Id", body.ERPCustomerID),
                Runs = Rows("SELECT TOP 20 Id, Action, Result, TemplateVersion, Summary, StartedDate, FinishedDate, UserNo FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp ORDER BY Id DESC", body.ERPCustomerID)
            }
        };

        /// <summary>The run log of a customer (summaries; a plan with its secrets masked on request of one run).</summary>
        [HttpPost("runs")]
        public Answer Runs([FromBody] CustomerRequest body) => new()
        {
            Data = Rows("SELECT TOP 100 Id, Action, Result, TemplateKey, TemplateVersion, Summary, ErrorText, StartedDate, FinishedDate, UserNo FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp ORDER BY Id DESC", body.ERPCustomerID)
        };

        private static List<Dictionary<string, object?>> Rows(string sql, string? erp = null)
        {
            using SqlConnection l_Connection = new SqlConnection(CommonUtils.ConnectionString);
            using SqlCommand l_Command = new SqlCommand(sql, l_Connection);
            if (erp != null) l_Command.Parameters.AddWithValue("@erp", erp);
            DataTable l_Table = new();
            new SqlDataAdapter(l_Command).Fill(l_Table);
            return l_Table.Rows.Cast<DataRow>().Select(r => l_Table.Columns.Cast<DataColumn>().ToDictionary(c => c.ColumnName, c => r[c] is DBNull ? null : r[c])).ToList();
        }
    }
}
