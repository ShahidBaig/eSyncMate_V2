using eSyncMate.DB.Entities;
using eSyncMate.Processor.Managers;
using eSyncMate.Processor.Models;
using Newtonsoft.Json;
using RestSharp;

namespace eSyncMate.Processor.Connections
{
    /// <summary>
    /// Task 00011 [P2-01]: calls to the Target seller orders API for ONE customer, with that customer's own connector.
    ///
    /// Before, two places (cancellations and the order-screen ASN re-send) called Target with an API key, seller token and
    /// seller id written in the code. Those belong to TAR6266P, so the calls for TAR6266PAH (Target SEI, its own seller
    /// account) went to the wrong seller. Now the connector of the customer's "Get Orders" route (route type 20) is used:
    /// its BaseUrl already holds ".../sellers/{seller id}/", and its headers (or OAuth, see RestConnector) authenticate.
    /// </summary>
    public static class TargetSellerApi
    {
        /// <summary>Connector of the customer's Target Get Orders route; null when the customer has no such route.</summary>
        public static ConnectorDataModel? GetConnector(string connectionString, string erpCustomerId)
        {
            RouteLookup.Found? l_Route = RouteLookup.Find(connectionString, erpCustomerId, (int)RouteTypesEnum.SCSGetOrders);

            if (l_Route == null || string.IsNullOrWhiteSpace(l_Route.SourceConnectorData))
                return null;

            ConnectorDataModel? l_Connector = ConnectorDataModel.Deserialize(l_Route.SourceConnectorData);

            if (l_Connector == null || string.IsNullOrWhiteSpace(l_Connector.BaseUrl) || !l_Connector.BaseUrl.Contains("/sellers/", StringComparison.OrdinalIgnoreCase))
                return null;

            if (string.IsNullOrWhiteSpace(l_Connector.CustomerID))
                l_Connector.CustomerID = erpCustomerId;

            return l_Connector;
        }

        /// <summary>GET orders/{orderNumber} - the order as Target has it.</summary>
        public static async Task<RestResponse> GetOrder(ConnectorDataModel connector, string orderNumber)
        {
            return await RestConnector.Execute(Request(connector, $"orders/{UrlValue.Escape(orderNumber)}", "GET"), string.Empty);
        }

        /// <summary>POST orders/{orderNumber}/bulk_fulfillments_create - send shipments (ASN).</summary>
        public static async Task<RestResponse> CreateFulfillments(ConnectorDataModel connector, string orderNumber, string body)
        {
            return await RestConnector.Execute(Request(connector, $"orders/{UrlValue.Escape(orderNumber)}/bulk_fulfillments_create", "POST"), body);
        }

        /// <summary>The order of a customer, or null when the customer has no Target connector or Target does not return it.</summary>
        public static SCSGetOrderResponseModel? FindOrder(string connectionString, string erpCustomerId, string orderNumber)
        {
            ConnectorDataModel? l_Connector = GetConnector(connectionString, erpCustomerId);

            if (l_Connector == null)
                return null;

            RestResponse l_Response = GetOrder(l_Connector, orderNumber).GetAwaiter().GetResult();

            if (!l_Response.IsSuccessful || string.IsNullOrWhiteSpace(l_Response.Content))
                return null;

            try
            {
                return JsonConvert.DeserializeObject<SCSGetOrderResponseModel>(l_Response.Content);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // a copy of the customer's connector for one call: same base URL, headers and auth, its own path and method
        private static ConnectorDataModel Request(ConnectorDataModel connector, string path, string method)
        {
            ConnectorDataModel l_Copy = JsonConvert.DeserializeObject<ConnectorDataModel>(JsonConvert.SerializeObject(connector))!;

            if (!l_Copy.BaseUrl.EndsWith("/"))
                l_Copy.BaseUrl += "/";

            l_Copy.Url = path;
            l_Copy.Method = method;
            l_Copy.BodyFormat = "Json";
            l_Copy.Parmeters = null;

            return l_Copy;
        }
    }
}
