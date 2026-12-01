using eSyncMate.Processor.Connections;
using eSyncMate.Processor.Helpers;
using eSyncMate.Processor.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Data.SqlClient;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>One connection check.</summary>
    public class ProvisioningCheckResult
    {
        [JsonProperty("kind")] public string Kind { get; set; } = string.Empty;
        [JsonProperty("itemKey")] public string ItemKey { get; set; } = string.Empty;
        [JsonProperty("connectorId")] public int? ConnectorId { get; set; }
        [JsonProperty("connector")] public string Connector { get; set; } = string.Empty;
        [JsonProperty("ok")] public bool Ok { get; set; }

        /// <summary>What was found (shop name, pages, HTTP status ...). Never a secret: keys and tokens are masked.</summary>
        [JsonProperty("detail")] public string Detail { get; set; } = string.Empty;
    }

    /// <summary>
    /// Task 00011 [P4-06]: connection checks of a customer under onboarding, with ITS stored connectors:
    ///   miraklAccount  GET {BaseUrl}/api/account (Authorization header of the connector)       -> the shop
    ///   walmartToken   POST {BaseUrl}token, client credentials, as WalmartConnector does         -> a token
    ///   amazonLwa      POST the LWA token endpoint with the refresh token, as AmazonConnector     -> a token
    ///   shopifyShop    POST {BaseUrl}graphql.json { shop { name } } with the shop's access token   -> the shop
    ///   targetSeller   GET {BaseUrl}orders?per_page=1 with the connector headers                  -> HTTP 200
    ///   sparsInventory SPARS token, then page 1 of the full inventory feed for the customer;
    ///                  Success false + Code 407 = "no items configured for this customer in SPARS"
    ///   sql            the database of the SQL connectors opens, and every procedure they call exists
    /// Reads only; nothing is sent that changes anything. The HTTP handler and the Shopify token can be replaced
    /// (tests run against a fake handler and never reach a real marketplace).
    /// </summary>
    public class ProvisioningChecker
    {
        public const string SparsNotConfigured = "not configured in SPARS";
        private const int SparsNoItemsConfiguredCode = 407;
        private static readonly HttpClient s_Default = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = TimeSpan.FromSeconds(60) };

        private readonly string _connectionString;
        private readonly string _encryptionKey;
        private readonly string? _templateFolder;
        private readonly HttpClient _http;

        /// <summary>Gets the Shopify access token of a connector (default: ShopifyConnector, as the routes do).</summary>
        public Func<ConnectorDataModel, Task<string>> ShopifyToken { get; set; } = c => ShopifyConnector.GetAccessToken(c.BaseUrl, c.ConsumerKey, c.ConsumerSecret, c.CustomerID);

        /// <summary>LWA token endpoint (default: AmazonConnector.TokenEndpoint).</summary>
        public string AmazonTokenEndpoint { get; set; } = AmazonConnector.TokenEndpoint;

        public ProvisioningChecker(string connectionString, string encryptionKey, string? templateFolder = null, HttpMessageHandler? handler = null)
        {
            _connectionString = connectionString;
            _encryptionKey = encryptionKey;
            _templateFolder = templateFolder;
            _http = handler == null ? s_Default : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(60) };
        }

        public async Task<List<ProvisioningCheckResult>> CheckAsync(string erpCustomerId, int userNo)
        {
            ProvisioningRegistry l_Registry = new(_connectionString);
            List<ProvisioningCheckResult> l_Results = new();
            ProvisionedCustomer? l_Customer = l_Registry.GetCustomer(erpCustomerId);
            int l_Run = l_Registry.StartRun(erpCustomerId, "Check", l_Customer?.TemplateKey, l_Customer?.TemplateVersion, userNo, l_Customer?.Id);

            if (l_Customer == null)
            {
                l_Registry.FinishRun(l_Run, ProvisioningRegistry.RunFailed, $"{erpCustomerId} is not under onboarding.");
                return l_Results;
            }

            MarketplaceTemplate? l_Template = TemplateLoader.Get(l_Customer.TemplateKey, _templateFolder);
            Dictionary<string, ProvisionedObject> l_Objects = l_Registry.GetObjects(l_Customer.Id).ToDictionary(o => o.ItemKey, StringComparer.OrdinalIgnoreCase);

            List<(string Kind, string Connector)> l_Probes = (l_Template?.Probes ?? new()).Select(p => (p.Kind, p.Connector)).ToList();

            // the SQL check runs on the first database connector the customer has
            string? l_SqlConnector = l_Template?.Connectors.FirstOrDefault(c => c.CopyFrom == "platform.db" && l_Objects.ContainsKey("connector." + c.Id))?.Id;
            if (l_SqlConnector != null && !l_Probes.Any(p => p.Kind == "sql"))
                l_Probes.Add(("sql", l_SqlConnector));

            foreach ((string l_Kind, string l_ConnectorId) in l_Probes)
            {
                ProvisioningCheckResult l_Result = new() { Kind = l_Kind, ItemKey = "connector." + l_ConnectorId };
                l_Results.Add(l_Result);

                if (!l_Objects.TryGetValue(l_Result.ItemKey, out ProvisionedObject? l_Object) || l_Object.ObjectId == null)
                {
                    l_Result.Detail = "this connector was not created for the customer (optional route not taken?)";
                    continue;
                }

                l_Result.ConnectorId = l_Object.ObjectId;
                (string Name, JObject Data)? l_Connector = ReadConnector(l_Object.ObjectId.Value);

                if (l_Connector == null)
                {
                    l_Result.Detail = $"connector {l_Object.ObjectId} is missing or cannot be decrypted";
                    continue;
                }

                l_Result.Connector = l_Connector.Value.Name;
                HashSet<string> l_Secrets = Secrets(l_Connector.Value.Data);

                try
                {
                    ConnectorDataModel l_Model = l_Connector.Value.Data.ToObject<ConnectorDataModel>() ?? new ConnectorDataModel();
                    (l_Result.Ok, l_Result.Detail) = l_Kind switch
                    {
                        "miraklAccount" => await Mirakl(l_Connector.Value.Data, l_Secrets),
                        "walmartToken" => await Walmart(l_Model, l_Secrets),
                        "amazonLwa" => await Amazon(l_Model, l_Secrets),
                        "shopifyShop" => await Shopify(l_Model, l_Secrets),
                        "targetSeller" => await Target(l_Connector.Value.Data, l_Secrets),
                        "sparsInventory" => await Spars(l_Model, erpCustomerId, l_Secrets),
                        "sql" => Sql(l_Model, l_Template!, l_Objects),
                        _ => (false, $"unknown check \"{l_Kind}\"")
                    };
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is InvalidOperationException || ex is JsonException || ex is SqlException || ex is UriFormatException)
                {
                    l_Result.Ok = false;
                    l_Result.Detail = Mask($"{ex.GetType().Name}: {ex.Message}", l_Secrets);
                }
            }

            string l_Summary = $"{l_Results.Count(r => r.Ok)} of {l_Results.Count} checks passed: " + string.Join("; ", l_Results.Select(r => $"{r.Kind} {(r.Ok ? "OK" : "FAILED")}"));
            l_Registry.FinishRun(l_Run, l_Results.All(r => r.Ok) ? ProvisioningRegistry.RunSuccess : ProvisioningRegistry.RunFailed, l_Summary, JsonConvert.SerializeObject(l_Results));
            return l_Results;
        }

        // ---------------------------------------------------------------- checks

        private async Task<(bool, string)> Mirakl(JObject data, HashSet<string> secrets)
        {
            using HttpRequestMessage l_Request = new(HttpMethod.Get, Combine(Prop(data, "BaseUrl"), "api/account"));
            AddHeaders(l_Request, data);
            using HttpResponseMessage l_Response = await _http.SendAsync(l_Request);
            string l_Body = await l_Response.Content.ReadAsStringAsync();
            if (!l_Response.IsSuccessStatusCode) return (false, Failed(l_Response, l_Body, secrets));
            JObject l_Shop = JObject.Parse(l_Body);
            return (true, $"Mirakl shop \"{l_Shop["shop_name"]}\" (id {l_Shop["shop_id"]})");
        }

        private async Task<(bool, string)> Walmart(ConnectorDataModel c, HashSet<string> secrets)
        {
            using HttpRequestMessage l_Request = new(HttpMethod.Post, Combine(c.BaseUrl, "token"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "client_credentials" })
            };
            l_Request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($"{c.ConsumerKey}:{c.ConsumerSecret}")));
            l_Request.Headers.TryAddWithoutValidation("WM_SVC.NAME", "WalmartAPI");
            l_Request.Headers.TryAddWithoutValidation("WM_QOS.CORRELATION_ID", Guid.NewGuid().ToString());
            l_Request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            string? l_Market = c.Headers?.FirstOrDefault(h => string.Equals(h?.Name?.Trim(), "WM_MARKET", StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(l_Market)) l_Request.Headers.TryAddWithoutValidation("WM_MARKET", l_Market.Trim());

            using HttpResponseMessage l_Response = await _http.SendAsync(l_Request);
            string l_Body = await l_Response.Content.ReadAsStringAsync();
            bool l_Ok = l_Response.IsSuccessStatusCode && !string.IsNullOrEmpty((string?)JObject.Parse(l_Body)["access_token"]);
            return l_Ok ? (true, $"Walmart token received{(string.IsNullOrWhiteSpace(l_Market) ? "" : " (market " + l_Market.Trim() + ")")}") : (false, Failed(l_Response, l_Body, secrets));
        }

        private async Task<(bool, string)> Amazon(ConnectorDataModel c, HashSet<string> secrets)
        {
            using HttpRequestMessage l_Request = new(HttpMethod.Post, AmazonTokenEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["application_id"] = c.Realm ?? "", ["client_id"] = c.ConsumerKey ?? "", ["client_secret"] = c.ConsumerSecret ?? "",
                    ["refresh_token"] = c.TokenSecret ?? "", ["grant_type"] = "refresh_token"
                })
            };
            using HttpResponseMessage l_Response = await _http.SendAsync(l_Request);
            string l_Body = await l_Response.Content.ReadAsStringAsync();
            bool l_Ok = l_Response.IsSuccessStatusCode && !string.IsNullOrEmpty((string?)JObject.Parse(l_Body)["access_token"]);
            return l_Ok ? (true, "Amazon login (LWA) token received") : (false, Failed(l_Response, l_Body, secrets));
        }

        private async Task<(bool, string)> Shopify(ConnectorDataModel c, HashSet<string> secrets)
        {
            string l_Token = await ShopifyToken(c);
            secrets.Add(l_Token);
            using HttpRequestMessage l_Request = new(HttpMethod.Post, Combine(c.BaseUrl, "graphql.json"))
            {
                Content = new StringContent("{\"query\":\"{ shop { name myshopifyDomain } }\"}", Encoding.UTF8, "application/json")
            };
            l_Request.Headers.TryAddWithoutValidation("X-Shopify-Access-Token", l_Token);
            using HttpResponseMessage l_Response = await _http.SendAsync(l_Request);
            string l_Body = await l_Response.Content.ReadAsStringAsync();
            JToken? l_Shop = l_Response.IsSuccessStatusCode ? JObject.Parse(l_Body).SelectToken("data.shop") : null;
            return l_Shop != null ? (true, $"Shopify shop \"{l_Shop["name"]}\" ({l_Shop["myshopifyDomain"]})") : (false, Failed(l_Response, l_Body, secrets));
        }

        private async Task<(bool, string)> Target(JObject data, HashSet<string> secrets)
        {
            using HttpRequestMessage l_Request = new(HttpMethod.Get, Combine(Prop(data, "BaseUrl"), "orders?per_page=1"));
            AddHeaders(l_Request, data);
            using HttpResponseMessage l_Response = await _http.SendAsync(l_Request);
            string l_Body = await l_Response.Content.ReadAsStringAsync();
            return l_Response.IsSuccessStatusCode ? (true, $"Target seller API answered HTTP {(int)l_Response.StatusCode}") : (false, Failed(l_Response, l_Body, secrets));
        }

        private async Task<(bool, string)> Spars(ConnectorDataModel c, string erpCustomerId, HashSet<string> secrets)
        {
            // token as SCSConnector.GetApiToken (RestConnector passes ConsumerKey as Company and ConsumerSecret as key)
            using HttpRequestMessage l_TokenRequest = new(HttpMethod.Get, Combine(c.BaseUrl, $"Get_Token?key={Uri.EscapeDataString(c.ConsumerSecret ?? "")}&Company={Uri.EscapeDataString(c.ConsumerKey ?? "")}"));
            using HttpResponseMessage l_TokenResponse = await _http.SendAsync(l_TokenRequest);
            string l_TokenBody = await l_TokenResponse.Content.ReadAsStringAsync();
            string? l_Token = l_TokenResponse.IsSuccessStatusCode ? (string?)JObject.Parse(l_TokenBody)["Token"] : null;
            if (string.IsNullOrEmpty(l_Token)) return (false, "SPARS token: " + Failed(l_TokenResponse, l_TokenBody, secrets));
            secrets.Add(l_Token);

            // page 1 of the full inventory feed, as SCSFullInventoryFeedRoute asks for it (reading; nothing is acknowledged)
            using HttpRequestMessage l_Request = new(new HttpMethod(string.IsNullOrWhiteSpace(c.Method) ? "GET" : c.Method.ToUpperInvariant()),
                                                     Combine(c.BaseUrl, (string.IsNullOrWhiteSpace(c.Url) ? "full-inventory-feed" : c.Url) + "?AccessToken=" + Uri.EscapeDataString(l_Token)))
            {
                Content = new StringContent(JsonConvert.SerializeObject(new { CustomerID = erpCustomerId, PageNo = 1 }), Encoding.UTF8, "application/json")
            };
            using HttpResponseMessage l_Response = await _http.SendAsync(l_Request);
            string l_Body = await l_Response.Content.ReadAsStringAsync();
            if (!l_Response.IsSuccessStatusCode) return (false, Failed(l_Response, l_Body, secrets));

            JObject l_Feed = JObject.Parse(l_Body);
            bool l_Success = (bool?)l_Feed["Success"] ?? false;
            int l_Code = (int?)l_Feed["Code"] ?? 0;
            if (!l_Success && l_Code == SparsNoItemsConfiguredCode)
                return (false, $"{erpCustomerId} is {SparsNotConfigured} (Code {l_Code}: {l_Feed["Message"]}) - SPARS must set up the customer's items first");
            if (!l_Success)
                return (false, $"SPARS answered Success false, Code {l_Code}: {Mask(Convert.ToString(l_Feed["Message"]) ?? "", secrets)}");
            return (true, $"SPARS full inventory feed: {l_Feed["TotalPages"]} page(s), {(l_Feed["InventoryFeed"] as JArray)?.Count ?? 0} item(s) on page 1");
        }

        private (bool, string) Sql(ConnectorDataModel c, MarketplaceTemplate template, Dictionary<string, ProvisionedObject> objects)
        {
            using SqlConnection l_Connection = new SqlConnection(c.ConnectionString);
            l_Connection.Open();
            string l_Database = Convert.ToString(new SqlCommand("SELECT DB_NAME()", l_Connection).ExecuteScalar()) ?? "";

            List<string> l_Missing = new();
            foreach (TemplateConnector l_Connector in template.Connectors.Where(x => objects.ContainsKey("connector." + x.Id)))
            {
                string? l_Procedure = TemplateValidator.ProcedureOf((string?)l_Connector.Data["Command"]);
                if (l_Procedure == null) continue;
                using SqlCommand l_Command = new SqlCommand("SELECT 1 FROM sys.objects WHERE type = 'P' AND name = @p", l_Connection);
                l_Command.Parameters.AddWithValue("@p", l_Procedure);
                if (l_Command.ExecuteScalar() == null) l_Missing.Add(l_Procedure);
            }

            return l_Missing.Count == 0 ? (true, $"database {l_Database} opens; every procedure the connectors call exists")
                                        : (false, $"database {l_Database}: procedure(s) missing: {string.Join(", ", l_Missing.Distinct())}");
        }

        // ---------------------------------------------------------------- helpers

        private (string Name, JObject Data)? ReadConnector(int id)
        {
            using SqlConnection l_Connection = new SqlConnection(_connectionString);
            using SqlCommand l_Command = new SqlCommand("SELECT Name, Data FROM dbo.Connectors WHERE Id = @id", l_Connection);
            l_Command.Parameters.AddWithValue("@id", id);
            l_Connection.Open();
            using SqlDataReader l_Reader = l_Command.ExecuteReader();
            if (!l_Reader.Read()) return null;
            try { return (Convert.ToString(l_Reader["Name"]) ?? "", JObject.Parse(EncryptionHelper.DecryptConnectorData(Convert.ToString(l_Reader["Data"]) ?? "{}", _encryptionKey) ?? "{}")); }
            catch (Exception ex) when (ex is JsonException || ex is System.Security.Cryptography.CryptographicException || ex is FormatException) { return null; }
        }

        private static void AddHeaders(HttpRequestMessage request, JObject data)
        {
            foreach (JObject l_Header in (data.GetValue("Headers", StringComparison.OrdinalIgnoreCase) as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                string? l_Name = (string?)l_Header.GetValue("Name", StringComparison.OrdinalIgnoreCase);
                string? l_Value = (string?)l_Header.GetValue("Value", StringComparison.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(l_Name) && l_Value != null) request.Headers.TryAddWithoutValidation(l_Name.Trim(), l_Value);
            }
        }

        // every value that must never be shown: secret properties, secret-like headers / parameters
        private static HashSet<string> Secrets(JObject data)
        {
            HashSet<string> l_Secrets = new(StringComparer.Ordinal);
            foreach (JProperty l_Property in data.Descendants().OfType<JProperty>().Where(p => p.Value.Type == JTokenType.String))
                if (TemplateExtractor.IsSecretName(l_Property.Name) || new[] { "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Password", "ConnectionString" }.Contains(l_Property.Name, StringComparer.OrdinalIgnoreCase))
                    l_Secrets.Add((string)l_Property.Value!);
            foreach (JObject l_Pair in data.Descendants().OfType<JObject>().Where(o => o.GetValue("Name", StringComparison.OrdinalIgnoreCase) != null))
                if (TemplateExtractor.IsSecretName((string?)l_Pair.GetValue("Name", StringComparison.OrdinalIgnoreCase) ?? "") || ((string?)l_Pair.GetValue("Value", StringComparison.OrdinalIgnoreCase) ?? "").Length >= 16)
                    l_Secrets.Add((string?)l_Pair.GetValue("Value", StringComparison.OrdinalIgnoreCase) ?? "");
            l_Secrets.RemoveWhere(s => s.Length < 3);
            return l_Secrets;
        }

        private static string Failed(HttpResponseMessage response, string body, HashSet<string> secrets)
        {
            string l_Body = Regex.Replace(body ?? "", "\"(access_token|refresh_token|token|Token|id_token)\"\\s*:\\s*\"[^\"]*\"", "\"$1\":\"***\"");
            l_Body = Mask(l_Body.Length > 200 ? l_Body.Substring(0, 200) + "..." : l_Body, secrets);
            return $"HTTP {(int)response.StatusCode} {response.StatusCode}: {l_Body}";
        }

        private static string Mask(string text, HashSet<string> secrets)
        {
            foreach (string l_Secret in secrets.Where(s => s.Length >= 3).OrderByDescending(s => s.Length))
                text = text.Replace(l_Secret, "***", StringComparison.Ordinal);
            return text;
        }

        private static string Combine(string? baseUrl, string path) => (baseUrl ?? "").TrimEnd('/') + "/" + path.TrimStart('/');

        private static string? Prop(JObject o, string name) => (string?)o.GetValue(name, StringComparison.OrdinalIgnoreCase);
    }
}
