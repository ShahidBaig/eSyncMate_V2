using eSyncMate.Processor.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data.SqlClient;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>The result of an apply.</summary>
    public class ProvisioningApplyResult
    {
        [JsonProperty("success")] public bool Success { get; set; }
        [JsonProperty("runId")] public int RunId { get; set; }
        [JsonProperty("message")] public string Message { get; set; } = string.Empty;
        [JsonProperty("plan")] public ProvisioningPlan Plan { get; set; } = new();

        /// <summary>Item key -> id of the row written (created or updated).</summary>
        [JsonProperty("objects")] public Dictionary<string, int> Objects { get; set; } = new();
    }

    /// <summary>
    /// Task 00011 [P4-03]: writes what a plan says, in ONE transaction.
    ///   - Plans first and refuses when the plan cannot be applied (errors or conflicts); the refusal is logged.
    ///   - An application lock ("eSyncMate.Onboarding") serialises applies; Ids of the tables without IDENTITY
    ///     (Customers, PartnerGroups, Connectors, Routes) are taken as MAX(Id) + 1 under that lock.
    ///   - Connector data is encrypted. Routes, flows and flow rows are created In-Active; Hangfire is not called
    ///     (activation is a separate step). On an update, Status, schedule, dates and JobID are never changed, and a
    ///     blank secret keeps the stored value.
    ///   - Any failure rolls back everything; the run log keeps the failure.
    /// </summary>
    public class ProvisioningApplier
    {
        public const string LockName = "eSyncMate.Onboarding";

        private readonly string _connectionString;
        private readonly string _encryptionKey;
        private readonly string? _templateFolder;

        /// <summary>Tests only: called after each item is written; throwing here proves the rollback.</summary>
        public Action<ProvisioningPlanItem>? AfterItem { get; set; }

        /// <summary>Tests only: runs after the lock is taken, before the plan is made again (to simulate a concurrent change).</summary>
        public Action? BeforeReplan { get; set; }

        public ProvisioningApplier(string connectionString, string encryptionKey, string? templateFolder = null)
        {
            _connectionString = connectionString;
            _encryptionKey = encryptionKey;
            _templateFolder = templateFolder;
        }

        /// <summary>
        /// Task 00011 [P4-04]: re-apply a customer under onboarding (e.g. after a new template version). Secrets left blank
        /// keep their stored values; Status, schedule, dates and JobID of routes and flows are never changed.
        /// </summary>
        public ProvisioningApplyResult ReApply(ProvisioningRequest request, int userNo)
        {
            ProvisioningRegistry l_Registry = new(_connectionString);
            if (l_Registry.GetCustomer((request.ERPCustomerID ?? string.Empty).Trim()) == null)
            {
                int l_Run = l_Registry.StartRun((request.ERPCustomerID ?? string.Empty).Trim(), "ReApply", request.TemplateKey, null, userNo);
                string l_Message = $"{request.ERPCustomerID} is not under onboarding; use Apply for a new customer or Adopt for an existing one.";
                l_Registry.FinishRun(l_Run, ProvisioningRegistry.RunFailed, l_Message);
                return new ProvisioningApplyResult { RunId = l_Run, Message = l_Message };
            }

            return Apply(request, userNo, "ReApply");
        }

        /// <summary>
        /// Task 00011 [P4-05]: take an EXISTING customer under its template. Rows found are recorded (Origin Adopted) and not
        /// changed; missing rows are created In-Active; rows the template does not have are listed (Extra) and left; nothing
        /// is deleted. Refused when anything is ambiguous.
        /// </summary>
        public ProvisioningApplyResult Adopt(ProvisioningRequest request, int userNo)
        {
            return Apply(request, userNo, "Adopt");
        }

        public ProvisioningApplyResult Apply(ProvisioningRequest request, int userNo, string action = "Apply")
        {
            ProvisioningRegistry l_Registry = new(_connectionString);
            ProvisioningPlan l_Plan = new ProvisioningPlanner(_connectionString, _encryptionKey, _templateFolder).Plan(request, action == "Adopt");
            ProvisioningApplyResult l_Result = new() { Plan = l_Plan };
            string l_PlanJson = JsonConvert.SerializeObject(l_Plan);

            l_Result.RunId = l_Registry.StartRun(l_Plan.ERPCustomerID, action, l_Plan.TemplateKey, l_Plan.TemplateVersion, userNo);

            if (!l_Plan.CanApply)
            {
                l_Result.Message = $"Not applied: {l_Plan.Summary}." + (l_Plan.Errors.Count > 0 ? " " + string.Join(" ", l_Plan.Errors.Take(5)) : string.Empty);
                l_Registry.FinishRun(l_Result.RunId, l_Plan.Errors.Count > 0 ? ProvisioningRegistry.RunFailed : ProvisioningRegistry.RunConflict, l_Result.Message, l_PlanJson);
                return l_Result;
            }

            int? l_ProvisionedId = null;

            try
            {
                using SqlConnection l_Connection = new SqlConnection(_connectionString);
                l_Connection.Open();
                using SqlTransaction l_Transaction = l_Connection.BeginTransaction();

                Exec(l_Connection, l_Transaction, @"DECLARE @r INT; EXEC @r = sys.sp_getapplock @Resource = @lock, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 60000;
                                                    IF @r < 0 THROW 51600, 'Another onboarding apply is running; try again in a minute.', 1;", ("@lock", LockName));

                // Task 00011 [P7]: the plan was made before the lock - another apply may have finished in between. Plan again
                // under the lock; anything different (actions, rows, content) and nothing is written.
                BeforeReplan?.Invoke();
                ProvisioningPlan l_Again = new ProvisioningPlanner(_connectionString, _encryptionKey, _templateFolder).Plan(request, action == "Adopt");
                if (Fingerprint(l_Again) != Fingerprint(l_Plan))
                    throw new InvalidOperationException("The database changed since the plan (another onboarding action finished meanwhile). Make the plan again.");

                Dictionary<string, int> l_Ids = new(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> l_Parties = new()
                {
                    ["SPARS"] = Scalar(l_Connection, l_Transaction, "SELECT Id FROM dbo.Customers WHERE ERPCustomerID = 'SPARS Customer'") ?? throw new InvalidOperationException("Party 'SPARS Customer' is missing."),
                    ["eSyncMate"] = Scalar(l_Connection, l_Transaction, "SELECT Id FROM dbo.Customers WHERE ERPCustomerID = 'eSyncMate'") ?? throw new InvalidOperationException("Party 'eSyncMate' is missing.")
                };

                ProvisionedCustomer? l_Existing = l_Registry.GetCustomer(l_Plan.ERPCustomerID, l_Connection, l_Transaction);
                Dictionary<string, ProvisionedObject> l_Owned = l_Existing == null ? new() : l_Registry.GetObjects(l_Existing.Id, l_Connection, l_Transaction).ToDictionary(o => o.ItemKey, StringComparer.OrdinalIgnoreCase);

                foreach (ProvisioningPlanItem l_Item in l_Plan.Items)
                {
                    int l_Id = l_Item.Action switch
                    {
                        ProvisioningPlan.Create => Create(l_Connection, l_Transaction, l_Item, l_Ids, l_Parties, userNo),
                        ProvisioningPlan.Update => Update(l_Connection, l_Transaction, l_Item, l_Ids, l_Parties, userNo),
                        ProvisioningPlan.NoChange => l_Item.ExistingId ?? throw new InvalidOperationException($"{l_Item.ItemKey}: no row id."),
                        ProvisioningPlan.Matched => l_Item.ExistingId ?? throw new InvalidOperationException($"{l_Item.ItemKey}: no row id."),
                        _ => throw new InvalidOperationException($"{l_Item.ItemKey}: {l_Item.Action} cannot be applied.")
                    };

                    l_Ids[l_Item.ItemKey] = l_Id;

                    if (l_Item.ItemKey == "customer")
                    {
                        l_ProvisionedId = l_Registry.SaveCustomer(new ProvisionedCustomer
                        {
                            ERPCustomerID = l_Plan.ERPCustomerID, CustomerId = l_Id, TemplateKey = l_Plan.TemplateKey, TemplateVersion = l_Plan.TemplateVersion,
                            FieldValues = l_Plan.FieldValues,   // Task 00011 [P7]: non-secret values only (secrets stay in the connectors)
                            Mode = l_Existing?.Mode ?? (action == "Adopt" ? ProvisionedCustomer.ModeAdopted : ProvisionedCustomer.ModeProvisioned), Prefix = request.Prefix ?? request.MarketplaceLabel, MarketplaceLabel = request.MarketplaceLabel
                        }, userNo, l_Connection, l_Transaction);
                    }

                    l_Registry.SaveObject(new ProvisionedObject
                    {
                        ProvisionedCustomerId = l_ProvisionedId ?? throw new InvalidOperationException("The customer item must come first."),
                        ItemKey = l_Item.ItemKey, ObjectType = l_Item.ObjectType, ObjectTable = l_Item.Table, ObjectId = l_Id,
                        TemplateVersion = l_Plan.TemplateVersion,
                        Origin = l_Owned.TryGetValue(l_Item.ItemKey, out ProvisionedObject? l_Was) ? l_Was.Origin
                               : l_Item.Action == ProvisioningPlan.Matched ? ProvisionedObject.OriginAdopted : ProvisionedObject.OriginCreated,
                        ContentHash = l_Item.ContentHash
                    }, l_Connection, l_Transaction);

                    AfterItem?.Invoke(l_Item);
                }

                // Task 00011 [P7]: a customer onboarding made gets its two inventory feed tables (SCSInventoryFeedData_<id>,
                // SCSInventoryFeed_<id>_Log) and its place in the feed view - before, somebody created them by hand. Same
                // transaction: no customer without tables. An adopted customer keeps what it has (never changed).
                bool l_Provisioned = action == "Apply" || (action == "ReApply" && l_Existing?.Mode != ProvisionedCustomer.ModeAdopted);
                if (l_Provisioned)
                {
                    if (Scalar<object>(l_Connection, l_Transaction, "SELECT OBJECT_ID('dbo.Sp_EnsureCustomerFeedTables', 'P')") is null or DBNull)
                        throw new InvalidOperationException("Procedure Sp_EnsureCustomerFeedTables is missing (OB_04_CustomerFeedTables.sql).");
                    Exec(l_Connection, l_Transaction, "EXEC dbo.Sp_EnsureCustomerFeedTables @p_CustomerID = @erp", ("@erp", l_Plan.ERPCustomerID));
                }

                l_Transaction.Commit();

                l_Result.Objects = l_Ids;
                l_Result.Success = true;
                l_Result.Message = l_Plan.Adopt
                    ? $"Adopted: {l_Plan.Summary}. Existing rows are recorded unchanged; new routes are In-Active, new flow rows of existing routes take their status and schedule."
                    : l_Existing != null
                        ? $"Re-applied: {l_Plan.Summary}. Routes keep their status, schedule and jobs; new routes are In-Active."
                        : $"Applied: {l_Plan.Summary}. Routes and flows are In-Active; activate them from the flows when the checks pass.";
                l_Registry.FinishRun(l_Result.RunId, ProvisioningRegistry.RunSuccess, l_Result.Message, l_PlanJson, null, l_ProvisionedId);
            }
            catch (Exception ex)
            {
                // the transaction is rolled back by its disposal; the message holds no secret (they are never put in SQL text)
                l_Result.Success = false;
                l_Result.Objects.Clear();
                l_Result.Message = "Nothing was written (rolled back): " + ex.Message;
                l_Registry.FinishRun(l_Result.RunId, ProvisioningRegistry.RunFailed, l_Result.Message, l_PlanJson, ex.ToString());
            }

            return l_Result;
        }

        private static string Fingerprint(ProvisioningPlan plan) =>
            plan.CanApply + "|" + string.Join(";", plan.Items.Select(i => $"{i.ItemKey}:{i.Action}:{i.ExistingId}:{i.ContentHash}"));

        // ---------------------------------------------------------------- create

        private int Create(SqlConnection c, SqlTransaction t, ProvisioningPlanItem item, Dictionary<string, int> ids, Dictionary<string, int> parties, int userNo)
        {
            JObject p = item.Payload;

            switch (item.ObjectType)
            {
                case "Customer":
                    return Insert(c, t, "Customers", @"INSERT INTO dbo.Customers (Id, Name, ERPCustomerID, Marketplace, MarketplaceCode, UseNewAuthentication, CreatedDate, CreatedBy)
                                                         VALUES (@id, @name, @erp, @mkt, @code, 0, GETDATE(), @user)",
                        ("@name", S(p, "Name")), ("@erp", S(p, "ERPCustomerID")), ("@mkt", S(p, "Marketplace")), ("@code", S(p, "MarketplaceCode")), ("@user", userNo));

                case "PartnerGroup":
                    return Insert(c, t, "PartnerGroups", @"INSERT INTO dbo.PartnerGroups (Id, SourcePartyId, DestinationPartyId, Description, CreatedDate, CreatedBy)
                                                             VALUES (@id, @src, @dst, @desc, GETDATE(), @user)",
                        ("@src", ids["customer"]), ("@dst", (int)p["DestinationPartyId"]!), ("@desc", S(p, "Description")), ("@user", userNo));

                case "Connector":
                    if (ProvisioningPlanner.HasKeepMarker(p))
                        throw new InvalidOperationException($"{item.Name}: a new connector needs its secrets.");
                    return Insert(c, t, "Connectors", @"INSERT INTO dbo.Connectors (Id, TypeId, Name, Data, CreatedDate, CreatedBy)
                                                          VALUES (@id, @type, @name, @data, GETDATE(), @user)",
                        ("@type", (int)p["TypeId"]!), ("@name", S(p, "Name")), ("@data", EncryptionHelper.EncryptConnectorData(p["Data"]!.ToString(Formatting.None), _encryptionKey)), ("@user", userNo));

                case "Route":
                    return Insert(c, t, "Routes", @"INSERT INTO dbo.Routes (Id, TypeId, Status, SourcePartyId, DestinationPartyId, SourceConnectorId, DestinationConnectorId, MapId, PartyGroupId,
                                                                            CreatedDate, CreatedBy, FrequencyType, StartDate, EndDate, RepeatCount, WeekDays, OnDay, ExecutionTime, JobID, Name, RouteGroup, CustomerName)
                                                      VALUES (@id, @type, 'In-Active', @srcParty, @dstParty, @srcConn, @dstConn, @map, @group,
                                                              GETDATE(), @user, @freq, @start, @end, @repeat, @week, @onDay, @time, NULL, @name, @routeGroup, @erp)",
                        RouteValues(p, ids, parties).Concat(new (string, object?)[] { ("@user", userNo), ("@freq", S(p, "FrequencyType")), ("@start", (DateTime)p["StartDate"]!), ("@end", (DateTime)p["EndDate"]!),
                            ("@repeat", (int?)p["RepeatCount"] ?? 0), ("@week", S(p, "WeekDays")), ("@onDay", S(p, "OnDay")), ("@time", S(p, "ExecutionTime")) }).ToArray());

                case "Flow":
                    return Identity(c, t, @"INSERT INTO dbo.Flows (CustomerID, Title, Description, Status, CreatedDate, CreatedBy, SequenceNo)
                                            VALUES (@erp, @title, @desc, @status, GETDATE(), @user, @seq)",
                        ("@status", S(p, "Status") ?? "In-Active"),   // Task 00011 [P6]: adopt mirrors live routes, else In-Active
                        ("@erp", S(p, "CustomerID")), ("@title", S(p, "Title")), ("@desc", S(p, "Description")), ("@user", userNo), ("@seq", (int)p["SequenceNo"]!));

                case "FlowDetail":
                    return Identity(c, t, @"INSERT INTO dbo.FlowDetails (FlowId, RouteId, Status, FrequencyType, StartDate, EndDate, RepeatCount, WeekDays, OnDay, ExecutionTime, CreatedDate, CreatedBy)
                                            VALUES (@flow, @route, @status, @freq, @start, @end, @repeat, @week, @onDay, @time, GETDATE(), @user)",
                        ("@status", S(p, "Status") ?? "In-Active"),   // Task 00011 [P6]: adopt mirrors the live route, else In-Active
                        ("@flow", ids[S(p, "Flow")!]), ("@route", ids[S(p, "Route")!]), ("@freq", S(p, "FrequencyType")), ("@start", (DateTime)p["StartDate"]!), ("@end", (DateTime)p["EndDate"]!),
                        ("@repeat", (int?)p["RepeatCount"] ?? 0), ("@week", S(p, "WeekDays")), ("@onDay", S(p, "OnDay")), ("@time", S(p, "ExecutionTime")), ("@user", userNo));

                case "ShipNode":
                    return item.Table == "WalmartShipNodes"
                        ? Identity(c, t, "INSERT INTO dbo.WalmartShipNodes (WHSID, ShipNode, APIName, CustomerID) VALUES (@whs, @node, @api, @erp)",
                            ("@whs", S(p, "WHSID")), ("@node", S(p, "ShipNode")), ("@api", S(p, "APIName")), ("@erp", S(p, "CustomerID")))
                        : Identity(c, t, $"INSERT INTO dbo.[{ShipNodeTable(item.Table)}] (WHSID, ShipNode, CustomerID) VALUES (@whs, @node, @erp)",
                            ("@whs", S(p, "WHSID")), ("@node", S(p, "ShipNode")), ("@erp", S(p, "CustomerID")));

                case "Setting":
                    return Identity(c, t, "INSERT INTO dbo.CustomerSettings (CustomerID, SettingKey, SettingValue, CreatedDate) VALUES (@erp, @key, @value, GETDATE())",
                        ("@erp", S(p, "CustomerID")), ("@key", S(p, "SettingKey")), ("@value", S(p, "SettingValue")));
            }

            throw new InvalidOperationException($"Unknown object type {item.ObjectType}.");
        }

        // ---------------------------------------------------------------- update (never Status, schedule, dates, JobID)

        private int Update(SqlConnection c, SqlTransaction t, ProvisioningPlanItem item, Dictionary<string, int> ids, Dictionary<string, int> parties, int userNo)
        {
            JObject p = item.Payload;
            int l_Id = item.ExistingId ?? throw new InvalidOperationException($"{item.ItemKey}: no row to update.");

            switch (item.ObjectType)
            {
                case "Customer":
                    Exec(c, t, "UPDATE dbo.Customers SET Name = @name, Marketplace = @mkt, MarketplaceCode = @code, ModifiedDate = GETDATE(), ModifiedBy = @user WHERE Id = @id",
                        ("@id", l_Id), ("@name", S(p, "Name")), ("@mkt", S(p, "Marketplace")), ("@code", S(p, "MarketplaceCode")), ("@user", userNo));
                    break;

                case "PartnerGroup":
                    Exec(c, t, "UPDATE dbo.PartnerGroups SET Description = @desc, ModifiedDate = GETDATE(), ModifiedBy = @user WHERE Id = @id",
                        ("@id", l_Id), ("@desc", S(p, "Description")), ("@user", userNo));
                    break;

                case "Connector":
                    // a secret the re-apply did not give (keep marker) takes the stored value - also inside Headers / Parmeters,
                    // matched by name; then MergeConnectorData keeps stored properties the template does not set
                    string l_Stored = Convert.ToString(Scalar<object>(c, t, "SELECT Data FROM dbo.Connectors WHERE Id = @id", ("@id", l_Id))) ?? string.Empty;
                    JObject l_StoredData = JObject.Parse(EncryptionHelper.DecryptConnectorData(l_Stored, _encryptionKey) is { Length: > 0 } s ? s : "{}");
                    JObject l_Incoming = (JObject)p["Data"]!.DeepClone();
                    foreach (JValue l_Keep in l_Incoming.Descendants().OfType<JValue>().Where(v => ProvisioningPlanner.IsKeepMarker(v.Value as string)).ToList())
                    {
                        string? l_Old = (string?)ProvisioningPlanner.StoredAt(l_StoredData, l_Keep);
                        if (string.IsNullOrEmpty(l_Old))
                            throw new InvalidOperationException($"{item.Name}: a secret was left blank but the connector has no stored value at {l_Keep.Path}.");
                        l_Keep.Value = l_Old;
                    }
                    // the template's values win, also an empty one (EncryptionHelper.MergeConnectorData would keep the stored value
                    // of a blank Url / BaseUrl / Command / ...: right for the edit screen, wrong here); properties the template
                    // does not set are kept from the stored data
                    JObject l_Result = (JObject)l_StoredData.DeepClone();
                    foreach (JProperty l_Property in l_Incoming.Properties())
                    {
                        JProperty? l_Same = l_Result.Properties().FirstOrDefault(x => x.Name.Equals(l_Property.Name, StringComparison.OrdinalIgnoreCase));
                        if (l_Same != null) l_Same.Value = l_Property.Value.DeepClone(); else l_Result[l_Property.Name] = l_Property.Value.DeepClone();
                    }
                    string l_Merged = l_Result.ToString(Formatting.None);
                    Exec(c, t, "UPDATE dbo.Connectors SET TypeId = @type, Name = @name, Data = @data, ModifiedDate = GETDATE(), ModifiedBy = @user WHERE Id = @id",
                        ("@id", l_Id), ("@type", (int)p["TypeId"]!), ("@name", S(p, "Name")), ("@data", EncryptionHelper.EncryptConnectorData(l_Merged, _encryptionKey)), ("@user", userNo));
                    break;

                case "Route":
                    Exec(c, t, @"UPDATE dbo.Routes SET TypeId = @type, SourcePartyId = @srcParty, DestinationPartyId = @dstParty, SourceConnectorId = @srcConn, DestinationConnectorId = @dstConn,
                                        MapId = @map, PartyGroupId = @group, Name = @name, RouteGroup = @routeGroup, CustomerName = @erp, ModifiedDate = GETDATE(), ModifiedBy = @user
                                 WHERE Id = @id",
                        RouteValues(p, ids, parties).Concat(new (string, object?)[] { ("@id", l_Id), ("@user", userNo) }).ToArray());
                    break;

                case "Flow":
                    Exec(c, t, "UPDATE dbo.Flows SET Title = @title, Description = @desc, SequenceNo = @seq, ModifiedDate = GETDATE(), ModifiedBy = @user WHERE Id = @id",
                        ("@id", l_Id), ("@title", S(p, "Title")), ("@desc", S(p, "Description")), ("@seq", (int)p["SequenceNo"]!), ("@user", userNo));
                    break;

                case "FlowDetail":
                    Exec(c, t, "UPDATE dbo.FlowDetails SET FlowId = @flow, RouteId = @route, ModifiedDate = GETDATE(), ModifiedBy = @user WHERE Id = @id",
                        ("@id", l_Id), ("@flow", ids[S(p, "Flow")!]), ("@route", ids[S(p, "Route")!]), ("@user", userNo));
                    break;

                case "ShipNode":
                    Exec(c, t, $"UPDATE dbo.[{ShipNodeTable(item.Table)}] SET ShipNode = @node WHERE ID = @id", ("@id", l_Id), ("@node", S(p, "ShipNode")));
                    break;

                case "Setting":
                    Exec(c, t, "UPDATE dbo.CustomerSettings SET SettingValue = @value, ModifiedDate = GETDATE() WHERE Id = @id", ("@id", l_Id), ("@value", S(p, "SettingValue")));
                    break;

                default:
                    throw new InvalidOperationException($"Unknown object type {item.ObjectType}.");
            }

            return l_Id;
        }

        // ---------------------------------------------------------------- helpers

        private static (string, object?)[] RouteValues(JObject p, Dictionary<string, int> ids, Dictionary<string, int> parties)
        {
            int Party(string party) => party == TemplateRouteEnd.PartyCustomer ? ids["customer"] : parties[party];

            return new (string, object?)[]
            {
                ("@type", (int)p["TypeId"]!), ("@srcParty", Party(S(p, "SourceParty")!)), ("@dstParty", Party(S(p, "DestinationParty")!)),
                ("@srcConn", ids[S(p, "SourceConnector")!]), ("@dstConn", ids[S(p, "DestinationConnector")!]), ("@map", (int?)p["MapId"] ?? 0),
                ("@group", ids[S(p, "PartnerGroup")!]), ("@name", S(p, "Name")), ("@routeGroup", S(p, "RouteGroup")), ("@erp", S(p, "CustomerName"))
            };
        }

        private static string ShipNodeTable(string table) => TemplateWarehouses.Tables.Contains(table) ? table : throw new InvalidOperationException($"Ship node table {table} is not allowed.");

        private static string? S(JObject p, string name) => p[name] is JValue { Value: not null } v ? Convert.ToString(v.Value) : null;

        // tables without IDENTITY: the next Id under the application lock (UPDLOCK / HOLDLOCK keeps it for the transaction)
        private static int Insert(SqlConnection c, SqlTransaction t, string table, string insertSql, params (string, object?)[] values)
        {
            int l_Id = Scalar(c, t, $"SELECT ISNULL(MAX(Id), 0) + 1 FROM dbo.[{table}] WITH (UPDLOCK, HOLDLOCK)") ?? 1;
            Exec(c, t, insertSql, values.Concat(new (string, object?)[] { ("@id", l_Id) }).ToArray());
            return l_Id;
        }

        private static int Identity(SqlConnection c, SqlTransaction t, string insertSql, params (string, object?)[] values)
        {
            return Scalar(c, t, insertSql + "; SELECT CAST(SCOPE_IDENTITY() AS INT);", values) ?? throw new InvalidOperationException("No identity returned.");
        }

        private static void Exec(SqlConnection c, SqlTransaction t, string sql, params (string Name, object? Value)[] values)
        {
            using SqlCommand l_Command = Command(c, t, sql, values);
            l_Command.ExecuteNonQuery();
        }

        private static int? Scalar(SqlConnection c, SqlTransaction t, string sql, params (string Name, object? Value)[] values)
        {
            object? l_Value = Scalar<object>(c, t, sql, values);
            return l_Value == null || l_Value is DBNull ? null : Convert.ToInt32(l_Value);
        }

        private static T? Scalar<T>(SqlConnection c, SqlTransaction t, string sql, params (string Name, object? Value)[] values)
        {
            using SqlCommand l_Command = Command(c, t, sql, values);
            return (T?)l_Command.ExecuteScalar();
        }

        private static SqlCommand Command(SqlConnection c, SqlTransaction t, string sql, (string Name, object? Value)[] values)
        {
            SqlCommand l_Command = new SqlCommand(sql, c, t) { CommandTimeout = 120 };
            foreach (var v in values) l_Command.Parameters.AddWithValue(v.Name, v.Value ?? DBNull.Value);
            return l_Command;
        }
    }
}
