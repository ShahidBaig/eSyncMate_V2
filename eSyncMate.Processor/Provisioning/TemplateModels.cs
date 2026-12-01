using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P3-01]: a marketplace template - what one customer of a marketplace consists of (connectors, routes,
    /// flows, warehouse mapping, settings) and which values a developer has to enter for a new customer.
    /// One JSON file per marketplace in Provisioning/Templates; shared blocks (e.g. erp-common) are merged in by "include".
    ///
    /// Values may contain placeholders {{name}}:
    ///   built-in   {{erpCustomerId}} {{customerName}} {{prefix}} {{marketplaceLabel}}
    ///   fields     {{&lt;field key&gt;}}  (entered in the onboarding screen)
    ///   platform   {{platform.spars.baseUrl}} {{platform.spars.consumerKey}} {{platform.spars.consumerSecret}} {{platform.db}}
    ///              (copied from the platform connectors, never typed in)
    /// Runtime tokens of the route managers (@CUSTOMERID@, @ROUTETYPEID@, @USERNO@, @BATCHID@, ...) are left untouched.
    /// </summary>
    public class MarketplaceTemplate
    {
        [JsonProperty("key")] public string Key { get; set; } = string.Empty;
        [JsonProperty("version")] public string Version { get; set; } = string.Empty;
        [JsonProperty("marketplaceCode")] public string MarketplaceCode { get; set; } = string.Empty;
        [JsonProperty("displayName")] public string DisplayName { get; set; } = string.Empty;
        [JsonProperty("description")] public string Description { get; set; } = string.Empty;

        /// <summary>Keys of blocks whose connectors, routes and flows are merged in (by id; this template wins).</summary>
        [JsonProperty("include")] public List<string> Include { get; set; } = new();

        /// <summary>A block only (e.g. erp-common): merged into templates, never offered as a marketplace.</summary>
        [JsonProperty("isBlock")] public bool IsBlock { get; set; }

        [JsonProperty("fields")] public List<TemplateField> Fields { get; set; } = new();
        [JsonProperty("warehouses")] public TemplateWarehouses? Warehouses { get; set; }

        /// <summary>CustomerSettings rows (key -> value with placeholders), e.g. amazon.sellerId.</summary>
        [JsonProperty("customerSettings")] public Dictionary<string, string> CustomerSettings { get; set; } = new();

        [JsonProperty("connectors")] public List<TemplateConnector> Connectors { get; set; } = new();
        [JsonProperty("routes")] public List<TemplateRoute> Routes { get; set; } = new();
        [JsonProperty("flows")] public List<TemplateFlow> Flows { get; set; } = new();
        [JsonProperty("probes")] public List<TemplateProbe> Probes { get; set; } = new();

        /// <summary>
        /// Task 00011 [P3-03]: changes to routes that come from an included block, by route id - only the properties given
        /// (e.g. { "placeOrder": { "map": { "name": "Knot Order Transformation" } } }). Arrays are replaced, null removes a value.
        /// </summary>
        [JsonProperty("routeOverrides")] public Dictionary<string, JObject> RouteOverrides { get; set; } = new();

        /// <summary>
        /// Task 00011 [P3-04]: routes of an included block this marketplace does not use (e.g. fetchCancellations for a
        /// marketplace that cancels another way). Removed after the merge, with the block connectors no other route uses.
        /// </summary>
        [JsonProperty("excludeRoutes")] public List<string> ExcludeRoutes { get; set; } = new();

        [JsonProperty("options")] public JObject Options { get; set; } = new();

        /// <summary>File the template was read from (not part of the JSON).</summary>
        [JsonIgnore] public string SourceFile { get; set; } = string.Empty;
    }

    /// <summary>A value the developer enters for a new customer (onboarding screen, credentials step).</summary>
    public class TemplateField
    {
        public const string TypeText = "text", TypeUrl = "url", TypeSecret = "secret", TypeNumber = "number", TypeBool = "bool", TypeSelect = "select";
        public static readonly string[] Types = { TypeText, TypeUrl, TypeSecret, TypeNumber, TypeBool, TypeSelect };

        [JsonProperty("key")] public string Key { get; set; } = string.Empty;
        [JsonProperty("label")] public string Label { get; set; } = string.Empty;
        [JsonProperty("type")] public string Type { get; set; } = TypeText;
        [JsonProperty("required")] public bool Required { get; set; }
        [JsonProperty("default")] public string? Default { get; set; }
        [JsonProperty("help")] public string? Help { get; set; }
        [JsonProperty("pattern")] public string? Pattern { get; set; }
        [JsonProperty("options")] public List<string> Options { get; set; } = new();
    }

    /// <summary>Warehouse mapping of the marketplace (ERP WHSID -> ship node / location / Mirakl code).</summary>
    public class TemplateWarehouses
    {
        public static readonly string[] Tables = { "TargetPlusShipNodes", "WalmartShipNodes", "AmazonWarehouseMap" };

        [JsonProperty("table")] public string Table { get; set; } = string.Empty;
        [JsonProperty("targetLabel")] public string TargetLabel { get; set; } = string.Empty;
        [JsonProperty("pattern")] public string? Pattern { get; set; }
        [JsonProperty("min")] public int Min { get; set; }

        /// <summary>
        /// Task 00011 [P4-05]: warehouse ids that are valid without an ATS_&lt;id&gt; column (Amazon "DEFAULT": the default
        /// location, sent with quantity 0 or the total by setting - AmazonUploadWarehouseWiseInventoryRoute).
        /// </summary>
        [JsonProperty("specialIds")] public List<string> SpecialIds { get; set; } = new();

        /// <summary>WalmartShipNodes only: value of the APIName column.</summary>
        [JsonProperty("apiName")] public string? ApiName { get; set; }
    }

    public class TemplateConnector
    {
        /// <summary>Unique id in the template; item key "connector.&lt;id&gt;".</summary>
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("name")] public string Name { get; set; } = string.Empty;

        /// <summary>ConnectorTypes.Name, e.g. eSyncMate, SPARS, Shopify, Walmart.</summary>
        [JsonProperty("connectorType")] public string ConnectorType { get; set; } = string.Empty;

        /// <summary>Platform connector to copy the stored data from (e.g. platform.db, platform.spars) before "data" is applied.</summary>
        [JsonProperty("copyFrom")] public string? CopyFrom { get; set; }

        /// <summary>Becomes Connectors.Data (ConnectorDataModel JSON, encrypted when saved).</summary>
        [JsonProperty("data")] public JObject Data { get; set; } = new();

        [JsonProperty("module")] public string? Module { get; set; }
    }

    public class TemplateRoute
    {
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("name")] public string Name { get; set; } = string.Empty;

        /// <summary>RouteTypesEnum name, e.g. KnotGetOrders.</summary>
        [JsonProperty("routeType")] public string RouteType { get; set; } = string.Empty;

        [JsonProperty("source")] public TemplateRouteEnd Source { get; set; } = new();
        [JsonProperty("destination")] public TemplateRouteEnd Destination { get; set; } = new();

        /// <summary>customer-eSyncMate or customer-SPARS.</summary>
        [JsonProperty("partnerGroup")] public string PartnerGroup { get; set; } = string.Empty;

        [JsonProperty("map")] public TemplateMap? Map { get; set; }
        [JsonProperty("group")] public string Group { get; set; } = string.Empty;
        [JsonProperty("schedule")] public TemplateSchedule Schedule { get; set; } = new();

        /// <summary>Module of the onboarding screen (inventory, orders, asn, cancellations, prices, products).</summary>
        [JsonProperty("module")] public string Module { get; set; } = string.Empty;

        /// <summary>Optional routes are offered unticked; the rest of the module is always created.</summary>
        [JsonProperty("optional")] public bool Optional { get; set; }
    }

    public class TemplateRouteEnd
    {
        public const string PartyCustomer = "customer", PartyESyncMate = "eSyncMate", PartySpars = "SPARS";
        public static readonly string[] Parties = { PartyCustomer, PartyESyncMate, PartySpars };

        [JsonProperty("party")] public string Party { get; set; } = string.Empty;
        [JsonProperty("connector")] public string Connector { get; set; } = string.Empty;
    }

    public class TemplateMap
    {
        /// <summary>reuse = the marketplace map (Maps.Name), copy = a copy per customer named "{{prefix}} - Order Transformation".</summary>
        [JsonProperty("mode")] public string Mode { get; set; } = "reuse";
        [JsonProperty("name")] public string Name { get; set; } = string.Empty;
        [JsonProperty("allowCustomerOverride")] public bool AllowCustomerOverride { get; set; }
    }

    public class TemplateSchedule
    {
        public static readonly string[] Frequencies = { "Minutely", "Hourly", "Daily", "Weekly", "Monthly" };

        [JsonProperty("frequency")] public string Frequency { get; set; } = string.Empty;
        [JsonProperty("repeat")] public int Repeat { get; set; }
        [JsonProperty("executionTime")] public string? ExecutionTime { get; set; }
        [JsonProperty("weekDays")] public string? WeekDays { get; set; }
        [JsonProperty("onDay")] public string? OnDay { get; set; }
    }

    public class TemplateFlow
    {
        [JsonProperty("id")] public string Id { get; set; } = string.Empty;
        [JsonProperty("title")] public string Title { get; set; } = string.Empty;
        [JsonProperty("description")] public string Description { get; set; } = string.Empty;
        [JsonProperty("routes")] public List<string> Routes { get; set; } = new();
    }

    /// <summary>Connection check run after creation (onboarding customer page).</summary>
    public class TemplateProbe
    {
        public static readonly string[] Kinds = { "miraklAccount", "walmartToken", "amazonLwa", "shopifyShop", "targetSeller", "sparsInventory", "sql" };

        [JsonProperty("connector")] public string Connector { get; set; } = string.Empty;
        [JsonProperty("kind")] public string Kind { get; set; } = string.Empty;
    }
}
