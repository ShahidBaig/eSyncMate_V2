using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>Task 00011 [P4-02]: what a developer asks for - a customer of a marketplace, made from a template.</summary>
    public class ProvisioningRequest
    {
        [JsonProperty("templateKey")] public string TemplateKey { get; set; } = string.Empty;
        [JsonProperty("erpCustomerId")] public string ERPCustomerID { get; set; } = string.Empty;

        /// <summary>Customers.Name; empty = the ERP id (as for every customer today).</summary>
        [JsonProperty("customerName")] public string? CustomerName { get; set; }

        /// <summary>{{marketplaceLabel}}: the first part of every route, connector and flow name (e.g. "Knot Home Decor"). Must be unique.</summary>
        [JsonProperty("marketplaceLabel")] public string MarketplaceLabel { get; set; } = string.Empty;

        /// <summary>{{prefix}}; empty = the marketplace label.</summary>
        [JsonProperty("prefix")] public string? Prefix { get; set; }

        /// <summary>Customers.Marketplace (free text shown on the Customers screen); empty = the template's display name.</summary>
        [JsonProperty("marketplaceText")] public string? MarketplaceText { get; set; }

        /// <summary>Values of the template fields (secrets included; they are never written to the run log).</summary>
        [JsonProperty("values")] public Dictionary<string, string?> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("warehouses")] public List<ProvisioningWarehouse> Warehouses { get; set; } = new();

        /// <summary>Optional routes of the template to create too (required routes are always created).</summary>
        [JsonProperty("optionalRoutes")] public List<string> OptionalRoutes { get; set; } = new();

        /// <summary>Route / flow-detail schedule dates; empty = today 00:00 and five years later.</summary>
        /// <summary>
        /// Task 00011 [P4-04]: re-apply only - rows of the customer that were changed outside onboarding (Setup screens) get
        /// the template's values back. Without it such edits are only reported (plan warning) and left as they are.
        /// </summary>
        [JsonProperty("restoreChangedOutside")] public bool RestoreChangedOutside { get; set; }

        [JsonProperty("startDate")] public DateTime? StartDate { get; set; }
        [JsonProperty("endDate")] public DateTime? EndDate { get; set; }
    }

    public class ProvisioningWarehouse
    {
        /// <summary>ERP warehouse (SCSInventoryFeed must have a column ATS_&lt;WHSID&gt;).</summary>
        [JsonProperty("whsid")] public string WHSID { get; set; } = string.Empty;

        /// <summary>Ship node / location of the marketplace for that warehouse.</summary>
        [JsonProperty("target")] public string Target { get; set; } = string.Empty;
    }

    /// <summary>The result of a plan: every object with what would happen to it. Nothing is written by a plan.</summary>
    public class ProvisioningPlan
    {
        public const string Create = "Create", Update = "Update", NoChange = "No change", Conflict = "Conflict";

        /// <summary>Task 00011 [P4-05] adopt: the row exists already; it is recorded in the registry and NOT changed.</summary>
        public const string Matched = "Matched";

        /// <summary>Task 00011 [P7]: the non-secret field values the plan used (saved in the registry); never serialized.</summary>
        [JsonIgnore, System.Text.Json.Serialization.JsonIgnore] public Dictionary<string, string> FieldValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>True for an adopt plan (existing customer taken under its template).</summary>
        [JsonProperty("adopt")] public bool Adopt { get; set; }

        /// <summary>Adopt: rows of the customer the template does not have. Listed only; never changed or deleted.</summary>
        [JsonProperty("extra")] public List<string> Extra { get; set; } = new();

        [JsonProperty("templateKey")] public string TemplateKey { get; set; } = string.Empty;
        [JsonProperty("templateVersion")] public string TemplateVersion { get; set; } = string.Empty;
        [JsonProperty("erpCustomerId")] public string ERPCustomerID { get; set; } = string.Empty;

        /// <summary>Provisioned / Adopted when the customer is already in the registry, else empty.</summary>
        [JsonProperty("registered")] public string? Registered { get; set; }

        [JsonProperty("items")] public List<ProvisioningPlanItem> Items { get; set; } = new();

        /// <summary>Problems that stop the apply (wrong input, template not valid, ...).</summary>
        [JsonProperty("errors")] public List<string> Errors { get; set; } = new();

        /// <summary>Worth reading, does not stop the apply.</summary>
        [JsonProperty("warnings")] public List<string> Warnings { get; set; } = new();

        [JsonProperty("canApply")] public bool CanApply => Errors.Count == 0 && Items.All(i => i.Action != Conflict);

        [JsonProperty("summary")] public string Summary =>
            (Items.Any(i => i.Action == Matched) ? $"{Items.Count(i => i.Action == Matched)} {Matched}, " : string.Empty)
            + string.Join(", ", new[] { Create, Update, NoChange, Conflict }.Select(a => $"{Items.Count(i => i.Action == a)} {a}"))
            + (Extra.Count > 0 ? $", {Extra.Count} extra" : string.Empty)
            + (Errors.Count > 0 ? $", {Errors.Count} error(s)" : string.Empty);
    }

    public class ProvisioningPlanItem
    {
        /// <summary>customer, partnerGroup.SPARS, connector.&lt;id&gt;, route.&lt;id&gt;, flow.&lt;id&gt;, flowDetail.&lt;route id&gt;, shipNode.&lt;WHSID&gt;, setting.&lt;key&gt;</summary>
        [JsonProperty("itemKey")] public string ItemKey { get; set; } = string.Empty;
        [JsonProperty("objectType")] public string ObjectType { get; set; } = string.Empty;
        [JsonProperty("table")] public string Table { get; set; } = string.Empty;
        [JsonProperty("name")] public string Name { get; set; } = string.Empty;
        [JsonProperty("action")] public string Action { get; set; } = ProvisioningPlan.Create;

        /// <summary>Id of the existing row (Update, No change, Conflict).</summary>
        [JsonProperty("existingId")] public int? ExistingId { get; set; }

        [JsonProperty("reason")] public string? Reason { get; set; }

        /// <summary>
        /// Task 00011 [P4-04]: fields of the existing row that differ from the template although onboarding did not change
        /// them (edited on a Setup screen). Shown so a re-apply never overwrites such an edit unnoticed. Never secret values.
        /// </summary>
        [JsonProperty("changedOutside")] public List<string> ChangedOutside { get; set; } = new();

        /// <summary>What would be written, secrets shown as {{secret:&lt;field&gt;}}. Safe for the run log and the screen.</summary>
        [JsonProperty("display")] public JObject Display { get; set; } = new();

        /// <summary>SHA-256 of Display (secrets left out): stored in the registry, compared on the next plan.</summary>
        [JsonProperty("contentHash")] public string ContentHash { get; set; } = string.Empty;

        /// <summary>What would really be written, secrets included. NEVER serialised.</summary>
        [JsonIgnore, System.Text.Json.Serialization.JsonIgnore] public JObject Payload { get; set; } = new();   // both serializers: never sent
    }
}
