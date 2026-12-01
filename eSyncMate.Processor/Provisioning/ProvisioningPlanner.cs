using eSyncMate.Processor.Helpers;
using eSyncMate.Processor.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Data.SqlClient;
using System.Text.RegularExpressions;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P4-02]: works out what creating (or re-applying) a customer from a template would do, object by object:
    /// Create, Update, No change or Conflict. Reads only - a plan never writes.
    ///
    /// Rules
    ///   - An object recorded in the registry for this customer: its row is compared by content hash (No change / Update).
    ///   - An object NOT in the registry whose natural key already exists (connector / route name, customer id, flow title,
    ///     ship node, setting): Conflict - it was not made by onboarding; the Adopt step (P4-05) takes such rows over.
    ///   - Anything else: Create.
    ///   - Secrets (secret fields, values copied from the platform connectors) are in Payload only; Display, the hash and
    ///     the run log hold {{secret:name}}. The plan is refused if a secret value would appear in Display.
    /// </summary>
    public class ProvisioningPlanner
    {
        public const string SettingPlatformSpars = "Onboarding.PlatformSparsConnectorId";
        public const string SettingPlatformDb = "Onboarding.PlatformDbConnectorId";

        private static readonly Regex s_ErpId = new(@"^[A-Z][A-Z0-9]{2,19}$", RegexOptions.Compiled);
        private static readonly Regex s_Placeholder = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);
        private static readonly string[] SecretProperties = { "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Password", "ConnectionString" };

        private readonly string _connectionString;
        private readonly string _encryptionKey;
        private readonly string? _templateFolder;

        public ProvisioningPlanner(string connectionString, string encryptionKey, string? templateFolder = null)
        {
            _connectionString = connectionString;
            _encryptionKey = encryptionKey;
            _templateFolder = templateFolder;
        }

        /// <param name="adopt">Task 00011 [P4-05]: plan to take an EXISTING customer (not made by onboarding) under the template.</param>
        public ProvisioningPlan Plan(ProvisioningRequest request, bool adopt = false)
        {
            ProvisioningPlan l_Plan = new() { TemplateKey = request.TemplateKey, ERPCustomerID = (request.ERPCustomerID ?? string.Empty).Trim(), Adopt = adopt };

            MarketplaceTemplate? l_Template = TemplateLoader.Get(request.TemplateKey, _templateFolder);

            if (l_Template == null || l_Template.IsBlock)
            {
                l_Plan.Errors.Add($"Template \"{request.TemplateKey}\" does not exist.");
                return l_Plan;
            }

            l_Plan.TemplateVersion = l_Template.Version;
            l_Plan.Errors.AddRange(TemplateValidator.Validate(l_Template, _connectionString).Select(p => "Template not valid: " + p));

            using SqlConnection l_Connection = new SqlConnection(_connectionString);
            l_Connection.Open();
            Db l_Db = new(l_Connection);

            string l_Erp = l_Plan.ERPCustomerID;
            string l_Label = (request.MarketplaceLabel ?? string.Empty).Trim();

            // ---------------------------------------------------------------- input
            if (!s_ErpId.IsMatch(l_Erp))
                l_Plan.Errors.Add($"ERP customer id \"{l_Erp}\" must be 3 to 20 capital letters / digits, starting with a letter (like KNO8068).");
            if (l_Label.Length == 0)
                l_Plan.Errors.Add("The marketplace label is required (first part of every route and connector name, e.g. \"Knot Home Decor\").");

            if (l_Template.MarketplaceCode == "AMAZON" && !l_Db.Exists("SELECT 1 FROM sys.tables WHERE name = 'CustomerSettings'"))
                l_Plan.Errors.Add("A new Amazon customer needs the Amazon fixes of Stage 0 / OB_06 (table CustomerSettings with the seller id) on this database.");

            Dictionary<string, string> l_Values = new(StringComparer.OrdinalIgnoreCase)
            {
                ["erpCustomerId"] = l_Erp,
                ["customerName"] = string.IsNullOrWhiteSpace(request.CustomerName) ? l_Erp : request.CustomerName.Trim(),
                ["marketplaceLabel"] = l_Label,
                ["prefix"] = string.IsNullOrWhiteSpace(request.Prefix) ? l_Label : request.Prefix.Trim()
            };
            Dictionary<string, string> l_Secrets = new(StringComparer.Ordinal);      // secret value -> name shown instead

            foreach (string l_Unknown in request.Values.Keys.Where(k => !l_Template.Fields.Any(f => f.Key.Equals(k, StringComparison.OrdinalIgnoreCase))))
                l_Plan.Errors.Add($"Value \"{l_Unknown}\" is not a field of template {l_Template.Key}.");

            // ---------------------------------------------------------------- registry
            ProvisioningRegistry l_Registry = new(_connectionString);
            ProvisionedCustomer? l_Registered = l_Registry.IsInstalled() ? l_Registry.GetCustomer(l_Erp, l_Connection) : null;
            Dictionary<string, ProvisionedObject> l_Owned = l_Registered == null ? new() : l_Registry.GetObjects(l_Registered.Id, l_Connection).ToDictionary(o => o.ItemKey, StringComparer.OrdinalIgnoreCase);

            if (!l_Registry.IsInstalled())
                l_Plan.Errors.Add("The provisioning registry is not on this database (run OB_08_Provisioning_Registry.sql).");

            // Task 00011 [P6]: an adopted customer was set up by hand - what is not given now is not known; it means "keep what the
            // row has" (keep markers), the same way the adopt recorded it, so a re-apply compares like with like and never writes
            // a default or a platform value (e.g. the database connection string) over the customer's own
            bool l_KeepUnknown = adopt || string.Equals(l_Registered?.Mode, ProvisionedCustomer.ModeAdopted, StringComparison.OrdinalIgnoreCase);
            Dictionary<string, string> l_PlatformKept = new(StringComparer.Ordinal);   // keep marker -> the platform value (for rows to create)

            if (adopt && l_Registered != null)
                l_Plan.Errors.Add($"{l_Erp} is already under onboarding ({l_Registered.Mode}); use re-apply.");
            if (adopt && l_Db.Int("SELECT Id FROM dbo.Customers WHERE ERPCustomerID = @v", l_Erp) == null)
                l_Plan.Errors.Add($"Customer {l_Erp} does not exist; adopt is for existing customers (use apply for a new one).");

            if (l_Registered != null)
            {
                l_Plan.Registered = l_Registered.Mode;
                if (!l_Registered.TemplateKey.Equals(l_Template.Key, StringComparison.OrdinalIgnoreCase))
                    l_Plan.Errors.Add($"{l_Erp} is under template \"{l_Registered.TemplateKey}\", not \"{l_Template.Key}\".");
            }

            foreach (TemplateField l_Field in l_Template.Fields)
            {
                request.Values.TryGetValue(l_Field.Key, out string? l_Given);
                // Task 00011 [P7]: a re-apply that does not give a non-secret field takes the value typed in the wizard
                if (string.IsNullOrWhiteSpace(l_Given) && l_Field.Type != TemplateField.TypeSecret && l_Registered != null
                    && l_Registered.FieldValues.TryGetValue(l_Field.Key, out string? l_Stored))
                    l_Given = l_Stored;
                string l_Value = string.IsNullOrWhiteSpace(l_Given) ? (l_Field.Default ?? string.Empty) : l_Given.Trim();

                // Task 00011 [P4-04]: re-apply of a customer under onboarding - a secret left blank keeps the stored value
                // adopt: no field is needed for rows that exist; a row that must be created and needs a blank value is refused later
                if (l_Value.Length == 0 && ((l_Field.Type == TemplateField.TypeSecret && l_Registered != null) || l_KeepUnknown))
                {
                    l_Value = KeepMarker(l_Field.Key);
                    l_Values[l_Field.Key] = l_Value;
                    l_Secrets[l_Value] = l_Field.Key;
                    continue;
                }

                string? l_Problem = CheckField(l_Field, l_Value);

                if (l_Problem != null)
                    l_Plan.Errors.Add($"{l_Field.Label} ({l_Field.Key}): {l_Problem}");

                l_Values[l_Field.Key] = l_Value;
                if (l_Field.Type == TemplateField.TypeSecret && l_Value.Length > 0)
                    l_Secrets[l_Value] = l_Field.Key;
                else if (l_Field.Type != TemplateField.TypeSecret)
                    l_Plan.FieldValues[l_Field.Key] = l_Value;
            }

            // ---------------------------------------------------------------- platform connectors (SPARS, database)
            Dictionary<string, JObject> l_Platform = new();

            foreach ((string l_Key, string l_SettingName) in new[] { ("platform.spars", SettingPlatformSpars), ("platform.db", SettingPlatformDb) })
            {
                if (!l_Template.Connectors.Any(c => c.CopyFrom == l_Key) && !l_Template.Connectors.Any(c => c.Data.ToString().Contains("{{" + l_Key)))
                    continue;

                (int Id, string Name, JObject Data)? l_Found = FindPlatformConnector(l_Db, l_Key, l_SettingName, l_Plan);
                if (l_Found == null) continue;

                l_Platform[l_Key] = l_Found.Value.Data;
                foreach (JProperty l_Property in l_Found.Value.Data.Descendants().OfType<JProperty>().Where(p => p.Value.Type == JTokenType.String
                             && (SecretProperties.Contains(p.Name, StringComparer.OrdinalIgnoreCase) || TemplateExtractor.IsSecretName(p.Name))))
                    if (((string)p_Value(l_Property)).Length >= 4) l_Secrets[(string)p_Value(l_Property)] = $"{l_Key}.{l_Property.Name}";
            }

            if (l_Platform.TryGetValue("platform.spars", out JObject? l_Spars))
            {
                l_Values["platform.spars.baseUrl"] = Prop(l_Spars, "BaseUrl") ?? string.Empty;
                l_Values["platform.spars.consumerKey"] = Prop(l_Spars, "ConsumerKey") ?? string.Empty;
                l_Values["platform.spars.consumerSecret"] = Prop(l_Spars, "ConsumerSecret") ?? string.Empty;
            }
            if (l_Platform.TryGetValue("platform.db", out JObject? l_DbConnector))
                l_Values["platform.db"] = Prop(l_DbConnector, "ConnectionString") ?? string.Empty;

            // ---------------------------------------------------------------- what is selected
            foreach (string l_Optional in request.OptionalRoutes.Where(id => !l_Template.Routes.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && r.Optional)))
                l_Plan.Errors.Add($"\"{l_Optional}\" is not an optional route of template {l_Template.Key}.");

            // adopt: an optional route is taken when the customer has a route of that type
            HashSet<int> l_CustomerTypes = adopt ? new(l_Db.Table("SELECT DISTINCT TypeId FROM dbo.Routes WHERE CustomerName = @v AND ISNULL(Status, '') <> 'DELETED'", l_Erp).Rows.Cast<DataRow>().Select(r => Convert.ToInt32(r[0]))) : new();
            // re-apply without a list (the customer page): the optional routes the customer has under onboarding stay
            bool l_KeepOwnedOptional = l_Registered != null && request.OptionalRoutes.Count == 0;
            List<TemplateRoute> l_Routes = l_Template.Routes.Where(r => !r.Optional || request.OptionalRoutes.Contains(r.Id, StringComparer.OrdinalIgnoreCase)
                                                                       || (adopt && Enum.TryParse<RouteTypesEnum>(r.RouteType, out RouteTypesEnum l_Type) && l_CustomerTypes.Contains((int)l_Type))
                                                                       || (l_KeepOwnedOptional && l_Owned.ContainsKey("route." + r.Id))).ToList();
            HashSet<string> l_RouteIds = new(l_Routes.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
            HashSet<string> l_ConnectorIds = new(l_Routes.SelectMany(r => new[] { r.Source.Connector, r.Destination.Connector }), StringComparer.OrdinalIgnoreCase);
            List<TemplateConnector> l_Connectors = l_Template.Connectors.Where(c => l_ConnectorIds.Contains(c.Id)).ToList();
            List<TemplateFlow> l_Flows = l_Template.Flows.Select(f => new TemplateFlow { Id = f.Id, Title = f.Title, Description = f.Description, Routes = f.Routes.Where(l_RouteIds.Contains).ToList() })
                                                         .Where(f => f.Routes.Count > 0).ToList();

            // ---------------------------------------------------------------- warehouses
            List<ProvisioningWarehouse> l_Warehouses = request.Warehouses.Select(w => new ProvisioningWarehouse { WHSID = (w.WHSID ?? "").Trim().ToUpperInvariant(), Target = (w.Target ?? "").Trim() }).ToList();

            // adopt / re-apply without warehouses given: the customer's own ship-node rows (the screen does not ask again)
            if ((adopt || l_Registered != null) && l_Warehouses.Count == 0 && l_Template.Warehouses != null && TemplateWarehouses.Tables.Contains(l_Template.Warehouses.Table))
                l_Warehouses = l_Db.Table($"SELECT WHSID, ShipNode FROM dbo.[{l_Template.Warehouses.Table}] WHERE CustomerID = @v ORDER BY WHSID", l_Erp).Rows.Cast<DataRow>()
                                   .Select(r => new ProvisioningWarehouse { WHSID = Convert.ToString(r["WHSID"])!.Trim().ToUpperInvariant(), Target = Convert.ToString(r["ShipNode"])!.Trim() }).ToList();

            if (l_Template.Warehouses == null)
            {
                if (l_Warehouses.Count > 0) l_Plan.Warnings.Add("This template has no warehouse mapping; the warehouses given are ignored.");
                l_Warehouses.Clear();
            }
            else
            {
                // adopt takes the customer as it is: the warehouse rules only warn
                List<string> l_WarehouseProblems = l_KeepUnknown ? l_Plan.Warnings : l_Plan.Errors;

                if (l_Warehouses.Count < l_Template.Warehouses.Min)
                    l_WarehouseProblems.Add($"At least {l_Template.Warehouses.Min} warehouse(s) must be mapped ({l_Template.Warehouses.TargetLabel}).");

                HashSet<string> l_Ats = new(l_Db.Strings("SELECT SUBSTRING(name, 5, 50) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.SCSInventoryFeed') AND name LIKE 'ATS[_]%'"), StringComparer.OrdinalIgnoreCase);

                foreach (var l_Duplicate in l_Warehouses.GroupBy(w => w.WHSID).Where(g => g.Count() > 1))
                    l_WarehouseProblems.Add($"Warehouse {l_Duplicate.Key} is mapped {l_Duplicate.Count()} times.");

                foreach (ProvisioningWarehouse l_Warehouse in l_Warehouses)
                {
                    if (!l_Ats.Contains(l_Warehouse.WHSID) && !l_Template.Warehouses.SpecialIds.Contains(l_Warehouse.WHSID, StringComparer.OrdinalIgnoreCase))
                        l_WarehouseProblems.Add($"Warehouse {l_Warehouse.WHSID} has no column ATS_{l_Warehouse.WHSID} in SCSInventoryFeed (known: {string.Join(", ", l_Ats.OrderBy(x => x))}).");
                    if (l_Warehouse.Target.Length == 0)
                        l_WarehouseProblems.Add($"Warehouse {l_Warehouse.WHSID}: the {l_Template.Warehouses.TargetLabel} is empty.");
                    else if (!string.IsNullOrEmpty(l_Template.Warehouses.Pattern) && !Regex.IsMatch(l_Warehouse.Target, l_Template.Warehouses.Pattern))
                        l_WarehouseProblems.Add($"Warehouse {l_Warehouse.WHSID}: \"{l_Warehouse.Target}\" does not look like a {l_Template.Warehouses.TargetLabel}.");
                }
            }

            DateTime l_Start = (request.StartDate ?? DateTime.Today).Date;
            DateTime l_End = request.EndDate ?? l_Start.AddYears(5);
            if (l_End <= l_Start) l_Plan.Errors.Add("The end date must be after the start date.");

            // ---------------------------------------------------------------- items
            string Render(string text, string where)
            {
                return s_Placeholder.Replace(text ?? string.Empty, m =>
                {
                    if (l_Values.TryGetValue(m.Groups[1].Value, out string? l_Value)) return l_Value;
                    l_Plan.Errors.Add($"{where}: {{{{{m.Groups[1].Value}}}}} has no value.");
                    return m.Value;
                });
            }

            JObject RenderObject(JObject data, string where)
            {
                JObject l_Copy = (JObject)data.DeepClone();
                foreach (JValue l_Value in l_Copy.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.String && v.Value != null).ToList())
                    l_Value.Value = Render((string)l_Value!, where);
                return l_Copy;
            }

            int? l_CustomerRow = l_Db.Int("SELECT Id FROM dbo.Customers WHERE ERPCustomerID = @v", l_Erp);

            // customer
            Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem
            {
                ItemKey = "customer", ObjectType = "Customer", Table = "Customers", Name = l_Erp,
                Payload = new JObject
                {
                    ["Name"] = l_Values["customerName"], ["ERPCustomerID"] = l_Erp, ["MarketplaceCode"] = l_Template.MarketplaceCode,
                    ["Marketplace"] = string.IsNullOrWhiteSpace(request.MarketplaceText) ? l_Template.DisplayName.ToUpperInvariant() : request.MarketplaceText.Trim()
                }
            }, l_CustomerRow);

            // partner groups (customer -> SPARS, customer -> eSyncMate)
            foreach ((string l_Group, string l_PartyErp) in new[] { ("customer-SPARS", "SPARS Customer"), ("customer-eSyncMate", "eSyncMate") })
            {
                if (!l_Routes.Any(r => r.PartnerGroup == l_Group)) continue;

                int? l_PartyId = l_Db.Int("SELECT Id FROM dbo.Customers WHERE ERPCustomerID = @v", l_PartyErp);
                if (l_PartyId == null) { l_Plan.Errors.Add($"Party \"{l_PartyErp}\" is missing in Customers."); continue; }

                string l_Suffix = l_Group == "customer-SPARS" ? "SPARS" : "eSyncMate";
                int? l_Existing = l_CustomerRow == null ? null : l_Db.Int($"SELECT Id FROM dbo.PartnerGroups WHERE SourcePartyId = {l_CustomerRow} AND DestinationPartyId = CAST(@v AS INT)", l_PartyId.Value.ToString());

                Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem
                {
                    ItemKey = "partnerGroup." + l_Suffix, ObjectType = "PartnerGroup", Table = "PartnerGroups", Name = $"{l_Erp} - {l_Suffix}",
                    Payload = new JObject { ["SourceParty"] = "customer", ["DestinationPartyId"] = l_PartyId, ["Description"] = $"{l_Erp} - {l_Suffix}" }
                }, l_Existing);
            }

            // connectors
            Dictionary<string, int> l_ConnectorTypes = l_Db.Pairs("SELECT Name, Id FROM dbo.ConnectorTypes");
            foreach (TemplateConnector l_Connector in l_Connectors)
            {
                JObject l_Data = new();
                if (l_Connector.CopyFrom != null && l_Platform.TryGetValue(l_Connector.CopyFrom, out JObject? l_From))
                    l_Data = l_KeepUnknown ? KeepPlatformValues(l_From, l_Connector.CopyFrom, l_PlatformKept, l_Secrets) : (JObject)l_From.DeepClone();
                foreach (JProperty l_Property in l_Connector.Data.Properties())
                    l_Data[l_Property.Name] = l_Property.Value.DeepClone();
                l_Data = RenderObject(l_Data, $"connector \"{l_Connector.Id}\"");

                string l_Name = Render(l_Connector.Name, $"connector \"{l_Connector.Id}\" name");
                if (!l_ConnectorTypes.TryGetValue(l_Connector.ConnectorType, out int l_TypeId))
                    l_Plan.Errors.Add($"Connector type \"{l_Connector.ConnectorType}\" is not in ConnectorTypes.");

                Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem
                {
                    ItemKey = "connector." + l_Connector.Id, ObjectType = "Connector", Table = "Connectors", Name = l_Name,
                    Payload = new JObject { ["Name"] = l_Name, ["TypeId"] = l_TypeId, ["ConnectorType"] = l_Connector.ConnectorType, ["Data"] = l_Data }
                }, l_Db.Int("SELECT Id FROM dbo.Connectors WHERE Name = @v", l_Name));
            }

            // routes
            Dictionary<string, int> l_Maps = l_Db.Pairs("SELECT Name, MIN(Id) FROM dbo.Maps GROUP BY Name");
            foreach (TemplateRoute l_Route in l_Routes)
            {
                string l_Name = Render(l_Route.Name, $"route \"{l_Route.Id}\" name");
                int l_MapId = 0;

                if (l_Route.Map != null && !string.IsNullOrWhiteSpace(l_Route.Map.Name))
                {
                    if (l_Route.Map.Mode != "reuse") l_Plan.Errors.Add($"route \"{l_Route.Id}\": map mode \"{l_Route.Map.Mode}\" is not supported yet (reuse only).");
                    else if (!l_Maps.TryGetValue(l_Route.Map.Name, out l_MapId)) l_Plan.Errors.Add($"route \"{l_Route.Id}\": map \"{l_Route.Map.Name}\" does not exist.");
                }

                JObject l_Payload = new()
                {
                    ["Name"] = l_Name, ["TypeId"] = (int)Enum.Parse<RouteTypesEnum>(l_Route.RouteType), ["RouteType"] = l_Route.RouteType,
                    ["SourceParty"] = l_Route.Source.Party, ["SourceConnector"] = "connector." + l_Route.Source.Connector,
                    ["DestinationParty"] = l_Route.Destination.Party, ["DestinationConnector"] = "connector." + l_Route.Destination.Connector,
                    ["PartnerGroup"] = "partnerGroup." + (l_Route.PartnerGroup == "customer-SPARS" ? "SPARS" : "eSyncMate"),
                    ["MapId"] = l_MapId, ["MapName"] = l_Route.Map?.Name, ["RouteGroup"] = l_Route.Group, ["CustomerName"] = l_Erp,
                    ["FrequencyType"] = l_Route.Schedule.Frequency, ["RepeatCount"] = l_Route.Schedule.Repeat,
                    ["ExecutionTime"] = l_Route.Schedule.ExecutionTime == null ? null : Render(l_Route.Schedule.ExecutionTime, $"route \"{l_Route.Id}\" schedule"),
                    ["WeekDays"] = l_Route.Schedule.WeekDays, ["OnDay"] = l_Route.Schedule.OnDay
                };

                Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem { ItemKey = "route." + l_Route.Id, ObjectType = "Route", Table = "Routes", Name = l_Name, Payload = l_Payload },
                    l_Db.Int("SELECT Id FROM dbo.Routes WHERE Name = @v", l_Name), new JObject { ["StartDate"] = l_Start, ["EndDate"] = l_End });
            }

            // flows and their route rows
            int l_Sequence = 0;
            foreach (TemplateFlow l_Flow in l_Flows)
            {
                string l_Title = Render(l_Flow.Title, $"flow \"{l_Flow.Id}\" title");
                int? l_FlowRow = l_Db.Int("SELECT CAST(Id AS INT) FROM dbo.Flows WHERE CustomerID = @v AND Title = @w AND ISNULL(Status, '') <> 'DELETED'", l_Erp, l_Title);

                Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem
                {
                    ItemKey = "flow." + l_Flow.Id, ObjectType = "Flow", Table = "Flows", Name = l_Title,
                    Payload = new JObject { ["CustomerID"] = l_Erp, ["Title"] = l_Title, ["Description"] = Render(l_Flow.Description, $"flow \"{l_Flow.Id}\""), ["SequenceNo"] = l_Sequence++ }
                }, l_FlowRow);

                foreach (string l_RouteId in l_Flow.Routes)
                {
                    TemplateRoute l_Route = l_Routes.Single(r => r.Id.Equals(l_RouteId, StringComparison.OrdinalIgnoreCase));
                    Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem
                    {
                        ItemKey = "flowDetail." + l_Route.Id, ObjectType = "FlowDetail", Table = "FlowDetails", Name = $"{l_Title} / {Render(l_Route.Name, l_Route.Id)}",
                        Payload = new JObject
                        {
                            ["Flow"] = "flow." + l_Flow.Id, ["Route"] = "route." + l_Route.Id, ["FrequencyType"] = l_Route.Schedule.Frequency, ["RepeatCount"] = l_Route.Schedule.Repeat,
                            ["ExecutionTime"] = l_Route.Schedule.ExecutionTime == null ? null : Render(l_Route.Schedule.ExecutionTime, l_Route.Id),
                            ["WeekDays"] = l_Route.Schedule.WeekDays, ["OnDay"] = l_Route.Schedule.OnDay
                        }
                    }, null, new JObject { ["StartDate"] = l_Start, ["EndDate"] = l_End });
                }
            }

            // ship nodes
            if (l_Template.Warehouses != null)
            {
                string l_Table = l_Template.Warehouses.Table;
                foreach (ProvisioningWarehouse l_Warehouse in l_Warehouses)
                {
                    JObject l_Payload = new() { ["WHSID"] = l_Warehouse.WHSID, ["ShipNode"] = l_Warehouse.Target, ["CustomerID"] = l_Erp };
                    if (l_Table == "WalmartShipNodes") l_Payload["APIName"] = l_Template.Warehouses.ApiName ?? "WalmartAPI";

                    Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem { ItemKey = "shipNode." + l_Warehouse.WHSID, ObjectType = "ShipNode", Table = l_Table, Name = $"{l_Warehouse.WHSID} -> {l_Warehouse.Target}", Payload = l_Payload },
                        l_Db.Int($"SELECT ID FROM dbo.[{l_Table}] WHERE CustomerID = @v AND WHSID = @w", l_Erp, l_Warehouse.WHSID));
                }
            }

            // customer settings
            foreach (var l_Setting in l_Template.CustomerSettings)
            {
                string l_Value = Render(l_Setting.Value, $"customerSettings \"{l_Setting.Key}\"");
                Add(l_Plan, l_Owned, l_Db, new ProvisioningPlanItem
                {
                    ItemKey = "setting." + l_Setting.Key, ObjectType = "Setting", Table = "CustomerSettings", Name = l_Setting.Key,
                    Payload = new JObject { ["CustomerID"] = l_Erp, ["SettingKey"] = l_Setting.Key, ["SettingValue"] = l_Value }
                }, l_Db.Int("SELECT Id FROM dbo.CustomerSettings WHERE CustomerID = @v AND SettingKey = @w", l_Erp, l_Setting.Key));
            }

            // names must fit their columns and be unique within the plan
            foreach ((string l_Type, string l_Column) in new[] { ("Connector", "Connectors.Name"), ("Route", "Routes.Name"), ("Flow", "Flows.Title") })
            {
                int l_Max = l_Db.Int("SELECT CASE WHEN c.max_length = -1 THEN 100000 WHEN t.name LIKE 'n%' THEN c.max_length / 2 ELSE c.max_length END FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.' + PARSENAME(@v, 2)) AND c.name = PARSENAME(@v, 1)", l_Column) ?? 100000;
                foreach (ProvisioningPlanItem l_Item in l_Plan.Items.Where(i => i.ObjectType == l_Type && i.Name.Length > l_Max))
                    l_Plan.Errors.Add($"{l_Type} name \"{l_Item.Name}\" is longer than {l_Max} characters ({l_Column}).");
                foreach (var l_Twice in l_Plan.Items.Where(i => i.ObjectType == l_Type).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                    l_Plan.Errors.Add($"{l_Type} name \"{l_Twice.Key}\" would be used {l_Twice.Count()} times.");
            }

            // ---------------------------------------------------------------- display without secrets, hashes, leak check
            foreach (ProvisioningPlanItem l_Item in l_Plan.Items)
            {
                l_Item.Display = Mask((JObject)l_Item.Payload.DeepClone(), l_Secrets);
                foreach (string l_DateKey in new[] { "StartDate", "EndDate" }) l_Item.Display.Remove(l_DateKey);
                l_Item.ContentHash = ProvisioningRegistry.Hash(l_Item.Display);
            }

            if (adopt)
            {
                MatchForAdopt(l_Plan, l_Db, l_Erp);
                MirrorLiveRoutes(l_Plan, l_Db);
            }
            else
                ResolveActions(l_Plan, l_Owned, l_Db);

            // a row to CREATE has nothing to keep: the platform values go in (Payload only; Display and the hash keep the markers)
            foreach (ProvisioningPlanItem l_Item in l_Plan.Items.Where(i => i.Action == ProvisioningPlan.Create))
                foreach (JValue l_Kept in l_Item.Payload.Descendants().OfType<JValue>().Where(v => v.Value is string s && l_PlatformKept.ContainsKey(s)).ToList())
                    l_Kept.Value = l_PlatformKept[(string)l_Kept.Value!];

            // look at the values, not the JSON text (the marker's control character is escaped in JSON)
            foreach (ProvisioningPlanItem l_Item in l_Plan.Items.Where(i => HasKeepMarker(i.Payload)))
            {
                if (l_Item.Action == ProvisioningPlan.Create)
                    l_Plan.Errors.Add($"{l_Item.Name}: is new, so its secret(s) must be given ({string.Join(", ", KeptFields(l_Item.Payload))}).");
            }

            // adopt: what the existing rows differ in from the template (shown, not changed)
            if (adopt)
            {
                Dictionary<string, ProvisionedObject> l_Matched = l_Plan.Items.Where(i => i.Action == ProvisioningPlan.Matched && i.ExistingId != null)
                    .ToDictionary(i => i.ItemKey, i => new ProvisionedObject { ItemKey = i.ItemKey, ObjectTable = i.Table, ObjectId = i.ExistingId }, StringComparer.OrdinalIgnoreCase);
                foreach (ProvisioningPlanItem l_Item in l_Plan.Items.Where(i => i.Action == ProvisioningPlan.Matched && (i.ObjectType == "Connector" || i.ObjectType == "Route")))
                    l_Item.ChangedOutside = ChangedOutside(l_Db, l_Item, l_Matched);
            }

            // rows of this customer edited outside onboarding (Setup screens): reported, never silently overwritten
            foreach (ProvisioningPlanItem l_Item in l_Plan.Items.Where(i => i.ExistingId != null && l_Owned.ContainsKey(i.ItemKey) && i.Action != ProvisioningPlan.Conflict))
            {
                l_Item.ChangedOutside = ChangedOutside(l_Db, l_Item, l_Owned);
                if (l_Item.ChangedOutside.Count > 0 && request.RestoreChangedOutside && l_Item.Action == ProvisioningPlan.NoChange)
                {
                    l_Item.Action = ProvisioningPlan.Update;
                    l_Item.Reason = $"restore the template values of {string.Join(", ", l_Item.ChangedOutside)} (changed outside onboarding)";
                }
                if (l_Item.ChangedOutside.Count > 0)
                    l_Plan.Warnings.Add($"{l_Item.Name}: changed outside onboarding ({string.Join(", ", l_Item.ChangedOutside)})"
                        + (l_Item.Action == ProvisioningPlan.Update ? " - the apply WILL overwrite these with the template." : " - left as it is (the template did not change)."));
            }

            foreach (ProvisioningPlanItem l_Item in l_Plan.Items.Where(i => i.ObjectType == "Connector" && i.Action == ProvisioningPlan.NoChange && i.ExistingId != null))
            {
                JObject? l_Stored = StoredData(l_Db, l_Item.ExistingId!.Value);
                // a copy: paths must start at the connector data, not at the payload ("Data.ConsumerSecret" is not in the stored data)
                List<string> l_Changed = l_Stored == null ? new() : ChangedSecrets((JObject)l_Item.Payload["Data"]!.DeepClone(), l_Stored, l_Secrets);
                if (l_Changed.Count > 0)
                {
                    l_Item.Action = ProvisioningPlan.Update;
                    l_Item.Reason = $"new value for {string.Join(", ", l_Changed)}";
                }
            }

            string l_Json = JsonConvert.SerializeObject(l_Plan);
            foreach (string l_Secret in l_Secrets.Keys.Where(s => s.Length >= 4))
                if (l_Json.Contains(l_Secret, StringComparison.Ordinal))
                    throw new InvalidOperationException("REFUSED: a secret value would be shown in the plan. Nothing was written.");

            return l_Plan;
        }

        // ---------------------------------------------------------------- adopt (P4-05)

        /// <summary>
        /// Task 00011 [P6]: a flow row that adopt CREATES for a route the customer already has takes that route's own status and
        /// schedule (not the template's), and a new flow holding an active route is Active. Otherwise the Flows screen would show
        /// a live route as In-Active, and saving that flow there (Sp_LogAndUpdateRoute) would switch the live route off or move
        /// its schedule. Only the new rows get these values; the route itself is never touched and nothing is scheduled.
        /// </summary>
        private static void MirrorLiveRoutes(ProvisioningPlan plan, Db db)
        {
            Dictionary<string, ProvisioningPlanItem> l_Routes = plan.Items.Where(i => i.ObjectType == "Route").ToDictionary(i => i.ItemKey, StringComparer.OrdinalIgnoreCase);

            foreach (ProvisioningPlanItem l_Detail in plan.Items.Where(i => i.ObjectType == "FlowDetail" && i.Action == ProvisioningPlan.Create))
            {
                if (!l_Routes.TryGetValue((string?)l_Detail.Payload["Route"] ?? string.Empty, out ProvisioningPlanItem? l_Route)
                    || l_Route.Action != ProvisioningPlan.Matched || l_Route.ExistingId == null)
                    continue;

                DataTable l_Live = db.Table(@"SELECT Status, FrequencyType, StartDate, EndDate, RepeatCount, WeekDays, OnDay, ExecutionTime
                                              FROM dbo.Routes WHERE Id = CAST(@v AS INT)", l_Route.ExistingId.Value.ToString());
                if (l_Live.Rows.Count == 0) continue;
                DataRow l_Row = l_Live.Rows[0];

                l_Detail.Payload["Status"] = string.Equals(Convert.ToString(l_Row["Status"]), "Active", StringComparison.OrdinalIgnoreCase) ? "Active" : "In-Active";
                l_Detail.Payload["FrequencyType"] = Convert.ToString(l_Row["FrequencyType"]);
                if (l_Row["StartDate"] is DateTime l_Start) l_Detail.Payload["StartDate"] = l_Start;
                if (l_Row["EndDate"] is DateTime l_End) l_Detail.Payload["EndDate"] = l_End;
                l_Detail.Payload["RepeatCount"] = l_Row["RepeatCount"] is DBNull ? 0 : Convert.ToInt32(l_Row["RepeatCount"]);
                l_Detail.Payload["WeekDays"] = l_Row["WeekDays"] is DBNull ? null : Convert.ToString(l_Row["WeekDays"]);
                l_Detail.Payload["OnDay"] = l_Row["OnDay"] is DBNull ? null : Convert.ToString(l_Row["OnDay"]);
                l_Detail.Payload["ExecutionTime"] = l_Row["ExecutionTime"] is DBNull ? null : Convert.ToString(l_Row["ExecutionTime"]);
                l_Detail.Reason = $"missing - will be created with the status ({l_Detail.Payload["Status"]}) and schedule of route {l_Route.ExistingId} (the live route is not touched)";
            }

            foreach (ProvisioningPlanItem l_Flow in plan.Items.Where(i => i.ObjectType == "Flow" && i.Action == ProvisioningPlan.Create))
            {
                bool l_Active = plan.Items.Any(d => d.ObjectType == "FlowDetail" && (string?)d.Payload["Flow"] == l_Flow.ItemKey && (string?)d.Payload["Status"] == "Active");
                l_Flow.Payload["Status"] = l_Active ? "Active" : "In-Active";
                if (l_Active) l_Flow.Reason = "missing - will be created Active (it holds active routes; nothing is scheduled)";
            }
        }

        /// <summary>
        /// Matches the template items to the rows of an existing customer: routes by route type (two routes of one type =
        /// Ambiguous unless one has the template name), connectors through the matched routes, flows by title or by the
        /// matched routes they hold, flow rows by flow + route; customer, partner groups, ship nodes and settings by key.
        /// Found = Matched (recorded, not changed), not found = Create (In-Active), unclear = Conflict. Customer rows the
        /// template does not have are listed as Extra.
        /// </summary>
        private static void MatchForAdopt(ProvisioningPlan plan, Db db, string erp)
        {
            Dictionary<string, string> l_Ambiguous = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, HashSet<int>> l_ConnectorIds = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ProvisioningPlanItem> l_ByKey = plan.Items.ToDictionary(i => i.ItemKey, StringComparer.OrdinalIgnoreCase);

            // routes
            DataTable l_Routes = db.Table("SELECT Id, Name, TypeId, SourceConnectorId, DestinationConnectorId, Status FROM dbo.Routes WHERE CustomerName = @v AND ISNULL(Status, '') <> 'DELETED' ORDER BY Id", erp);
            HashSet<int> l_UsedRoutes = new();

            foreach (ProvisioningPlanItem l_Item in plan.Items.Where(i => i.ObjectType == "Route"))
            {
                int l_Type = (int)l_Item.Payload["TypeId"]!;
                List<DataRow> l_Candidates = l_Routes.Rows.Cast<DataRow>().Where(r => Convert.ToInt32(r["TypeId"]) == l_Type && !l_UsedRoutes.Contains(Convert.ToInt32(r["Id"]))).ToList();
                DataRow? l_Pick = l_Candidates.Count == 1 ? l_Candidates[0] : l_Candidates.FirstOrDefault(r => string.Equals(Convert.ToString(r["Name"]), l_Item.Name, StringComparison.OrdinalIgnoreCase));

                if (l_Pick == null && l_Candidates.Count > 1)
                {
                    l_Ambiguous[l_Item.ItemKey] = "several routes of this type: " + string.Join(", ", l_Candidates.Select(r => $"{r["Id"]} \"{r["Name"]}\""));
                    continue;
                }

                if (l_Pick == null)
                {
                    if (l_Item.ExistingId != null)
                        l_Ambiguous[l_Item.ItemKey] = $"no route of this type, and the name is used by route {l_Item.ExistingId} of another customer";
                    else
                        l_Item.ExistingId = null;
                    continue;
                }

                l_Item.ExistingId = Convert.ToInt32(l_Pick["Id"]);
                l_UsedRoutes.Add(l_Item.ExistingId.Value);

                foreach ((string l_Side, string l_Column) in new[] { ("SourceConnector", "SourceConnectorId"), ("DestinationConnector", "DestinationConnectorId") })
                {
                    string l_ConnectorKey = (string)l_Item.Payload[l_Side]!;
                    if (!l_ConnectorIds.ContainsKey(l_ConnectorKey)) l_ConnectorIds[l_ConnectorKey] = new HashSet<int>();
                    l_ConnectorIds[l_ConnectorKey].Add(Convert.ToInt32(l_Pick[l_Column]));
                }
            }

            // connectors: through the matched routes
            foreach (ProvisioningPlanItem l_Item in plan.Items.Where(i => i.ObjectType == "Connector"))
            {
                if (l_ConnectorIds.TryGetValue(l_Item.ItemKey, out HashSet<int>? l_Ids) && l_Ids.Count == 1)
                    l_Item.ExistingId = l_Ids.First();
                else if (l_Ids != null && l_Ids.Count > 1)
                    l_Ambiguous[l_Item.ItemKey] = "the matched routes use different connectors for it: " + string.Join(", ", l_Ids.OrderBy(x => x));
                else if (l_Item.ExistingId != null)
                {
                    string? l_UsedBy = db.String(@"SELECT TOP 1 CONCAT(R.Id, ' ""', R.Name, '"" of ', R.CustomerName) FROM dbo.Routes R
                                                   WHERE CAST(@v AS INT) IN (R.SourceConnectorId, R.DestinationConnectorId) AND ISNULL(R.CustomerName, '') <> @w AND ISNULL(R.Status, '') <> 'DELETED'",
                                                 l_Item.ExistingId.Value.ToString(), erp);
                    if (l_UsedBy != null)
                        l_Ambiguous[l_Item.ItemKey] = $"no matched route uses it, and connector {l_Item.ExistingId} with this name is used by route {l_UsedBy}";
                    else
                        l_Item.Reason = "found by name (no route of another customer uses it)";
                }
            }

            // flows: by title, else the flow holding most of its matched routes
            DataTable l_Flows = db.Table(@"SELECT CAST(F.Id AS INT) AS Id, F.Title, CAST(FD.Id AS INT) AS DetailId, FD.RouteId FROM dbo.Flows F
                                               LEFT JOIN dbo.FlowDetails FD ON FD.FlowId = F.Id AND ISNULL(FD.Status, '') <> 'DELETED'
                                          WHERE F.CustomerID = @v AND ISNULL(F.Status, '') <> 'DELETED'", erp);
            HashSet<int> l_UsedFlows = new();

            foreach (ProvisioningPlanItem l_Item in plan.Items.Where(i => i.ObjectType == "Flow"))
            {
                if (l_Item.ExistingId != null && l_UsedFlows.Add(l_Item.ExistingId.Value)) continue;

                HashSet<int> l_RouteIds = new(plan.Items.Where(i => i.ObjectType == "FlowDetail" && (string?)i.Payload["Flow"] == l_Item.ItemKey)
                    .Select(i => l_ByKey[(string)i.Payload["Route"]!].ExistingId).Where(id => id != null).Select(id => id!.Value));
                var l_Best = l_Flows.Rows.Cast<DataRow>().Where(r => r["RouteId"] is not DBNull && l_RouteIds.Contains(Convert.ToInt32(r["RouteId"])) && !l_UsedFlows.Contains(Convert.ToInt32(r["Id"])))
                    .GroupBy(r => Convert.ToInt32(r["Id"])).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
                l_Item.ExistingId = l_Best?.Key;
                if (l_Best != null) l_UsedFlows.Add(l_Best.Key);
            }

            foreach (ProvisioningPlanItem l_Item in plan.Items.Where(i => i.ObjectType == "FlowDetail"))
            {
                int? l_Flow = l_ByKey[(string)l_Item.Payload["Flow"]!].ExistingId, l_Route = l_ByKey[(string)l_Item.Payload["Route"]!].ExistingId;
                l_Item.ExistingId = l_Flow == null || l_Route == null ? null
                    : l_Flows.Rows.Cast<DataRow>().Where(r => Convert.ToInt32(r["Id"]) == l_Flow && r["RouteId"] is not DBNull && Convert.ToInt32(r["RouteId"]) == l_Route && r["DetailId"] is not DBNull)
                             .Select(r => (int?)Convert.ToInt32(r["DetailId"])).FirstOrDefault();
            }

            // actions
            foreach (ProvisioningPlanItem l_Item in plan.Items)
            {
                if (l_Ambiguous.TryGetValue(l_Item.ItemKey, out string? l_Why)) { l_Item.Action = ProvisioningPlan.Conflict; l_Item.Reason = "ambiguous: " + l_Why; }
                else if (l_Item.ExistingId != null) { l_Item.Action = ProvisioningPlan.Matched; l_Item.Reason = (l_Item.Reason != null ? l_Item.Reason + "; " : "") + "exists - recorded, not changed"; }
                else { l_Item.Action = ProvisioningPlan.Create; l_Item.Reason = "missing - will be created In-Active"; }
            }

            if (l_ByKey.TryGetValue("customer", out ProvisioningPlanItem? l_Customer) && l_Customer.Action != ProvisioningPlan.Matched)
                plan.Errors.Add($"Customer {erp} does not exist.");

            // extra rows of the customer: listed, never touched
            foreach (DataRow r in l_Routes.Rows.Cast<DataRow>().Where(r => !l_UsedRoutes.Contains(Convert.ToInt32(r["Id"]))))
                plan.Extra.Add($"Route {r["Id"]} \"{r["Name"]}\" ({r["Status"]}) - not in the template, left as it is");
            foreach (var l_Flow in l_Flows.Rows.Cast<DataRow>().GroupBy(r => Convert.ToInt32(r["Id"])).Where(g => !l_UsedFlows.Contains(g.Key)))
                plan.Extra.Add($"Flow {l_Flow.Key} \"{l_Flow.First()["Title"]}\" - not in the template, left as it is");
        }

        // ---------------------------------------------------------------- actions

        private static void Add(ProvisioningPlan plan, Dictionary<string, ProvisionedObject> owned, Db db, ProvisioningPlanItem item, int? existingByKey, JObject? extraPayload = null)
        {
            if (extraPayload != null)
                foreach (JProperty l_Property in extraPayload.Properties()) item.Payload[l_Property.Name] = l_Property.Value;

            item.ExistingId = existingByKey;
            plan.Items.Add(item);
        }

        // after the hashes are known: compare with the registry
        private static void ResolveActions(ProvisioningPlan plan, Dictionary<string, ProvisionedObject> owned, Db db)
        {
            foreach (ProvisioningPlanItem l_Item in plan.Items)
            {
                if (owned.TryGetValue(l_Item.ItemKey, out ProvisionedObject? l_Owned))
                {
                    bool l_RowThere = l_Owned.ObjectId != null && db.Exists($"SELECT 1 FROM dbo.[{l_Owned.ObjectTable}] WHERE {(l_Owned.ObjectTable.EndsWith("ShipNodes") ? "ID" : "Id")} = {l_Owned.ObjectId}");

                    if (!l_RowThere)
                    {
                        l_Item.Action = l_Item.ExistingId == null ? ProvisioningPlan.Create : ProvisioningPlan.Conflict;
                        l_Item.Reason = l_Item.ExistingId == null ? "the row recorded for it no longer exists" : "the recorded row is gone and another row has this name";
                        continue;
                    }

                    // the recorded content is what the template gives: nothing is written, so another row's name does not matter
                    // (an adopted row keeps its own name; another row of the customer may carry the template name)
                    if (l_Owned.ContentHash == l_Item.ContentHash)
                    {
                        l_Item.ExistingId = l_Owned.ObjectId;
                        l_Item.Action = ProvisioningPlan.NoChange;
                        l_Item.Reason = null;
                        continue;
                    }

                    if (l_Item.ExistingId != null && l_Item.ExistingId != l_Owned.ObjectId)
                    {
                        l_Item.Action = ProvisioningPlan.Conflict;
                        l_Item.Reason = $"another row ({l_Item.ExistingId}) already has this name; this customer's row is {l_Owned.ObjectId}";
                        continue;
                    }

                    l_Item.ExistingId = l_Owned.ObjectId;
                    l_Item.Action = l_Owned.ContentHash == l_Item.ContentHash ? ProvisioningPlan.NoChange : ProvisioningPlan.Update;
                    l_Item.Reason = l_Item.Action == ProvisioningPlan.Update ? "the template gives other content than the recorded version" : null;
                }
                else if (l_Item.ExistingId != null)
                {
                    l_Item.Action = ProvisioningPlan.Conflict;
                    l_Item.Reason = $"{l_Item.Table} row {l_Item.ExistingId} already exists and was not created by onboarding (use Adopt)";
                }
                else
                {
                    l_Item.Action = ProvisioningPlan.Create;
                }
            }
        }

        // ---------------------------------------------------------------- edits outside onboarding

        /// <summary>Names of the fields whose stored value differs from what the template gives (connectors: non-secret data; routes: all but status / schedule / dates / job).</summary>
        private List<string> ChangedOutside(Db db, ProvisioningPlanItem item, Dictionary<string, ProvisionedObject> owned)
        {
            List<string> l_Changed = new();
            int l_Id = item.ExistingId!.Value;

            if (item.ObjectType == "Connector")
            {
                if (!string.Equals(db.String("SELECT Name FROM dbo.Connectors WHERE Id = CAST(@v AS INT)", l_Id.ToString()), (string?)item.Display["Name"], StringComparison.Ordinal))
                    l_Changed.Add("Name");

                JObject? l_Stored = StoredData(db, l_Id);
                if (l_Stored == null) return l_Changed;

                foreach (JProperty l_Property in ((JObject)item.Display["Data"]!).Properties())
                {
                    if (l_Property.Value.ToString().Contains("{{secret:")) continue;                     // secrets: compared elsewhere, never shown
                    JToken? l_Old = l_Stored.GetValue(l_Property.Name, StringComparison.OrdinalIgnoreCase);
                    string l_New = l_Property.Value.Type == JTokenType.String ? (string?)l_Property.Value ?? "" : l_Property.Value.ToString(Formatting.None);
                    string l_Was = l_Old == null ? "" : l_Old.Type == JTokenType.String ? (string?)l_Old ?? "" : l_Old.ToString(Formatting.None);
                    if (l_Property.Value.Type == JTokenType.Array || l_Property.Value.Type == JTokenType.Object)
                    {
                        // Task 00011 [P6]: a value kept from the row ({{secret:keep:...}}) is the row's own: not compared
                        if (l_Old != null && l_Property.Value.ToString().Contains("{{secret:" + KeptName))
                        {
                            JObject l_Wrapped = new() { [l_Property.Name] = l_Old.DeepClone() };
                            foreach (JValue l_Kept in ((JContainer)l_Property.Value).Descendants().OfType<JValue>().Where(v => ((string?)v.Value as string ?? "").StartsWith("{{secret:" + KeptName)))
                            {
                                JValue l_Probe = (JValue)new JObject { [l_Property.Name] = l_Property.Value.DeepClone() }.SelectToken(l_Kept.Path.Substring(l_Kept.Path.IndexOf(l_Property.Name, StringComparison.Ordinal)))!;
                                if (StoredAt(l_Wrapped, l_Probe) is JValue l_Same) l_Same.Value = l_Kept.Value;
                            }
                            l_Old = l_Wrapped[l_Property.Name];
                        }
                        // headers / parameters: compare without the secret values
                        if (!string.Equals(Mask((JObject)new JObject { ["x"] = l_Old?.DeepClone() }, new()).ToString(Formatting.None),
                                           Mask((JObject)new JObject { ["x"] = l_Property.Value.DeepClone() }, new()).ToString(Formatting.None), StringComparison.Ordinal))
                            l_Changed.Add(l_Property.Name);
                        continue;
                    }
                    if (!string.Equals(l_Was, l_New, StringComparison.Ordinal)) l_Changed.Add(l_Property.Name);
                }
            }
            else if (item.ObjectType == "Route")
            {
                DataTable l_Row = db.Table("SELECT Name, TypeId, SourceConnectorId, DestinationConnectorId, ISNULL(MapId, 0) AS MapId, RouteGroup, PartyGroupId FROM dbo.Routes WHERE Id = CAST(@v AS INT)", l_Id.ToString());
                if (l_Row.Rows.Count == 0) return l_Changed;
                DataRow r = l_Row.Rows[0];
                int? OwnedId(string key) => owned.TryGetValue(key, out ProvisionedObject? o) ? o.ObjectId : null;

                if (Convert.ToString(r["Name"]) != (string?)item.Payload["Name"]) l_Changed.Add("Name");
                if (Convert.ToInt32(r["TypeId"]) != (int)item.Payload["TypeId"]!) l_Changed.Add("Route type");
                if (Convert.ToInt32(r["SourceConnectorId"]) != OwnedId((string)item.Payload["SourceConnector"]!)) l_Changed.Add("Source connector");
                if (Convert.ToInt32(r["DestinationConnectorId"]) != OwnedId((string)item.Payload["DestinationConnector"]!)) l_Changed.Add("Destination connector");
                if (Convert.ToInt32(r["MapId"]) != ((int?)item.Payload["MapId"] ?? 0)) l_Changed.Add("Map");
                if ((Convert.ToString(r["RouteGroup"]) ?? "") != ((string?)item.Payload["RouteGroup"] ?? "")) l_Changed.Add("Route group");
                if (Convert.ToInt32(r["PartyGroupId"]) != OwnedId((string)item.Payload["PartnerGroup"]!)) l_Changed.Add("Partner group");
            }

            return l_Changed;
        }

        // ---------------------------------------------------------------- re-apply: keep stored secrets

        /// <summary>Stands for "keep the stored value of this secret" in a payload; replaced by the applier, never stored.</summary>
        public const string KeepPrefix = "\u0001KEEP:";

        public static string KeepMarker(string field) => KeepPrefix + field + "\u0001";

        public static bool IsKeepMarker(string? value) => value != null && value.StartsWith(KeepPrefix, StringComparison.Ordinal);

        public static bool HasKeepMarker(JToken token) => token is JContainer l_Container
            ? l_Container.DescendantsAndSelf().OfType<JValue>().Any(v => IsKeepMarker(v.Value as string))
            : token is JValue l_Value && IsKeepMarker(l_Value.Value as string);

        /// <summary>
        /// Task 00011 [P6]: the platform connector's data with every non-empty text replaced by a keep marker (the pair names of
        /// Headers / Parmeters stay, they locate the stored value); the real values are remembered for rows to create.
        /// </summary>
        private static JObject KeepPlatformValues(JObject platform, string key, Dictionary<string, string> kept, Dictionary<string, string> secrets)
        {
            JObject l_Data = (JObject)platform.DeepClone();
            foreach (JValue l_Value in l_Data.Descendants().OfType<JValue>().Where(v => v.Value is string { Length: > 0 }).ToList())
            {
                if (l_Value.Parent is JProperty { Name: var l_Name } && l_Name.Equals("Name", StringComparison.OrdinalIgnoreCase) && l_Value.Parent.Parent?.Parent is JArray)
                    continue;
                string l_Marker = KeepMarker($"{key}.{l_Value.Path}");
                kept[l_Marker] = (string)l_Value.Value!;
                secrets[l_Marker] = $"{KeptName}{key}.{l_Value.Path}";   // Display / hash / log: {{secret:keep:platform.db.ConnectionString}}
                l_Value.Value = l_Marker;
            }
            return l_Data;
        }

        /// <summary>Display name prefix of a value that is kept from the row (Display shows {{secret:keep:...}}).</summary>
        private const string KeptName = "keep:";

        private static IEnumerable<string> KeptFields(JObject payload) =>
            payload.Descendants().OfType<JValue>().Where(v => IsKeepMarker(v.Value as string)).Select(v => ((string)v.Value!).Substring(KeepPrefix.Length).TrimEnd('\u0001')).Distinct();

        private JObject? StoredData(Db db, int connectorId)
        {
            string? l_Data = db.String("SELECT Data FROM dbo.Connectors WHERE Id = CAST(@v AS INT)", connectorId.ToString());
            try { return l_Data == null ? null : JObject.Parse(EncryptionHelper.DecryptConnectorData(l_Data, _encryptionKey) ?? "{}"); }
            catch (Exception ex) when (ex is JsonException || ex is System.Security.Cryptography.CryptographicException || ex is FormatException) { return null; }
        }

        /// <summary>Secret values given in the request that differ from what the connector holds (names only, never values).</summary>
        private static List<string> ChangedSecrets(JObject data, JObject stored, Dictionary<string, string> secrets)
        {
            List<string> l_Changed = new();
            foreach (JValue l_Value in data.Descendants().OfType<JValue>().Where(v => v.Value is string s && secrets.ContainsKey(s) && !IsKeepMarker(s)))
            {
                JToken? l_Old = StoredAt(stored, l_Value);
                if (!string.Equals((string?)l_Old, (string)l_Value.Value!, StringComparison.Ordinal))
                    l_Changed.Add(secrets[(string)l_Value.Value!]);
            }
            return l_Changed.Distinct().ToList();
        }

        /// <summary>
        /// The stored value at the same place: by path, but inside Headers / Parmeters the pair is matched by its Name
        /// (the order of the pairs may differ).
        /// </summary>
        public static JToken? StoredAt(JObject stored, JValue value)
        {
            if (value.Parent is JProperty l_Property && l_Property.Parent is JObject l_Pair && l_Pair.Parent is JArray l_Array
                && l_Array.Parent is JProperty l_ArrayProperty && l_ArrayProperty.Parent == value.Root)
            {
                string? l_Name = (string?)l_Pair.GetValue("Name", StringComparison.OrdinalIgnoreCase);
                JArray? l_StoredArray = stored.GetValue(l_ArrayProperty.Name, StringComparison.OrdinalIgnoreCase) as JArray;
                JObject? l_StoredPair = l_StoredArray?.OfType<JObject>().FirstOrDefault(o => string.Equals((string?)o.GetValue("Name", StringComparison.OrdinalIgnoreCase), l_Name, StringComparison.OrdinalIgnoreCase));
                return l_StoredPair?.GetValue(l_Property.Name, StringComparison.OrdinalIgnoreCase);
            }

            return stored.SelectToken(value.Path);
        }

        // ---------------------------------------------------------------- helpers

        private (int Id, string Name, JObject Data)? FindPlatformConnector(Db db, string key, string settingName, ProvisioningPlan plan)
        {
            bool l_Spars = key == "platform.spars";
            int? l_Configured = int.TryParse(db.String("SELECT TOP 1 TagValue FROM dbo.ApplicationSettings WHERE TagName = @v", settingName), out int l_Id) ? l_Id : null;

            // candidates: the configured connector, else every connector used by a route, most used first
            DataTable l_Rows = db.Table(l_Configured != null
                ? $"SELECT C.Id, C.Name, C.Data, 1 AS Uses FROM dbo.Connectors C WHERE C.Id = {l_Configured}"
                : @"SELECT C.Id, C.Name, C.Data, COUNT(*) AS Uses FROM dbo.Connectors C
                         INNER JOIN dbo.Routes R ON C.Id IN (R.SourceConnectorId, R.DestinationConnectorId)
                    WHERE ISNULL(R.Status, '') <> 'DELETED' GROUP BY C.Id, C.Name, C.Data ORDER BY COUNT(*) DESC, C.Id");

            foreach (DataRow l_Row in l_Rows.Rows)
            {
                JObject l_Data;
                try { l_Data = JObject.Parse(EncryptionHelper.DecryptConnectorData(Convert.ToString(l_Row["Data"]) ?? "{}", _encryptionKey) ?? "{}"); }
                catch (Exception ex) when (ex is JsonException || ex is System.Security.Cryptography.CryptographicException || ex is FormatException) { continue; }

                bool l_Fits = l_Spars
                    ? string.Equals(Prop(l_Data, "AuthType"), "SPARSGetToken", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(Prop(l_Data, "ConsumerKey")) && !string.IsNullOrEmpty(Prop(l_Data, "BaseUrl"))
                    : Prop(l_Data, "ConnectivityType") == ConnectorTypesEnum.SqlServer.ToString() && !string.IsNullOrEmpty(Prop(l_Data, "ConnectionString"));

                if (!l_Fits) continue;

                int l_ConnectorId = Convert.ToInt32(l_Row["Id"]);
                string l_Name = Convert.ToString(l_Row["Name"]) ?? string.Empty;

                if (l_Configured == null)
                    plan.Warnings.Add($"{key}: no ApplicationSettings \"{settingName}\"; using the most used fitting connector {l_ConnectorId} \"{l_Name}\".");

                // only what a copy needs: the connection, not the command of that connector
                JObject l_Copy = new();
                foreach (string l_Property in l_Spars ? new[] { "ConnectivityType", "AuthType", "BaseUrl", "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Username", "Password", "Realm", "Headers" }
                                                      : new[] { "ConnectivityType", "ConnectionString" })
                    if (l_Data.GetValue(l_Property, StringComparison.OrdinalIgnoreCase) is JToken l_Value)
                        l_Copy[l_Property] = l_Value.DeepClone();

                return (l_ConnectorId, l_Name, l_Copy);
            }

            plan.Errors.Add(l_Configured != null
                ? $"{key}: connector {l_Configured} (ApplicationSettings \"{settingName}\") is missing or is not a {(l_Spars ? "SPARS (SPARSGetToken)" : "SQL Server")} connector."
                : $"{key}: no {(l_Spars ? "SPARS (SPARSGetToken)" : "SQL Server")} connector found to copy from; set ApplicationSettings \"{settingName}\".");
            return null;
        }

        private static JObject Mask(JObject data, Dictionary<string, string> secrets)
        {
            // by name first: a key / secret / token / password is masked whatever its length (the SPARS consumer key is 3 characters)
            foreach (JProperty l_Property in data.Descendants().OfType<JProperty>().Where(p => p.Value is JValue { Type: JTokenType.String } v && v.Value != null && ((string)v!).Length > 0
                         && (SecretProperties.Contains(p.Name, StringComparer.OrdinalIgnoreCase) || TemplateExtractor.IsSecretName(p.Name))).ToList())
                l_Property.Value = "{{secret:" + (secrets.TryGetValue((string)l_Property.Value!, out string? l_Known) ? l_Known : l_Property.Name) + "}}";

            // pairs (headers / parameters): a secret-like name masks its value
            foreach (JObject l_Pair in data.Descendants().OfType<JObject>().Where(o => o.GetValue("Name", StringComparison.OrdinalIgnoreCase) is JValue n && TemplateExtractor.IsSecretName((string?)n ?? "")).ToList())
                foreach (JProperty l_Value in l_Pair.Properties().Where(p => p.Name.Equals("Value", StringComparison.OrdinalIgnoreCase) && p.Value.Type == JTokenType.String && ((string?)p.Value ?? "").Length > 0).ToList())
                    l_Value.Value = "{{secret:" + (secrets.TryGetValue((string?)l_Value.Value ?? "", out string? l_Field) ? l_Field : (string?)l_Pair.GetValue("Name", StringComparison.OrdinalIgnoreCase)) + "}}";

            foreach (JValue l_Value in data.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.String && v.Value != null).ToList())
            {
                string l_Text = (string)l_Value!;
                foreach (var l_Secret in secrets.Where(s => s.Key.Length >= 4).OrderByDescending(s => s.Key.Length))
                    l_Text = l_Text.Replace(l_Secret.Key, "{{secret:" + l_Secret.Value + "}}", StringComparison.Ordinal);
                l_Value.Value = l_Text;
            }
            return data;
        }

        public static string? CheckField(TemplateField field, string value)
        {
            if (value.Length == 0)
                return field.Required ? "is required" : null;
            if (!string.IsNullOrEmpty(field.Pattern) && !Regex.IsMatch(value, field.Pattern))
                return "has the wrong format";

            return field.Type switch
            {
                TemplateField.TypeUrl => Uri.TryCreate(value, UriKind.Absolute, out Uri? l_Uri) && (l_Uri.Scheme == Uri.UriSchemeHttps || l_Uri.Scheme == Uri.UriSchemeHttp) ? null : "is not an http(s) address",
                TemplateField.TypeNumber => double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? null : "is not a number",
                TemplateField.TypeBool => value is "true" or "false" ? null : "must be true or false",
                TemplateField.TypeSelect => field.Options.Contains(value) ? null : $"must be one of {string.Join(", ", field.Options)}",
                _ => null
            };
        }

        private static string? Prop(JObject o, string name) => o.GetValue(name, StringComparison.OrdinalIgnoreCase) is JValue { Type: JTokenType.String } v ? (string?)v : null;

        private static JToken p_Value(JProperty property) => property.Value;

        /// <summary>Small read helper on one open connection.</summary>
        private sealed class Db
        {
            private readonly SqlConnection _connection;
            public Db(SqlConnection connection) { _connection = connection; }

            private SqlCommand Command(string sql, string[] values)
            {
                SqlCommand l_Command = new SqlCommand(sql, _connection) { CommandTimeout = 120 };
                string[] l_Names = { "@v", "@w" };
                for (int i = 0; i < values.Length && i < l_Names.Length; i++) l_Command.Parameters.AddWithValue(l_Names[i], values[i]);
                return l_Command;
            }

            public DataTable Table(string sql, params string[] values)
            {
                using SqlCommand l_Command = Command(sql, values);
                DataTable l_Table = new DataTable();
                new SqlDataAdapter(l_Command).Fill(l_Table);
                return l_Table;
            }

            public bool Exists(string sql, params string[] values) => Table(sql, values).Rows.Count > 0;

            public int? Int(string sql, params string[] values)
            {
                using SqlCommand l_Command = Command(sql, values);
                object? l_Value = l_Command.ExecuteScalar();
                return l_Value == null || l_Value is DBNull ? null : Convert.ToInt32(l_Value);
            }

            public string? String(string sql, params string[] values)
            {
                using SqlCommand l_Command = Command(sql, values);
                return l_Command.ExecuteScalar() as string;
            }

            public List<string> Strings(string sql) => Table(sql).Rows.Cast<DataRow>().Select(r => Convert.ToString(r[0]) ?? string.Empty).ToList();

            public Dictionary<string, int> Pairs(string sql) => Table(sql).Rows.Cast<DataRow>().GroupBy(r => Convert.ToString(r[0]) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                                                                     .ToDictionary(g => g.Key, g => Convert.ToInt32(g.First()[1]), StringComparer.OrdinalIgnoreCase);
        }
    }
}
