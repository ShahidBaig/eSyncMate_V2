using eSyncMate.Processor.Helpers;
using eSyncMate.Processor.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Data.SqlClient;
using System.Text;
using System.Text.RegularExpressions;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P3-02]: drafts a template from an existing customer (routes, connectors, flows, settings).
    /// The connector data is decrypted to read it, but no secret leaves this class: keys, passwords, tokens and long header
    /// values become {{fields}}, SPARS and database connectors become "copyFrom platform", and the customer id / name /
    /// label become built-in placeholders. Before returning, the JSON is searched for every decrypted secret value;
    /// if one is found the draft is refused. A draft is a starting point for a developer, not a finished template.
    /// </summary>
    public static class TemplateExtractor
    {
        public class Result
        {
            public MarketplaceTemplate Template { get; set; } = new();
            public string Json { get; set; } = string.Empty;

            /// <summary>What the developer has to review (never contains a secret value).</summary>
            public List<string> Notes { get; set; } = new();
        }

        // Realm is not a secret: on the Target connectors it is the host name, which is also in BaseUrl
        private static readonly string[] SecretProperties = { "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Password", "ConnectionString" };
        private static readonly string[] PlatformOwnedProperties = { "BaseUrl", "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Password", "Username", "ConnectionString", "Realm", "AuthType" };
        private static readonly string[] CustomerParameterWords = { "seller", "shop", "store", "account", "brand", "partner" };
        private const int LongHeaderValue = 16;

        public static Result Extract(string connectionString, string encryptionKey, string erpCustomerId, string templateKey)
        {
            Result l_Result = new();
            HashSet<string> l_SecretValues = new(StringComparer.Ordinal);

            using SqlConnection l_Connection = new SqlConnection(connectionString);
            l_Connection.Open();

            DataTable Query(string sql, params (string Name, object Value)[] parameters)
            {
                using SqlCommand l_Command = new SqlCommand(sql, l_Connection) { CommandTimeout = 120 };
                foreach (var p in parameters) l_Command.Parameters.AddWithValue(p.Name, p.Value);
                DataTable l_Table = new DataTable();
                new SqlDataAdapter(l_Command).Fill(l_Table);
                return l_Table;
            }

            // ---- customer and the two platform parties ----
            DataTable l_Customer = Query("SELECT Id, Name, ERPCustomerID, MarketplaceCode FROM dbo.Customers WHERE ERPCustomerID = @c", ("@c", erpCustomerId));
            if (l_Customer.Rows.Count != 1)
                throw new InvalidOperationException($"Customer {erpCustomerId} was not found (or found {l_Customer.Rows.Count} times).");

            int l_CustomerId = Convert.ToInt32(l_Customer.Rows[0]["Id"]);
            string l_CustomerName = Convert.ToString(l_Customer.Rows[0]["Name"]) ?? string.Empty;
            string l_MarketplaceCode = Convert.ToString(l_Customer.Rows[0]["MarketplaceCode"]) ?? string.Empty;

            int PartyId(string erp) => Query("SELECT Id FROM dbo.Customers WHERE ERPCustomerID = @c", ("@c", erp)).Rows.Cast<DataRow>().Select(r => Convert.ToInt32(r["Id"])).FirstOrDefault(-1);
            int l_SparsId = PartyId("SPARS Customer"), l_ESyncMateId = PartyId("eSyncMate");

            // ---- routes ----
            DataTable l_Routes = Query(@"SELECT R.Id, R.Name, R.TypeId, R.Status, R.SourcePartyId, R.DestinationPartyId, R.SourceConnectorId, R.DestinationConnectorId,
                                                R.PartyGroupId, PG.DestinationPartyId AS GroupDestination, M.Name AS MapName, R.RouteGroup,
                                                R.FrequencyType, R.RepeatCount, R.ExecutionTime, R.WeekDays, R.OnDay
                                         FROM dbo.Routes R
                                              LEFT JOIN dbo.PartnerGroups PG ON PG.Id = R.PartyGroupId
                                              LEFT JOIN dbo.Maps M ON M.Id = R.MapId
                                         WHERE R.CustomerName = @c AND ISNULL(R.Status, '') <> 'DELETED'
                                         ORDER BY R.Id", ("@c", erpCustomerId));

            if (l_Routes.Rows.Count == 0)
                throw new InvalidOperationException($"Customer {erpCustomerId} has no routes (Routes.CustomerName).");

            string l_Label = l_Routes.Rows.Cast<DataRow>().Select(r => Convert.ToString(r["Name"]) ?? string.Empty)
                                     .Select(n => n.Contains(" - ") ? n.Substring(0, n.IndexOf(" - ", StringComparison.Ordinal)) : string.Empty)
                                     .GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;

            // texts of the customer become placeholders (longest first, so "Amazon MWA" wins over a shorter id)
            List<(string Value, string Placeholder)> l_Replacements = new[] { (erpCustomerId, "{{erpCustomerId}}"), (l_CustomerName, "{{customerName}}"), (l_Label, "{{marketplaceLabel}}") }
                .Where(x => !string.IsNullOrWhiteSpace(x.Item1)).Distinct().OrderByDescending(x => x.Item1.Length).ToList();

            string Generalise(string? text)
            {
                string l_Text = text ?? string.Empty;
                foreach (var r in l_Replacements)
                    l_Text = Regex.Replace(l_Text, @"(?<![A-Za-z0-9])" + Regex.Escape(r.Value) + @"(?![A-Za-z0-9])", r.Placeholder.Replace("$", "$$"));
                return l_Text;
            }

            string PartyOf(int partyId) => partyId == l_SparsId ? TemplateRouteEnd.PartySpars : partyId == l_ESyncMateId ? TemplateRouteEnd.PartyESyncMate : TemplateRouteEnd.PartyCustomer;

            // ---- connectors used by the routes ----
            Dictionary<int, string> l_ConnectorKeys = new();
            Dictionary<int, HashSet<string>> l_ConnectorParties = new();

            foreach (DataRow r in l_Routes.Rows)
            {
                foreach ((string Column, string PartyColumn) in new[] { ("SourceConnectorId", "SourcePartyId"), ("DestinationConnectorId", "DestinationPartyId") })
                {
                    int l_Id = Convert.ToInt32(r[Column]);
                    if (!l_ConnectorParties.ContainsKey(l_Id)) l_ConnectorParties[l_Id] = new HashSet<string>();
                    l_ConnectorParties[l_Id].Add(PartyOf(Convert.ToInt32(r[PartyColumn])));
                }
            }

            MarketplaceTemplate l_Template = new()
            {
                Key = templateKey,
                Version = "0.1.0",
                MarketplaceCode = l_MarketplaceCode,
                DisplayName = l_Label,
                Description = $"DRAFT extracted from customer {erpCustomerId} on {DateTime.Now:yyyy-MM-dd}. Review every note before use."
            };

            Dictionary<string, string> l_FieldByValue = new(StringComparer.Ordinal);

            string FieldFor(string value, string baseName, string type, string label, bool keepDefault)
            {
                if (l_FieldByValue.TryGetValue(type + "|" + value, out string? l_Existing))
                    return l_Existing;

                string l_Key = CamelCase(baseName);
                for (int i = 2; l_Template.Fields.Any(f => f.Key.Equals(l_Key, StringComparison.OrdinalIgnoreCase)) || TemplateValidator.BuiltInPlaceholders.Contains(l_Key, StringComparer.OrdinalIgnoreCase); i++)
                    l_Key = CamelCase(baseName) + i;

                // Task 00011: a second value of the same kind gets a numbered label too (the reviewer names it; the validator refuses duplicates)
                string l_Number = l_Key.Substring(CamelCase(baseName).Length);
                l_Template.Fields.Add(new TemplateField { Key = l_Key, Label = l_Number.Length > 0 ? $"{label} {l_Number}" : label, Type = type, Required = true, Default = keepDefault ? value : null });
                l_FieldByValue[type + "|" + value] = l_Key;
                return l_Key;
            }

            DataTable l_Connectors = Query(@"SELECT C.Id, C.Name, C.Data, CT.Name AS TypeName FROM dbo.Connectors C LEFT JOIN dbo.ConnectorTypes CT ON CT.Id = C.TypeId
                                             WHERE C.Id IN (" + string.Join(",", l_ConnectorParties.Keys.DefaultIfEmpty(-1)) + ") ORDER BY C.Id");

            foreach (DataRow c in l_Connectors.Rows)
            {
                int l_Id = Convert.ToInt32(c["Id"]);
                string l_Name = Generalise(Convert.ToString(c["Name"]));
                string l_Key = UniqueId(CamelCase(Regex.Replace(l_Name, @"\{\{[^}]+\}\}", " ")), l_ConnectorKeys.Values, "connector");
                l_ConnectorKeys[l_Id] = l_Key;

                JObject l_Data;
                try { l_Data = JObject.Parse(EncryptionHelper.DecryptConnectorData(Convert.ToString(c["Data"]) ?? "{}", encryptionKey) ?? "{}"); }
                catch (Exception ex) when (ex is JsonException || ex is System.Security.Cryptography.CryptographicException || ex is FormatException)
                {
                    l_Data = new JObject();
                    l_Result.Notes.Add($"connector \"{l_Key}\": its data could not be read (wrong encryption key?) - fill it by hand");
                }

                CollectSecrets(l_Data, l_SecretValues);

                // property names are compared without case: connectors hold both "Name"/"Value" and "name"/"value" headers
                string l_Connectivity = Get(l_Data, "ConnectivityType") ?? string.Empty;
                string? l_CopyFrom = l_Connectivity == ConnectorTypesEnum.SqlServer.ToString() ? "platform.db"
                                   : string.Equals(Get(l_Data, "AuthType"), "SPARSGetToken", StringComparison.OrdinalIgnoreCase) ? "platform.spars" : null;

                if (l_CopyFrom == null && l_ConnectorParties[l_Id].Contains(TemplateRouteEnd.PartySpars))
                    l_Result.Notes.Add($"connector \"{l_Key}\" is on the SPARS side of a route but does not use SPARS authentication - check the route's parties");

                if (l_CopyFrom != null)
                {
                    foreach (string l_Property in PlatformOwnedProperties)
                        Remove(l_Data, l_Property);
                }
                else
                {
                    foreach (string l_Property in SecretProperties.Concat(new[] { "Username" }))
                    {
                        string? l_Value = Get(l_Data, l_Property);
                        if (string.IsNullOrEmpty(l_Value)) continue;

                        bool l_IsSecret = !l_Property.Equals("Username", StringComparison.OrdinalIgnoreCase);
                        Set(l_Data, l_Property, "{{" + FieldFor(l_Value, l_Property, l_IsSecret ? TemplateField.TypeSecret : TemplateField.TypeText, $"{SplitWords(l_Property)} ({l_Label})", false) + "}}");
                    }

                }

                // headers: on EVERY connector (a connector copied from the platform can still carry its own keys)
                foreach (JObject l_Header in Pairs(l_Data, "Headers"))
                {
                    string l_HeaderName = Get(l_Header, "Name") ?? string.Empty;
                    string? l_Value = Get(l_Header, "Value");
                    if (string.IsNullOrEmpty(l_Value) || l_Value.Contains("{{")) continue;
                    if (l_Value.Length < LongHeaderValue && !IsSecretName(l_HeaderName)) continue;

                    string l_Type = IsCustomerName(l_HeaderName) && !IsSecretName(l_HeaderName) ? TemplateField.TypeText : TemplateField.TypeSecret;
                    Set(l_Header, "Value", "{{" + FieldFor(l_Value, "header " + l_HeaderName, l_Type, $"Header {l_HeaderName} ({l_Label})", false) + "}}");
                }

                foreach (JObject l_Parameter in Pairs(l_Data, "Parmeters"))
                {
                    string l_ParameterName = Get(l_Parameter, "Name") ?? string.Empty;
                    string? l_Value = Get(l_Parameter, "Value");
                    if (string.IsNullOrEmpty(l_Value) || l_Value.Contains("{{") || Generalise(l_Value) != l_Value) continue;

                    if (IsSecretName(l_ParameterName))
                        Set(l_Parameter, "Value", "{{" + FieldFor(l_Value, l_ParameterName, TemplateField.TypeSecret, $"{SplitWords(l_ParameterName)} ({l_Label})", false) + "}}");
                    else if (IsCustomerName(l_ParameterName))
                        Set(l_Parameter, "Value", "{{" + FieldFor(l_Value, l_ParameterName, TemplateField.TypeText, $"{SplitWords(l_ParameterName)} ({l_Label})", false) + "}}");
                    else if (l_Value.Length >= LongHeaderValue && Regex.IsMatch(l_Value, @"^[A-Za-z0-9+/=_\-\.]+$") && Regex.IsMatch(l_Value, @"\d") && Regex.IsMatch(l_Value, "[A-Za-z]"))
                        l_Result.Notes.Add($"connector \"{l_Key}\": parameter \"{l_ParameterName}\" holds a long code - check whether it is customer-specific");
                }

                // anything else under a secret-like property name (e.g. "apiKey" deeper in the data)
                foreach (JProperty l_Property in l_Data.Descendants().OfType<JProperty>().Where(x => x.Value.Type == JTokenType.String && IsSecretName(x.Name)).ToList())
                {
                    string l_Value = (string)l_Property.Value!;
                    if (l_Value.Length < 6 || l_Value.Contains("{{")) continue;
                    l_Property.Value = "{{" + FieldFor(l_Value, l_Property.Name, TemplateField.TypeSecret, $"{SplitWords(l_Property.Name)} ({l_Label})", false) + "}}";
                }

                foreach (JValue l_Text in l_Data.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.String).ToList())
                {
                    string l_Value = (string)l_Text!;
                    foreach (var l_Field in l_FieldByValue.Where(f => !f.Key.StartsWith(TemplateField.TypeUrl + "|")).OrderByDescending(f => f.Key.Length))
                    {
                        string l_FieldValue = l_Field.Key.Substring(l_Field.Key.IndexOf('|') + 1);
                        if (l_FieldValue.Length >= 6 && l_Value != "{{" + l_Field.Value + "}}")
                            l_Value = l_Value.Replace(l_FieldValue, "{{" + l_Field.Value + "}}", StringComparison.Ordinal);
                    }
                    l_Text.Value = l_Value;
                }

                if (l_CopyFrom == null && Get(l_Data, "BaseUrl") is string l_BaseUrl && l_BaseUrl.Length > 0 && !l_BaseUrl.Contains("{{"))
                    Set(l_Data, "BaseUrl", "{{" + FieldFor(l_BaseUrl, "baseUrl", TemplateField.TypeUrl, $"Base URL ({l_Label})", true) + "}}");

                GeneraliseStrings(l_Data, Generalise);

                l_Template.Connectors.Add(new TemplateConnector
                {
                    Id = l_Key,
                    Name = l_Name,
                    ConnectorType = Convert.ToString(c["TypeName"]) ?? string.Empty,
                    CopyFrom = l_CopyFrom,
                    Data = l_Data
                });
            }

            // ---- routes ----
            Dictionary<int, string> l_RouteKeys = new();

            foreach (DataRow r in l_Routes.Rows)
            {
                int l_TypeId = Convert.ToInt32(r["TypeId"]);
                string l_TypeName = Enum.GetName(typeof(RouteTypesEnum), l_TypeId) ?? l_TypeId.ToString();
                string l_Key = UniqueId(CamelCase(l_TypeName), l_RouteKeys.Values, "route");
                l_RouteKeys[Convert.ToInt32(r["Id"])] = l_Key;

                string l_Group = Convert.ToString(r["RouteGroup"]) ?? string.Empty;
                string? l_MapName = r["MapName"] as string;
                int? l_GroupDestination = r["GroupDestination"] is DBNull ? null : Convert.ToInt32(r["GroupDestination"]);

                l_Template.Routes.Add(new TemplateRoute
                {
                    Id = l_Key,
                    Name = Generalise(Convert.ToString(r["Name"])),
                    RouteType = l_TypeName,
                    Source = new TemplateRouteEnd { Party = PartyOf(Convert.ToInt32(r["SourcePartyId"])), Connector = l_ConnectorKeys.GetValueOrDefault(Convert.ToInt32(r["SourceConnectorId"]), "missing") },
                    Destination = new TemplateRouteEnd { Party = PartyOf(Convert.ToInt32(r["DestinationPartyId"])), Connector = l_ConnectorKeys.GetValueOrDefault(Convert.ToInt32(r["DestinationConnectorId"]), "missing") },
                    PartnerGroup = l_GroupDestination == l_SparsId ? "customer-SPARS" : "customer-eSyncMate",
                    Map = string.IsNullOrWhiteSpace(l_MapName) ? null : new TemplateMap { Mode = "reuse", Name = l_MapName },
                    Group = l_Group,
                    Module = ModuleOf(l_Group, l_TypeName),
                    Schedule = new TemplateSchedule
                    {
                        Frequency = Convert.ToString(r["FrequencyType"]) ?? string.Empty,
                        Repeat = r["RepeatCount"] is DBNull ? 0 : Convert.ToInt32(r["RepeatCount"]),
                        ExecutionTime = NullIfEmpty(r["ExecutionTime"]),
                        WeekDays = NullIfEmpty(r["WeekDays"]),
                        OnDay = NullIfEmpty(r["OnDay"])
                    }
                });

                if (l_GroupDestination == null)
                    l_Result.Notes.Add($"route \"{l_Key}\": partner group {r["PartyGroupId"]} not found - partnerGroup guessed");
                if (!string.IsNullOrWhiteSpace(l_MapName) && (l_MapName.Contains(erpCustomerId, StringComparison.OrdinalIgnoreCase) || (l_CustomerName.Length > 0 && l_MapName.Contains(l_CustomerName, StringComparison.OrdinalIgnoreCase))))
                    l_Result.Notes.Add($"route \"{l_Key}\": map \"{l_MapName}\" is named after the customer - consider mode \"copy\"");
            }

            // ---- flows ----
            DataTable l_Flows = Query(@"SELECT F.Id, F.Title, F.Description, FD.RouteId FROM dbo.Flows F
                                             LEFT JOIN dbo.FlowDetails FD ON FD.FlowId = F.Id AND ISNULL(FD.Status, '') <> 'DELETED'
                                        WHERE F.CustomerID = @c AND ISNULL(F.Status, '') <> 'DELETED' ORDER BY F.SequenceNo, F.Id, FD.Id", ("@c", erpCustomerId));

            foreach (var l_Flow in l_Flows.Rows.Cast<DataRow>().GroupBy(r => Convert.ToInt32(r["Id"])))
            {
                DataRow l_First = l_Flow.First();
                string l_Title = Generalise(Convert.ToString(l_First["Title"]));

                l_Template.Flows.Add(new TemplateFlow
                {
                    Id = UniqueId(CamelCase(Regex.Replace(l_Title, @"\{\{[^}]+\}\}", " ")), l_Template.Flows.Select(f => f.Id), "flow"),
                    Title = l_Title,
                    Description = Generalise(Convert.ToString(l_First["Description"])),
                    Routes = l_Flow.Where(r => r["RouteId"] is not DBNull).Select(r => l_RouteKeys.GetValueOrDefault(Convert.ToInt32(r["RouteId"]), "route" + r["RouteId"])).Distinct().ToList()
                });
            }

            foreach (TemplateRoute l_Route in l_Template.Routes.Where(r => !l_Template.Flows.Any(f => f.Routes.Contains(r.Id))))
                l_Result.Notes.Add($"route \"{l_Route.Id}\" is in no flow of {erpCustomerId} - add it to a flow or remove it");

            // ---- warehouses and settings ----
            string l_ShipNodeTable = Query("SELECT ShipNodeTable FROM dbo.Marketplaces WHERE Code = @m", ("@m", l_MarketplaceCode)).Rows.Cast<DataRow>().Select(r => Convert.ToString(r[0])).FirstOrDefault() ?? string.Empty;
            if (!string.IsNullOrEmpty(l_ShipNodeTable))
                l_Template.Warehouses = new TemplateWarehouses { Table = l_ShipNodeTable, TargetLabel = "Ship node", Min = 1, ApiName = l_ShipNodeTable == "WalmartShipNodes" ? "WalmartAPI" : null };

            if (Query("SELECT 1 FROM sys.tables WHERE name = 'CustomerSettings'").Rows.Count > 0)
            {
                foreach (DataRow s in Query("SELECT SettingKey, SettingValue FROM dbo.CustomerSettings WHERE CustomerID = @c ORDER BY SettingKey", ("@c", erpCustomerId)).Rows)
                {
                    string l_SettingKey = Convert.ToString(s["SettingKey"]) ?? string.Empty;
                    string l_Value = Convert.ToString(s["SettingValue"]) ?? string.Empty;
                    l_SecretValues.Add(l_Value);
                    l_Template.CustomerSettings[l_SettingKey] = "{{" + FieldFor(l_Value, l_SettingKey.Replace('.', ' '), TemplateField.TypeText, $"{l_SettingKey} ({l_Label})", false) + "}}";
                }
            }

            l_Result.Notes.Add($"{l_Template.Fields.Count} value(s) become fields; their values are NOT in the draft and must be entered per customer");

            // ---- no secret may leave ----
            string l_Json = JsonConvert.SerializeObject(l_Template, Formatting.Indented, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });

            foreach (string l_Secret in l_SecretValues.Where(v => v.Length >= 6))
            {
                if (!l_Json.Contains(l_Secret, StringComparison.Ordinal) && !l_Json.Contains(JsonConvert.ToString(l_Secret).Trim('"'), StringComparison.Ordinal))
                    continue;

                // say where (JSON path), never what
                string l_Where = string.Join(", ", JObject.Parse(l_Json).Descendants().OfType<JValue>()
                                     .Where(v => v.Type == JTokenType.String && ((string)v!).Contains(l_Secret, StringComparison.Ordinal)).Select(v => v.Path).Take(5));
                throw new InvalidOperationException($"REFUSED: a secret value would be written into the draft at {l_Where}. Nothing was written.");
            }

            l_Result.Template = l_Template;
            l_Result.Json = l_Json;
            return l_Result;
        }

        // every value that must never appear in a draft (property names without case)
        private static void CollectSecrets(JObject data, HashSet<string> secrets)
        {
            foreach (string l_Property in SecretProperties.Concat(new[] { "Username" }))
                if (Get(data, l_Property) is string l_Value && l_Value.Length > 0) secrets.Add(l_Value);

            foreach (string l_Array in new[] { "Headers", "Parmeters" })
                foreach (JObject l_Pair in Pairs(data, l_Array))
                    if (Get(l_Pair, "Value") is string l_Value && l_Value.Length > 0
                        && ((l_Array == "Headers" && l_Value.Length >= LongHeaderValue) || IsSecretName(Get(l_Pair, "Name") ?? string.Empty)))
                        secrets.Add(l_Value);

            foreach (JProperty l_Property in data.Descendants().OfType<JProperty>().Where(x => x.Value.Type == JTokenType.String && IsSecretName(x.Name)))
                if (((string)l_Property.Value!).Length >= 6) secrets.Add((string)l_Property.Value!);
        }

        private static readonly Regex s_SecretName = new(@"key|token|secret|password|passwd|pwd|signature|credential|bearer|authorization", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>A property / header / parameter name that holds a secret (x-api-key, x-seller-token, ClientSecret, Authorization, ...).</summary>
        public static bool IsSecretName(string name) => s_SecretName.IsMatch(name ?? string.Empty) && !Regex.IsMatch(name ?? string.Empty, @"^(KeyFieldName|AuthType|ContentType)$", RegexOptions.IgnoreCase);

        private static bool IsCustomerName(string name) => CustomerParameterWords.Any(w => (name ?? string.Empty).Contains(w, StringComparison.OrdinalIgnoreCase));

        private static string? Get(JObject o, string name) => o.GetValue(name, StringComparison.OrdinalIgnoreCase) is JValue { Type: JTokenType.String } v ? (string?)v : null;

        private static void Set(JObject o, string name, string value)
        {
            JProperty? l_Property = o.Properties().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (l_Property != null) l_Property.Value = value; else o[name] = value;
        }

        private static void Remove(JObject o, string name)
        {
            foreach (JProperty l_Property in o.Properties().Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList())
                l_Property.Remove();
        }

        private static IEnumerable<JObject> Pairs(JObject o, string arrayName) => (o.GetValue(arrayName, StringComparison.OrdinalIgnoreCase) as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();

        private static void GeneraliseStrings(JContainer token, Func<string, string> generalise)
        {
            foreach (JValue l_Value in token.DescendantsAndSelf().OfType<JValue>().Where(v => v.Type == JTokenType.String).ToList())
            {
                string l_Text = (string)l_Value!;
                if (!l_Text.Contains("{{")) l_Value.Value = generalise(l_Text);
                else l_Value.Value = Regex.Replace(l_Text, @"(\{\{[^}]+\}\})|([^{]+)", m => m.Groups[1].Success ? m.Value : generalise(m.Value));
            }
        }

        private static string ModuleOf(string group, string typeName)
        {
            string l_Text = (group + " " + typeName).ToLowerInvariant();
            if (l_Text.Contains("cancel")) return "cancellations";
            if (l_Text.Contains("asn") || l_Text.Contains("shipment")) return "asn";
            if (l_Text.Contains("price")) return "prices";
            if (l_Text.Contains("catalog") || l_Text.Contains("product") || l_Text.Contains("itemtype")) return "products";
            if (l_Text.Contains("order")) return "orders";
            if (l_Text.Contains("inventory") || l_Text.Contains("inv")) return "inventory";
            return string.IsNullOrWhiteSpace(group) ? "other" : CamelCase(group);
        }

        private static string UniqueId(string wanted, IEnumerable<string> taken, string fallback)
        {
            string l_Base = string.IsNullOrEmpty(wanted) ? fallback : wanted;
            HashSet<string> l_Taken = new(taken, StringComparer.OrdinalIgnoreCase);
            string l_Id = l_Base;
            for (int i = 2; l_Taken.Contains(l_Id); i++) l_Id = l_Base + i;
            return l_Id;
        }

        public static string CamelCase(string text)
        {
            string[] l_Words = Regex.Split(SplitWords(text ?? string.Empty), "[^A-Za-z0-9]+").Where(w => w.Length > 0).ToArray();
            if (l_Words.Length == 0) return string.Empty;

            StringBuilder l_Out = new(l_Words[0].ToLowerInvariant());
            foreach (string l_Word in l_Words.Skip(1))
                l_Out.Append(char.ToUpperInvariant(l_Word[0])).Append(l_Word.Substring(1).ToLowerInvariant());

            string l_Result = l_Out.ToString();
            if (char.IsDigit(l_Result[0])) l_Result = "x" + l_Result;
            return l_Result.Length > 40 ? l_Result.Substring(0, 40) : l_Result;
        }

        private static string SplitWords(string text) => Regex.Replace(text, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");

        private static string? NullIfEmpty(object value) => value is DBNull || string.IsNullOrWhiteSpace(Convert.ToString(value)) ? null : Convert.ToString(value);
    }
}
