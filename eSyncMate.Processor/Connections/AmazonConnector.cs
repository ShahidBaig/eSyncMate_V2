using eSyncMate.Processor.Models;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace eSyncMate.Processor.Connections
{
    /// <summary>
    /// Amazon SP-API access (Login with Amazon refresh-token grant).
    ///
    /// Task 00011 [P2-03]: the access token used to live in one static field shared by every Amazon customer, so two
    /// Amazon customers running in the same process could send each other's token. It is now cached per LWA client +
    /// refresh token, and the marketplace / seller ids come from the connector (parameters "marketplaceId" and
    /// "sellerId") with the former hard-coded values as the default.
    /// </summary>
    public class AmazonConnector : RestConnector, IConnector
    {
        // Task 00011 [P2-03]: defaults = the values that were hard-coded in the Amazon routes (US marketplace, AMA1005 seller)
        public const string DefaultMarketplaceId = "ATVPDKIKX0DER";
        public const string DefaultSellerId = "A3NX96R6O9JSG4";

        // Connector parameters that are settings for the routes; RestConnector does not send them to Amazon
        public const string MarketplaceIdParameter = "marketplaceId";
        public const string SellerIdParameter = "sellerId";

        public static string TokenEndpoint { get; set; } = "https://api.amazon.com/auth/o2/token";

        private class CachedToken
        {
            public string AccessToken { get; set; } = string.Empty;
            public DateTime ExpiresUtc { get; set; }
        }

        private static readonly ConcurrentDictionary<string, CachedToken> Tokens = new();
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

        /// <summary>
        /// Access token of one Amazon application + seller authorization. Cached until one minute before it expires
        /// (Amazon issues it for an hour), one entry per client id + refresh token.
        /// </summary>
        public static async Task<string> GetAccessToken(string clientId, string clientSecret, string applicationId, string refreshToken)
        {
            string l_Key = CacheKey(clientId, refreshToken);

            if (Tokens.TryGetValue(l_Key, out CachedToken? l_Cached) && l_Cached.ExpiresUtc > DateTime.UtcNow.AddMinutes(1))
                return l_Cached.AccessToken;

            SemaphoreSlim l_Lock = Locks.GetOrAdd(l_Key, _ => new SemaphoreSlim(1, 1));

            await l_Lock.WaitAsync();

            try
            {
                // another thread may have fetched it while this one waited
                if (Tokens.TryGetValue(l_Key, out l_Cached) && l_Cached.ExpiresUtc > DateTime.UtcNow.AddMinutes(1))
                    return l_Cached.AccessToken;

                using HttpRequestMessage l_Request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        { "application_id", applicationId ?? string.Empty },
                        { "client_id", clientId ?? string.Empty },
                        { "client_secret", clientSecret ?? string.Empty },
                        { "refresh_token", refreshToken ?? string.Empty },
                        { "grant_type", "refresh_token" }
                    })
                };

                using HttpResponseMessage l_Response = await SharedHttpClientFactory.Amazon.SendAsync(l_Request);
                string l_Body = await l_Response.Content.ReadAsStringAsync();

                string l_Token = string.Empty;
                double l_ExpiresIn = 0;

                try
                {
                    JObject l_Json = JObject.Parse(l_Body);

                    l_Token = l_Json.Value<string>("access_token") ?? string.Empty;
                    l_ExpiresIn = l_Json.Value<double?>("expires_in") ?? 0;
                }
                catch (Exception)
                {
                    // not JSON: reported below with the HTTP status
                }

                if (!l_Response.IsSuccessStatusCode || string.IsNullOrEmpty(l_Token))
                {
                    Tokens.TryRemove(l_Key, out _);
                    throw new Exception($"Amazon token request failed (HTTP {(int)l_Response.StatusCode}): {l_Body}");
                }

                if (l_ExpiresIn <= 0)
                    l_ExpiresIn = 3600;

                Tokens[l_Key] = new CachedToken { AccessToken = l_Token, ExpiresUtc = DateTime.UtcNow.AddSeconds(l_ExpiresIn) };

                return l_Token;
            }
            finally
            {
                l_Lock.Release();
            }
        }

        // Kept for IConnector; the token is returned by GetAccessToken, not stored in a shared field
        public async Task GetApiToken(string BaseURL, string clientId, string clientSecret, string ApplicationID, string RefereshToken, string GrantType)
        {
            await GetAccessToken(clientId, clientSecret, ApplicationID, RefereshToken);
        }

        /// <summary>Marketplace id of the connector (parameter "marketplaceId"); the US marketplace when not set.</summary>
        public static string GetMarketplaceId(ConnectorDataModel? connector)
        {
            string l_Value = GetSetting(connector, MarketplaceIdParameter);

            return string.IsNullOrEmpty(l_Value) ? DefaultMarketplaceId : l_Value;
        }

        /// <summary>Seller id of the connector (parameter "sellerId"); empty when not set, so the caller keeps its own source.</summary>
        public static string GetSellerId(ConnectorDataModel? connector)
        {
            return GetSetting(connector, SellerIdParameter);
        }

        public static bool IsSettingParameter(string? name)
        {
            return string.Equals(name, MarketplaceIdParameter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, SellerIdParameter, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetSetting(ConnectorDataModel? connector, string name)
        {
            if (connector?.Parmeters == null)
                return string.Empty;

            Parameter? l_Parameter = connector.Parmeters.FirstOrDefault(p => string.Equals(p?.Name, name, StringComparison.OrdinalIgnoreCase));

            return l_Parameter?.Value?.Trim() ?? string.Empty;
        }

        private static string CacheKey(string clientId, string refreshToken)
        {
            byte[] l_Hash = SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken ?? string.Empty));

            return $"{clientId}|{Convert.ToHexString(l_Hash)}";
        }
    }
}
