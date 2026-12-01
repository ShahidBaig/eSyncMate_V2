using eSyncMate.Processor.Models;
using System.Data.SqlClient;
using System.Text.RegularExpressions;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P3-01]: checks a merged template before it can be used. Returns the problems found (empty = valid).
    /// Without a connection string only the file itself is checked; with one, the route types, connector types,
    /// maps and stored procedures are checked against the database too.
    /// </summary>
    public static class TemplateValidator
    {
        public static readonly string[] BuiltInPlaceholders = { "erpCustomerId", "customerName", "prefix", "marketplaceLabel" };
        public static readonly string[] PlatformPlaceholders = { "platform.spars.baseUrl", "platform.spars.consumerKey", "platform.spars.consumerSecret", "platform.db" };
        public static readonly string[] PlatformConnectors = { "platform.db", "platform.spars" };
        public static readonly string[] PartnerGroups = { "customer-eSyncMate", "customer-SPARS" };

        private static readonly Regex s_Placeholder = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);
        private static readonly Regex s_Procedure = new(@"^\s*EXEC(?:UTE)?\s+(?:\[?dbo\]?\.)?\[?([A-Za-z0-9_]+)\]?", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex s_Version = new(@"^\d+\.\d+\.\d+$", RegexOptions.Compiled);

        public static List<string> Validate(MarketplaceTemplate template, string? connectionString = null)
        {
            List<string> l_Problems = new();
            void Problem(string text) => l_Problems.Add($"[{template.Key}] {text}");

            // ---- header ----
            if (!template.IsBlock)
            {
                if (!s_Version.IsMatch(template.Version ?? string.Empty)) Problem($"version \"{template.Version}\" is not like 1.0.0");
                if (string.IsNullOrWhiteSpace(template.MarketplaceCode)) Problem("marketplaceCode is missing");
                if (string.IsNullOrWhiteSpace(template.DisplayName)) Problem("displayName is missing");
                if (template.Routes.Count == 0) Problem("the template has no routes");
            }

            // ---- fields ----
            foreach (var l_Duplicate in template.Fields.GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                Problem($"field \"{l_Duplicate.Key}\" is defined {l_Duplicate.Count()} times");

            // Task 00011: the wizard shows the labels - two fields with one label cannot be told apart
            foreach (var l_Same in template.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Label)).GroupBy(f => f.Label.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                Problem($"fields {string.Join(", ", l_Same.Select(f => "\"" + f.Key + "\""))} have the same label \"{l_Same.Key}\"; say what each one is for");

            foreach (TemplateField l_Field in template.Fields)
            {
                if (string.IsNullOrWhiteSpace(l_Field.Key) || !Regex.IsMatch(l_Field.Key, "^[A-Za-z][A-Za-z0-9_]*$")) Problem($"field key \"{l_Field.Key}\" must start with a letter and hold letters, digits and _ only");
                if (BuiltInPlaceholders.Contains(l_Field.Key, StringComparer.OrdinalIgnoreCase)) Problem($"field \"{l_Field.Key}\" has the name of a built-in value");
                if (!TemplateField.Types.Contains(l_Field.Type)) Problem($"field \"{l_Field.Key}\": type \"{l_Field.Type}\" is not one of {string.Join(", ", TemplateField.Types)}");
                if (l_Field.Type == TemplateField.TypeSelect && l_Field.Options.Count == 0) Problem($"field \"{l_Field.Key}\": a select needs options");
                if (l_Field.Type == TemplateField.TypeSecret && !string.IsNullOrEmpty(l_Field.Default)) Problem($"field \"{l_Field.Key}\": a secret must not have a default value");
                if (!string.IsNullOrEmpty(l_Field.Pattern) && !IsRegex(l_Field.Pattern)) Problem($"field \"{l_Field.Key}\": pattern is not a valid regular expression");
            }

            // ---- warehouses ----
            if (template.Warehouses != null)
            {
                if (!TemplateWarehouses.Tables.Contains(template.Warehouses.Table)) Problem($"warehouses.table \"{template.Warehouses.Table}\" is not one of {string.Join(", ", TemplateWarehouses.Tables)}");
                if (!string.IsNullOrEmpty(template.Warehouses.Pattern) && !IsRegex(template.Warehouses.Pattern)) Problem("warehouses.pattern is not a valid regular expression");
            }

            // ---- connectors ----
            HashSet<string> l_ConnectorIds = new(StringComparer.OrdinalIgnoreCase);

            foreach (TemplateConnector l_Connector in template.Connectors)
            {
                if (string.IsNullOrWhiteSpace(l_Connector.Id)) Problem("a connector has no id");
                else if (!l_ConnectorIds.Add(l_Connector.Id)) Problem($"connector id \"{l_Connector.Id}\" is used twice");

                if (string.IsNullOrWhiteSpace(l_Connector.Name)) Problem($"connector \"{l_Connector.Id}\" has no name");
                if (string.IsNullOrWhiteSpace(l_Connector.ConnectorType)) Problem($"connector \"{l_Connector.Id}\" has no connectorType");
                if (l_Connector.CopyFrom != null && !PlatformConnectors.Contains(l_Connector.CopyFrom)) Problem($"connector \"{l_Connector.Id}\": copyFrom \"{l_Connector.CopyFrom}\" is not one of {string.Join(", ", PlatformConnectors)}");

                string l_Kind = (string?)l_Connector.Data["ConnectivityType"] ?? string.Empty;

                if (l_Connector.CopyFrom == null && l_Kind != ConnectorTypesEnum.SqlServer.ToString() && l_Kind != ConnectorTypesEnum.Rest.ToString())
                    Problem($"connector \"{l_Connector.Id}\": data.ConnectivityType must be SqlServer or Rest");

                // a secret value must come from a field or the platform, never be written in the template
                foreach (string l_SecretKey in new[] { "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Password", "ConnectionString" })
                {
                    string? l_Value = (string?)l_Connector.Data.GetValue(l_SecretKey, StringComparison.OrdinalIgnoreCase);

                    if (!string.IsNullOrEmpty(l_Value) && !s_Placeholder.IsMatch(l_Value))
                        Problem($"connector \"{l_Connector.Id}\": data.{l_SecretKey} holds a value; secrets must be a {{{{placeholder}}}}");
                }

                // "Name"/"Value" and "name"/"value" both occur in stored connectors
                foreach (var l_Header in (l_Connector.Data.GetValue("Headers", StringComparison.OrdinalIgnoreCase) as Newtonsoft.Json.Linq.JArray)?.OfType<Newtonsoft.Json.Linq.JObject>() ?? Enumerable.Empty<Newtonsoft.Json.Linq.JObject>())
                {
                    string? l_Value = (string?)l_Header.GetValue("Value", StringComparison.OrdinalIgnoreCase);

                    if (!string.IsNullOrEmpty(l_Value) && !s_Placeholder.IsMatch(l_Value) && l_Value.Length >= 16)
                        Problem($"connector \"{l_Connector.Id}\": header \"{l_Header.GetValue("Name", StringComparison.OrdinalIgnoreCase)}\" holds a long fixed value; secrets must be a {{{{placeholder}}}}");
                }

                // any other value under a secret-like name (x-api-key, x-seller-token, ClientSecret, ...)
                foreach (Newtonsoft.Json.Linq.JProperty l_Property in l_Connector.Data.Descendants().OfType<Newtonsoft.Json.Linq.JProperty>()
                             .Where(x => x.Value.Type == Newtonsoft.Json.Linq.JTokenType.String && TemplateExtractor.IsSecretName(x.Name)))
                {
                    string l_Value = (string)l_Property.Value!;
                    if (l_Value.Length >= 6 && !s_Placeholder.IsMatch(l_Value))
                        Problem($"connector \"{l_Connector.Id}\": {l_Property.Path} holds a value; secrets must be a {{{{placeholder}}}}");
                }

                foreach (var l_Pair in new[] { "Headers", "Parmeters" }.SelectMany(a => (l_Connector.Data.GetValue(a, StringComparison.OrdinalIgnoreCase) as Newtonsoft.Json.Linq.JArray)?.OfType<Newtonsoft.Json.Linq.JObject>() ?? Enumerable.Empty<Newtonsoft.Json.Linq.JObject>()))
                {
                    string l_Name = (string?)l_Pair.GetValue("Name", StringComparison.OrdinalIgnoreCase) ?? string.Empty;
                    string l_Value = (string?)l_Pair.GetValue("Value", StringComparison.OrdinalIgnoreCase) ?? string.Empty;
                    if (TemplateExtractor.IsSecretName(l_Name) && l_Value.Length >= 6 && !s_Placeholder.IsMatch(l_Value))
                        Problem($"connector \"{l_Connector.Id}\": \"{l_Name}\" holds a value; secrets must be a {{{{placeholder}}}}");
                }
            }

            // ---- routes ----
            HashSet<string> l_RouteIds = new(StringComparer.OrdinalIgnoreCase);

            foreach (var l_Duplicate in template.Routes.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                Problem($"route name \"{l_Duplicate.Key}\" is used {l_Duplicate.Count()} times");

            foreach (TemplateRoute l_Route in template.Routes)
            {
                if (string.IsNullOrWhiteSpace(l_Route.Id)) Problem("a route has no id");
                else if (!l_RouteIds.Add(l_Route.Id)) Problem($"route id \"{l_Route.Id}\" is used twice");

                if (string.IsNullOrWhiteSpace(l_Route.Name)) Problem($"route \"{l_Route.Id}\" has no name");
                if (!Enum.TryParse<RouteTypesEnum>(l_Route.RouteType, false, out _) || int.TryParse(l_Route.RouteType, out _)) Problem($"route \"{l_Route.Id}\": routeType \"{l_Route.RouteType}\" is not a RouteTypesEnum name");
                if (!PartnerGroups.Contains(l_Route.PartnerGroup)) Problem($"route \"{l_Route.Id}\": partnerGroup \"{l_Route.PartnerGroup}\" is not one of {string.Join(", ", PartnerGroups)}");
                if (string.IsNullOrWhiteSpace(l_Route.Module)) Problem($"route \"{l_Route.Id}\" has no module");

                foreach ((string l_Side, TemplateRouteEnd l_End) in new[] { ("source", l_Route.Source), ("destination", l_Route.Destination) })
                {
                    if (!TemplateRouteEnd.Parties.Contains(l_End.Party)) Problem($"route \"{l_Route.Id}\": {l_Side}.party \"{l_End.Party}\" is not one of {string.Join(", ", TemplateRouteEnd.Parties)}");
                    if (!l_ConnectorIds.Contains(l_End.Connector)) Problem($"route \"{l_Route.Id}\": {l_Side}.connector \"{l_End.Connector}\" is not a connector of the template");
                }

                if (!TemplateSchedule.Frequencies.Contains(l_Route.Schedule.Frequency)) Problem($"route \"{l_Route.Id}\": schedule.frequency \"{l_Route.Schedule.Frequency}\" is not one of {string.Join(", ", TemplateSchedule.Frequencies)}");
                if ((l_Route.Schedule.Frequency == "Minutely" || l_Route.Schedule.Frequency == "Hourly") && l_Route.Schedule.Repeat < 1) Problem($"route \"{l_Route.Id}\": schedule.repeat must be 1 or more");

                if (l_Route.Map != null && l_Route.Map.Mode != "reuse" && l_Route.Map.Mode != "copy") Problem($"route \"{l_Route.Id}\": map.mode must be reuse or copy");
            }

            // ---- flows and probes ----
            foreach (TemplateFlow l_Flow in template.Flows)
            {
                if (string.IsNullOrWhiteSpace(l_Flow.Title)) Problem($"flow \"{l_Flow.Id}\" has no title");
                if (l_Flow.Routes.Count == 0) Problem($"flow \"{l_Flow.Id}\" has no routes");

                foreach (string l_RouteId in l_Flow.Routes.Where(r => !l_RouteIds.Contains(r)))
                    Problem($"flow \"{l_Flow.Id}\": route \"{l_RouteId}\" is not a route of the template");
            }

            foreach (var l_Twice in template.Flows.SelectMany(f => f.Routes.Select(r => (Flow: f.Id, Route: r))).GroupBy(x => x.Route, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                Problem($"route \"{l_Twice.Key}\" is in more than one flow ({string.Join(", ", l_Twice.Select(x => x.Flow))})");

            if (!template.IsBlock)
                foreach (TemplateRoute l_Route in template.Routes.Where(r => !template.Flows.Any(f => f.Routes.Contains(r.Id, StringComparer.OrdinalIgnoreCase))))
                    Problem($"route \"{l_Route.Id}\" is in no flow (it could never be activated)");

            // a fixed name would collide with the first customer made from the template (names are unique on the Setup screens)
            if (!template.IsBlock)
            {
                foreach (TemplateConnector l_Connector in template.Connectors.Where(c => !s_Placeholder.IsMatch(c.Name)))
                    Problem($"connector \"{l_Connector.Id}\": name \"{l_Connector.Name}\" has no placeholder ({{{{marketplaceLabel}}}}); a second customer would get the same name");
                foreach (TemplateRoute l_Route in template.Routes.Where(r => !s_Placeholder.IsMatch(r.Name)))
                    Problem($"route \"{l_Route.Id}\": name \"{l_Route.Name}\" has no placeholder; a second customer would get the same name");
            }

            if (!template.IsBlock)
                foreach (TemplateConnector l_Connector in template.Connectors.Where(c => !template.Routes.Any(r => r.Source.Connector.Equals(c.Id, StringComparison.OrdinalIgnoreCase) || r.Destination.Connector.Equals(c.Id, StringComparison.OrdinalIgnoreCase))))
                    Problem($"connector \"{l_Connector.Id}\" is used by no route");

            foreach (TemplateProbe l_Probe in template.Probes)
            {
                if (!TemplateProbe.Kinds.Contains(l_Probe.Kind)) Problem($"probe kind \"{l_Probe.Kind}\" is not one of {string.Join(", ", TemplateProbe.Kinds)}");
                if (!l_ConnectorIds.Contains(l_Probe.Connector)) Problem($"probe: connector \"{l_Probe.Connector}\" is not a connector of the template");
            }

            // ---- placeholders ----
            HashSet<string> l_Known = new(BuiltInPlaceholders.Concat(PlatformPlaceholders).Concat(template.Fields.Select(f => f.Key)), StringComparer.OrdinalIgnoreCase);

            foreach ((string l_Where, string l_Text) in AllTexts(template))
                foreach (Match l_Match in s_Placeholder.Matches(l_Text))
                    if (!l_Known.Contains(l_Match.Groups[1].Value))
                        Problem($"{l_Where}: placeholder {{{{{l_Match.Groups[1].Value}}}}} is not a field, a built-in or a platform value");

            // ---- database ----
            if (!string.IsNullOrWhiteSpace(connectionString))
                CheckDatabase(template, connectionString, Problem);

            return l_Problems;
        }

        /// <summary>Names of the parameters a command passes by name (EXEC proc @p_A = 1, @p_B = '@TOKEN@' -> @p_A, @p_B).</summary>
        public static IEnumerable<string> NamedParameters(string? command)
        {
            return Regex.Matches(command ?? string.Empty, @"(?<![A-Za-z0-9_'])(@[A-Za-z_][A-Za-z0-9_]*)\s*=").Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The stored procedure a connector command runs (EXEC name ...), or null.</summary>
        public static string? ProcedureOf(string? command)
        {
            Match l_Match = s_Procedure.Match(command ?? string.Empty);

            return l_Match.Success ? l_Match.Groups[1].Value : null;
        }

        private static void CheckDatabase(MarketplaceTemplate template, string connectionString, Action<string> problem)
        {
            try
            {
                using SqlConnection l_Connection = new SqlConnection(connectionString);

                l_Connection.Open();

                bool Exists(string sql, string value)
                {
                    using SqlCommand l_Command = new SqlCommand(sql, l_Connection);
                    l_Command.Parameters.AddWithValue("@v", value);
                    return l_Command.ExecuteScalar() != null;
                }

                foreach (TemplateRoute l_Route in template.Routes.Where(r => Enum.TryParse<RouteTypesEnum>(r.RouteType, false, out _)))
                {
                    int l_Id = (int)Enum.Parse<RouteTypesEnum>(l_Route.RouteType);

                    if (!Exists("SELECT 1 FROM RouteTypes WHERE Id = CAST(@v AS INT)", l_Id.ToString()))
                        problem($"route \"{l_Route.Id}\": route type {l_Route.RouteType} ({l_Id}) is not in table RouteTypes");
                }

                foreach (string l_Type in template.Connectors.Select(c => c.ConnectorType).Distinct(StringComparer.OrdinalIgnoreCase))
                    if (!string.IsNullOrWhiteSpace(l_Type) && !Exists("SELECT 1 FROM ConnectorTypes WHERE Name = @v", l_Type))
                        problem($"connectorType \"{l_Type}\" is not in table ConnectorTypes");

                foreach (TemplateRoute l_Route in template.Routes.Where(r => r.Map != null && !string.IsNullOrWhiteSpace(r.Map.Name)))
                    if (!Exists("SELECT 1 FROM Maps WHERE Name = @v", l_Route.Map!.Name))
                        problem($"route \"{l_Route.Id}\": map \"{l_Route.Map.Name}\" is not in table Maps");

                foreach (TemplateConnector l_Connector in template.Connectors)
                {
                    string? l_Procedure = ProcedureOf((string?)l_Connector.Data["Command"]);

                    if (l_Procedure != null && !Exists("SELECT 1 FROM sys.objects WHERE type = 'P' AND name = @v", l_Procedure))
                    {
                        problem($"connector \"{l_Connector.Id}\": procedure {l_Procedure} does not exist");
                        continue;
                    }

                    // EXEC proc @p_Name = value: every named parameter must be a parameter of the procedure
                    foreach (string l_Parameter in NamedParameters((string?)l_Connector.Data["Command"]))
                        if (!Exists("SELECT 1 FROM sys.parameters WHERE object_id = OBJECT_ID('dbo.' + PARSENAME(REPLACE(@v, '|', '.'), 2)) AND name = PARSENAME(REPLACE(@v, '|', '.'), 1)", l_Procedure + "|" + l_Parameter))
                            problem($"connector \"{l_Connector.Id}\": procedure {l_Procedure} has no parameter {l_Parameter}");
                }
            }
            catch (SqlException ex)
            {
                problem($"database checks could not run: {ex.Message}");
            }
        }

        private static IEnumerable<(string Where, string Text)> AllTexts(MarketplaceTemplate template)
        {
            foreach (TemplateConnector l_Connector in template.Connectors)
            {
                yield return ($"connector \"{l_Connector.Id}\" name", l_Connector.Name);

                foreach (var l_Token in l_Connector.Data.Descendants().OfType<Newtonsoft.Json.Linq.JValue>().Where(v => v.Type == Newtonsoft.Json.Linq.JTokenType.String))
                    yield return ($"connector \"{l_Connector.Id}\" data", (string)l_Token!);
            }

            foreach (TemplateRoute l_Route in template.Routes)
            {
                yield return ($"route \"{l_Route.Id}\" name", l_Route.Name);
                yield return ($"route \"{l_Route.Id}\" schedule", string.Join(" ", l_Route.Schedule.ExecutionTime, l_Route.Schedule.WeekDays, l_Route.Schedule.OnDay));
            }

            foreach (TemplateFlow l_Flow in template.Flows)
            {
                yield return ($"flow \"{l_Flow.Id}\" title", l_Flow.Title);
                yield return ($"flow \"{l_Flow.Id}\" description", l_Flow.Description);
            }

            foreach (var l_Setting in template.CustomerSettings)
                yield return ($"customerSettings \"{l_Setting.Key}\"", l_Setting.Value);
        }

        private static bool IsRegex(string pattern)
        {
            try { _ = new Regex(pattern); return true; }
            catch (ArgumentException) { return false; }
        }
    }
}
