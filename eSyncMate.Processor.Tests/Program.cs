using Microsoft.Extensions.Configuration;
using eSyncMate.Processor.Connections;
using eSyncMate.Processor.Models;
using RestSharp;
using Parameter = eSyncMate.Processor.Models.Parameter;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Web;

// Task 00011: console test runner. Each test prints PASS / FAIL; the exit code is the number of failures.
// A local fake server stands in for Amazon, so no real marketplace is called.

int failures = 0;

void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(string.IsNullOrEmpty(detail) ? "" : "  -> " + detail)}");

    if (!ok)
        failures++;
}

// Task 00011 [P4-04]: "connector-check <id> [<expected secret>]" = how a connector is stored (dev database). Prints names and states, never a value of a secret.
if (args.Length > 1 && args[0].Equals("connector-check", StringComparison.OrdinalIgnoreCase))
{
    using var l_Connection = new System.Data.SqlClient.SqlConnection(Golden.DevConnection());
    using var l_Command = new System.Data.SqlClient.SqlCommand("SELECT Name, Data, ModifiedDate FROM dbo.Connectors WHERE Id = @id", l_Connection);
    l_Command.Parameters.AddWithValue("@id", int.Parse(args[1]));
    l_Connection.Open();
    using var l_Reader = l_Command.ExecuteReader();
    if (!l_Reader.Read()) { Console.WriteLine("no connector " + args[1]); return 1; }
    string l_Stored = Convert.ToString(l_Reader["Data"]) ?? "";
    var l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(l_Stored, CommonUtils.EncryptionKey) ?? "{}");
    string l_Expected = args.Length > 2 ? args[2] : "";
    string State(string? value) => string.IsNullOrEmpty(value) ? "EMPTY" : (l_Expected.Length > 0 && value == l_Expected ? "= expected value" : $"set ({value.Length} characters)");
    Console.WriteLine($"connector {args[1]} \"{l_Reader["Name"]}\" modified {l_Reader["ModifiedDate"]}");
    Console.WriteLine($"  stored encrypted (ENC:): {l_Stored.StartsWith("ENC:")}");
    foreach (string l_Plain in new[] { "ConnectivityType", "AuthType", "BaseUrl", "Url", "Method", "BodyFormat", "CustomerID" })
        Console.WriteLine($"  {l_Plain} = {(string?)l_Data.GetValue(l_Plain, StringComparison.OrdinalIgnoreCase)}");
    foreach (string l_Secret in new[] { "ConsumerKey", "ConsumerSecret", "Token", "Password" })
        if (l_Data.GetValue(l_Secret, StringComparison.OrdinalIgnoreCase) != null) Console.WriteLine($"  {l_Secret}: {State((string?)l_Data.GetValue(l_Secret, StringComparison.OrdinalIgnoreCase))}");
    foreach (var l_Header in (l_Data.GetValue("Headers", StringComparison.OrdinalIgnoreCase) as Newtonsoft.Json.Linq.JArray)?.OfType<Newtonsoft.Json.Linq.JObject>() ?? Enumerable.Empty<Newtonsoft.Json.Linq.JObject>())
        Console.WriteLine($"  header {(string?)l_Header.GetValue("Name", StringComparison.OrdinalIgnoreCase)}: {State((string?)l_Header.GetValue("Value", StringComparison.OrdinalIgnoreCase))}");
    return 0;
}

// Task 00011 [P4-05]: "adopt-plan <ERPCustomerID> <templateKey> <label> [detail]" = adopt plan of an existing customer (dev, reads only)
if (args.Length > 3 && args[0].Equals("adopt-plan", StringComparison.OrdinalIgnoreCase))
{
    var l_AdoptPlan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(Golden.DevConnection(), CommonUtils.EncryptionKey)
        .Plan(new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = args[2], ERPCustomerID = args[1], MarketplaceLabel = args[3] }, adopt: true);
    Console.WriteLine($"ADOPT {args[1]} as {args[2]}: {l_AdoptPlan.Summary} {(l_AdoptPlan.CanApply ? "(can adopt)" : "(cannot adopt)")}");
    bool l_Detail = args.Length > 4;
    foreach (var l_Item in l_AdoptPlan.Items.Where(i => l_Detail || i.Action != "Matched"))
        Console.WriteLine($"  {l_Item.Action,-8} {l_Item.ItemKey,-40} {l_Item.ExistingId,6} {l_Item.Name} | {l_Item.Reason}{(l_Item.ChangedOutside.Count > 0 ? " | differs: " + string.Join(", ", l_Item.ChangedOutside) : "")}");
    foreach (string l_Extra in l_AdoptPlan.Extra) Console.WriteLine("  EXTRA   " + l_Extra);
    foreach (string l_Error in l_AdoptPlan.Errors) Console.WriteLine("  ERROR   " + l_Error);
    return 0;
}

// Task 00011 [P6]: "adopt-rehearsal adopt|revert" = Stage 7 on the dev copy. adopt: every live customer in the plan's order is
// adopted; its existing rows (routes, connectors, flows, flow rows, partner groups, ship nodes, settings) must be byte-identical
// afterwards, and a re-apply plan must show No change. revert: OB_10 for each, then the same rows must still be identical.
if (args.Length > 1 && args[0].Equals("adopt-rehearsal", StringComparison.OrdinalIgnoreCase))
{
    string l_Cs = Golden.DevConnection();
    string l_Snapshots = Path.Combine(Golden.TaskFolder(), "..", "..", "..", "eSyncMate.Processor.Tests", "bin", "adopt-rehearsal");
    Directory.CreateDirectory(l_Snapshots);
    (string Erp, string Template)[] l_Order = { ("WKE1000", "shopify"), ("KNO8068", "knot"), ("LOW2221MP", "lowes"), ("MAC0149M", "macys"), ("MIC1300MP", "michaels"),
        ("WAL4001MP", "walmart"), ("WAL4001MPCA", "walmart"), ("AMA1005", "amazon"), ("AMA1006", "amazon"), ("TAR6266P", "target"), ("TAR6266PAH", "target") };

    string Scalar(string sql, string erp)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_Cs);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection) { CommandTimeout = 300 };
        l_Command.Parameters.AddWithValue("@erp", erp);
        l_Connection.Open();
        // FOR JSON comes back split over several rows of ~2000 characters: join them all
        var l_Text = new System.Text.StringBuilder();
        using (var l_Reader = l_Command.ExecuteReader()) while (l_Reader.Read()) l_Text.Append(Convert.ToString(l_Reader[0]));
        return l_Text.ToString();
    }

    // every row of the customer as JSON (ids fixed at the first snapshot, so new rows do not count)
    string Snapshot(string erp) => Scalar(@"SELECT
          (SELECT * FROM dbo.Routes WHERE CustomerName = @erp ORDER BY Id FOR JSON PATH) AS Routes,
          (SELECT * FROM dbo.Connectors WHERE Id IN (SELECT SourceConnectorId FROM dbo.Routes WHERE CustomerName = @erp UNION SELECT DestinationConnectorId FROM dbo.Routes WHERE CustomerName = @erp) ORDER BY Id FOR JSON PATH) AS Connectors,
          (SELECT * FROM dbo.Flows WHERE CustomerID = @erp ORDER BY Id FOR JSON PATH) AS Flows,
          (SELECT FD.* FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp ORDER BY FD.Id FOR JSON PATH) AS FlowDetails,
          (SELECT G.* FROM dbo.PartnerGroups G JOIN dbo.Customers C ON C.Id IN (G.SourcePartyId, G.DestinationPartyId) WHERE C.ERPCustomerID = @erp ORDER BY G.Id FOR JSON PATH) AS PartnerGroups,
          (SELECT * FROM dbo.Customers WHERE ERPCustomerID = @erp FOR JSON PATH) AS Customer,
          (SELECT * FROM dbo.CustomerSettings WHERE CustomerID = @erp ORDER BY Id FOR JSON PATH) AS Settings,
          (SELECT * FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp ORDER BY ID FOR JSON PATH) AS TargetNodes,
          (SELECT * FROM dbo.WalmartShipNodes WHERE CustomerID = @erp ORDER BY ID FOR JSON PATH) AS WalmartNodes
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", erp);

    // the same rows as the snapshot (rows the adopt added are left out)
    string Restrict(string now, string before)
    {
        var l_Now = Newtonsoft.Json.Linq.JObject.Parse(now); var l_Before = Newtonsoft.Json.Linq.JObject.Parse(before);
        foreach (var l_Property in l_Now.Properties().ToList())
        {
            if (l_Property.Value is not Newtonsoft.Json.Linq.JArray l_Rows) continue;
            var l_Ids = (l_Before[l_Property.Name] as Newtonsoft.Json.Linq.JArray ?? new()).Select(r => (string?)(r["Id"] ?? r["ID"])).ToHashSet();
            l_Property.Value = new Newtonsoft.Json.Linq.JArray(l_Rows.Where(r => l_Ids.Contains((string?)(r["Id"] ?? r["ID"]))));
        }
        foreach (var l_Property in l_Before.Properties()) if (l_Now[l_Property.Name] == null) l_Now[l_Property.Name] = new Newtonsoft.Json.Linq.JArray();
        // FOR JSON leaves out an empty table: a table the customer had no rows in stays left out
        foreach (var l_Property in l_Now.Properties().ToList()) if (l_Before[l_Property.Name] == null && l_Property.Value is Newtonsoft.Json.Linq.JArray { Count: 0 }) l_Property.Remove();
        return l_Now.ToString(Newtonsoft.Json.Formatting.None);
    }
    string Normal(string json) => Newtonsoft.Json.Linq.JObject.Parse(json).ToString(Newtonsoft.Json.Formatting.None);

    int l_Failures = 0;
    void Line(bool ok, string text) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + text); if (!ok) l_Failures++; }

    if (args[1].Equals("snapshot", StringComparison.OrdinalIgnoreCase) && args.Length > 3)
    {
        File.WriteAllText(args[3], Snapshot(args[2]));   // one customer's rows as JSON, for a manual compare
        return 0;
    }

    if (args[1].Equals("adopt", StringComparison.OrdinalIgnoreCase))
    {
        foreach (var (l_Erp, l_Key) in l_Order)
        {
            string l_Label = Scalar(@"SELECT TOP 1 LEFT(Name, CHARINDEX(' - ', Name) - 1) FROM dbo.Routes WHERE CustomerName = @erp AND Name LIKE '% - %' AND ISNULL(Status, '') <> 'DELETED'
                                      GROUP BY LEFT(Name, CHARINDEX(' - ', Name) - 1) ORDER BY COUNT(*) DESC", l_Erp);
            string l_Before = Snapshot(l_Erp);
            File.WriteAllText(Path.Combine(l_Snapshots, l_Erp + ".json"), l_Before);
            var l_Request = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = l_Key, ERPCustomerID = l_Erp, MarketplaceLabel = l_Label };
            var l_Result = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_Cs, CommonUtils.EncryptionKey).Adopt(l_Request, 1);
            Line(l_Result.Success, $"{l_Erp,-12} adopt as {l_Key} '{l_Label}': {l_Result.Message}");
            if (!l_Result.Success) continue;
            string l_After = Restrict(Snapshot(l_Erp), l_Before);
            Line(l_After == Normal(l_Before), $"{l_Erp,-12} every existing row byte-identical after the adopt");
            var l_Re = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_Cs, CommonUtils.EncryptionKey).Plan(new() { TemplateKey = l_Key, ERPCustomerID = l_Erp, MarketplaceLabel = l_Label });
            Line(l_Re.CanApply && l_Re.Items.All(i => i.Action == "No change"), $"{l_Erp,-12} re-apply plan: {l_Re.Summary}"
                + string.Concat(l_Re.Items.Where(i => i.Action != "No change").Select(i => $" | {i.ItemKey} {i.Action} {i.Reason}")) + string.Concat(l_Re.Errors.Select(e => " | ERROR " + e)));
            Line(Scalar("SELECT Mode FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp", l_Erp) == "Adopted"
                 && Scalar("SELECT COUNT(*) FROM dbo.ProvisionedObjects O JOIN dbo.ProvisionedCustomers P ON P.Id = O.ProvisionedCustomerId WHERE P.ERPCustomerID = @erp", l_Erp) == l_Result.Plan.Items.Count.ToString(),
                 $"{l_Erp,-12} registry: Adopted, {l_Result.Plan.Items.Count} objects");
        }
    }
    else
    {
        string l_Script = File.ReadAllText(Path.Combine(Golden.TaskFolder(), "OB_10_Adopt_Revert.sql"));
        foreach (var (l_Erp, _) in l_Order)
        {
            var l_Messages = new System.Text.StringBuilder();
            using (var l_Connection = new System.Data.SqlClient.SqlConnection(l_Cs))
            {
                l_Connection.InfoMessage += (_, e) => l_Messages.Append(e.Message).Append(' ');
                l_Connection.Open();
                using var l_Command = new System.Data.SqlClient.SqlCommand(l_Script.Replace("DECLARE @ERPCustomerID VARCHAR(50) = '';", $"DECLARE @ERPCustomerID VARCHAR(50) = '{l_Erp}';")
                                                                                  .Replace("DECLARE @Apply         BIT         = 0;", "DECLARE @Apply         BIT         = 1;"), l_Connection);
                using var l_Reader = l_Command.ExecuteReader();
                do { while (l_Reader.Read()) { } } while (l_Reader.NextResult());
            }
            Line(l_Messages.ToString().Contains("REVERTED"), $"{l_Erp,-12} OB_10: {l_Messages.ToString().Trim()}");
            string l_File = Path.Combine(l_Snapshots, l_Erp + ".json");
            if (File.Exists(l_File))
                Line(Normal(Snapshot(l_Erp)) == Normal(File.ReadAllText(l_File)), $"{l_Erp,-12} all rows exactly as before the adopt (nothing left, nothing missing)");
        }
    }

    Console.WriteLine(l_Failures == 0 ? "REHEARSAL OK" : $"{l_Failures} FAILED");
    return l_Failures == 0 ? 0 : 1;
}

// Task 00011: "safe-point <ERP>" = every REST connector the onboarding registry holds for this DEV customer points at
// http://localhost:59999/ (nothing listens there): checks, test runs and activated routes can never reach SPARS or a marketplace
// (dev holds copies of production keys). Only customers whose ERP id starts with ZZ.
if (args.Length > 1 && args[0].Equals("safe-point", StringComparison.OrdinalIgnoreCase))
{
    string l_Erp = args[1].Trim().ToUpperInvariant();
    if (!l_Erp.StartsWith("ZZ")) { Console.WriteLine("REFUSED: safe-point is for ZZ test customers only."); return 2; }
    using var l_Cs = new System.Data.SqlClient.SqlConnection(Golden.DevConnection());
    l_Cs.Open();
    var l_Ids = new List<int>();
    using (var l_List = new System.Data.SqlClient.SqlCommand(@"SELECT O.ObjectId FROM dbo.ProvisionedObjects O JOIN dbo.ProvisionedCustomers P ON P.Id = O.ProvisionedCustomerId
                                                              WHERE P.ERPCustomerID = @erp AND O.ObjectTable = 'Connectors'", l_Cs))
    {
        l_List.Parameters.AddWithValue("@erp", l_Erp);
        using var l_Reader = l_List.ExecuteReader();
        while (l_Reader.Read()) l_Ids.Add(l_Reader.GetInt32(0));
    }
    int l_Pointed = 0;
    foreach (int l_Id in l_Ids)
    {
        string l_Stored = Convert.ToString(new System.Data.SqlClient.SqlCommand($"SELECT Data FROM dbo.Connectors WHERE Id = {l_Id}", l_Cs).ExecuteScalar()) ?? "";
        var l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(l_Stored, CommonUtils.EncryptionKey) ?? "{}");
        if ((string?)l_Data["ConnectivityType"] != "Rest") continue;
        l_Data["BaseUrl"] = "http://localhost:59999/";
        using var l_Write = new System.Data.SqlClient.SqlCommand("UPDATE dbo.Connectors SET Data = @d WHERE Id = @id", l_Cs);
        l_Write.Parameters.AddWithValue("@d", eSyncMate.Processor.Helpers.EncryptionHelper.EncryptConnectorData(l_Data.ToString(Newtonsoft.Json.Formatting.None), CommonUtils.EncryptionKey));
        l_Write.Parameters.AddWithValue("@id", l_Id);
        l_Write.ExecuteNonQuery();
        l_Pointed++;
    }
    Console.WriteLine($"SAFE: {l_Pointed} of {l_Ids.Count} connectors of {l_Erp} are REST and now point at http://localhost:59999/");
    return 0;
}

// Task 00011 [P6]: "reapply-plan <ERP> <template> <label>" = what a re-apply of a customer under onboarding would do (read only)
if (args.Length > 3 && args[0].Equals("reapply-plan", StringComparison.OrdinalIgnoreCase))
{
    var l_RePlan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(Golden.DevConnection(), CommonUtils.EncryptionKey)
        .Plan(new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = args[2], ERPCustomerID = args[1], MarketplaceLabel = args[3] });
    Console.WriteLine($"REAPPLY {args[1]}: {l_RePlan.Summary}");
    foreach (var l_Item in l_RePlan.Items.Where(i => i.Action != "No change"))
        Console.WriteLine($"  {l_Item.Action,-9} {l_Item.ItemKey,-40} {l_Item.ExistingId,6} {l_Item.Reason}");
    foreach (string l_Error in l_RePlan.Errors) Console.WriteLine("  ERROR   " + l_Error);
    foreach (string l_Warning in l_RePlan.Warnings.Where(w => !w.Contains("Onboarding.Platform"))) Console.WriteLine("  WARNING " + l_Warning);
    return 0;
}

// Task 00011 [P4-04]: "plan-demo" = plan of the demo customer ZZDEMO01 without secrets (as a re-apply would see it)
if (args.Length > 0 && args[0].Equals("plan-demo", StringComparison.OrdinalIgnoreCase))
{
    var l_DemoPlan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(Golden.DevConnection(), CommonUtils.EncryptionKey).Plan(new eSyncMate.Processor.Provisioning.ProvisioningRequest
        { TemplateKey = "knot", ERPCustomerID = "ZZDEMO01", MarketplaceLabel = "ZZ Demo Knot 01", Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } } });
    Console.WriteLine("PLAN " + l_DemoPlan.Summary + (l_DemoPlan.CanApply ? " (can apply)" : " (cannot apply)"));
    foreach (var l_Item in l_DemoPlan.Items.Where(i => i.Action != "No change" || i.ChangedOutside.Count > 0))
        Console.WriteLine($"  {l_Item.Action,-9} {l_Item.ItemKey} {l_Item.ExistingId} {l_Item.Reason} {(l_Item.ChangedOutside.Count > 0 ? "| changed outside: " + string.Join(", ", l_Item.ChangedOutside) : "")}");
    foreach (string l_Warning in l_DemoPlan.Warnings.Where(w => !w.Contains("Onboarding.Platform"))) Console.WriteLine("  WARNING " + l_Warning);
    foreach (string l_Error in l_DemoPlan.Errors) Console.WriteLine("  ERROR " + l_Error);
    return 0;
}

// Task 00011 [P4-04]: "demo create" / "demo remove" = Knot test customer ZZDEMO01 on the dev database, to look at in the browser
if (args.Length > 1 && args[0].Equals("demo", StringComparison.OrdinalIgnoreCase))
{
    string l_Dev = Golden.DevConnection();
    if (args[1].Equals("restore", StringComparison.OrdinalIgnoreCase))
    {
        var l_Restore = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_Dev, CommonUtils.EncryptionKey).ReApply(new eSyncMate.Processor.Provisioning.ProvisioningRequest
        {
            TemplateKey = "knot", ERPCustomerID = "ZZDEMO01", MarketplaceLabel = "ZZ Demo Knot 01", RestoreChangedOutside = true,
            Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } }
        }, 1);
        Console.WriteLine(l_Restore.Message);
        foreach (var l_Item in l_Restore.Plan.Items.Where(i => i.Action == "Update")) Console.WriteLine($"  Update {l_Item.ItemKey} {l_Item.ExistingId}: {l_Item.Reason}");
        return l_Restore.Success ? 0 : 1;
    }
    if (args[1].Equals("create", StringComparison.OrdinalIgnoreCase))
    {
        var l_Demo = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_Dev, CommonUtils.EncryptionKey).Apply(new eSyncMate.Processor.Provisioning.ProvisioningRequest
        {
            TemplateKey = "knot", ERPCustomerID = "ZZDEMO01", MarketplaceLabel = "ZZ Demo Knot 01",
            // the marketplace url points at localhost from the start: stored in the registry, so a re-apply / key change keeps it there
            Values = new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = "zz-demo-not-a-real-key-0000000000", ["baseUrl"] = "http://localhost:59999/" },
            Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } }
        }, 1);
        Console.WriteLine(l_Demo.Message);
        foreach (var l_Object in l_Demo.Objects.Where(o => o.Key.StartsWith("route.") || o.Key == "customer")) Console.WriteLine($"  {l_Object.Key} = {l_Object.Value}");

        // SAFE DEMO: every REST connector of the demo customer points at localhost:59999 (nothing listens there), so a check,
        // a test run or an activated route of the demo can never reach SPARS or a marketplace (the dev keys are production copies)
        int l_Pointed = 0;
        foreach (int l_ConnectorId in l_Demo.Objects.Where(o => o.Key.StartsWith("connector.")).Select(o => o.Value))
        {
            using var l_Read = new System.Data.SqlClient.SqlConnection(l_Dev);
            l_Read.Open();
            string l_Stored = Convert.ToString(new System.Data.SqlClient.SqlCommand($"SELECT Data FROM dbo.Connectors WHERE Id = {l_ConnectorId}", l_Read).ExecuteScalar()) ?? "";
            var l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(l_Stored, CommonUtils.EncryptionKey) ?? "{}");
            if ((string?)l_Data["ConnectivityType"] != "Rest") continue;
            l_Data["BaseUrl"] = "http://localhost:59999/";
            using var l_Write = new System.Data.SqlClient.SqlCommand("UPDATE dbo.Connectors SET Data = @d WHERE Id = @id", l_Read);
            l_Write.Parameters.AddWithValue("@d", eSyncMate.Processor.Helpers.EncryptionHelper.EncryptConnectorData(l_Data.ToString(Newtonsoft.Json.Formatting.None), CommonUtils.EncryptionKey));
            l_Write.Parameters.AddWithValue("@id", l_ConnectorId);
            l_Write.ExecuteNonQuery();
            l_Pointed++;
        }
        Console.WriteLine($"  SAFE: {l_Pointed} REST connectors of the demo point at http://localhost:59999/ (nothing outside is ever called)");
        return l_Demo.Success ? 0 : 1;
    }
    using var l_Connection = new System.Data.SqlClient.SqlConnection(l_Dev);
    using var l_Command = new System.Data.SqlClient.SqlCommand(@"
        DECLARE @erp VARCHAR(50) = 'ZZDEMO01'; DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
        -- what a test run / activation of the demo leaves behind
        DELETE FROM dbo.RouteLog WHERE RouteId IN (SELECT Id FROM dbo.Routes WHERE CustomerName = @erp);
        DELETE FROM dbo.RouteData WHERE RouteId IN (SELECT Id FROM dbo.Routes WHERE CustomerName = @erp);
        DELETE FROM dbo.Notifications WHERE RouteId IN (SELECT Id FROM dbo.Routes WHERE CustomerName = @erp);
        DELETE FROM dbo.FlowHistory WHERE FlowId IN (SELECT Id FROM dbo.Flows WHERE CustomerID = @erp);
        DELETE FROM dbo.InventoryBatchWiseFeedDetail WHERE CustomerID = @erp; DELETE FROM dbo.InventoryBatchWise WHERE CustomerID = @erp;
        DELETE FROM dbo.SCSInventoryFeed WHERE CustomerID = @erp;
        DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
        DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
        DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp; DELETE FROM dbo.Routes WHERE CustomerName = @erp;
        DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
        DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
        DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
        DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;
        SELECT (SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp) + (SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp);", l_Connection);
    l_Connection.Open();
    Console.WriteLine("ZZDEMO01 removed; rows left: " + l_Command.ExecuteScalar());
    return 0;
}

// Task 00011 [P3-02]: "extract <ERPCustomerID> <templateKey> [outFile]" = draft a template from a customer on the dev database
if (args.Length > 0 && args[0].Equals("extract", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length < 3) { Console.WriteLine("usage: extract <ERPCustomerID> <templateKey> [outFile]"); return 2; }

    var l_Draft = eSyncMate.Processor.Provisioning.TemplateExtractor.Extract(Golden.DevConnection(), CommonUtils.EncryptionKey, args[1], args[2]);
    string l_Out = args.Length > 3 ? args[3] : Path.Combine(Golden.TaskFolder(), "drafts", args[2] + ".draft.json");

    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(l_Out))!);
    File.WriteAllText(l_Out, l_Draft.Json);

    Console.WriteLine($"Draft written: {Path.GetFullPath(l_Out)}");
    Console.WriteLine($"  {l_Draft.Template.Connectors.Count} connectors, {l_Draft.Template.Routes.Count} routes, {l_Draft.Template.Flows.Count} flows, {l_Draft.Template.Fields.Count} fields");
    foreach (string l_Note in l_Draft.Notes) Console.WriteLine("  NOTE  " + l_Note);
    foreach (string l_Problem in eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Draft.Template, Golden.DevConnection())) Console.WriteLine("  CHECK " + l_Problem);
    return 0;
}

// Task 00011 [P4-03]: "only <name> [<name> ...]" runs only the test groups whose name starts with one of the names (e.g. only Apply)
string[] l_OnlyGroups = args.Length > 1 && args[0].Equals("only", StringComparison.OrdinalIgnoreCase) ? args.Skip(1).ToArray() : Array.Empty<string>();
bool RunGroup(string name) => l_OnlyGroups.Length == 0 || l_OnlyGroups.Any(o => name.StartsWith(o, StringComparison.OrdinalIgnoreCase));

// Task 00011 [P0-04]: "golden capture" / "golden compare" = baseline of the procedures on the dev database (mock orders, rolled back)
if (args.Length > 0 && args[0].Equals("golden", StringComparison.OrdinalIgnoreCase))
{
    Golden.ShowAll = args.Contains("all", StringComparer.OrdinalIgnoreCase);
    Golden.Legacy = args.Contains("legacy", StringComparer.OrdinalIgnoreCase);
    return Golden.Run(args.Length > 1 ? args[1] : "");
}

if (RunGroup("AmazonTokenTests")) await AmazonTokenTests();
if (RunGroup("MarketplaceTests")) MarketplaceTests();
if (RunGroup("FeedTableTests")) FeedTableTests();
if (RunGroup("FieldMappingTests")) FieldMappingTests();
if (RunGroup("SettingsAndPriceRuleTests")) SettingsAndPriceRuleTests();
if (RunGroup("TargetSellerTests")) await TargetSellerTests();
if (RunGroup("RouteLookupTests")) RouteLookupTests();
if (RunGroup("TestRunTests")) TestRunTests();
if (RunGroup("SmallFixTests")) SmallFixTests();
if (RunGroup("TemplateTests")) TemplateTests();
if (RunGroup("ExtractorTests")) ExtractorTests();
if (RunGroup("ErpCommonTests")) ErpCommonTests();
if (RunGroup("MarketplaceTemplateTests")) MarketplaceTemplateTests();
if (RunGroup("RegistryTests")) RegistryTests();
if (RunGroup("PlannerTests")) PlannerTests();
if (RunGroup("ApplyTests")) ApplyTests();
if (RunGroup("ReApplyTests")) ReApplyTests();
if (RunGroup("AdoptTests")) AdoptTests();
if (RunGroup("CheckTests")) await CheckTests();
if (RunGroup("DeveloperTests")) await DeveloperTests();
if (RunGroup("OnboardingApiTests")) await OnboardingApiTests();
if (RunGroup("CustomerPageTests")) CustomerPageTests();
if (RunGroup("AdoptLiveTests")) AdoptLiveTests();
if (RunGroup("RemoveProvisionedTests")) RemoveProvisionedTests();
if (RunGroup("ReleaseFolderTests")) ReleaseFolderTests();
if (RunGroup("AmazonApiErrorTests")) await AmazonApiErrorTests();

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");

return failures;

// ── Task 00006: an Amazon call that fails keeps Amazon's answer (the upload routes used to log only "400") ──
async Task AmazonApiErrorTests()
{
    Console.WriteLine();
    Console.WriteLine("== [00006] AmazonApiException keeps Amazon's answer ==");

    const string l_AmazonBody = "{\"errors\":[{\"code\":\"InvalidInput\",\"message\":\"merchantId\"}]}";

    using HttpResponseMessage l_Ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
    bool l_OkPassed = true;
    try { await eSyncMate.Processor.Managers.AmazonApiException.EnsureSuccess(l_Ok, "createFeedDocument"); }
    catch (Exception) { l_OkPassed = false; }
    Check("200 does not throw", l_OkPassed);

    using HttpResponseMessage l_Bad = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(l_AmazonBody) };
    Exception? l_Caught = null;
    try { await eSyncMate.Processor.Managers.AmazonApiException.EnsureSuccess(l_Bad, "createFeedDocument"); }
    catch (Exception ex) { l_Caught = ex; }

    Check("400 throws AmazonApiException", l_Caught is eSyncMate.Processor.Managers.AmazonApiException, l_Caught?.GetType().Name ?? "no exception");
    Check("message names the step and status", l_Caught?.Message == "Amazon createFeedDocument failed: HTTP 400", l_Caught?.Message ?? "");
    Check("details = Amazon's answer", eSyncMate.Processor.Managers.AmazonApiException.DetailsOf(l_Caught!, "fallback") == l_AmazonBody);
    Check("other exceptions keep the fallback", eSyncMate.Processor.Managers.AmazonApiException.DetailsOf(new Exception("x"), "fallback") == "fallback");

    using HttpResponseMessage l_Long = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(new string('x', 5000)) };
    try { await eSyncMate.Processor.Managers.AmazonApiException.EnsureSuccess(l_Long, "createFeed (submit)"); }
    catch (eSyncMate.Processor.Managers.AmazonApiException ex) { Check("long answer cut to 2000 characters", ex.ResponseBody.Length == 2000, ex.ResponseBody.Length.ToString()); }
}

// ── Task 00011 [P1-01]: marketplace code of a customer decides its warehouse mapping table (dev database, read only) ──
void MarketplaceTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P1-01] Marketplaces table and Customers.MarketplaceCode ==");

    string l_Connection;

    try { l_Connection = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    (string Customer, string? Code, string? Table)[] l_Expected =
    {
        ("AMA1005", "AMAZON", "TargetPlusShipNodes"), ("AMA1006", "AMAZON", "TargetPlusShipNodes"),
        ("WAL4001MP", "WALMART", "WalmartShipNodes"), ("WAL4001MPCA", "WALMART", "WalmartShipNodes"),
        ("TAR6266PAH", "TARGETPLUS", "TargetPlusShipNodes"), ("LOW2221MP", "LOWES", "TargetPlusShipNodes"),
        ("KNO8068", "KNOT", "TargetPlusShipNodes"), ("MAC0149M", "MACYS", "TargetPlusShipNodes"),
        ("MIC1300MP", "MICHAELS", "TargetPlusShipNodes"), ("WKE1000", "SHOPIFY", "TargetPlusShipNodes"),
        ("eSyncMate", null, null), ("NO-SUCH-CUSTOMER", null, null)
    };

    foreach (var l_Item in l_Expected)
    {
        string? l_Code = eSyncMate.DB.Entities.Marketplaces.GetCode(l_Connection, l_Item.Customer);
        string? l_Table = eSyncMate.DB.Entities.Marketplaces.GetShipNodeTable(l_Connection, l_Item.Customer);

        Check($"{l_Item.Customer}: code {l_Item.Code ?? "(none)"}, table {l_Item.Table ?? "(former rule)"}", l_Code == l_Item.Code && l_Table == l_Item.Table, $"got {l_Code ?? "null"} / {l_Table ?? "null"}");
    }

    Check("customer id with a quote is handled as a value, not as SQL", eSyncMate.DB.Entities.Marketplaces.GetShipNodeTable(l_Connection, "x' OR '1'='1") == null);
}

// ── Task 00011 [P1-03]: tables of a new customer, feed view and cleanup list (dev database, everything rolled back) ──
void FeedTableTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P1-03] Sp_EnsureCustomerFeedTables, feed view, cleanup list ==");

    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    using System.Data.SqlClient.SqlConnection l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);

    l_Connection.Open();

    object? Scalar(System.Data.SqlClient.SqlTransaction? transaction, string sql)
    {
        using System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection, transaction) { CommandTimeout = 300 };
        return l_Command.ExecuteScalar();
    }

    if (Scalar(null, "SELECT OBJECT_ID('dbo.Sp_EnsureCustomerFeedTables')") is DBNull)
    {
        Console.WriteLine("SKIP  OB_04_CustomerFeedTables.sql is not applied on this database");
        return;
    }

    int l_TablesBefore = Convert.ToInt32(Scalar(null, "SELECT COUNT(*) FROM sys.sql_expression_dependencies WHERE referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData')"));

    using (System.Data.SqlClient.SqlTransaction l_Transaction = l_Connection.BeginTransaction())
    {
        try
        {
            Scalar(l_Transaction, "INSERT INTO Customers (Id, Name, ERPCustomerID, Marketplace, CreatedBy) VALUES (990098, 'ZZTEST02', 'ZZTEST02', 'P1-03 TEST', 1)");

            Check("new customer: first call creates both tables", (string?)Scalar(l_Transaction, "DECLARE @r TABLE (c VARCHAR(50), d SYSNAME, ds VARCHAR(20), l SYSNAME, ls VARCHAR(20), n INT); INSERT INTO @r EXEC dbo.Sp_EnsureCustomerFeedTables 'ZZTEST02'; SELECT ds + '/' + ls FROM @r") == "created/created");
            Check("second call changes nothing", (string?)Scalar(l_Transaction, "DECLARE @r TABLE (c VARCHAR(50), d SYSNAME, ds VARCHAR(20), l SYSNAME, ls VARCHAR(20), n INT); INSERT INTO @r EXEC dbo.Sp_EnsureCustomerFeedTables 'ZZTEST02'; SELECT ds + '/' + ls FROM @r") == "already there/already there");
            Check("the feed view reads the new data table", Convert.ToInt32(Scalar(l_Transaction, "SELECT COUNT(*) FROM sys.sql_expression_dependencies WHERE referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData') AND referenced_entity_name = 'SCSInventoryFeedData_ZZTEST02'")) == 1);
            Check("the view kept every table it read before", Convert.ToInt32(Scalar(l_Transaction, "SELECT COUNT(*) FROM sys.sql_expression_dependencies WHERE referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData')")) == l_TablesBefore + 1);
            Check("both nightly cleanups will include the new customer", (string?)Scalar(l_Transaction, "SELECT CAST(HasDataTable AS VARCHAR(1)) + CAST(HasLogTable AS VARCHAR(1)) FROM dbo.fn_CustomerFeedTables() WHERE CustomerID = 'ZZTEST02'") == "11");

            foreach ((string Id, int Error, string Case) l_Bad in new[] { ("BAD-ID", 51402, "characters other than letters, digits and _"), ("NOSUCHCUSTOMER", 51403, "customer that is not in Customers"), ("x]; DROP TABLE Orders;--", 51402, "SQL in the id") })
            {
                int l_Number = Convert.ToInt32(Scalar(l_Transaction, "DECLARE @e INT = 0; BEGIN TRY EXEC dbo.Sp_EnsureCustomerFeedTables '" + l_Bad.Id.Replace("'", "''") + "'; END TRY BEGIN CATCH SET @e = ERROR_NUMBER(); END CATCH; SELECT @e"));

                Check($"refused: {l_Bad.Case}", l_Number == l_Bad.Error, $"error {l_Number}");
            }
        }
        finally
        {
            l_Transaction.Rollback();
        }
    }

    Check("after the rollback: no test table, no test customer, the view as before",
        Convert.ToInt32(Scalar(null, "SELECT (SELECT COUNT(*) FROM sys.tables WHERE name LIKE '%ZZTEST02%') + (SELECT COUNT(*) FROM Customers WHERE ERPCustomerID = 'ZZTEST02')")) == 0
        && Convert.ToInt32(Scalar(null, "SELECT COUNT(*) FROM sys.sql_expression_dependencies WHERE referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData')")) == l_TablesBefore);
}

// ── Task 00011 [P1-04]: order field mappings - own rows, otherwise the rows of the marketplace (dev database, rolled back) ──
void FieldMappingTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P1-04] OrderFieldMappings: marketplace rows for a customer without own rows ==");

    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    using System.Data.SqlClient.SqlConnection l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);

    l_Connection.Open();

    string Rows(System.Data.SqlClient.SqlTransaction? transaction, string? customer, bool withCustomer = false)
    {
        using System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand("EXEC dbo.Sp_GetOrderFieldMappings @p_CustomerID = @c", l_Connection, transaction);

        l_Command.Parameters.AddWithValue("@c", (object?)customer ?? DBNull.Value);

        List<string> l_Lines = new List<string>();

        using (System.Data.SqlClient.SqlDataReader l_Reader = l_Command.ExecuteReader())
        {
            while (l_Reader.Read())
                l_Lines.Add((withCustomer ? l_Reader["CustomerID"] + "|" : "") + l_Reader["FieldName"] + "|" + l_Reader["ReadPath"] + "|" + l_Reader["WritePath"] + "|" + l_Reader["ValueType"] + "|" + l_Reader["Priority"]);
        }

        return string.Join("\n", l_Lines);
    }

    using (System.Data.SqlClient.SqlCommand l_Check = new System.Data.SqlClient.SqlCommand("SELECT OBJECT_ID('dbo.fn_OrderFieldMappingsFor')", l_Connection))
    {
        if (l_Check.ExecuteScalar() is DBNull)
        {
            Console.WriteLine("SKIP  OB_05_OrderFieldMappings.sql is not applied on this database");
            return;
        }
    }

    string l_Amazon = Rows(null, "AMA1005");

    Check("AMA1005 (own rows) has its 3 fields", l_Amazon.Split('\n').Length == 3, l_Amazon.Replace("\n", " ; "));
    Check("AMA1006 (no own rows) gets the same fields from the Amazon marketplace rows", Rows(null, "AMA1006") == l_Amazon);
    Check("WAL4001MPCA (no own rows) gets the Walmart fields", Rows(null, "WAL4001MPCA") == Rows(null, "WAL4001MP") && Rows(null, "WAL4001MP").Split('\n').Length == 3);
    Check("WKE1000: Shopify has no marketplace rows, so still nothing", Rows(null, "WKE1000") == "");
    Check("unknown customer: nothing", Rows(null, "NO-SUCH-CUSTOMER") == "");
    Check("all customers (no parameter): AMA1006 is included with its 3 rows", Rows(null, null, true).Split('\n').Count(l => l.StartsWith("AMA1006|")) == 3);

    using (System.Data.SqlClient.SqlTransaction l_Transaction = l_Connection.BeginTransaction())
    {
        try
        {
            using (System.Data.SqlClient.SqlCommand l_Insert = new System.Data.SqlClient.SqlCommand("INSERT INTO dbo.OrderFieldMappings (CustomerID, FieldName, ReadPath, ValueType, Priority) VALUES ('AMA1006', 'ShipDate', '$.OwnPath', 'TEXT', 1)", l_Connection, l_Transaction))
                l_Insert.ExecuteNonQuery();

            Check("a customer row wins: AMA1006 with one own row gets only that row", Rows(l_Transaction, "AMA1006") == "ShipDate|$.OwnPath|$.OwnPath|TEXT|1", Rows(l_Transaction, "AMA1006").Replace("\n", " ; "));
            Check("the own row of AMA1006 does not touch AMA1005", Rows(l_Transaction, "AMA1005") == l_Amazon);
        }
        finally
        {
            l_Transaction.Rollback();
        }
    }

    Check("after the rollback AMA1006 gets the marketplace rows again", Rows(null, "AMA1006") == l_Amazon);
}

// ── Task 00011 [P1-05]: Amazon seller id from CustomerSettings; price auto-approve by marketplace flag (dev database, rolled back) ──
void SettingsAndPriceRuleTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P1-05] CustomerSettings (Amazon seller id) and Sp_ProductPrices by marketplace flag ==");

    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    using System.Data.SqlClient.SqlConnection l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);

    l_Connection.Open();

    object? Scalar(System.Data.SqlClient.SqlTransaction? transaction, string sql)
    {
        using System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection, transaction) { CommandTimeout = 300 };
        return l_Command.ExecuteScalar();
    }

    string Lines(System.Data.SqlClient.SqlTransaction? transaction, string sql)
    {
        using System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection, transaction) { CommandTimeout = 300 };
        using System.Data.SqlClient.SqlDataReader l_Reader = l_Command.ExecuteReader();

        List<string> l_Lines = new List<string>();

        do
        {
            while (l_Reader.Read())
                l_Lines.Add(string.Join("|", Enumerable.Range(0, l_Reader.FieldCount).Select(i => l_Reader.IsDBNull(i) ? "<NULL>" : Convert.ToString(l_Reader.GetValue(i)))));
        }
        while (l_Reader.NextResult());

        return string.Join(" ; ", l_Lines);
    }

    if (Scalar(null, "SELECT OBJECT_ID('dbo.ZDB_OB_06_Definitions')") is DBNull)
    {
        Console.WriteLine("SKIP  OB_06_CustomerSettings_PriceRule.sql is not applied on this database");
        return;
    }

    const string l_SellerOf = "DECLARE @r TABLE (s VARCHAR(100)); INSERT INTO @r EXEC dbo.Sp_GetAmazonSellerId '{0}'; SELECT s FROM @r";

    using System.Data.SqlClient.SqlTransaction l_Transaction = l_Connection.BeginTransaction();

    try
    {
        // ---- seller id ----
        Check("AMA1006: seller id comes from the setting", (string?)Scalar(l_Transaction, string.Format(l_SellerOf, "AMA1006")) == "AAFU50LW1NJ5N");

        Scalar(l_Transaction, "UPDATE dbo.CustomerSettings SET SettingValue = 'CHANGED-ID' WHERE CustomerID = 'AMA1006' AND SettingKey = 'amazon.sellerId'");
        Check("a changed setting is what the procedure returns", (string?)Scalar(l_Transaction, string.Format(l_SellerOf, "AMA1006")) == "CHANGED-ID");

        Scalar(l_Transaction, "DELETE FROM dbo.CustomerSettings WHERE CustomerID = 'AMA1006' AND SettingKey = 'amazon.sellerId'");
        Check("without a setting the former id of the procedure still applies", (string?)Scalar(l_Transaction, string.Format(l_SellerOf, "AMA1006")) == "AAFU50LW1NJ5N");

        Scalar(l_Transaction, "INSERT INTO dbo.CustomerSettings (CustomerID, SettingKey, SettingValue) VALUES ('ZZNEWAMZ', 'amazon.sellerId', 'NEW-SELLER')");
        Check("a new Amazon customer needs a setting row only", (string?)Scalar(l_Transaction, string.Format(l_SellerOf, "ZZNEWAMZ")) == "NEW-SELLER");

        // ---- price procedure: the saved former definition against the new one, on the same mock data ----
        string l_Old = (string)Scalar(l_Transaction, "SELECT TOP 1 Definition FROM dbo.ZDB_OB_06_Definitions WHERE ObjectName = 'Sp_ProductPrices' ORDER BY Id")!;
        int l_At = l_Old.IndexOf("PROCEDURE", StringComparison.OrdinalIgnoreCase);

        l_Old = "CREATE " + l_Old.Substring(l_At).Replace("[dbo].[Sp_ProductPrices]", "[dbo].[Sp_ProductPrices_FormerCopy]");
        Scalar(l_Transaction, l_Old);

        (string Name, string Customer, string Setup)[] l_Cases =
        {
            ("auto-approve customer, new items", "MAC0149M", ""),
            ("auto-approve customer, one item already priced", "LOW2221MP",
                "INSERT INTO CustomerProductCatalogPrices (CustomerID, ItemId, ProductID, Status) VALUES ('LOW2221MP', 'ZZOB06-1', 'P1', 'APPROVED'); INSERT INTO SCS_ProductPrices (ItemID, ListPrice, MapPrice, OffPrice, CustomerID, SyncStatus, Id, CreatedDate, CreatedBy) VALUES ('ZZOB06-1', '1', '1', '1', 'LOW2221MP', 'SYNCED', 'P1', '2026-01-01', 1);"),
            ("auto-approve customer Knot", "KNO8068", ""),
            ("auto-approve customer Michaels", "MIC1300MP", ""),
            ("normal customer, item unknown -> refused", "TAR6266P", ""),
            ("normal customer, items known, one waiting", "WAL4001MP",
                "INSERT INTO CustomerProductCatalogPrices (CustomerID, ItemId, ProductID, Status) VALUES ('WAL4001MP', 'ZZOB06-1', 'P1', 'APPROVED'), ('WAL4001MP', 'ZZOB06-2', 'P2', 'APPROVED'); INSERT INTO SCS_ProductPrices (ItemID, ListPrice, MapPrice, OffPrice, CustomerID, SyncStatus, Id, CreatedDate, CreatedBy) VALUES ('ZZOB06-1', '1', '1', '1', 'WAL4001MP', 'NEW', 'P1', '2026-01-01', 1);"),
            ("normal customer Amazon, items known", "AMA1005",
                "INSERT INTO CustomerProductCatalogPrices (CustomerID, ItemId, ProductID, Status) VALUES ('AMA1005', 'ZZOB06-1', 'P1', 'APPROVED'), ('AMA1005', 'ZZOB06-2', 'P2', 'APPROVED');"),
        };

        string Run(string procedure, string customer, string setup)
        {
            l_Transaction.Save("price_case");

            try
            {
                Scalar(l_Transaction, "DELETE FROM Temp_SCS_ProductPrices WHERE CustomerID = '" + customer + "'; " + setup
                    + " INSERT INTO Temp_SCS_ProductPrices (ItemID, ListPrice, MapPrice, OffPrice, ID, CustomerID) VALUES ('ZZOB06-1', '10.00', '9.00', '8.00', 'P1', '" + customer + "'), ('ZZOB06-2', '20.00', '19.00', '18.00', 'P2', '" + customer + "');");

                return Lines(l_Transaction, "EXEC " + procedure + " @p_CustomerID = '" + customer + "', @p_UserNo = 1;"
                    + " SELECT 'PRICE', ItemID, ListPrice, MapPrice, OffPrice, SyncStatus, Id FROM SCS_ProductPrices WHERE CustomerID = '" + customer + "' AND ItemID LIKE 'ZZOB06%' ORDER BY ItemID;"
                    + " SELECT 'CATALOG', ItemId, ProductID, Status FROM CustomerProductCatalogPrices WHERE CustomerID = '" + customer + "' AND ItemId LIKE 'ZZOB06%' ORDER BY ItemId;"
                    + " SELECT 'TEMP-LEFT', COUNT(*) FROM Temp_SCS_ProductPrices WHERE CustomerID = '" + customer + "';");
            }
            finally
            {
                l_Transaction.Rollback("price_case");
            }
        }

        foreach (var l_Case in l_Cases)
        {
            string l_Former = Run("dbo.Sp_ProductPrices_FormerCopy", l_Case.Customer, l_Case.Setup);
            string l_New = Run("dbo.Sp_ProductPrices", l_Case.Customer, l_Case.Setup);

            Check($"Sp_ProductPrices {l_Case.Customer}: {l_Case.Name} - same as the former procedure",
                l_Former == l_New && l_Former.Length > 0, l_Former == l_New ? l_New.Split(" ; ")[0] : "FORMER " + l_Former + "  NEW " + l_New);
        }

        // a customer that exists nowhere: the marketplace flag alone decides
        Scalar(l_Transaction, "INSERT INTO Customers (Id, Name, ERPCustomerID, Marketplace, CreatedBy) VALUES (990097, 'ZZNEWKNOT', 'ZZNEWKNOT', 'P1-05 TEST', 1); UPDATE Customers SET MarketplaceCode = 'KNOT' WHERE Id = 990097;");

        string l_NewKnot = Run("dbo.Sp_ProductPrices", "ZZNEWKNOT", "");

        Check("a new Knot customer is auto-approved without a procedure change",
            l_NewKnot.Contains("PRICE|ZZOB06-1|10.00|9.00|8.00|APPROVED") && l_NewKnot.Contains("CATALOG|ZZOB06-2|P2|APPROVED"), l_NewKnot);
    }
    finally
    {
        l_Transaction.Rollback();
    }

    Check("after the rollback: no test settings, prices or procedure copy left",
        Convert.ToInt32(Scalar(null, "SELECT (SELECT COUNT(*) FROM dbo.CustomerSettings WHERE SettingValue IN ('CHANGED-ID', 'NEW-SELLER')) + (SELECT COUNT(*) FROM SCS_ProductPrices WHERE ItemID LIKE 'ZZOB06%') + (SELECT COUNT(*) FROM CustomerProductCatalogPrices WHERE ItemId LIKE 'ZZOB06%') + (SELECT COUNT(*) FROM Temp_SCS_ProductPrices WHERE ItemID LIKE 'ZZOB06%') + CASE WHEN OBJECT_ID('dbo.Sp_ProductPrices_FormerCopy') IS NULL THEN 0 ELSE 1 END + ABS((SELECT COUNT(*) FROM dbo.CustomerSettings WHERE SettingKey = 'amazon.sellerId') - 4)")) == 0);
}

// ── Task 00011 [P2-01]: Target calls with the customer's own connector, no keys in the code ──
async Task TargetSellerTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P2-01] Target seller API: the customer's own connector ==");

    // 1. no Target key, seller token or seller id literal left in the Processor source
    string l_Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "eSyncMate.Processor"));
    string[] l_Hits = Directory.GetFiles(l_Root, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
        .Where(f => { string s = File.ReadAllText(f); return s.Contains("64dd4d52") || s.Contains("b6151b11") || s.Contains("sellers/5d949496"); })
        .Select(Path.GetFileName).ToArray()!;

    Check("no Target key / seller token / fixed seller path in eSyncMate.Processor", l_Hits.Length == 0, string.Join(", ", l_Hits));

    // 2. the requests are built from the connector: base URL with the seller, headers, method, path, body (fake server)
    const string l_FakeRoot = "http://localhost:5198/";
    System.Collections.Concurrent.ConcurrentQueue<(string Method, string Path, string ApiKey, string SellerId, string Token, string Body)> l_Calls = new();

    using (HttpListener l_Server = new HttpListener())
    {
        l_Server.Prefixes.Add(l_FakeRoot);
        l_Server.Start();

        Task l_Loop = Task.Run(async () =>
        {
            for (int i = 0; i < 2; i++)
            {
                HttpListenerContext l_Context = await l_Server.GetContextAsync();
                using StreamReader l_Reader = new StreamReader(l_Context.Request.InputStream, Encoding.UTF8);
                string l_Body = await l_Reader.ReadToEndAsync();

                l_Calls.Enqueue((l_Context.Request.HttpMethod, l_Context.Request.Url!.AbsolutePath, l_Context.Request.Headers["x-api-key"] ?? "",
                                 l_Context.Request.Headers["x-seller-id"] ?? "", l_Context.Request.Headers["x-seller-token"] ?? "", l_Body));

                byte[] l_Bytes = Encoding.UTF8.GetBytes(l_Context.Request.HttpMethod == "GET" ? "{\"id\":\"1\",\"order_lines\":[{\"order_line_number\":\"7\"}]}" : "{\"ok\":true}");

                l_Context.Response.StatusCode = l_Context.Request.HttpMethod == "GET" ? 200 : 201;
                l_Context.Response.ContentType = "application/json";
                await l_Context.Response.OutputStream.WriteAsync(l_Bytes);
                l_Context.Response.Close();
            }
        });

        ConnectorDataModel l_Connector = new ConnectorDataModel
        {
            ConnectivityType = "Rest",
            AuthType = "",
            BaseUrl = l_FakeRoot + "seller_orders/v1/sellers/SELLER-SEI",
            Method = "GET",
            BodyFormat = "Json",
            CustomerID = "TAR6266PAH",
            Headers = new List<ConnectorHeader>
            {
                new ConnectorHeader { Name = "x-api-key", Value = "KEY-SEI" },
                new ConnectorHeader { Name = "x-seller-id", Value = "SELLER-SEI" },
                new ConnectorHeader { Name = "x-seller-token", Value = "TOKEN-SEI" }
            }
        };

        RestSharp.RestResponse l_Get = await TargetSellerApi.GetOrder(l_Connector, "PO 123/4");
        RestSharp.RestResponse l_Post = await TargetSellerApi.CreateFulfillments(l_Connector, "PO 123/4", "{\"items\":[1]}");

        await l_Loop;
        l_Server.Stop();

        var l_All = l_Calls.ToArray();

        Check("GET order: path under the customer's seller, order number escaped",
            l_All.Length == 2 && l_All[0].Method == "GET" && l_All[0].Path == "/seller_orders/v1/sellers/SELLER-SEI/orders/PO%20123%2F4", l_All.Length > 0 ? l_All[0].Method + " " + l_All[0].Path : "no call");
        Check("POST fulfillments: path, method and body",
            l_All.Length == 2 && l_All[1].Method == "POST" && l_All[1].Path == "/seller_orders/v1/sellers/SELLER-SEI/orders/PO%20123%2F4/bulk_fulfillments_create" && l_All[1].Body == "{\"items\":[1]}",
            l_All.Length > 1 ? l_All[1].Method + " " + l_All[1].Path + " " + l_All[1].Body : "no call");
        Check("both calls carry the connector's own key, seller id and token", l_All.All(c => c.ApiKey == "KEY-SEI" && c.SellerId == "SELLER-SEI" && c.Token == "TOKEN-SEI"));
        Check("responses come back (200 / 201)", (int)l_Get.StatusCode == 200 && (int)l_Post.StatusCode == 201, $"{(int)l_Get.StatusCode} / {(int)l_Post.StatusCode}");
        Check("the original connector is not changed by a call", l_Connector.Url == null && l_Connector.Method == "GET");
    }

    // 3. dev database: each Target customer gets its own connector and seller account; other customers get none
    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    CommonUtils.LoadFromDatabase(l_ConnectionString);   // encryption key of the dev connectors

    ConnectorDataModel? l_Safavieh = TargetSellerApi.GetConnector(l_ConnectionString, "TAR6266P");
    ConnectorDataModel? l_Sei = TargetSellerApi.GetConnector(l_ConnectionString, "TAR6266PAH");

    string SellerOf(ConnectorDataModel? c) => c?.BaseUrl == null ? "" : c.BaseUrl.Split("/sellers/")[1].Trim('/');
    string HeaderOf(ConnectorDataModel? c, string name) => c?.Headers?.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    Check("TAR6266P: its Get Orders connector is found", l_Safavieh != null && SellerOf(l_Safavieh).Length > 0);
    Check("TAR6266PAH: its own connector with ANOTHER seller account than TAR6266P", l_Sei != null && SellerOf(l_Sei).Length > 0 && SellerOf(l_Sei) != SellerOf(l_Safavieh));
    Check("TAR6266PAH: the seller id header matches its base URL", HeaderOf(l_Sei, "x-seller-id") == SellerOf(l_Sei));
    Check("TAR6266PAH: its key and token differ from TAR6266P's (the code used TAR6266P's for both)",
        HeaderOf(l_Sei, "x-api-key").Length > 0 && HeaderOf(l_Sei, "x-seller-token").Length > 0
        && (HeaderOf(l_Sei, "x-api-key") != HeaderOf(l_Safavieh, "x-api-key") || HeaderOf(l_Sei, "x-seller-token") != HeaderOf(l_Safavieh, "x-seller-token")));
    Check("a customer without a Target Get Orders route (MAC0149M) gets no connector, so no Target call", TargetSellerApi.GetConnector(l_ConnectionString, "MAC0149M") == null);
    Check("an unknown customer gets no connector", TargetSellerApi.GetConnector(l_ConnectionString, "NO-SUCH-CUSTOMER") == null);
}

// ── Task 00011 [P2-02]: routes found by customer + route type instead of customer-id lists (dev database, read only) ──
void RouteLookupTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P2-02] RouteLookup: route of a customer by route type ==");

    // brand of the Target items (no database needed)
    Check("brand: parameter 'brand' of the source connector wins", eSyncMate.Processor.Managers.DownloadTargetItemsRoute.BrandOf(new ConnectorDataModel { CustomerID = "TAR6266P", Parmeters = new List<Parameter> { new Parameter { Name = "Brand", Value = " Augusta " } } }) == "Augusta");
    Check("brand without parameter: TAR6266PAH = SEI (former rule)", eSyncMate.Processor.Managers.DownloadTargetItemsRoute.BrandOf(new ConnectorDataModel { CustomerID = "TAR6266PAH" }) == "SEI");
    Check("brand without parameter: any other customer = Safavieh (former rule)", eSyncMate.Processor.Managers.DownloadTargetItemsRoute.BrandOf(new ConnectorDataModel { CustomerID = "TAR6266P" }) == "Safavieh");

    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    using System.Data.SqlClient.SqlConnection l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);

    l_Connection.Open();

    string? Text(string sql)
    {
        using System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        object? l_Value = l_Command.ExecuteScalar();
        return l_Value == null || l_Value is DBNull ? null : Convert.ToString(l_Value);
    }

    int? IdOf(string customer, RouteTypesEnum type) => eSyncMate.DB.Entities.RouteLookup.Find(l_ConnectionString, customer, (int)type)?.RouteId;

    // re-process (ACKERROR): the routes the former code found by name are the ones found by type now
    Check("TAR6266P: Target Get Orders by type = the route named 'Target - Get Orders'",
        IdOf("TAR6266P", RouteTypesEnum.SCSGetOrders)?.ToString() == Text("SELECT Id FROM Routes WHERE Name = 'Target - Get Orders' AND CustomerName = 'TAR6266P'"));
    Check("TAR6266PAH: Target Get Orders by type = the route named 'Target SEI - Get Orders'",
        IdOf("TAR6266PAH", RouteTypesEnum.SCSGetOrders)?.ToString() == Text("SELECT Id FROM Routes WHERE Name = 'Target SEI - Get Orders' AND CustomerName = 'TAR6266PAH'"));
    Check("MIC1300MP: Michaels Get Orders is found now (the former check asked for WAL4001MP)", IdOf("MIC1300MP", RouteTypesEnum.MichealGetOrders) != null);
    Check("MAC0149M has no Target or Michaels Get Orders route", IdOf("MAC0149M", RouteTypesEnum.SCSGetOrders) == null && IdOf("MAC0149M", RouteTypesEnum.MichealGetOrders) == null);

    // portal price upload: the route by type = the route the two ApplicationSettings tags name
    Check("TAR6266P: bulk price route by type = ApplicationSettings RouteExecutePriceData",
        IdOf("TAR6266P", RouteTypesEnum.SCSBulkItemPrices)?.ToString() == Text("SELECT TOP 1 TagValue FROM ApplicationSettings WHERE TagName = 'RouteExecutePriceData'"));
    Check("TAR6266PAH: bulk price route by type = ApplicationSettings BulkUpdatePricesFromCustomerPortal_TAR6266PAH",
        IdOf("TAR6266PAH", RouteTypesEnum.SCSBulkItemPrices)?.ToString() == Text("SELECT TOP 1 TagValue FROM ApplicationSettings WHERE TagName = 'BulkUpdatePricesFromCustomerPortal_TAR6266PAH'"));

    // ASN re-send: for every customer the new lookup gives the ASN route type the former SQL gave
    int[] l_AsnTypes = { (int)RouteTypesEnum.ASNShipmentNotification, (int)RouteTypesEnum.WalmartASNShipmentNotification, (int)RouteTypesEnum.MacysASNShipmentNotification,
                         (int)RouteTypesEnum.LowesASNShipmentNotification, (int)RouteTypesEnum.AmazonASNShipmentNotification, (int)RouteTypesEnum.KnotASNShipmentNotification,
                         (int)RouteTypesEnum.MichealASNShipmentNotification };
    string l_In = string.Join(",", l_AsnTypes);
    List<string> l_Customers = new List<string>();

    using (System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand("SELECT ERPCustomerID FROM Customers WHERE ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')", l_Connection))
    using (System.Data.SqlClient.SqlDataReader l_Reader = l_Command.ExecuteReader())
        while (l_Reader.Read()) l_Customers.Add(l_Reader.GetString(0));

    List<string> l_Diff = new List<string>();

    foreach (string l_Customer in l_Customers)
    {
        string l_Old = Text($"SELECT TOP 1 TypeId FROM Routes WHERE CustomerName = '{l_Customer}' AND TypeId IN ({l_In})") ?? "0";
        int l_New = l_AsnTypes.FirstOrDefault(t => eSyncMate.DB.Entities.RouteLookup.Find(l_ConnectionString, l_Customer, t) != null);

        if (l_Old != l_New.ToString())
            l_Diff.Add($"{l_Customer}: {l_Old} -> {l_New}");
    }

    Check($"ASN route type per customer: new lookup = former SQL ({l_Customers.Count} customers)", l_Diff.Count == 0, string.Join(", ", l_Diff));
    Check("a customer id with SQL in it is only a value", eSyncMate.DB.Entities.RouteLookup.Find(l_ConnectionString, "x' OR '1'='1", (int)RouteTypesEnum.SCSGetOrders) == null);
    Check("order 9900009 belongs to WAL4001MPCA (customer of an order)", eSyncMate.DB.Entities.RouteLookup.CustomerOfOrder(l_ConnectionString, 9900009) == "WAL4001MPCA");
}

// ── Task 00011 [P2-04]: test run of an In-Active route (dev database; route "System - Stale Lock Cleanup" works in the database only) ──
void TestRunTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P2-04] Test run of an In-Active route ==");

    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    CommonUtils.ConnectionString = l_ConnectionString;
    CommonUtils.LoadFromDatabase(l_ConnectionString);

    using System.Data.SqlClient.SqlConnection l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);

    l_Connection.Open();

    string? Text(string sql)
    {
        using System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        object? l_Value = l_Command.ExecuteScalar();
        return l_Value == null || l_Value is DBNull ? null : Convert.ToString(l_Value);
    }

    string? l_RouteId = Text("SELECT TOP 1 Id FROM Routes WHERE TypeId = 72 AND Status = 'In-Active' ORDER BY Id");

    if (l_RouteId == null)
    {
        Console.WriteLine("SKIP  no In-Active route of type 72 (Stale Lock Cleanup) on this database");
        return;
    }

    int l_Id = Convert.ToInt32(l_RouteId);
    string l_Before = Text($"SELECT Status + '|' + ISNULL(JobID, '<null>') + '|' + ISNULL(FrequencyType, '') + '|' + CAST(ISNULL(RepeatCount, 0) AS VARCHAR(10)) FROM Routes WHERE Id = {l_Id}")!;
    int LogCount() => Convert.ToInt32(Text($"SELECT COUNT(*) FROM RouteLog WHERE RouteId = {l_Id}"));

    Microsoft.Extensions.Configuration.IConfiguration l_InProcess = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["RouteEngine:UseExternalProcess"] = "false" }).Build();

    eSyncMate.Processor.Managers.RouteEngine l_Engine = new eSyncMate.Processor.Managers.RouteEngine(l_InProcess);

    // 1. the normal run still skips an In-Active route
    // (removing the schedule may log that Hangfire is not set up in this test program; the route itself must not run)
    int RanCount() => Convert.ToInt32(Text($"SELECT COUNT(*) FROM RouteLog WHERE RouteId = {l_Id} AND (Message LIKE '[[]StaleLockCleanup]%' OR Message LIKE 'TEST RUN of route%')"));
    int l_Ran0 = RanCount();
    l_Engine.Execute(l_Id);
    Check("normal run of an In-Active route: the route does not run", RanCount() == l_Ran0);
    int l_Logs0 = LogCount();

    // 2. the test run runs it once
    l_Engine.ExecuteTestRun(l_Id);
    int l_Logs1 = LogCount();
    string? l_Marker = Text($"SELECT TOP 1 Message FROM RouteLog WHERE RouteId = {l_Id} ORDER BY Id DESC");
    Check("test run (in process): the route ran and logged", l_Logs1 > l_Logs0, $"{l_Logs1 - l_Logs0} new log rows");
    Check("test run is marked as TEST RUN in the route log",
        Convert.ToInt32(Text($"SELECT COUNT(*) FROM RouteLog WHERE RouteId = {l_Id} AND Message LIKE 'TEST RUN of route%' AND Id > (SELECT ISNULL(MAX(Id), 0) - {l_Logs1 - l_Logs0} FROM RouteLog WHERE RouteId = {l_Id})")) == 1);
    Check("status, JobID and schedule unchanged after the test run", Text($"SELECT Status + '|' + ISNULL(JobID, '<null>') + '|' + ISNULL(FrequencyType, '') + '|' + CAST(ISNULL(RepeatCount, 0) AS VARCHAR(10)) FROM Routes WHERE Id = {l_Id}") == l_Before, l_Before);
    Check("the route lock is released after the test run", Convert.ToInt32(Text($"IF OBJECT_ID('dbo.RouteExecutionLock') IS NULL SELECT 0 ELSE SELECT COUNT(*) FROM RouteExecutionLock WHERE RouteId = {l_Id} AND IsActive = 1")) == 0);

    // 3. RouteWorker (external process) with and without --testRun
    string l_Worker = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "eSyncMate.RouteWorker", "bin", "Release", "net8.0", "eSyncMate.RouteWorker.exe"));

    if (!File.Exists(l_Worker))
    {
        Console.WriteLine("SKIP  RouteWorker build not found: " + l_Worker);
        return;
    }

    int RunWorker(string arguments)
    {
        using System.Diagnostics.Process l_Process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(l_Worker, arguments)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(l_Worker)!
        })!;

        l_Process.StandardOutput.ReadToEnd();
        l_Process.WaitForExit(120000);
        return l_Process.ExitCode;
    }

    int l_Logs2 = LogCount();
    int l_Exit1 = RunWorker($"--routeId {l_Id}");
    Check("RouteWorker without --testRun: In-Active route skipped", l_Exit1 == 0 && LogCount() == l_Logs2, $"exit {l_Exit1}");

    int l_Exit2 = RunWorker($"--routeId {l_Id} --testRun");
    Check("RouteWorker with --testRun: the route ran", l_Exit2 == 0 && LogCount() > l_Logs2, $"exit {l_Exit2}, {LogCount() - l_Logs2} new log rows");
    Check("status, JobID and schedule unchanged after the RouteWorker test run", Text($"SELECT Status + '|' + ISNULL(JobID, '<null>') + '|' + ISNULL(FrequencyType, '') + '|' + CAST(ISNULL(RepeatCount, 0) AS VARCHAR(10)) FROM Routes WHERE Id = {l_Id}") == l_Before);
}

// ── Task 00011 [P7]: the client release folder is an exact copy of the task-folder scripts (tools/build_release.py) ──
void ReleaseFolderTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P7] Client release folder ==");

    string l_Task = Golden.TaskFolder();
    string l_Release = Path.Combine(l_Task, "ClientRelease");
    Check("ClientRelease folder exists (python tools/build_release.py)", Directory.Exists(l_Release));
    if (!Directory.Exists(l_Release)) return;

    // line endings normalised like tools/build_release.py (git may check the files out with CRLF or LF)
    string Sha(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.Latin1.GetBytes(System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file)).Replace("\r\n", "\n")))).ToLowerInvariant();

    var l_Rows = File.ReadAllLines(Path.Combine(l_Release, "MANIFEST.md"))
        .Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^\| (.+?) \| (.+?) \| `([0-9a-f]{64})` \|$")).Where(m => m.Success).ToList();
    var l_Wrong = l_Rows.Where(m => !File.Exists(Path.Combine(l_Release, m.Groups[1].Value)) || !File.Exists(Path.Combine(l_Task, m.Groups[2].Value))
                                  || Sha(Path.Combine(l_Release, m.Groups[1].Value)) != m.Groups[3].Value
                                  || Sha(Path.Combine(l_Task, m.Groups[2].Value)) != m.Groups[3].Value).Select(m => m.Groups[1].Value).ToList();
    Check($"every release file equals its source ({l_Rows.Count} files)", l_Rows.Count > 0 && l_Wrong.Count == 0, "rebuild: python tools/build_release.py | differs: " + string.Join(", ", l_Wrong));

    var l_InRelease = l_Rows.Select(m => m.Groups[2].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var l_Missing = Directory.GetFiles(l_Task, "OB_*.sql").Select(Path.GetFileName).Where(f => f != "OB_00_Export_Live_Config.sql" && !l_InRelease.Contains(f!)).ToList();
    Check("every OB script of the task folder is in the release", l_Missing.Count == 0, string.Join(", ", l_Missing));

    var l_Extra = Directory.GetFiles(l_Release, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(l_Release, f).Replace(Path.DirectorySeparatorChar, '/'))
        .Where(f => f != "MANIFEST.md" && !l_Rows.Any(m => m.Groups[1].Value == f)).ToList();
    Check("no file in the release folder that the manifest does not list", l_Extra.Count == 0, string.Join(", ", l_Extra));
}

// ── Task 00011 [P7]: OB_11 removes a customer the wizard made (rollback of a new customer) - dev: ZZREMOVE01 ──
void RemoveProvisionedTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P7] OB_11 remove a provisioned customer ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_Erp = "ZZREMOVE01";

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    string RunRemove(bool apply)
    {
        string l_Script = File.ReadAllText(Path.Combine(Golden.TaskFolder(), "OB_11_Provisioned_Customer_Remove.sql"))
            .Replace("DECLARE @ERPCustomerID VARCHAR(50) = '';", $"DECLARE @ERPCustomerID VARCHAR(50) = '{l_Erp}';")
            .Replace("DECLARE @Apply         BIT         = 0;", $"DECLARE @Apply         BIT         = {(apply ? 1 : 0)};");
        var l_Messages = new System.Text.StringBuilder();
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        l_Connection.InfoMessage += (_, e) => l_Messages.Append(e.Message).Append(' ');
        l_Connection.Open();
        using var l_Command = new System.Data.SqlClient.SqlCommand(l_Script, l_Connection);
        using (var l_Reader = l_Command.ExecuteReader()) { do { while (l_Reader.Read()) { } } while (l_Reader.NextResult()); }
        return l_Messages.ToString();
    }

    // everything of the customer, counted by its own keys (independent of the registry the script reads)
    string Count() => Text(@"SELECT CONCAT(
        (SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp), '/', (SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp), '/',
        (SELECT COUNT(*) FROM dbo.Connectors WHERE Name LIKE 'ZZ Remove 01%'), '/', (SELECT COUNT(*) FROM dbo.Flows WHERE CustomerID = @erp), '/',
        (SELECT COUNT(*) FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp), '/', (SELECT COUNT(*) FROM dbo.CustomerSettings WHERE CustomerID = @erp), '/',
        (SELECT COUNT(*) FROM dbo.PartnerGroups G JOIN dbo.Customers C ON C.Id IN (G.SourcePartyId, G.DestinationPartyId) WHERE C.ERPCustomerID = @erp), '/',
        (SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp), '/',
        (SELECT COUNT(*) FROM dbo.RouteLog L JOIN dbo.Routes R ON R.Id = L.RouteId WHERE R.CustomerName = @erp))");

    var l_Template = eSyncMate.Processor.Provisioning.TemplateLoader.Get("knot")!;
    var l_Request = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Remove 01" };
    foreach (var f in l_Template.Fields) l_Request.Values[f.Key] = f.Default ?? (f.Type == "url" ? "http://localhost:59999/" : "zz-fake-" + f.Key + "-0123456789");
    l_Request.Warehouses.Add(new() { WHSID = "L10", Target = "ZZ-L10" });
    var l_Made = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(l_Request, 1);
    Check("customer made by the wizard engine", l_Made.Success, l_Made.Message);
    Check("... with its two inventory feed tables, read by the feed view (Sp_EnsureCustomerFeedTables in the apply)",
        Text("SELECT COUNT(*) FROM sys.tables WHERE name IN ('SCSInventoryFeedData_ZZREMOVE01', 'SCSInventoryFeed_ZZREMOVE01_Log')") == "2"
        && Text("SELECT COUNT(*) FROM sys.sql_expression_dependencies WHERE referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData') AND referenced_entity_name = 'SCSInventoryFeedData_ZZREMOVE01'") == "1");
    int l_RouteId = l_Made.Objects["route.knotGetOrders"];
    Text($"INSERT INTO dbo.RouteLog (RouteId, Type, Message, Details, CreatedDate, CreatedBy) VALUES ({l_RouteId}, 6, 'ZZ test run', '', GETDATE(), 1); SELECT 1;");
    string l_Before = Count();

    Check("dry run changes nothing", RunRemove(false).Contains("DRY RUN") && Count() == l_Before, l_Before);
    Text($"UPDATE dbo.Routes SET Status = 'Active' WHERE Id = {l_RouteId}; SELECT 1;");
    Check("refused while a route is Active", RunRemove(true).Contains("REFUSED") && Count() == l_Before);
    Text($"UPDATE dbo.Routes SET Status = 'In-Active' WHERE Id = {l_RouteId}; SELECT 1;");
    string l_Removed = RunRemove(true);
    Check($"removed: customer / routes / connectors / flows / ship nodes / settings / partner groups / registry / logs {l_Before} -> {Count()}",
        l_Removed.Contains("REMOVED") && Count() == "0/0/0/0/0/0/0/0/0", l_Removed);
    Check("the history is kept, unlinked", Convert.ToInt32(Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND ProvisionedCustomerId IS NULL")) > 0);
    Check("... its feed tables are dropped and the feed view still works without them",
        Text("SELECT COUNT(*) FROM sys.tables WHERE name IN ('SCSInventoryFeedData_ZZREMOVE01', 'SCSInventoryFeed_ZZREMOVE01_Log')") == "0"
        && Text("SELECT COUNT(*) FROM (SELECT TOP 1 Id FROM dbo.VW_AllSCSInventoryFeedData) X") != "");
    Text("DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; SELECT 1;");
}

// ── Task 00011 [P6]: adopting a customer whose routes are LIVE but whose flows are missing (AMA1006 at the client):
//    the new flow rows take the live route's status + schedule, the route itself is untouched (dev: ZZADOPTLIVE, removed afterwards) ──
void AdoptLiveTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P6] Adopt with live routes and missing flows ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_Erp = "ZZADOPTLIVE";

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    void Remove() => Text(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
        DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
        DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
        DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp;
        DELETE C FROM dbo.Connectors C WHERE C.Id IN (SELECT SourceConnectorId FROM dbo.Routes WHERE CustomerName = @erp UNION SELECT DestinationConnectorId FROM dbo.Routes WHERE CustomerName = @erp)
                                       AND C.Name LIKE 'ZZ Adopt Live%';
        DELETE FROM dbo.Routes WHERE CustomerName = @erp;
        DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
        DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
        DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
        DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc; SELECT 1;");

    Remove();
    try
    {
        // a "hand-made" Knot customer: made by the engine, then flows and registry removed; one route made live by hand
        var l_Template = eSyncMate.Processor.Provisioning.TemplateLoader.Get("knot")!;
        var l_Request = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Adopt Live" };
        foreach (var f in l_Template.Fields) l_Request.Values[f.Key] = f.Default ?? (f.Type == "url" ? "http://localhost:59999/" : "zz-fake-" + f.Key + "-0123456789");
        l_Request.Warehouses.Add(new() { WHSID = "L10", Target = "ZZ-L10" });
        var l_Made = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(l_Request, 1);
        Check("test customer made", l_Made.Success, l_Made.Message);
        int l_RouteId = l_Made.Objects["route.knotGetOrders"];
        Text($@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp; DELETE FROM dbo.Flows WHERE CustomerID = @erp;
            DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc; DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp;
            DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;
            UPDATE dbo.Routes SET Status = 'Active', FrequencyType = 'Minutely', RepeatCount = 7, ExecutionTime = NULL, JobID = 'zz-live-job' WHERE Id = {l_RouteId}; SELECT 1;");
        string l_RouteBefore = Text($"SELECT CONCAT(Status, '|', FrequencyType, '|', RepeatCount, '|', JobID, '|', CONVERT(VARCHAR(30), ModifiedDate, 126)) FROM dbo.Routes WHERE Id = {l_RouteId}");

        var l_Planner = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey);
        var l_Plan = l_Planner.Plan(new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Adopt Live" }, adopt: true);
        var l_Detail = l_Plan.Items.Single(i => i.ItemKey == "flowDetail.knotGetOrders");
        var l_Flow = l_Plan.Items.Single(i => i.ItemKey == (string?)l_Detail.Payload["Flow"]);
        var l_OtherDetail = l_Plan.Items.First(i => i.ObjectType == "FlowDetail" && (string?)i.Payload["Flow"] != l_Flow.ItemKey);
        Check($"adopt plan: {l_Plan.Summary}", l_Plan.CanApply, string.Join(" | ", l_Plan.Errors));
        Check("the new flow row of the live route: Active, every 7 minutes (the route's, not the template's)", l_Detail.Action == "Create"
            && (string?)l_Detail.Payload["Status"] == "Active" && (string?)l_Detail.Payload["FrequencyType"] == "Minutely" && (int?)l_Detail.Payload["RepeatCount"] == 7, l_Detail.Payload.ToString(Newtonsoft.Json.Formatting.None));
        Check("its flow: Active; a flow of In-Active routes stays In-Active", (string?)l_Flow.Payload["Status"] == "Active"
            && (string?)l_Plan.Items.Single(i => i.ItemKey == (string?)l_OtherDetail.Payload["Flow"]).Payload["Status"] == "In-Active");

        var l_Adopted = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Adopt(
            new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Adopt Live" }, 1);
        Check($"adopt: {l_Adopted.Message}", l_Adopted.Success);
        Check("database: flow row Active / Minutely / 7, its flow Active",
            Text($"SELECT CONCAT(FD.Status, '|', FD.FrequencyType, '|', FD.RepeatCount, '|', F.Status) FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE FD.RouteId = {l_RouteId}") == "Active|Minutely|7|Active");
        Check("the live route is untouched (status, schedule, job, modified date)",
            Text($"SELECT CONCAT(Status, '|', FrequencyType, '|', RepeatCount, '|', JobID, '|', CONVERT(VARCHAR(30), ModifiedDate, 126)) FROM dbo.Routes WHERE Id = {l_RouteId}") == l_RouteBefore, l_RouteBefore);
        Check("no other route became Active", Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND Status = 'Active'") == "1");

        var l_Again = l_Planner.Plan(new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Adopt Live" });
        Check($"re-apply plan right after the adopt changes nothing ({l_Again.Summary})", l_Again.Items.All(i => i.Action == "No change"),
            string.Join(" | ", l_Again.Items.Where(i => i.Action != "No change").Select(i => i.ItemKey + " " + i.Action + " " + i.Reason)));

        // OB_10: undo the adopt (the client's rollback)
        string RunRevert(bool apply)
        {
            string l_Script = File.ReadAllText(Path.Combine(Golden.TaskFolder(), "OB_10_Adopt_Revert.sql"))
                .Replace("DECLARE @ERPCustomerID VARCHAR(50) = '';", $"DECLARE @ERPCustomerID VARCHAR(50) = '{l_Erp}';")
                .Replace("DECLARE @Apply         BIT         = 0;", $"DECLARE @Apply         BIT         = {(apply ? 1 : 0)};");
            var l_Messages = new System.Text.StringBuilder();
            using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
            l_Connection.InfoMessage += (_, e) => l_Messages.Append(e.Message).Append(' ');
            l_Connection.Open();
            using var l_Command = new System.Data.SqlClient.SqlCommand(l_Script, l_Connection);
            using (var l_Reader = l_Command.ExecuteReader()) { do { while (l_Reader.Read()) { } } while (l_Reader.NextResult()); }
            return l_Messages.ToString();
        }

        string l_Routes = Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp");
        Check("OB_10 dry run changes nothing", RunRevert(false).Contains("DRY RUN") && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "1");
        string l_Reverted = RunRevert(true);
        Check("OB_10 revert: the registry is gone, the flows the adopt made are gone", l_Reverted.Contains("REVERTED")
            && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "0" && Text("SELECT COUNT(*) FROM dbo.Flows WHERE CustomerID = @erp") == "0", l_Reverted);
        Check("... the customer's own routes all stay, the live one untouched", Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp") == l_Routes
            && Text($"SELECT CONCAT(Status, '|', FrequencyType, '|', RepeatCount, '|', JobID, '|', CONVERT(VARCHAR(30), ModifiedDate, 126)) FROM dbo.Routes WHERE Id = {l_RouteId}") == l_RouteBefore);
        Check("... the history is kept, unlinked", Convert.ToInt32(Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND ProvisionedCustomerId IS NULL")) > 0);
        Check("... and the customer can be adopted again (same plan)", l_Planner.Plan(new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Adopt Live" }, adopt: true).Summary == l_Plan.Summary);

        // refusal: a route the adopt created that was switched on
        var l_Second = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Adopt(
            new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Adopt Live" }, 1);
        Text($@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            UPDATE dbo.ProvisionedObjects SET Origin = 'Created' WHERE ProvisionedCustomerId = @pc AND ObjectTable = 'Routes' AND ObjectId = {l_RouteId}; SELECT 1;");
        Check("OB_10 refuses while a route the adopt created is Active", l_Second.Success && RunRevert(true).Contains("REFUSED")
            && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "1");
    }
    finally
    {
        Remove();
    }

    Check("the test customer is removed again", Text("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp") == "0"
        && Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp") == "0");
}

// ── Task 00011 [P5-03]: what the customer page sends - a bare re-apply keeps the customer's optional routes and warehouses
//    (dev: Shopify test customer ZZPAGESHOP, removed afterwards) ──
void CustomerPageTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P5-03] Customer page: bare re-apply ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_Erp = "ZZPAGESHOP";

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    void Remove() => Text(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
        DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
        DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
        DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp; DELETE FROM dbo.Routes WHERE CustomerName = @erp;
        DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
        DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
        DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
        DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc; SELECT 1;");

    Remove();
    try
    {
        var l_Template = eSyncMate.Processor.Provisioning.TemplateLoader.Get("shopify")!;
        var l_Request = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = "shopify", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Page Shop", OptionalRoutes = { "shopifyGetCancelledOrders" } };
        foreach (var f in l_Template.Fields) l_Request.Values[f.Key] = f.Default ?? (f.Type == "url" ? "https://zz-page.myshopify.com/admin/api/2026-10/" : "zz-fake-" + f.Key + "-0123456789");
        l_Request.Warehouses.Add(new() { WHSID = "L10", Target = "ZZNODE" });
        var l_Made = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(l_Request, 1);
        Check("Shopify test customer with one optional route created", l_Made.Success && l_Made.Objects.ContainsKey("route.shopifyGetCancelledOrders"), l_Made.Message);

        // exactly what the customer page sends: template, id, label - no values, warehouses or optional routes
        var l_Bare = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey)
            .Plan(new() { TemplateKey = "shopify", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Page Shop" });
        Check($"bare re-apply plan: all No change ({l_Bare.Summary})", l_Bare.CanApply && l_Bare.Items.All(i => i.Action == "No change"), string.Join(" | ", l_Bare.Errors.Concat(l_Bare.Items.Where(i => i.Action != "No change").Select(i => i.ItemKey + " " + i.Action))));
        Check("... keeps the optional route it has, adds none it does not have", l_Bare.Items.Any(i => i.ItemKey == "route.shopifyGetCancelledOrders")
            && !l_Bare.Items.Any(i => i.ItemKey == "route.shopifyCancellationLines" || i.ItemKey == "route.walmartSendCancellationsToErp"));
        Check("... keeps its warehouse", l_Bare.Items.Any(i => i.ItemKey == "shipNode.L10"));
    }
    finally
    {
        Remove();
    }

    Check("the test customer is removed again", Text("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp") == "0");

    // [P7] every template: a customer made by the wizard, then the bare re-apply the customer page sends -> all No change
    foreach (var l_Each in eSyncMate.Processor.Provisioning.TemplateLoader.Marketplaces().ToList())
    {
        Remove();
        try
        {
            var l_Req = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = l_Each.Key, ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Page " + l_Each.Key };
            foreach (var f in l_Each.Fields)
                l_Req.Values[f.Key] = f.Default ?? (f.Type == "url" ? "http://localhost:59999/" : f.Type == "number" ? "12345" : f.Type == "bool" ? "true"
                                                   : f.Type == "select" ? f.Options.First() : "zz-fake-" + f.Key + "-0123456789");
            if (l_Each.Warehouses != null)
                for (int i = 0; i < Math.Max(1, l_Each.Warehouses.Min); i++) l_Req.Warehouses.Add(new() { WHSID = "L1" + i, Target = "ZZ-NODE-" + i });
            var l_Made = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(l_Req, 1);
            if (!l_Made.Success) { Check($"{l_Each.Key}: test customer made", false, l_Made.Message); continue; }
            var l_Plan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey)
                .Plan(new() { TemplateKey = l_Each.Key, ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Page " + l_Each.Key });
            Check($"{l_Each.Key}: bare re-apply of a wizard customer = all No change ({l_Plan.Summary})", l_Plan.CanApply && l_Plan.Items.All(i => i.Action == "No change"),
                string.Join(" | ", l_Plan.Errors.Concat(l_Plan.Items.Where(i => i.Action != "No change").Select(i => $"{i.ItemKey} {i.Action} {i.Reason}"))));
        }
        finally
        {
            Remove();
        }
    }
}

// ── Task 00011 [P4-08]: the onboarding API end to end on dev (customer ZZAPIKNOT, developer ZZDEVAPI; removed afterwards).
//    Hangfire uses an IN-MEMORY storage with no server (jobs are recorded, never run); checks use the fake network. ──
async Task OnboardingApiTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-08] Onboarding API (in-memory Hangfire, fake network) ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_Erp = "ZZAPIKNOT", l_Key = "zz-fake-mirakl-key-0123456789";
    CommonUtils.ConnectionString = l_ConnectionString;
    Hangfire.JobStorage.Current = new Hangfire.InMemory.InMemoryStorage();

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    void Remove()
    {
        Text(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            DELETE FROM dbo.Notifications WHERE RouteId IN (SELECT Id FROM dbo.Routes WHERE CustomerName = @erp);
            DELETE FROM dbo.FlowHistory WHERE FlowId IN (SELECT Id FROM dbo.Flows WHERE CustomerID = @erp);
            DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
            DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
            DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp; DELETE FROM dbo.Routes WHERE CustomerName = @erp;
            DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
            DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
            DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
            DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;
            DELETE D FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId WHERE U.USERID = 'zzdevapi'; DELETE FROM dbo.Users WHERE USERID = 'zzdevapi';");
    }

    List<string> RecurringJobsOf(IEnumerable<int> routeIds)
    {
        using var l_Storage = Hangfire.JobStorage.Current.GetConnection();
        var l_Ids = routeIds.ToList();
        return Hangfire.Storage.StorageConnectionExtensions.GetRecurringJobs(l_Storage).Select(j => j.Id).Where(id => l_Ids.Any(r => id.Contains($"[{r}]"))).ToList();
    }

    // the controller as the API runs it for a signed-in developer
    var l_Controller = new eSyncMate.Processor.Controllers.OnboardingController(
        Microsoft.Extensions.Logging.Abstractions.NullLogger<eSyncMate.Processor.Controllers.OnboardingController>.Instance,
        new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["UseExternalProcess"] = "false" }).Build());

    // a fake network for the checks: every answer OK
    var l_Fake = new FakeHttp(request => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
    {
        Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/api/account") ? "{\"shop_id\": 1, \"shop_name\": \"ZZ\"}"
                                  : request.RequestUri!.AbsolutePath.EndsWith("/Get_Token") ? "{\"Token\": \"zz-spars-token\"}"
                                  : "{\"Success\": true, \"Code\": 100, \"TotalPages\": 1, \"InventoryFeed\": []}")
    }));
    eSyncMate.Processor.Controllers.OnboardingController.CheckerFactory = () => new eSyncMate.Processor.Provisioning.ProvisioningChecker(l_ConnectionString, CommonUtils.EncryptionKey, null, l_Fake);

    Remove();
    try
    {
        int l_Developer = int.Parse(Text(@"DECLARE @id INT = (SELECT MAX(Id) + 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK));
            INSERT INTO dbo.Users (Id, FirstName, LastName, Email, Mobile, Password, Status, CreatedDate, CreatedBy, UserType, Company, CustomerName, IsSetupAllowed, USERID, MFAEnabled, ThemePreference, MustChangePassword)
            VALUES (@id, 'ZZ', 'Api', 'zzdevapi@test.invalid', '', 'x', 'Active', GETDATE(), 1, 'ADMIN', '', '', 1, 'zzdevapi', 0, 'light', 0);
            INSERT INTO dbo.DeveloperUsers (UserId, Note) VALUES (@id, 'Task 00011 test'); SELECT @id;"));
        l_Controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            { User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("id", l_Developer.ToString()) }, "Bearer")) } };

        // the controller is protected and POST only
        var l_Type = typeof(eSyncMate.Processor.Controllers.OnboardingController);
        var l_Actions = l_Type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
        Check("the controller has [DeveloperOnly] and [Authorize]; every action is POST", l_Type.GetCustomAttributes(typeof(eSyncMate.Processor.Provisioning.DeveloperOnlyAttribute), true).Length == 1
            && l_Type.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true).Length == 1
            && l_Actions.All(m => m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.HttpPostAttribute), false).Length == 1), string.Join(", ", l_Actions.Select(m => m.Name)));

        var l_Templates = l_Controller.Templates();
        string l_TemplatesJson = Newtonsoft.Json.JsonConvert.SerializeObject(l_Templates.Data);
        Check("templates: the eight marketplaces", l_Templates.Code == 200 && Newtonsoft.Json.Linq.JArray.Parse(l_TemplatesJson).Count == 8);

        eSyncMate.Processor.Provisioning.ProvisioningRequest Request() => new()
        {
            TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Api Knot",
            Values = new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = l_Key }, Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } }
        };

        var l_Plan = l_Controller.Plan(new() { Request = Request() });
        Check($"plan: can be applied ({l_Plan.Message}), logged, no secret in the answer", l_Plan.Code == 200 && !Newtonsoft.Json.JsonConvert.SerializeObject(l_Plan).Contains(l_Key)
            && Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Action = 'Plan' AND Result = 'Success'") == "1");

        // what the browser receives: the API serializes with AddNewtonsoftJson (MVC settings); System.Text.Json checked too
        var l_MvcSettings = new Microsoft.AspNetCore.Mvc.MvcNewtonsoftJsonOptions().SerializerSettings;
        string l_AsSent = Newtonsoft.Json.JsonConvert.SerializeObject(l_Plan, l_MvcSettings);
        string l_AsStj = System.Text.Json.JsonSerializer.Serialize(l_Plan.Data, l_Plan.Data!.GetType());
        Check("the plan as the API sends it (MVC Newtonsoft settings) has no payload and no key", l_AsSent.Length > 1000 && !l_AsSent.Contains("\"payload\"", StringComparison.OrdinalIgnoreCase)
            && !l_AsSent.Contains(l_Key) && l_AsSent.Contains("{{secret:headerAuthorization}}"));
        Check("... and with System.Text.Json neither (both ignore attributes)", !l_AsStj.Contains("Payload") && !l_AsStj.Contains(l_Key));

        var l_Apply = l_Controller.Apply(Request());
        Check($"apply: the customer is created ({l_Apply.Message})", l_Apply.Code == 200);
        Check("... and the answer holds no secret", !Newtonsoft.Json.JsonConvert.SerializeObject(l_Apply).Contains(l_Key));
        var l_Objects = ((eSyncMate.Processor.Provisioning.ProvisioningApplyResult)l_Apply.Data!).Objects;
        List<int> l_RouteIds = l_Objects.Where(o => o.Key.StartsWith("route.")).Select(o => o.Value).ToList();

        Check("customers: lists it", Newtonsoft.Json.JsonConvert.SerializeObject(l_Controller.Customers().Data).Contains(l_Erp));
        var l_Customer = Newtonsoft.Json.Linq.JObject.FromObject(l_Controller.Customer(new() { ERPCustomerID = l_Erp }).Data!);
        Check("customer: every object with its row, no connector data", ((Newtonsoft.Json.Linq.JArray)l_Customer["Objects"]!).Count == l_Objects.Count
            && ((Newtonsoft.Json.Linq.JArray)l_Customer["Objects"]!).All(o => (int)o["RowExists"]! == 1) && !l_Customer.ToString().Contains("ENC:"));

        // activation needs a passed check
        var l_Early = l_Controller.Activate(new() { ERPCustomerID = l_Erp });
        Check("activate before any check: refused", l_Early.Code != 200 && l_Early.Message.Contains("connection checks first"), l_Early.Message);
        var l_EarlyRoute = l_Controller.ActivateRoute(new() { ERPCustomerID = l_Erp, RouteItemKey = "route.fullInventory" });
        Check("activate ONE route before any check: refused the same way", l_EarlyRoute.Code != 200 && l_EarlyRoute.Message.Contains("connection checks first")
            && Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND Status = 'Active'") == "0", l_EarlyRoute.Message);

        // the database connectors get the dev connection (the copied one has the old dev password), then the checks pass
        foreach (int l_Id in l_Objects.Where(o => o.Key.StartsWith("connector.")).Select(o => o.Value))
        {
            var l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text($"SELECT Data FROM dbo.Connectors WHERE Id = {l_Id}"), CommonUtils.EncryptionKey)!);
            if ((string?)l_Data["ConnectivityType"] != "SqlServer") continue;
            l_Data["ConnectionString"] = l_ConnectionString;
            Text($"UPDATE dbo.Connectors SET Data = '{eSyncMate.Processor.Helpers.EncryptionHelper.EncryptConnectorData(l_Data.ToString(Newtonsoft.Json.Formatting.None), CommonUtils.EncryptionKey)}' WHERE Id = {l_Id}");
        }
        var l_Check = await l_Controller.Check(new() { ERPCustomerID = l_Erp });
        Check($"check: {l_Check.Message} (fake network, dev database)", l_Check.Code == 200, Newtonsoft.Json.JsonConvert.SerializeObject(l_Check.Data));

        // activate all flows - the Flows screen's own code
        var l_Activate = l_Controller.Activate(new() { ERPCustomerID = l_Erp });
        Check($"activate: {l_Activate.Message}", l_Activate.Code == 200, l_Activate.Message);
        Check("... every route Active with its job; flows and flow rows Active", Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND (Status <> 'Active' OR ISNULL(JobID, '') = '')") == "0"
            && Text("SELECT COUNT(*) FROM dbo.Flows WHERE CustomerID = @erp AND Status <> 'Active'") == "0"
            && Text("SELECT COUNT(*) FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp AND FD.Status <> 'Active'") == "0");
        Check($"... Hangfire recurring jobs exist for the 8 routes (in memory: {RecurringJobsOf(l_RouteIds).Count})", RecurringJobsOf(l_RouteIds).Select(j => j.Substring(0, j.IndexOf(']') + 1)).Distinct().Count() == 8);
        Check("... FlowHistory records the activation", int.Parse(Text("SELECT COUNT(*) FROM dbo.FlowHistory WHERE FlowId IN (SELECT Id FROM dbo.Flows WHERE CustomerID = @erp)")) >= 8);

        // the Flows screen's own endpoint still works the same (it calls the moved code): one flow off
        long l_FlowId = long.Parse(Text("SELECT TOP 1 Id FROM dbo.Flows WHERE CustomerID = @erp ORDER BY Id"));
        var l_FlowsController = new eSyncMate.Processor.Controllers.FlowsController(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<eSyncMate.Processor.Controllers.FlowsController>.Instance,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()) { ControllerContext = l_Controller.ControllerContext };
        var l_Model = new EditFlowDataModel { Id = l_FlowId, CustomerID = l_Erp, Title = Text($"SELECT Title FROM dbo.Flows WHERE Id = {l_FlowId}"), Description = "", Status = "In-Active", ModifiedBy = l_Developer,
            FlowDetails = Text($"SELECT STRING_AGG(RouteId, ',') FROM dbo.FlowDetails WHERE FlowId = {l_FlowId} AND ISNULL(Status, '') <> 'DELETED'").Split(',').Select(r => new SaveFlowDetailsDataModel
                { RouteId = int.Parse(r), Status = "In-Active", FrequencyType = "Minutely", RepeatCount = 15, StartDate = DateTime.Today, EndDate = DateTime.Today.AddYears(5) }).ToList() };
        var l_Screen = await l_FlowsController.UpdateFlow(l_Model);
        Check("Flows screen endpoint updateFlow (moved code): one flow In-Active, its routes In-Active without job", l_Screen.Code == 100
            && Text($"SELECT COUNT(*) FROM dbo.Routes R JOIN dbo.FlowDetails FD ON FD.RouteId = R.Id WHERE FD.FlowId = {l_FlowId} AND (R.Status <> 'In-Active' OR ISNULL(R.JobID, '') <> '')") == "0", l_Screen.Message);

        // deactivate everything
        var l_Deactivate = l_Controller.Deactivate(new() { ERPCustomerID = l_Erp });
        Check($"deactivate: {l_Deactivate.Message}", l_Deactivate.Code == 200);
        Check("... every route In-Active without job, no recurring job left", Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND (Status <> 'In-Active' OR ISNULL(JobID, '') <> '')") == "0"
            && RecurringJobsOf(l_RouteIds).Count == 0, string.Join(", ", RecurringJobsOf(l_RouteIds)));

        // ONE route of a flow (customer page route buttons): the other routes keep their status
        long l_BigFlow = long.Parse(Text(@"SELECT TOP 1 F.Id FROM dbo.Flows F JOIN dbo.FlowDetails FD ON FD.FlowId = F.Id AND ISNULL(FD.Status, '') <> 'DELETED'
            WHERE F.CustomerID = @erp GROUP BY F.Id ORDER BY COUNT(*) DESC, F.Id"));
        List<int> l_FlowRoutes = Text($"SELECT STRING_AGG(RouteId, ',') FROM dbo.FlowDetails WHERE FlowId = {l_BigFlow} AND ISNULL(Status, '') <> 'DELETED'").Split(',').Select(int.Parse).ToList();
        string l_OneKey = l_Objects.First(o => o.Key.StartsWith("route.") && o.Value == l_FlowRoutes[0]).Key;
        string l_FlowKey = l_Objects.First(o => o.Key.StartsWith("flow.") && o.Value == l_BigFlow).Key;
        int l_One = l_FlowRoutes[0];
        string l_Others = string.Join(",", l_FlowRoutes.Skip(1));
        string RouteState(int id) => Text($"SELECT Status + '|' + IIF(ISNULL(JobID, '') = '', 'nojob', 'job') FROM dbo.Routes WHERE Id = {id}");
        Check($"the test flow has several routes ({l_FlowRoutes.Count}, {l_FlowKey})", l_FlowRoutes.Count >= 2);

        var l_RouteOn = l_Controller.ActivateRoute(new() { ERPCustomerID = l_Erp, RouteItemKey = l_OneKey });
        Check($"activateRoute: {l_RouteOn.Message}", l_RouteOn.Code == 200, l_RouteOn.Message);
        Check("... only that route Active with its job; the other routes of the flow stay In-Active without job", RouteState(l_One) == "Active|job"
            && Text($"SELECT COUNT(*) FROM dbo.Routes WHERE Id IN ({l_Others}) AND (Status <> 'In-Active' OR ISNULL(JobID, '') <> '')") == "0",
            string.Join(" ", l_FlowRoutes.Select(r => $"{r}={RouteState(r)}")));
        Check("... flow row Active, its flow rows match the routes, no other route of the customer switched on",
            Text($"SELECT Status FROM dbo.Flows WHERE Id = {l_BigFlow}") == "Active"
            && Text($"SELECT COUNT(*) FROM dbo.FlowDetails WHERE FlowId = {l_BigFlow} AND ISNULL(Status, '') <> 'DELETED' AND Status <> IIF(RouteId = {l_One}, 'Active', 'In-Active')") == "0"
            && Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND Status = 'Active'") == "1"
            && Text($"SELECT COUNT(*) FROM dbo.FlowDetails WHERE FlowId = {l_BigFlow} AND ISNULL(Status, '') <> 'DELETED'") == l_FlowRoutes.Count.ToString());
        Check("... exactly one recurring job (that route)", RecurringJobsOf(l_RouteIds).Select(j => j.Substring(0, j.IndexOf(']') + 1)).Distinct().SequenceEqual(new[] { $"Route [{l_One}]" }),
            string.Join(", ", RecurringJobsOf(l_RouteIds)));

        var l_FlowRest = l_Controller.Activate(new() { ERPCustomerID = l_Erp, FlowItemKey = l_FlowKey });
        Check($"then the flow button: every route of the flow Active ({l_FlowRest.Message})", l_FlowRest.Code == 200
            && Text($"SELECT COUNT(*) FROM dbo.Routes WHERE Id IN ({string.Join(",", l_FlowRoutes)}) AND (Status <> 'Active' OR ISNULL(JobID, '') = '')") == "0");

        var l_RouteOff = l_Controller.DeactivateRoute(new() { ERPCustomerID = l_Erp, RouteItemKey = l_OneKey });
        Check($"deactivateRoute: {l_RouteOff.Message}", l_RouteOff.Code == 200 && RouteState(l_One) == "In-Active|nojob"
            && Text($"SELECT COUNT(*) FROM dbo.Routes WHERE Id IN ({l_Others}) AND (Status <> 'Active' OR ISNULL(JobID, '') = '')") == "0"
            && Text($"SELECT Status FROM dbo.Flows WHERE Id = {l_BigFlow}") == "Active", string.Join(" ", l_FlowRoutes.Select(r => $"{r}={RouteState(r)}")));
        Check("route buttons refuse a route that is not the customer's, and an empty route",
            l_Controller.ActivateRoute(new() { ERPCustomerID = l_Erp, RouteItemKey = "route.notThere" }).Code != 200
            && l_Controller.ActivateRoute(new() { ERPCustomerID = "KNO8068", RouteItemKey = l_OneKey }).Code != 200
            && l_Controller.ActivateRoute(new() { ERPCustomerID = l_Erp }).Code != 200);

        var l_FlowOff = l_Controller.Deactivate(new() { ERPCustomerID = l_Erp, FlowItemKey = l_FlowKey });
        Check($"flow button off: every route of the flow In-Active again ({l_FlowOff.Message})", l_FlowOff.Code == 200
            && Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND (Status <> 'In-Active' OR ISNULL(JobID, '') <> '')") == "0"
            && Text($"SELECT Status FROM dbo.Flows WHERE Id = {l_BigFlow}") == "In-Active" && RecurringJobsOf(l_RouteIds).Count == 0);

        // a test run of an In-Active route: queued (in memory, never run here), status unchanged
        var l_TestRun = l_Controller.TestRun(new() { ERPCustomerID = l_Erp, RouteItemKey = "route.fullInventory" });
        Check($"testRun: queued ({l_TestRun.Message})", l_TestRun.Code == 200 && Text($"SELECT Status FROM dbo.Routes WHERE Id = {l_Objects["route.fullInventory"]}") == "In-Active");
        Check("testRun of a route of another customer is refused", l_Controller.TestRun(new() { ERPCustomerID = l_Erp, RouteId = 115 }).Code != 200);

        // re-apply without secrets / adopt of an onboarded customer / runs
        var l_Re = l_Controller.ReApply(new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Api Knot", Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } } });
        Check($"reapply without secrets: {l_Re.Message}", l_Re.Code == 200);
        Check("adopt of an onboarded customer: refused", l_Controller.Adopt(Request()).Code != 200);

        // the customer page re-applies with template, id and label only: warehouses = the customer's own ship-node rows
        var l_Bare = l_Controller.ReApply(new() { TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Api Knot" });
        Check($"reapply without warehouses (customer page): {l_Bare.Message}", l_Bare.Code == 200
            && ((eSyncMate.Processor.Provisioning.ProvisioningApplyResult)l_Bare.Data!).Plan.Items.Where(i => i.ObjectType == "ShipNode").All(i => i.Action == "No change")
            && ((eSyncMate.Processor.Provisioning.ProvisioningApplyResult)l_Bare.Data!).Plan.Items.Any(i => i.ObjectType == "ShipNode"));
        // [P5-04] adopt candidates: existing customers with routes that are not under onboarding, with the suggested template + label
        var l_Candidates = Newtonsoft.Json.Linq.JArray.FromObject(l_Controller.AdoptCandidates().Data!);
        var l_Kno = l_Candidates.FirstOrDefault(c => (string?)c["ERPCustomerID"] == "KNO8068");
        Check($"adopt candidates: {l_Candidates.Count}, KNO8068 suggested knot / label '{l_Kno?["Label"]}', the onboarded test customer is not offered",
            (string?)l_Kno?["TemplateKey"] == "knot" && !string.IsNullOrWhiteSpace((string?)l_Kno?["Label"]) && !l_Candidates.Any(c => (string?)c["ERPCustomerID"] == l_Erp));
        var l_Header = Newtonsoft.Json.Linq.JObject.FromObject(l_Controller.Customer(new() { ERPCustomerID = l_Erp }).Data!)["Customer"];
        Check("customer: the registry entry for the page header (template, version, mode, label)", (string?)l_Header?["TemplateKey"] == "knot" && (string?)l_Header?["Mode"] == "Provisioned"
            && (string?)l_Header?["MarketplaceLabel"] == "ZZ Api Knot");
        string l_Runs = Newtonsoft.Json.JsonConvert.SerializeObject(l_Controller.Runs(new() { ERPCustomerID = l_Erp }).Data);
        Check("runs: every action is in the log, none holds the key", new[] { "\"Plan\"", "\"Apply\"", "\"Check\"", "\"Activate\"", "\"Deactivate\"", "\"TestRun\"", "\"ReApply\"", "\"Adopt\"" }.All(a => l_Runs.Contains(a))
            && Text($"SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND (ISNULL(PlanJson, '') LIKE '%{l_Key}%' OR ISNULL(Summary, '') LIKE '%{l_Key}%')") == "0");
    }
    finally
    {
        eSyncMate.Processor.Controllers.OnboardingController.CheckerFactory = null;
        eSyncMate.Processor.Provisioning.DeveloperAccess.ClearCache();
        Remove();
    }

    Check("the test customer and developer are removed again", Text("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp") == "0" && Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp") == "0"
        && Text("SELECT COUNT(*) FROM dbo.Users WHERE USERID = 'zzdevapi'") == "0");
}

// ── Task 00011 [P4-07]: Developer role (dev: test users ZZDEVUSER1 / 2, removed afterwards) ──
async Task DeveloperTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-07] Developer role ==");

    string l_ConnectionString = Golden.DevConnection();
    string l_Grant = File.ReadAllText(Path.Combine(Golden.TaskFolder(), "OB_09_Developer_Grant.sql"));

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    // the grant script as a developer runs it, with its four values set; returns the PRINT lines
    string Grant(string user, string action, bool apply)
    {
        string l_Sql = l_Grant.Replace("DECLARE @User   NVARCHAR(200) = N'';", $"DECLARE @User   NVARCHAR(200) = N'{user}';")
                              .Replace("DECLARE @Action VARCHAR(10)   = 'GRANT';", $"DECLARE @Action VARCHAR(10)   = '{action}';")
                              .Replace("DECLARE @Note   NVARCHAR(400) = N'';", "DECLARE @Note   NVARCHAR(400) = N'Task 00011 test';")
                              .Replace("DECLARE @Apply  BIT           = 0;", $"DECLARE @Apply  BIT           = {(apply ? 1 : 0)};");
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        var l_Messages = new List<string>();
        l_Connection.InfoMessage += (_, e) => l_Messages.Add(e.Message);
        using var l_Command = new System.Data.SqlClient.SqlCommand(l_Sql, l_Connection);
        l_Connection.Open();
        l_Command.ExecuteNonQuery();
        return string.Join(" | ", l_Messages);
    }

    void Remove() => Text("DELETE D FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId WHERE U.USERID LIKE 'zzdevuser%'; DELETE FROM dbo.Users WHERE USERID LIKE 'zzdevuser%'; SELECT 1");

    Check("OB_09 is applied on dev (table DeveloperUsers), Developer is not a row of Roles", Text("SELECT CASE WHEN OBJECT_ID('dbo.DeveloperUsers') IS NOT NULL THEN 1 ELSE 0 END") == "1"
        && Text("SELECT COUNT(*) FROM dbo.Roles WHERE Name = 'Developer'") == "0");

    Remove();
    try
    {
        int l_Dev = int.Parse(Text(@"DECLARE @id INT = (SELECT MAX(Id) + 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK));
            INSERT INTO dbo.Users (Id, FirstName, LastName, Email, Mobile, Password, Status, CreatedDate, CreatedBy, UserType, Company, CustomerName, IsSetupAllowed, USERID, MFAEnabled, ThemePreference, MustChangePassword)
            VALUES (@id, 'ZZ', 'Developer', 'zzdevuser1@test.invalid', '', 'x', 'Active', GETDATE(), 1, 'ADMIN', '', '', 1, 'zzdevuser1', 0, 'light', 0); SELECT @id;"));
        int l_Other = int.Parse(Text(@"DECLARE @id INT = (SELECT MAX(Id) + 1 FROM dbo.Users WITH (UPDLOCK, HOLDLOCK));
            INSERT INTO dbo.Users (Id, FirstName, LastName, Email, Mobile, Password, Status, CreatedDate, CreatedBy, UserType, Company, CustomerName, IsSetupAllowed, USERID, MFAEnabled, ThemePreference, MustChangePassword)
            VALUES (@id, 'ZZ', 'Inactive', 'zzdevuser2@test.invalid', '', 'x', 'In-Active', GETDATE(), 1, 'ADMIN', '', '', 1, 'zzdevuser2', 0, 'light', 0); SELECT @id;"));

        // the grant script
        string l_Dry = Grant("zzdevuser1", "GRANT", false);
        eSyncMate.Processor.Provisioning.DeveloperAccess.ClearCache();
        Check("grant script, dry run: says DRY RUN and grants nothing", l_Dry.Contains("DRY RUN") && !eSyncMate.Processor.Provisioning.DeveloperAccess.IsDeveloper(l_ConnectionString, l_Dev), l_Dry);
        string l_Done = Grant("zzdevuser1@test.invalid", "GRANT", true);
        eSyncMate.Processor.Provisioning.DeveloperAccess.ClearCache();
        Check("grant by e-mail: the user is a developer", l_Done.Contains("DONE: GRANT") && eSyncMate.Processor.Provisioning.DeveloperAccess.IsDeveloper(l_ConnectionString, l_Dev)
            && Text($"SELECT Note FROM dbo.DeveloperUsers WHERE UserId = {l_Dev}") == "Task 00011 test", l_Done);
        Check("grant again: nothing to do", !Grant("zzdevuser1", "GRANT", true).Contains("DONE") && Text($"SELECT COUNT(*) FROM dbo.DeveloperUsers WHERE UserId = {l_Dev}") == "1");
        Check("an In-Active user is not granted", !Grant("zzdevuser2", "GRANT", true).Contains("DONE") && Text($"SELECT COUNT(*) FROM dbo.DeveloperUsers WHERE UserId = {l_Other}") == "0");
        Check("an unknown user is refused", Grant("zz-nobody", "GRANT", true).Contains("REFUSED: no user"));
        Check("a listed user who is no longer Active is no developer", Text($"INSERT INTO dbo.DeveloperUsers (UserId) VALUES ({l_Other}); SELECT 1") == "1"
            && !eSyncMate.Processor.Provisioning.DeveloperAccess.IsDeveloper(l_ConnectionString, l_Other));
        Text($"DELETE FROM dbo.DeveloperUsers WHERE UserId = {l_Other}; SELECT 1");

        // the filter of the onboarding API
        eSyncMate.Processor.Provisioning.DeveloperOnlyAttribute.ConnectionString = l_ConnectionString;
        Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext Context(int? userId)
        {
            var l_Http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            if (userId != null)
                l_Http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("id", userId.Value.ToString()), new System.Security.Claims.Claim("roleName", "SuperAdmin") }, "Bearer"));
            var l_Action = new Microsoft.AspNetCore.Mvc.ActionContext(l_Http, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
            return new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(l_Action, new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>());
        }
        int? Status(Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext c) => (c.Result as Microsoft.AspNetCore.Mvc.ObjectResult)?.StatusCode;
        var l_Filter = new eSyncMate.Processor.Provisioning.DeveloperOnlyAttribute();

        var l_AsDeveloper = Context(l_Dev); l_Filter.OnAuthorization(l_AsDeveloper);
        var l_AsAdmin = Context(l_Other); l_Filter.OnAuthorization(l_AsAdmin);
        var l_Anonymous = Context(null); l_Filter.OnAuthorization(l_Anonymous);
        Check("[DeveloperOnly]: the developer passes", l_AsDeveloper.Result == null);
        Check("[DeveloperOnly]: a SuperAdmin who is not a developer gets 403", Status(l_AsAdmin) == 403);
        Check("[DeveloperOnly]: no signed-in user gets 401", Status(l_Anonymous) == 401);

        // the login token carries isDeveloper (the real token builder of AuthenticationController, with a test signing key)
        string TokenClaim(int userId)
        {
            string l_KeyBefore = CommonUtils.JwtKey, l_IssuerBefore = CommonUtils.JwtIssuer;
            try
            {
                CommonUtils.JwtKey = "zz-test-signing-key-for-the-token-check-0123456789"; CommonUtils.JwtIssuer = "zz-test";
                CommonUtils.ConnectionString = l_ConnectionString;
                var l_Auth = new eSyncMate.Processor.Controllers.AuthenticationController(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<eSyncMate.Processor.Controllers.AuthenticationController>.Instance);
                var l_Method = typeof(eSyncMate.Processor.Controllers.AuthenticationController).GetMethod("GenerateJSONWebToken", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                string l_Token = (string)l_Method.Invoke(l_Auth, new object[] { new LoginModel { Id = userId, FirstName = "", LastName = "", Mobile = "", Email = "", Status = "Active", UserType = "", Company = "", CustomerName = "", UserID = "" }, 15 })!;
                return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(l_Token).Claims.FirstOrDefault(c => c.Type == "isDeveloper")?.Value ?? "(missing)";
            }
            finally { CommonUtils.JwtKey = l_KeyBefore; CommonUtils.JwtIssuer = l_IssuerBefore; }
        }
        eSyncMate.Processor.Provisioning.DeveloperAccess.ClearCache();
        Check("login token: isDeveloper = true for the developer, false for anyone else", TokenClaim(l_Dev) == "true" && TokenClaim(l_Other) == "false", $"{TokenClaim(l_Dev)} / {TokenClaim(l_Other)}");

        // the user API refuses to delete a developer
        CommonUtils.ConnectionString = l_ConnectionString;
        var l_Users = new eSyncMate.Processor.Controllers.UserController(Microsoft.Extensions.Logging.Abstractions.NullLogger<eSyncMate.Processor.Controllers.UserController>.Instance)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
                { User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[] { new System.Security.Claims.Claim("id", "1") }, "Bearer")) } }
        };
        var l_Refused = await l_Users.DeleteUser(new DeleteUserModel { Id = l_Dev });
        Check("deleteUser of a developer is refused (\"remove the role first\") and the user stays", l_Refused.Code != 200 && (l_Refused.Message ?? "").Contains("Developer role")
            && Text($"SELECT Status FROM dbo.Users WHERE Id = {l_Dev}") == "Active", l_Refused.Message);

        // remove: the API refuses at once (after the 30-second cache)
        string l_Removed = Grant("zzdevuser1", "REMOVE", true);
        Check("remove script: the row is gone", l_Removed.Contains("DONE: REMOVE") && Text($"SELECT COUNT(*) FROM dbo.DeveloperUsers WHERE UserId = {l_Dev}") == "0", l_Removed);
        eSyncMate.Processor.Provisioning.DeveloperAccess.ClearCache();
        var l_AfterRemove = Context(l_Dev); l_Filter.OnAuthorization(l_AfterRemove);
        Check("... and the same token is refused (403) - no new login needed", Status(l_AfterRemove) == 403);
        var l_Deleted = await l_Users.DeleteUser(new DeleteUserModel { Id = l_Dev });
        Check("... now the user can be deleted", l_Deleted.Code == 200, l_Deleted.Message);
    }
    finally
    {
        eSyncMate.Processor.Provisioning.DeveloperOnlyAttribute.ConnectionString = null;
        eSyncMate.Processor.Provisioning.DeveloperAccess.ClearCache();
        Remove();
    }

    Check("the test users are removed again", Text("SELECT COUNT(*) FROM dbo.Users WHERE USERID LIKE 'zzdevuser%'") == "0" && Text("SELECT COUNT(*) FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId WHERE U.USERID LIKE 'zzdevuser%'") == "0");   // real developers (granted via OB_09) stay
}

// ── Task 00011 [P4-06]: connection checks - every HTTP call goes to a fake handler (nothing reaches a marketplace or SPARS);
//    test customers ZZCHK* on dev, removed afterwards ──
async Task CheckTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-06] Connection checks (fake HTTP) ==");

    string l_ConnectionString = Golden.DevConnection();
    string[] l_Customers = { "ZZCHKKNOT", "ZZCHKWAL", "ZZCHKAMA", "ZZCHKSHOP", "ZZCHKTAR" };

    string Text(string sql, string erp)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    void Remove(string erp)
    {
        Text(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
            DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
            DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp; DELETE FROM dbo.Routes WHERE CustomerName = @erp;
            DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
            DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
            DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
            DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;", erp);
    }

    // a customer of a template with fake values (no real key anywhere)
    eSyncMate.Processor.Provisioning.ProvisioningApplyResult Make(string template, string erp, Dictionary<string, string> values)
    {
        var l_Template = eSyncMate.Processor.Provisioning.TemplateLoader.Get(template)!;
        var l_Request = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = template, ERPCustomerID = erp, MarketplaceLabel = "ZZ Check " + erp };
        foreach (var l_Field in l_Template.Fields)
            l_Request.Values[l_Field.Key] = values.TryGetValue(l_Field.Key, out string? v) ? v : l_Field.Default ?? (l_Field.Type == "url" ? "https://zz-fake.test/" : "zz-fake-" + l_Field.Key + "-0123456789");
        if (l_Template.Warehouses != null) l_Request.Warehouses.Add(new() { WHSID = "L10", Target = "ZZNODE" });
        return new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(l_Request, 1);
    }

    // the fake network: answers by URL, records every request, refuses anything else
    var l_Sent = new List<(string Method, string Url, string Headers, string Body)>();
    int l_Answered = 0;     // every request the fake network answered (l_Sent is cleared per customer)
    Func<HttpRequestMessage, (int Status, string Body)> l_Answer = _ => (500, "no answer set");
    var l_Handler = new FakeHttp(async request =>
    {
        string l_Body = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
        l_Sent.Add((request.Method.Method, request.RequestUri!.ToString(), string.Join("; ", request.Headers.Select(h => h.Key + "=" + string.Join(",", h.Value))), l_Body));
        Interlocked.Increment(ref l_Answered);
        var (l_Status, l_Text) = l_Answer(request);
        return new HttpResponseMessage((System.Net.HttpStatusCode)l_Status) { Content = new StringContent(l_Text) };
    });
    var l_Checker = new eSyncMate.Processor.Provisioning.ProvisioningChecker(l_ConnectionString, CommonUtils.EncryptionKey, null, l_Handler)
    {
        ShopifyToken = _ => Task.FromResult("zz-fake-shopify-token-000"),
        AmazonTokenEndpoint = "https://zz-fake-amazon.test/auth/o2/token"
    };

    foreach (string l_Erp in l_Customers) Remove(l_Erp);
    try
    {
        // ---------------- Knot (Mirakl) + SPARS + SQL
        const string l_MiraklKey = "zz-fake-mirakl-key-0123456789";
        var l_Knot = Make("knot", "ZZCHKKNOT", new() { ["headerAuthorization"] = l_MiraklKey });
        Check("Knot test customer created", l_Knot.Success, l_Knot.Message);
        l_Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/api/account") ? (200, "{\"shop_id\": 2001, \"shop_name\": \"ZZ Knot Shop\"}")
                       : r.RequestUri!.AbsolutePath.EndsWith("/Get_Token") ? (200, "{\"Code\":\"100\",\"Token\":\"zz-spars-token-xyz\"}")
                       : r.RequestUri!.AbsolutePath.EndsWith("/full-inventory-feed") ? (200, "{\"Success\": false, \"Code\": 407, \"Message\": \"No items are configured against provided Customer ID.\"}")
                       : (599, "unexpected " + r.RequestUri);
        l_Sent.Clear();
        var l_KnotResults = await l_Checker.CheckAsync("ZZCHKKNOT", 1);
        var l_Mirakl = l_KnotResults.SingleOrDefault(x => x.Kind == "miraklAccount");
        Check("Knot: the Mirakl check passes with the shop name", l_Mirakl?.Ok == true && l_Mirakl.Detail.Contains("ZZ Knot Shop"), l_Mirakl?.Detail ?? "no result");
        Check("... it called GET <Mirakl URL>/api/account with the customer's key in Authorization",
            l_Sent.Any(s => s.Method == "GET" && s.Url == "https://knot-prod.mirakl.net/api/account" && s.Headers.Contains("Authorization=" + l_MiraklKey)),
            string.Join(" | ", l_Sent.Select(s => s.Method + " " + new Uri(s.Url).GetLeftPart(UriPartial.Path))));   // never the query: SPARS carries its key there
        var l_Spars = l_KnotResults.SingleOrDefault(x => x.Kind == "sparsInventory");
        Check("SPARS Code 407: the check fails with \"not configured in SPARS\"", l_Spars != null && !l_Spars.Ok && l_Spars.Detail.Contains("not configured in SPARS"), l_Spars?.Detail);
        Check("... SPARS was asked for a token, then page 1 of the customer's full feed with that token",
            l_Sent.Any(s => s.Url.Contains("/Get_Token?key=")) && l_Sent.Any(s => s.Url.Contains("/full-inventory-feed?AccessToken=zz-spars-token-xyz") && s.Body.Contains("\"CustomerID\":\"ZZCHKKNOT\"") && s.Body.Contains("\"PageNo\":1")));
        // the database connectors were copied from the most used SQL connector; on dev its connection string is the old one
        // (the dev password changed) - the check must say so, without the password
        var l_Sql = l_KnotResults.SingleOrDefault(x => x.Kind == "sql");
        string l_StoredConnection = (string?)Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(
            Text($"SELECT Data FROM dbo.Connectors WHERE Id = {l_Sql?.ConnectorId ?? 0}", ""), CommonUtils.EncryptionKey) ?? "{}")["ConnectionString"] ?? "";
        string l_StoredPassword = new System.Data.SqlClient.SqlConnectionStringBuilder(l_StoredConnection).Password;
        Check("SQL check: the copied connection either opens or the failure is reported without the password",
            l_Sql != null && (l_Sql.Ok || (l_Sql.Detail.Contains("SqlException") && (l_StoredPassword.Length == 0 || !l_Sql.Detail.Contains(l_StoredPassword)))), l_Sql?.Ok == true ? l_Sql.Detail : "failed as expected on dev (stale copied password)");

        // with the dev connection string in the customer's database connectors the SQL check passes
        foreach (int l_DbConnector in l_Knot.Objects.Where(o => o.Key.StartsWith("connector.db") || o.Key == "connector.eSyncMateDataConnection").Select(o => o.Value))
        {
            var l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text($"SELECT Data FROM dbo.Connectors WHERE Id = {l_DbConnector}", ""), CommonUtils.EncryptionKey)!);
            if ((string?)l_Data["ConnectivityType"] != "SqlServer") continue;
            l_Data["ConnectionString"] = l_ConnectionString;
            Text($"UPDATE dbo.Connectors SET Data = '{eSyncMate.Processor.Helpers.EncryptionHelper.EncryptConnectorData(l_Data.ToString(Newtonsoft.Json.Formatting.None), CommonUtils.EncryptionKey)}' WHERE Id = {l_DbConnector}", "");
        }
        var l_SqlAgain = (await l_Checker.CheckAsync("ZZCHKKNOT", 1)).SingleOrDefault(x => x.Kind == "sql");
        Check("SQL check with a working connection: passes (database opens, every procedure the connectors call exists)", l_SqlAgain?.Ok == true, l_SqlAgain?.Detail);
        Check("... no check result holds the Mirakl key or the SPARS token", !Newtonsoft.Json.JsonConvert.SerializeObject(l_KnotResults).Contains(l_MiraklKey)
            && !Newtonsoft.Json.JsonConvert.SerializeObject(l_KnotResults).Contains("zz-spars-token-xyz"));
        Check("... the runs are logged as Check / Failed (a check failed), without secrets",
            Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Action = 'Check' AND Result = 'Failed'", "ZZCHKKNOT") != "0"
            && Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND PlanJson LIKE '%zz-fake-mirakl%'", "ZZCHKKNOT") == "0");

        l_Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/api/account") ? (401, "{\"message\": \"Unauthorized: key " + l_MiraklKey + " is not valid\"}")
                       : r.RequestUri!.AbsolutePath.EndsWith("/Get_Token") ? (200, "{\"Code\":\"100\",\"Token\":\"zz-spars-token-xyz\"}")
                       : (200, "{\"Success\": true, \"Code\": 100, \"TotalPages\": 12, \"InventoryFeed\": [{}, {}]}");
        var l_Second = await l_Checker.CheckAsync("ZZCHKKNOT", 1);
        Check("Mirakl key refused (401): the check fails and the answer is shown with the key masked",
            l_Second.Single(x => x.Kind == "miraklAccount") is { Ok: false } m && m.Detail.Contains("HTTP 401") && !m.Detail.Contains(l_MiraklKey) && m.Detail.Contains("***"), l_Second.Single(x => x.Kind == "miraklAccount").Detail);
        Check("SPARS with items: the check passes (12 pages)", l_Second.Single(x => x.Kind == "sparsInventory") is { Ok: true } s && s.Detail.Contains("12 page"), l_Second.Single(x => x.Kind == "sparsInventory").Detail);

        // ---------------- Walmart
        var l_Wal = Make("walmart", "ZZCHKWAL", new());
        Check("Walmart test customer created", l_Wal.Success, l_Wal.Message);
        l_Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/token") ? (200, "{\"access_token\": \"zz-walmart-token\", \"expires_in\": 900}") : (200, "{\"Success\": true, \"TotalPages\": 1}");
        l_Sent.Clear();
        var l_WalResults = await l_Checker.CheckAsync("ZZCHKWAL", 1);
        Check("Walmart: the token check passes", l_WalResults.SingleOrDefault(x => x.Kind == "walmartToken")?.Ok == true, l_WalResults.SingleOrDefault(x => x.Kind == "walmartToken")?.Detail);
        Check("... POST token with Basic auth, WM_SVC.NAME and grant_type=client_credentials",
            l_Sent.Any(s => s.Method == "POST" && s.Url.EndsWith("/token") && s.Headers.Contains("Authorization=Basic ") && s.Headers.Contains("WM_SVC.NAME=WalmartAPI") && s.Body == "grant_type=client_credentials"));
        Check("... the Walmart token is not shown", !Newtonsoft.Json.JsonConvert.SerializeObject(l_WalResults).Contains("zz-walmart-token"));

        // ---------------- Amazon
        var l_Ama = Make("amazon", "ZZCHKAMA", new());
        Check("Amazon test customer created", l_Ama.Success, l_Ama.Message);
        l_Answer = r => r.RequestUri!.Host == "zz-fake-amazon.test" ? (400, "{\"error\": \"invalid_grant\", \"error_description\": \"The request has an invalid grant parameter : refresh_token\"}") : (200, "{\"Success\": true, \"TotalPages\": 1}");
        l_Sent.Clear();
        var l_AmaResults = await l_Checker.CheckAsync("ZZCHKAMA", 1);
        Check("Amazon: a refused refresh token fails the check with Amazon's answer", l_AmaResults.SingleOrDefault(x => x.Kind == "amazonLwa") is { Ok: false } a && a.Detail.Contains("invalid_grant"),
            l_AmaResults.SingleOrDefault(x => x.Kind == "amazonLwa")?.Detail);
        Check("... POST to the LWA endpoint with grant_type=refresh_token", l_Sent.Any(s => s.Method == "POST" && s.Url.StartsWith("https://zz-fake-amazon.test/") && s.Body.Contains("grant_type=refresh_token")));

        // ---------------- Shopify
        var l_Shop = Make("shopify", "ZZCHKSHOP", new());
        Check("Shopify test customer created", l_Shop.Success, l_Shop.Message);
        l_Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/graphql.json") ? (200, "{\"data\": {\"shop\": {\"name\": \"ZZ Store\", \"myshopifyDomain\": \"zz-store.myshopify.com\"}}}") : (200, "{\"Success\": true, \"TotalPages\": 1}");
        l_Sent.Clear();
        var l_ShopResults = await l_Checker.CheckAsync("ZZCHKSHOP", 1);
        Check("Shopify: the shop check passes with the shop name", l_ShopResults.SingleOrDefault(x => x.Kind == "shopifyShop") is { Ok: true } sh && sh.Detail.Contains("ZZ Store"), l_ShopResults.SingleOrDefault(x => x.Kind == "shopifyShop")?.Detail);
        Check("... GraphQL with the shop token in X-Shopify-Access-Token", l_Sent.Any(s => s.Url.EndsWith("/graphql.json") && s.Headers.Contains("X-Shopify-Access-Token=zz-fake-shopify-token-000")));

        // ---------------- Target
        var l_Tar = Make("target", "ZZCHKTAR", new());
        Check("Target test customer created", l_Tar.Success, l_Tar.Message);
        l_Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/orders") ? (200, "[]") : (200, "{\"Success\": true, \"TotalPages\": 1}");
        l_Sent.Clear();
        var l_TarResults = await l_Checker.CheckAsync("ZZCHKTAR", 1);
        Check("Target: the seller check passes", l_TarResults.SingleOrDefault(x => x.Kind == "targetSeller")?.Ok == true, l_TarResults.SingleOrDefault(x => x.Kind == "targetSeller")?.Detail);
        Check("... GET <seller orders URL>orders?per_page=1 with the customer's x-api-key", l_Sent.Any(s => s.Method == "GET" && s.Url.Contains("/sellers/") && s.Url.EndsWith("orders?per_page=1") && s.Headers.Contains("x-api-key=")));

        // ---------------- nothing went anywhere else; a customer not under onboarding gives no results
        // the checker's only way out is its HttpClient (built on the fake handler); Shopify token and Amazon endpoint are replaced
        Check($"every request of every check was answered by the fake network ({l_Answered} requests, none reached a real system)", l_Answered > 10 && l_Handler.Calls == l_Answered);
        Check("a customer not under onboarding: no checks, run logged as Failed", (await l_Checker.CheckAsync("ZZCHKNOBODY", 1)).Count == 0
            && Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Result = 'Failed'", "ZZCHKNOBODY") == "1");
        Text("DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp", "ZZCHKNOBODY");
    }
    finally
    {
        foreach (string l_Erp in l_Customers) Remove(l_Erp);
    }

    Check("the test customers are removed again", l_Customers.All(erp => Text("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp", erp) == "0"
        && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp", erp) == "0"));
}

// ── Task 00011 [P4-05]: adopt (dev: a legacy-style test customer ZZKNOT01, removed afterwards; real customers planned only) ──
void AdoptTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-05] Adopt ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_Erp = "ZZKNOT01", l_Key = "zz-test-mirakl-key-0123456789";

    eSyncMate.Processor.Provisioning.ProvisioningRequest Knot(string? key) => new()
    {
        TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Knot Test 01",
        Values = key == null ? new(StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = key },
        Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } }
    };

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    void Remove()
    {
        Text(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
            DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
            DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp; DELETE FROM dbo.Routes WHERE CustomerName = @erp;
            DELETE FROM dbo.Connectors WHERE Name LIKE 'ZZ Knot Test 01%' OR Name LIKE 'ZZ legacy%';
            DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
            DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
            DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID IN (@erp, 'ZZNOBODY'); DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;");
    }

    // the eleven existing customers on dev: an adopt plan reads only
    foreach ((string Erp, string Template, string Label) in new[] { ("AMA1005", "amazon", "Amazon"), ("AMA1006", "amazon", "Amazon MWA"), ("WAL4001MP", "walmart", "Walmart"),
        ("WAL4001MPCA", "walmart", "Walmart CA"), ("TAR6266P", "target", "Target"), ("TAR6266PAH", "target", "Target SEI"), ("LOW2221MP", "lowes", "Lowes"),
        ("MAC0149M", "macys", "Macys"), ("KNO8068", "knot", "Knot"), ("MIC1300MP", "michaels", "Michaels"), ("WKE1000", "shopify", "Shopify") })
    {
        var l_Real = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey)
            .Plan(new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = Template, ERPCustomerID = Erp, MarketplaceLabel = Label }, adopt: true);
        Check($"{Erp}: adopt plan without conflict ({l_Real.Summary})", l_Real.CanApply && !l_Real.Items.Any(i => i.Action == "Update" || i.Action == "No change"),
            string.Join(" | ", l_Real.Errors.Concat(l_Real.Items.Where(i => i.Action == "Conflict").Select(i => i.ItemKey + " " + i.Reason))));
    }

    Remove();
    try
    {
        // a customer as it is made by hand today: from the template, then the registry entry dropped and the rows changed
        var l_Made = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(Knot(l_Key), 1);
        Check("legacy test customer prepared", l_Made.Success, l_Made.Message);
        if (!l_Made.Success) return;

        var l_Knot = eSyncMate.Processor.Provisioning.TemplateLoader.Get("knot")!;
        var l_GetOrders = l_Knot.Routes.Single(r => r.RouteType == "KnotGetOrders");
        var l_Status = l_Knot.Routes.Single(r => r.RouteType == "KnotWHSWInventoryStatus");
        int l_GetOrdersRoute = l_Made.Objects["route." + l_GetOrders.Id], l_StatusRoute = l_Made.Objects["route." + l_Status.Id], l_MiraklId = l_Made.Objects["connector." + l_GetOrders.Source.Connector];
        int l_StatusConnector = l_Made.Objects["connector." + l_Status.Destination.Connector];

        Text(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
               DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc; DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp; DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;");
        Text($"UPDATE dbo.Connectors SET Name = 'ZZ legacy Knot Get Order' WHERE Id = {l_MiraklId}");
        Text($"UPDATE dbo.Routes SET Name = 'ZZ legacy - Get Orders', Status = 'Active', JobID = 'ZZJOB' WHERE Id = {l_GetOrdersRoute}");
        Text($"DELETE FROM dbo.FlowDetails WHERE RouteId = {l_StatusRoute}; DELETE FROM dbo.Routes WHERE Id = {l_StatusRoute}");
        string l_ExtraId = Text($@"DECLARE @id INT = (SELECT MAX(Id) + 1 FROM dbo.Routes WITH (UPDLOCK, HOLDLOCK));
            INSERT INTO dbo.Routes (Id, TypeId, Status, SourcePartyId, DestinationPartyId, SourceConnectorId, DestinationConnectorId, MapId, PartyGroupId, CreatedDate, CreatedBy, FrequencyType, RepeatCount, Name, RouteGroup, CustomerName)
            SELECT @id, 52, 'In-Active', SourcePartyId, DestinationPartyId, SourceConnectorId, DestinationConnectorId, 0, PartyGroupId, GETDATE(), 1, 'Minutely', 30, 'ZZ Knot Test 01 - Upload Inventory (old)', 'Inventory', CustomerName
            FROM dbo.Routes WHERE Id = {l_GetOrdersRoute}; SELECT @id;");
        int l_RoutesBefore = int.Parse(Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp"));

        // ambiguous: two Get Orders routes
        string l_DuplicateId = Text($@"DECLARE @id INT = (SELECT MAX(Id) + 1 FROM dbo.Routes WITH (UPDLOCK, HOLDLOCK));
            INSERT INTO dbo.Routes (Id, TypeId, Status, SourcePartyId, DestinationPartyId, SourceConnectorId, DestinationConnectorId, MapId, PartyGroupId, CreatedDate, CreatedBy, FrequencyType, RepeatCount, Name, RouteGroup, CustomerName)
            SELECT @id, TypeId, 'In-Active', SourcePartyId, DestinationPartyId, SourceConnectorId, DestinationConnectorId, 0, PartyGroupId, GETDATE(), 1, 'Minutely', 30, 'ZZ legacy - Get Orders (copy)', RouteGroup, CustomerName
            FROM dbo.Routes WHERE Id = {l_GetOrdersRoute}; SELECT @id;");
        var l_Ambiguous = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(Knot(null), adopt: true);
        Check("two routes of one type with other names: Conflict (ambiguous), adopt refused", !l_Ambiguous.CanApply
            && (l_Ambiguous.Items.Single(i => i.ItemKey == "route." + l_GetOrders.Id).Reason ?? "").Contains("several routes of this type"));
        var l_Refused = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Adopt(Knot(null), 1);
        // here also the Get Orders connector cannot be matched (renamed, and its route is the ambiguous one) -> it would be new and
        // needs the key: refused with the conflict AND that error, logged as Failed
        Check("... the adopt writes nothing, says why (1 Conflict) and is logged", !l_Refused.Success && l_Refused.Message.Contains("1 Conflict")
            && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "0"
            && Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Action = 'Adopt' AND Result IN ('Conflict', 'Failed')") == "1",
            l_Refused.Message + " / runs: " + Text("SELECT STRING_AGG(CONCAT(Action, ':', Result), ', ') FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp"));
        Text($"DELETE FROM dbo.Routes WHERE Id = {l_DuplicateId}");

        // the adopt plan
        var l_Plan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(Knot(null), adopt: true);
        Check($"adopt plan of the legacy customer can be applied without secrets ({l_Plan.Summary})", l_Plan.CanApply, string.Join(" | ", l_Plan.Errors));
        Check("... the renamed route and connector are Matched by type / by the route (names do not matter)",
            l_Plan.Items.Single(i => i.ItemKey == "route." + l_GetOrders.Id).Action == "Matched" && l_Plan.Items.Single(i => i.ItemKey == "route." + l_GetOrders.Id).ExistingId == l_GetOrdersRoute
            && l_Plan.Items.Single(i => i.ItemKey == "connector." + l_GetOrders.Source.Connector).ExistingId == l_MiraklId);
        Check("... and the plan shows how they differ from the template (Name)", l_Plan.Items.Single(i => i.ItemKey == "route." + l_GetOrders.Id).ChangedOutside.Contains("Name")
            && l_Plan.Items.Single(i => i.ItemKey == "connector." + l_GetOrders.Source.Connector).ChangedOutside.Contains("Name"));
        Check("... the deleted route and its flow row are Create; its connector (no route uses it) is Matched by name",
            l_Plan.Items.Where(i => i.Action == "Create").Select(i => i.ItemKey).OrderBy(x => x).SequenceEqual(new[] { "flowDetail." + l_Status.Id, "route." + l_Status.Id })
            && l_Plan.Items.Single(i => i.ItemKey == "connector." + l_Status.Destination.Connector).Action == "Matched");
        Check("... the extra route is listed, not touched", l_Plan.Extra.Count == 1 && l_Plan.Extra[0].Contains(l_ExtraId));
        Check("... the plan holds no secret", !Newtonsoft.Json.JsonConvert.SerializeObject(l_Plan).Contains(l_Key));

        // adopt
        var l_Adopt = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Adopt(Knot(null), 1);
        Check("adopt succeeds", l_Adopt.Success, l_Adopt.Message);
        Check("... registry: mode Adopted; matched rows Origin Adopted, the created ones Created",
            Text("SELECT Mode FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "Adopted"
            && Text($"SELECT Origin FROM dbo.ProvisionedObjects WHERE ObjectTable = 'Routes' AND ObjectId = {l_GetOrdersRoute}") == "Adopted"
            && Text($"SELECT Origin FROM dbo.ProvisionedObjects WHERE ItemKey = 'route.{l_Status.Id}' AND ProvisionedCustomerId = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp)") == "Created");
        Check("... nothing existing was changed (legacy names, Active, job, the key)", Text($"SELECT CONCAT(Name, '|', Status, '|', JobID) FROM dbo.Routes WHERE Id = {l_GetOrdersRoute}") == "ZZ legacy - Get Orders|Active|ZZJOB"
            && Text($"SELECT Name FROM dbo.Connectors WHERE Id = {l_MiraklId}") == "ZZ legacy Knot Get Order"
            && (eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text($"SELECT Data FROM dbo.Connectors WHERE Id = {l_MiraklId}"), CommonUtils.EncryptionKey) ?? "").Contains(l_Key));
        Check("... the missing route is created In-Active on the existing connector, nothing deleted (extra route still there)",
            Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp") == (l_RoutesBefore + 1).ToString()
            && Text($"SELECT CONCAT(R.Status, '|', R.DestinationConnectorId) FROM dbo.Routes R WHERE R.Id = {l_Adopt.Objects["route." + l_Status.Id]}") == $"In-Active|{l_StatusConnector}"
            && Text($"SELECT COUNT(*) FROM dbo.Routes WHERE Id = {l_ExtraId}") == "1" && Text($"SELECT COUNT(*) FROM dbo.ProvisionedObjects WHERE ObjectTable = 'Routes' AND ObjectId = {l_ExtraId}") == "0");

        // after the adopt: a normal plan sees everything as No change and reports the legacy names as changed outside onboarding
        var l_After = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(Knot(null));
        Check($"plan after the adopt: all No change, legacy differences reported ({l_After.Summary})", l_After.Items.All(i => i.Action == "No change")
            && l_After.Items.Single(i => i.ItemKey == "route." + l_GetOrders.Id).ChangedOutside.Contains("Name") && l_After.Registered == "Adopted");
        var l_Twice = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Adopt(Knot(null), 1);
        Check("adopt again is refused (already under onboarding - use re-apply)", !l_Twice.Success && l_Twice.Message.Contains("already under onboarding"));
        var l_Nobody = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(new() { TemplateKey = "knot", ERPCustomerID = "ZZNOBODY", MarketplaceLabel = "x" }, adopt: true);
        Check("adopt of a customer that does not exist is refused", l_Nobody.Errors.Any(e => e.Contains("does not exist")));
    }
    finally
    {
        Remove();
    }

    Check("the test customer is removed again", Text("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp") == "0" && Text("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp") == "0"
        && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "0");
}

// ── Task 00011 [P4-04]: re-apply after a template upgrade (dev database: test customer ZZKNOT01, removed afterwards) ──
void ReApplyTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-04] Re-apply ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_KeyA = "zz-test-mirakl-key-AAAA-0123456789", l_KeyB = "zz-test-mirakl-key-BBBB-9876543210";
    const string l_Erp = "ZZKNOT01";
    string l_Shipped = Path.Combine(AppContext.BaseDirectory, "Provisioning", "Templates");
    List<string> l_Folders = new();

    eSyncMate.Processor.Provisioning.ProvisioningRequest Knot(string? key) => new()
    {
        TemplateKey = "knot", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Knot Test 01",
        Values = key == null ? new(StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = key },
        Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } }
    };

    // a copy of the shipped templates with knot.json changed by the given action
    string Version(string version, Action<Newtonsoft.Json.Linq.JObject> change)
    {
        string l_Folder = Path.Combine(Path.GetTempPath(), "esm-reapply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(l_Folder);
        foreach (string l_File in Directory.GetFiles(l_Shipped, "*.json")) File.Copy(l_File, Path.Combine(l_Folder, Path.GetFileName(l_File)));
        var l_Knot = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(l_Folder, "knot.json")));
        l_Knot["version"] = version;
        change(l_Knot);
        File.WriteAllText(Path.Combine(l_Folder, "knot.json"), l_Knot.ToString());
        l_Folders.Add(l_Folder);
        return l_Folder;
    }

    string Text(string sql)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        return Convert.ToString(l_Command.ExecuteScalar()) ?? "";
    }

    void Exec(string sql) { Text(sql); }

    void Remove()
    {
        Exec(@"DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
            DELETE FROM dbo.Flows WHERE CustomerID = @erp; DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
            DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp; DELETE FROM dbo.Routes WHERE CustomerName = @erp;
            DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
            DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
            DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
            DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID IN (@erp, 'ZZKNOT09'); DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;");
    }

    string MiraklSecret(int connectorId)
    {
        string l_Data = Text("SELECT Data FROM dbo.Connectors WHERE Id = " + connectorId);
        var l_Json = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(l_Data, CommonUtils.EncryptionKey) ?? "{}");
        var l_Header = (l_Json.GetValue("Headers", StringComparison.OrdinalIgnoreCase) as Newtonsoft.Json.Linq.JArray)?.OfType<Newtonsoft.Json.Linq.JObject>()
            .FirstOrDefault(h => string.Equals((string?)h.GetValue("Name", StringComparison.OrdinalIgnoreCase), "Authorization", StringComparison.OrdinalIgnoreCase));
        return (string?)l_Header?.GetValue("Value", StringComparison.OrdinalIgnoreCase) ?? "";
    }

    Remove();
    try
    {
        // 1. version 1.0.0 (the shipped template)
        var l_First = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(Knot(l_KeyA), 1);
        Check("1.0.0 applied", l_First.Success, l_First.Message);
        if (!l_First.Success) return;

        var l_KnotTemplate = eSyncMate.Processor.Provisioning.TemplateLoader.Get("knot")!;
        var l_GetOrders = l_KnotTemplate.Routes.Single(r => r.RouteType == "KnotGetOrders");
        int l_MiraklId = l_First.Objects["connector." + l_GetOrders.Source.Connector];
        int l_RouteId = l_First.Objects["route." + l_GetOrders.Id];
        string l_OldUrl = Text("SELECT Data FROM dbo.Connectors WHERE Id = " + l_MiraklId);
        Check("... the Get Orders connector holds key A", MiraklSecret(l_MiraklId) == l_KeyA);

        // 2. what the Flows screen does on activation: Active, a job, an own schedule
        Exec($"UPDATE dbo.Routes SET Status = 'Active', JobID = 'ZZJOB', RepeatCount = 7 WHERE Id = {l_RouteId}");
        Exec($"UPDATE dbo.FlowDetails SET Status = 'Active', RepeatCount = 7 WHERE RouteId = {l_RouteId}");
        Exec($"UPDATE dbo.Flows SET Status = 'Active' WHERE Id = (SELECT FlowId FROM dbo.FlowDetails WHERE RouteId = {l_RouteId})");

        // 3. version 1.1.0: other URL for the Mirakl connector, other group and schedule for Get Orders
        string l_V11 = Version("1.1.0", k =>
        {
            var l_Connector = (Newtonsoft.Json.Linq.JObject)k["connectors"]!.First(c => (string?)c["id"] == l_GetOrders.Source.Connector);
            l_Connector["data"]!["Url"] = "api/orders?zz=1";
            var l_Route = (Newtonsoft.Json.Linq.JObject)k["routes"]!.First(r => (string?)r["id"] == l_GetOrders.Id);
            l_Route["group"] = "Orders ZZ";
            l_Route["schedule"] = new Newtonsoft.Json.Linq.JObject { ["frequency"] = "Minutely", ["repeat"] = 45 };
        });

        var l_Plan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).Plan(Knot(null));
        Check($"plan 1.1.0 without the secret: allowed for a customer under onboarding ({l_Plan.Summary})", l_Plan.CanApply, string.Join(" | ", l_Plan.Errors));
        Check("... Update for the connector, the route and its flow row; everything else No change",
            l_Plan.Items.Where(i => i.Action == "Update").Select(i => i.ItemKey).OrderBy(x => x).SequenceEqual(new[] { "connector." + l_GetOrders.Source.Connector, "flowDetail." + l_GetOrders.Id, "route." + l_GetOrders.Id }.OrderBy(x => x))
            && l_Plan.Items.Count(i => i.Action == "No change") == l_Plan.Items.Count - 3,
            string.Join(", ", l_Plan.Items.Where(i => i.Action != "No change").Select(i => i.ItemKey + " " + i.Action)));
        Check("... the plan shows the kept secret masked, never the key", !Newtonsoft.Json.JsonConvert.SerializeObject(l_Plan).Contains(l_KeyA)
            && l_Plan.Items.Single(i => i.ItemKey == "connector." + l_GetOrders.Source.Connector).Display.ToString().Contains("{{secret:headerAuthorization}}"));

        var l_ReApply = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).ReApply(Knot(null), 1);
        Check("re-apply 1.1.0 without the secret succeeds", l_ReApply.Success, l_ReApply.Message);
        Check("... the connector has the new URL", Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text("SELECT Data FROM dbo.Connectors WHERE Id = " + l_MiraklId), CommonUtils.EncryptionKey)!)["Url"]!.ToString() == "api/orders?zz=1");
        Check("... and still key A (the blank secret kept the stored value)", MiraklSecret(l_MiraklId) == l_KeyA);
        Check("... the route has the new group", Text($"SELECT RouteGroup FROM dbo.Routes WHERE Id = {l_RouteId}") == "Orders ZZ");
        Check("... but keeps Status Active, JobID ZZJOB and its own schedule (every 7)", Text($"SELECT CONCAT(Status, '|', JobID, '|', RepeatCount) FROM dbo.Routes WHERE Id = {l_RouteId}") == "Active|ZZJOB|7");
        Check("... the flow row keeps Active and every 7, the flow stays Active", Text($"SELECT CONCAT(FD.Status, '|', FD.RepeatCount, '|', F.Status) FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE FD.RouteId = {l_RouteId}") == "Active|7|Active");
        Check("... the registry records version 1.1.0", Text("SELECT TemplateVersion FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "1.1.0"
            && Text($"SELECT TemplateVersion FROM dbo.ProvisionedObjects WHERE ObjectTable = 'Routes' AND ObjectId = {l_RouteId}") == "1.1.0");
        Check("... the run is logged as ReApply / Success", Text("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Action = 'ReApply' AND Result = 'Success'") == "1");

        var l_After = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).Plan(Knot(null));
        Check($"plan 1.1.0 again: everything No change ({l_After.Summary})", l_After.Items.All(i => i.Action == "No change"));

        // 3b. edits made outside onboarding (like the Setup screens do): reported, kept, and restored only when asked
        {
            var l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text("SELECT Data FROM dbo.Connectors WHERE Id = " + l_MiraklId), CommonUtils.EncryptionKey)!);
            l_Data["Url"] = "api/orders?edited-by-hand=1";
            Exec($"UPDATE dbo.Connectors SET Data = '{eSyncMate.Processor.Helpers.EncryptionHelper.EncryptConnectorData(l_Data.ToString(Newtonsoft.Json.Formatting.None), CommonUtils.EncryptionKey)}' WHERE Id = {l_MiraklId}");
            Exec($"UPDATE dbo.Routes SET RouteGroup = 'Edited by hand' WHERE Id = {l_RouteId}");

            var l_Edited = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).Plan(Knot(null));
            var l_EditedConnector = l_Edited.Items.Single(i => i.ItemKey == "connector." + l_GetOrders.Source.Connector);
            var l_EditedRoute = l_Edited.Items.Single(i => i.ItemKey == "route." + l_GetOrders.Id);
            Check("hand edits: the plan reports them per field (connector Url, route group), still No change", l_EditedConnector.ChangedOutside.SequenceEqual(new[] { "Url" })
                && l_EditedRoute.ChangedOutside.SequenceEqual(new[] { "Route group" }) && l_Edited.Items.All(i => i.Action == "No change"),
                string.Join(" | ", l_Edited.Items.Where(i => i.ChangedOutside.Count > 0).Select(i => i.ItemKey + ": " + string.Join(",", i.ChangedOutside))));
            Check("... with a warning that names the field (never a secret)", l_Edited.Warnings.Count(w => w.Contains("changed outside onboarding")) == 2 && !Newtonsoft.Json.JsonConvert.SerializeObject(l_Edited).Contains(l_KeyA));

            var l_Keep = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).ReApply(Knot(null), 1);
            Check("re-apply WITHOUT the restore option leaves the hand edits", l_Keep.Success && Text($"SELECT RouteGroup FROM dbo.Routes WHERE Id = {l_RouteId}") == "Edited by hand"
                && Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text("SELECT Data FROM dbo.Connectors WHERE Id = " + l_MiraklId), CommonUtils.EncryptionKey)!)["Url"]!.ToString() == "api/orders?edited-by-hand=1");

            var l_RestoreRequest = Knot(null); l_RestoreRequest.RestoreChangedOutside = true;
            var l_RestorePlan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).Plan(l_RestoreRequest);
            Check("with RestoreChangedOutside: exactly those two rows are Update (\"restore the template values\")",
                l_RestorePlan.Items.Where(i => i.Action == "Update").Select(i => i.ItemKey).OrderBy(x => x).SequenceEqual(new[] { "connector." + l_GetOrders.Source.Connector, "route." + l_GetOrders.Id }.OrderBy(x => x))
                && l_RestorePlan.Items.Where(i => i.Action == "Update").All(i => (i.Reason ?? "").StartsWith("restore the template values")));
            var l_Restored = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).ReApply(l_RestoreRequest, 1);
            Check("... applied: the template URL and group are back", l_Restored.Success && Text($"SELECT RouteGroup FROM dbo.Routes WHERE Id = {l_RouteId}") == "Orders ZZ"
                && Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text("SELECT Data FROM dbo.Connectors WHERE Id = " + l_MiraklId), CommonUtils.EncryptionKey)!)["Url"]!.ToString() == "api/orders?zz=1", l_Restored.Message);
            Check("... the key, Status, JobID and schedule are untouched", MiraklSecret(l_MiraklId) == l_KeyA && Text($"SELECT CONCAT(Status, '|', JobID, '|', RepeatCount) FROM dbo.Routes WHERE Id = {l_RouteId}") == "Active|ZZJOB|7");
            Check("... and the plan is clean again", new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).Plan(Knot(null)).Items.All(i => i.Action == "No change" && i.ChangedOutside.Count == 0));

            // a template value that is EMPTY is restored too (the edit screen cannot empty a Url: it keeps the stored value of a blank field)
            string l_V13 = Version("1.3.0", k => { });     // shipped template: the Get Orders connector has an empty Url
            l_Data["Url"] = "api/orders?edited-by-hand=2";
            Exec($"UPDATE dbo.Connectors SET Data = '{eSyncMate.Processor.Helpers.EncryptionHelper.EncryptConnectorData(l_Data.ToString(Newtonsoft.Json.Formatting.None), CommonUtils.EncryptionKey)}' WHERE Id = {l_MiraklId}");
            var l_Empty = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey, l_V13).ReApply(l_RestoreRequest, 1);
            Check("an EMPTY template value is written too (Url back to empty, key kept)", l_Empty.Success
                && Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Text("SELECT Data FROM dbo.Connectors WHERE Id = " + l_MiraklId), CommonUtils.EncryptionKey)!)["Url"]!.ToString() == ""
                && MiraklSecret(l_MiraklId) == l_KeyA, l_Empty.Message);
            var l_Back = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).ReApply(Knot(null), 1);
            Check("... back on 1.1.0 for the next checks", l_Back.Success, l_Back.Message);
        }

        // 4. a new key given on re-apply is seen and written
        var l_NewKeyPlan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).Plan(Knot(l_KeyB));
        var l_Changed = l_NewKeyPlan.Items.Where(i => i.Action == "Update").ToList();
        Check("plan with key B: the connectors holding the key are Update (\"new value for headerAuthorization\")",
            l_Changed.Count > 0 && l_Changed.All(i => i.ObjectType == "Connector" && (i.Reason ?? "").Contains("headerAuthorization")), string.Join(", ", l_NewKeyPlan.Items.Where(i => i.Action != "No change").Select(i => i.ItemKey + " " + i.Reason)));
        var l_KeyBApply = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey, l_V11).ReApply(Knot(l_KeyB), 1);
        Check("re-apply with key B: the connector holds key B", l_KeyBApply.Success && MiraklSecret(l_MiraklId) == l_KeyB, l_KeyBApply.Message);
        Check("... route still Active / ZZJOB / every 7", Text($"SELECT CONCAT(Status, '|', JobID, '|', RepeatCount) FROM dbo.Routes WHERE Id = {l_RouteId}") == "Active|ZZJOB|7");

        // 5. a version that adds a connector needs its secret
        string l_V12 = Version("1.2.0", k =>
        {
            var l_Copy = (Newtonsoft.Json.Linq.JObject)k["connectors"]!.First(c => (string?)c["id"] == l_GetOrders.Source.Connector).DeepClone();
            l_Copy["id"] = "zzExtra"; l_Copy["name"] = "{{marketplaceLabel}} - ZZ Extra";
            ((Newtonsoft.Json.Linq.JArray)k["connectors"]!).Add(l_Copy);
            var l_Route = (Newtonsoft.Json.Linq.JObject)k["routes"]!.First(r => (string?)r["id"] == l_GetOrders.Id).DeepClone();
            l_Route["id"] = "zzExtraOrders"; l_Route["name"] = "{{marketplaceLabel}} - ZZ Extra Orders"; l_Route["source"]!["connector"] = "zzExtra";
            ((Newtonsoft.Json.Linq.JArray)k["routes"]!).Add(l_Route);
            ((Newtonsoft.Json.Linq.JArray)k["flows"]![0]!["routes"]!).Add("zzExtraOrders");
        });
        var l_NewConnectorPlan = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V12).Plan(Knot(null));
        Check("1.2.0 adds a connector: without the secret the plan is refused (\"is new, so its secret(s) must be given\")",
            !l_NewConnectorPlan.CanApply && l_NewConnectorPlan.Errors.Any(e => e.Contains("ZZ Extra") && e.Contains("headerAuthorization")), string.Join(" | ", l_NewConnectorPlan.Errors));
        var l_WithSecret = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey, l_V12).Plan(Knot(l_KeyB));
        Check($"... with the secret: Create for the new connector, route and flow row only ({l_WithSecret.Summary})", l_WithSecret.CanApply
            && l_WithSecret.Items.Where(i => i.Action == "Create").Select(i => i.ItemKey).OrderBy(x => x).SequenceEqual(new[] { "connector.zzExtra", "flowDetail.zzExtraOrders", "route.zzExtraOrders" }));

        // 6. wrong template / customer not under onboarding
        var l_Wrong = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(new() { TemplateKey = "michaels", ERPCustomerID = l_Erp, MarketplaceLabel = "ZZ Knot Test 01" });
        Check("re-apply with another template is refused", l_Wrong.Errors.Any(e => e.Contains("is under template \"knot\"")));
        var l_NotOnboarded = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).ReApply(new() { TemplateKey = "knot", ERPCustomerID = "ZZKNOT09", MarketplaceLabel = "x" }, 1);
        Check("re-apply of a customer not under onboarding is refused", !l_NotOnboarded.Success && l_NotOnboarded.Message.Contains("not under onboarding"));
        var l_NoSecretNew = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(new() { TemplateKey = "knot", ERPCustomerID = "ZZKNOT09", MarketplaceLabel = "ZZ Knot Test 09", Warehouses = { new() { WHSID = "L10", Target = "x" } } });
        Check("a NEW customer still has to give its secrets", l_NoSecretNew.Errors.Any(e => e.Contains("(headerAuthorization): is required")));
    }
    finally
    {
        Remove();
        foreach (string l_Folder in l_Folders) { try { Directory.Delete(l_Folder, true); } catch (IOException) { } }
    }

    Check("the test customer is removed again", Text("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp") == "0" && Text("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp") == "0");
}

// ── Task 00011 [P4-03]: apply (dev database: creates Knot test customers ZZKNOT01..03 and removes them again) ──
void ApplyTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-03] Apply ==");

    string l_ConnectionString = Golden.DevConnection();
    const string l_FakeKey = "zz-test-mirakl-key-0123456789";
    string[] l_TestCustomers = { "ZZKNOT01", "ZZKNOT02", "ZZKNOT03" };

    eSyncMate.Processor.Provisioning.ProvisioningRequest Knot(string erp) => new()
    {
        TemplateKey = "knot", ERPCustomerID = erp, MarketplaceLabel = "ZZ Knot Test " + erp.Substring(6),
        Values = new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = l_FakeKey },
        Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" } }
    };

    int Count(string sql, string erp)
    {
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
        l_Command.Parameters.AddWithValue("@erp", erp);
        l_Connection.Open();
        return Convert.ToInt32(l_Command.ExecuteScalar());
    }

    // removes a TEST customer: only rows recorded for it in the registry, plus its rows by customer id (never another customer's)
    void Remove(string erp)
    {
        if (!erp.StartsWith("ZZ")) throw new InvalidOperationException("only ZZ test customers are removed");
        using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
        using var l_Command = new System.Data.SqlClient.SqlCommand(@"
            DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp);
            DELETE FD FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp;
            DELETE FROM dbo.Flows WHERE CustomerID = @erp;
            DELETE FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp; DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
            DELETE FROM dbo.WalmartShipNodes WHERE CustomerID = @erp;
            DELETE FROM dbo.CustomerSettings WHERE CustomerID = @erp;
            DELETE FROM dbo.Routes WHERE CustomerName = @erp;
            DELETE C FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id WHERE O.ProvisionedCustomerId = @pc;
            DELETE G FROM dbo.PartnerGroups G JOIN dbo.Customers K ON K.Id = G.SourcePartyId WHERE K.ERPCustomerID = @erp;
            DELETE FROM dbo.Customers WHERE ERPCustomerID = @erp; DECLARE @ft NVARCHAR(MAX) = N''; SELECT @ft = @ft + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; ' FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @erp, N'SCSInventoryFeed_' + @erp + N'_Log'); IF @ft <> N'' BEGIN EXEC sys.sp_executesql @ft; IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1; END
            DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
            DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp;
            DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;", l_Connection);
        l_Command.Parameters.AddWithValue("@erp", erp);
        l_Connection.Open();
        l_Command.ExecuteNonQuery();
    }

    foreach (string l_Erp in l_TestCustomers) Remove(l_Erp);

    try
    {
        // 1. a failure half-way leaves nothing behind
        var l_Failing = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey);
        int l_Written = 0;
        l_Failing.AfterItem = item => { if (++l_Written == 12) throw new InvalidOperationException("forced test failure after 12 objects"); };
        var l_Failed = l_Failing.Apply(Knot("ZZKNOT01"), 1);
        Check("a failure after 12 objects: apply reports it", !l_Failed.Success && l_Failed.Message.Contains("forced test failure"), l_Failed.Message);
        Check("... and nothing is left (customer, connectors, registry)", Count("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp", "ZZKNOT01") == 0
            && Count("SELECT COUNT(*) FROM dbo.Connectors WHERE Name LIKE 'ZZ Knot Test 01 - %'", "ZZKNOT01") == 0
            && Count("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp", "ZZKNOT01") == 0);
        Check("... the run log keeps the failure", Count("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Action = 'Apply' AND Result = 'Failed'", "ZZKNOT01") == 1);

        // 1b. [P7] another onboarding action finishes between the plan and the lock: planned again under the lock, nothing written
        void Exec(string sql)
        {
            using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
            using var l_Command = new System.Data.SqlClient.SqlCommand(sql, l_Connection);
            l_Connection.Open();
            l_Command.ExecuteNonQuery();
        }
        var l_Racing = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey);
        l_Racing.BeforeReplan = () => Exec("INSERT INTO dbo.Connectors (Id, TypeId, Name, Data, CreatedDate, CreatedBy) SELECT MAX(Id) + 1, 1, 'ZZ Knot Test 01 - Get Order', '{}', GETDATE(), 1 FROM dbo.Connectors");
        var l_Raced = l_Racing.Apply(Knot("ZZKNOT01"), 1);
        Check("a row made between the plan and the lock: refused, plan again", !l_Raced.Success && l_Raced.Message.Contains("Make the plan again"), l_Raced.Message);
        Check("... and nothing of the customer is written", Count("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp", "ZZKNOT01") == 0
            && Count("SELECT COUNT(*) FROM dbo.Connectors WHERE Name LIKE 'ZZ Knot Test 01 - %'", "ZZKNOT01") == 1);
        Exec("DELETE FROM dbo.Connectors WHERE Name = 'ZZ Knot Test 01 - Get Order'");

        // 2. apply for real
        var l_Applier = new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey);
        var l_Result = l_Applier.Apply(Knot("ZZKNOT01"), 1);
        Check($"apply of a new Knot customer succeeds ({l_Result.Plan.Summary})", l_Result.Success, l_Result.Message);
        Check("... customer row with marketplace code KNOT", Count("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp AND MarketplaceCode = 'KNOT'", "ZZKNOT01") == 1);
        Check("... 8 routes, all In-Active and without a Hangfire job", Count("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp", "ZZKNOT01") == 8
            && Count("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp AND (Status <> 'In-Active' OR JobID IS NOT NULL)", "ZZKNOT01") == 0);
        Check("... all 8 routes show on the Routes screen (VW_Routes joins parties, connectors, partner group, route type)",
            Count("SELECT COUNT(*) FROM dbo.VW_Routes WHERE CustomerName = @erp", "ZZKNOT01") == 8);
        Check("... 3 flows and 8 flow rows, all In-Active", Count("SELECT COUNT(*) FROM dbo.Flows WHERE CustomerID = @erp AND Status = 'In-Active'", "ZZKNOT01") == 3
            && Count("SELECT COUNT(*) FROM dbo.FlowDetails FD JOIN dbo.Flows F ON F.Id = FD.FlowId WHERE F.CustomerID = @erp AND FD.Status = 'In-Active'", "ZZKNOT01") == 8);
        Check("... ship node L10 for the customer", Count("SELECT COUNT(*) FROM dbo.TargetPlusShipNodes WHERE CustomerID = @erp AND WHSID = 'L10' AND ShipNode = 'ZZ-L10'", "ZZKNOT01") == 1);
        Check("... registry: the customer and one row per object", Count("SELECT COUNT(*) FROM dbo.ProvisionedObjects O JOIN dbo.ProvisionedCustomers C ON C.Id = O.ProvisionedCustomerId WHERE C.ERPCustomerID = @erp", "ZZKNOT01") == l_Result.Plan.Items.Count);

        // connectors are stored encrypted; the secret is inside, not in clear text
        int l_MiraklId = l_Result.Objects.Where(o => o.Key.StartsWith("connector.")).Select(o => o.Value).First(id =>
        {
            using var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString);
            using var l_Command = new System.Data.SqlClient.SqlCommand("SELECT Data FROM dbo.Connectors WHERE Id = " + id, l_Connection);
            l_Connection.Open();
            return (eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Convert.ToString(l_Command.ExecuteScalar()) ?? "", CommonUtils.EncryptionKey) ?? "").Contains(l_FakeKey);
        });
        Check("... every connector is stored encrypted (ENC:) and the Mirakl key is inside", Count("SELECT COUNT(*) FROM dbo.Connectors C JOIN dbo.ProvisionedObjects O ON O.ObjectTable = 'Connectors' AND O.ObjectId = C.Id JOIN dbo.ProvisionedCustomers P ON P.Id = O.ProvisionedCustomerId WHERE P.ERPCustomerID = @erp AND C.Data NOT LIKE 'ENC:%'", "ZZKNOT01") == 0 && l_MiraklId > 0);
        Check("... the run log holds the plan without the secret", Count($"SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp AND Result = 'Success' AND PlanJson NOT LIKE '%{l_FakeKey}%'", "ZZKNOT01") == 1);

        // 3. plan again = No change; apply again changes nothing
        var l_Again = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey).Plan(Knot("ZZKNOT01"));
        Check($"plan again after the apply: everything is No change ({l_Again.Summary})", l_Again.Items.All(i => i.Action == "No change") && l_Again.Registered == "Provisioned");
        int l_RoutesBefore = Count("SELECT COUNT(*) FROM dbo.Routes", "");
        var l_Second = l_Applier.Apply(Knot("ZZKNOT01"), 1);
        Check("apply again: succeeds and writes no new row", l_Second.Success && Count("SELECT COUNT(*) FROM dbo.Routes", "") == l_RoutesBefore, l_Second.Message);

        // 4. two applies at the same time do not collide (Ids under the application lock)
        var l_Tasks = new[] { "ZZKNOT02", "ZZKNOT03" }.Select(erp => Task.Run(() => new eSyncMate.Processor.Provisioning.ProvisioningApplier(l_ConnectionString, CommonUtils.EncryptionKey).Apply(Knot(erp), 1))).ToArray();
        Task.WaitAll(l_Tasks);
        Check("two parallel applies both succeed", l_Tasks.All(x => x.Result.Success), string.Join(" | ", l_Tasks.Select(x => x.Result.Message)));
        Check("... with different route and connector ids", l_Tasks[0].Result.Objects.Where(o => o.Key.StartsWith("route.") || o.Key.StartsWith("connector.")).Select(o => o.Value)
            .Intersect(l_Tasks[1].Result.Objects.Where(o => o.Key.StartsWith("route.") || o.Key.StartsWith("connector.")).Select(o => o.Value)).Count() == 0);

        // 5. a plan with conflicts is refused and logged
        var l_Conflict = l_Applier.Apply(new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = "knot", ERPCustomerID = "KNO8068", MarketplaceLabel = "Knot",
            Values = new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = l_FakeKey }, Warehouses = { new() { WHSID = "L10", Target = "x" } } }, 1);
        Check("apply for the existing KNO8068 (not onboarded) is refused as Conflict", !l_Conflict.Success && Count("SELECT COUNT(*) FROM dbo.ProvisioningRuns WHERE Id = " + l_Conflict.RunId + " AND Result = 'Conflict'", "") == 1, l_Conflict.Message);
        using (var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString))
        using (var l_Command = new System.Data.SqlClient.SqlCommand("DELETE FROM dbo.ProvisioningRuns WHERE Id = " + l_Conflict.RunId, l_Connection)) { l_Connection.Open(); l_Command.ExecuteNonQuery(); }
    }
    finally
    {
        foreach (string l_Erp in l_TestCustomers) Remove(l_Erp);
    }

    Check("the test customers are removed again", l_TestCustomers.All(erp => Count("SELECT COUNT(*) FROM dbo.Customers WHERE ERPCustomerID = @erp", erp) == 0
        && Count("SELECT COUNT(*) FROM dbo.Routes WHERE CustomerName = @erp", erp) == 0 && Count("SELECT COUNT(*) FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp", erp) == 0));
}

// ── Task 00011 [P4-02]: plan (dev database, reads only) ──
void PlannerTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-02] Plan ==");

    string l_ConnectionString = Golden.DevConnection();
    var l_Planner = new eSyncMate.Processor.Provisioning.ProvisioningPlanner(l_ConnectionString, CommonUtils.EncryptionKey);
    const string l_FakeKey = "zz-test-mirakl-key-0123456789";

    eSyncMate.Processor.Provisioning.ProvisioningRequest NewKnot() => new()
    {
        TemplateKey = "knot", ERPCustomerID = "ZZKNOT01", MarketplaceLabel = "ZZ Knot Test",
        Values = new(StringComparer.OrdinalIgnoreCase) { ["headerAuthorization"] = l_FakeKey, ["erpFullFeedTime"] = "05:40" },
        Warehouses = { new() { WHSID = "L10", Target = "ZZ-L10" }, new() { WHSID = "l21", Target = "ZZ-L21" } }
    };

    var l_Plan = l_Planner.Plan(NewKnot());
    string l_Json = Newtonsoft.Json.JsonConvert.SerializeObject(l_Plan);

    Check($"new Knot customer: plan can be applied ({l_Plan.Summary})", l_Plan.CanApply && l_Plan.Errors.Count == 0, string.Join(" | ", l_Plan.Errors));
    Check("... every object is Create", l_Plan.Items.Count > 0 && l_Plan.Items.All(i => i.Action == eSyncMate.Processor.Provisioning.ProvisioningPlan.Create));
    Check("... objects: customer, 1 partner group (Knot uses SPARS only), 14 connectors, 8 routes, 3 flows with 8 route rows, 2 ship nodes",
        l_Plan.Items.Count(i => i.ObjectType == "Customer") == 1 && l_Plan.Items.Count(i => i.ObjectType == "PartnerGroup") == 1 && l_Plan.Items.Count(i => i.ObjectType == "Connector") == 14
        && l_Plan.Items.Count(i => i.ObjectType == "Route") == 8 && l_Plan.Items.Count(i => i.ObjectType == "Flow") == 3 && l_Plan.Items.Count(i => i.ObjectType == "FlowDetail") == 8
        && l_Plan.Items.Count(i => i.ObjectType == "ShipNode") == 2,
        string.Join(", ", l_Plan.Items.GroupBy(i => i.ObjectType).Select(g => $"{g.Count()} {g.Key}")));
    Check("... route names start with the label", l_Plan.Items.Where(i => i.ObjectType == "Route").All(i => i.Name.StartsWith("ZZ Knot Test - ")));
    Check("... no placeholder is left in what would be written", !l_Plan.Items.Any(i => i.Payload.ToString().Contains("{{")));
    Check("... the full feed runs at the time given (field erpFullFeedTime)", (string?)l_Plan.Items.Single(i => i.ItemKey == "route.fullInventory").Payload["ExecutionTime"] == "05:40");
    Check("... warehouse ids are upper-cased (l21 -> L21)", l_Plan.Items.Any(i => i.ItemKey == "shipNode.L21"));

    var l_Mirakl = l_Plan.Items.Where(i => i.ObjectType == "Connector").First(i => i.Payload["Data"]!.ToString().Contains(l_FakeKey));
    Check("the secret is in the payload but not in the plan the user / run log sees", !l_Json.Contains(l_FakeKey) && l_Mirakl.Display.ToString().Contains("{{secret:headerAuthorization}}"));
    var l_Spars = l_Plan.Items.Single(i => i.ItemKey == "connector.sparsCreateOrders");
    Check("SPARS connectors get the platform URL and keys (in the payload), shown masked",
        !string.IsNullOrEmpty((string?)l_Spars.Payload["Data"]!["ConsumerKey"]) && ((string?)l_Spars.Display["Data"]!["ConsumerKey"] ?? "").StartsWith("{{secret:")
        && (string?)l_Spars.Payload["Data"]!["Url"] == "Place_Order" && (string?)l_Spars.Payload["Data"]!["CustomerID"] == "ZZKNOT01");
    var l_Db = l_Plan.Items.Single(i => i.ItemKey == "connector.dbGetOrders");
    Check("database connectors get the platform connection string (masked in the plan)", ((string?)l_Db.Display["Data"]!["ConnectionString"] ?? "").StartsWith("{{secret:")
        && ((string?)l_Db.Payload["Data"]!["Command"] ?? "").Contains("'ZZKNOT01'"));
    Check("the plan warns which platform connectors it copies from (no ApplicationSettings yet)", l_Plan.Warnings.Count(w => w.Contains("Onboarding.Platform")) == 2, string.Join(" | ", l_Plan.Warnings));
    Check("the same request planned twice gives the same hashes", l_Planner.Plan(NewKnot()).Items.Select(i => i.ContentHash).SequenceEqual(l_Plan.Items.Select(i => i.ContentHash)));
    var l_OtherKey = NewKnot(); l_OtherKey.Values["headerAuthorization"] = "zz-another-key-9876543210";
    Check("a different secret does not change any hash (secrets are left out)", l_Planner.Plan(l_OtherKey).Items.Select(i => i.ContentHash).SequenceEqual(l_Plan.Items.Select(i => i.ContentHash)));

    // the existing Knot customer was not made by onboarding: everything that exists is a Conflict
    var l_Existing = NewKnot(); l_Existing.ERPCustomerID = "KNO8068"; l_Existing.MarketplaceLabel = "Knot";
    var l_ExistingPlan = l_Planner.Plan(l_Existing);
    Check("existing KNO8068 with label Knot: customer and the routes that exist by name are Conflicts, the plan cannot be applied",
        !l_ExistingPlan.CanApply && l_ExistingPlan.Items.Single(i => i.ItemKey == "customer").Action == "Conflict"
        && l_ExistingPlan.Items.Single(i => i.ItemKey == "route.getOrders" || i.Name == "Knot - Get Orders").Action == "Conflict", l_ExistingPlan.Summary);

    // wrong input: every problem is listed
    var l_Bad = NewKnot();
    l_Bad.ERPCustomerID = "zz-1"; l_Bad.MarketplaceLabel = "";
    l_Bad.Values.Remove("headerAuthorization"); l_Bad.Values["nope"] = "x"; l_Bad.Values["erpFullFeedTime"] = "25:00";
    l_Bad.Warehouses.Add(new() { WHSID = "L99", Target = "x" }); l_Bad.Warehouses.Add(new() { WHSID = "L10", Target = "y" });
    l_Bad.OptionalRoutes.Add("getOrders");
    var l_BadPlan = l_Planner.Plan(l_Bad);
    string l_Errors = string.Join(" | ", l_BadPlan.Errors);
    Check("wrong ERP id refused", l_Errors.Contains("ERP customer id \"zz-1\""));
    Check("missing label refused", l_Errors.Contains("marketplace label is required"));
    Check("missing secret refused", l_Errors.Contains("(headerAuthorization): is required"));
    Check("unknown value refused", l_Errors.Contains("Value \"nope\""));
    Check("value with the wrong format refused (25:00)", l_Errors.Contains("(erpFullFeedTime): has the wrong format"));
    Check("warehouse without an ATS column refused", l_Errors.Contains("Warehouse L99 has no column ATS_L99"));
    Check("warehouse mapped twice refused", l_Errors.Contains("Warehouse L10 is mapped 2 times"));
    Check("a required route given as optional refused", l_Errors.Contains("\"getOrders\" is not an optional route"));
    Check("... and that plan cannot be applied", !l_BadPlan.CanApply);

    var l_NoTemplate = l_Planner.Plan(new() { TemplateKey = "erp-common", ERPCustomerID = "ZZX001", MarketplaceLabel = "x" });
    Check("a block or unknown key is not a template", l_NoTemplate.Errors.Any(e => e.Contains("does not exist")));

    // all eight templates plan for a new customer without errors (except what the request has to give)
    foreach (var l_Template in eSyncMate.Processor.Provisioning.TemplateLoader.Marketplaces())
    {
        var l_Request = new eSyncMate.Processor.Provisioning.ProvisioningRequest { TemplateKey = l_Template.Key, ERPCustomerID = "ZZPLAN01", MarketplaceLabel = "ZZ Plan " + l_Template.Key };
        foreach (var l_Field in l_Template.Fields)
            l_Request.Values[l_Field.Key] = l_Field.Default ?? (l_Field.Type == "url" ? "https://example.test/" : l_Field.Type == "number" ? "1" : l_Field.Type == "bool" ? "true" : "zz-value-" + l_Field.Key);
        if (l_Template.Warehouses != null) l_Request.Warehouses.Add(new() { WHSID = "L10", Target = "ZZNODE" });
        var l_TemplatePlan = l_Planner.Plan(l_Request);
        Check($"{l_Template.Key}: a new customer can be planned ({l_TemplatePlan.Summary})", l_TemplatePlan.CanApply, string.Join(" | ", l_TemplatePlan.Errors.Concat(l_TemplatePlan.Items.Where(i => i.Action != "Create").Select(i => i.ItemKey + " " + i.Reason))));
    }
}

// ── Task 00011 [P4-01]: provisioning registry (dev database; customer rows in a rolled-back transaction, test runs deleted) ──
void RegistryTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P4-01] Provisioning registry ==");

    string l_ConnectionString = Golden.DevConnection();
    var l_Registry = new eSyncMate.Processor.Provisioning.ProvisioningRegistry(l_ConnectionString);

    Check("OB_08 is applied on dev (three registry tables)", l_Registry.IsInstalled());
    if (!l_Registry.IsInstalled()) return;

    const string l_Erp = "ZZREGTEST";

    using (var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString))
    {
        l_Connection.Open();
        using var l_Transaction = l_Connection.BeginTransaction();

        var l_Customer = new eSyncMate.Processor.Provisioning.ProvisionedCustomer { ERPCustomerID = l_Erp, TemplateKey = "knot", TemplateVersion = "1.0.0", Prefix = "ZZ Test", MarketplaceLabel = "ZZ Knot" };
        int l_Id = l_Registry.SaveCustomer(l_Customer, 1, l_Connection, l_Transaction);
        int l_Again = l_Registry.SaveCustomer(new eSyncMate.Processor.Provisioning.ProvisionedCustomer { ERPCustomerID = l_Erp, TemplateKey = "knot", TemplateVersion = "1.1.0" }, 1, l_Connection, l_Transaction);
        var l_Read = l_Registry.GetCustomer(l_Erp, l_Connection, l_Transaction);
        Check("SaveCustomer inserts once, a second save updates the same row", l_Id > 0 && l_Again == l_Id && l_Read?.TemplateVersion == "1.1.0");

        l_Registry.SaveObject(new eSyncMate.Processor.Provisioning.ProvisionedObject { ProvisionedCustomerId = l_Id, ItemKey = "route.getOrders", ObjectType = "Route", ObjectTable = "Routes", ObjectId = 999001, TemplateVersion = "1.0.0", ContentHash = "a" }, l_Connection, l_Transaction);
        l_Registry.SaveObject(new eSyncMate.Processor.Provisioning.ProvisionedObject { ProvisionedCustomerId = l_Id, ItemKey = "route.getOrders", ObjectType = "Route", ObjectTable = "Routes", ObjectId = 999001, TemplateVersion = "1.1.0", ContentHash = "b" }, l_Connection, l_Transaction);
        l_Registry.SaveObject(new eSyncMate.Processor.Provisioning.ProvisionedObject { ProvisionedCustomerId = l_Id, ItemKey = "connector.mirakl", ObjectType = "Connector", ObjectTable = "Connectors", ObjectId = 999002, TemplateVersion = "1.0.0", Origin = "Adopted" }, l_Connection, l_Transaction);
        var l_Objects = l_Registry.GetObjects(l_Id, l_Connection, l_Transaction);
        Check("SaveObject: one row per item key, a second save updates it (version, hash)", l_Objects.Count == 2
            && l_Objects.Single(o => o.ItemKey == "route.getOrders").ContentHash == "b" && l_Objects.Single(o => o.ItemKey == "route.getOrders").TemplateVersion == "1.1.0");
        Check("GetOwner finds the customer entry that owns a real row", l_Registry.GetOwner("Connectors", 999002, l_Connection, l_Transaction)?.ProvisionedCustomerId == l_Id
            && l_Registry.GetOwner("Connectors", 999003, l_Connection, l_Transaction) == null);

        bool l_ModeRefused = false;
        try { l_Registry.SaveCustomer(new eSyncMate.Processor.Provisioning.ProvisionedCustomer { ERPCustomerID = "ZZREGTEST2", TemplateKey = "knot", TemplateVersion = "1.0.0", Mode = "Other" }, 1, l_Connection, l_Transaction); }
        catch (System.Data.SqlClient.SqlException) { l_ModeRefused = true; }
        Check("the database refuses an unknown mode (only Provisioned / Adopted)", l_ModeRefused);

        // the failed statement above doomed nothing (no XACT_ABORT), but roll back everything anyway
        l_Transaction.Rollback();
    }

    Check("after the rollback nothing of the test customer is left", l_Registry.GetCustomer(l_Erp) == null);

    // the run log is written on its own connection and survives a rollback of the apply
    int l_Run = l_Registry.StartRun(l_Erp, "Plan", "knot", "1.0.0", 1);
    l_Registry.FinishRun(l_Run, eSyncMate.Processor.Provisioning.ProvisioningRegistry.RunSuccess, new string('x', 1500), "{\"plan\":1}");
    string l_Result = "", l_SummaryLength = "";
    using (var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString))
    using (var l_Command = new System.Data.SqlClient.SqlCommand("SELECT Result, LEN(Summary), FinishedDate FROM dbo.ProvisioningRuns WHERE Id = @id; DELETE FROM dbo.ProvisioningRuns WHERE ERPCustomerID = @erp;", l_Connection))
    {
        l_Command.Parameters.AddWithValue("@id", l_Run);
        l_Command.Parameters.AddWithValue("@erp", l_Erp);
        l_Connection.Open();
        using var l_Reader = l_Command.ExecuteReader();
        if (l_Reader.Read()) { l_Result = l_Reader.GetString(0); l_SummaryLength = Convert.ToString(l_Reader[1]) ?? ""; }
    }
    Check("StartRun / FinishRun write the run log (summary cut to 1000)", l_Result == "Success" && l_SummaryLength == "1000", $"{l_Result} / {l_SummaryLength}");

    // hash: same content in another order = same hash; another value = another hash
    var l_A = Newtonsoft.Json.Linq.JObject.Parse(@"{ ""b"": 1, ""a"": { ""y"": [1, 2], ""x"": ""t"" } }");
    var l_B = Newtonsoft.Json.Linq.JObject.Parse(@"{ ""a"": { ""x"": ""t"", ""y"": [1, 2] }, ""b"": 1 }");
    var l_C = Newtonsoft.Json.Linq.JObject.Parse(@"{ ""a"": { ""x"": ""t"", ""y"": [2, 1] }, ""b"": 1 }");
    Check("Hash ignores property order, not array order or values", eSyncMate.Processor.Provisioning.ProvisioningRegistry.Hash(l_A) == eSyncMate.Processor.Provisioning.ProvisioningRegistry.Hash(l_B)
        && eSyncMate.Processor.Provisioning.ProvisioningRegistry.Hash(l_A) != eSyncMate.Processor.Provisioning.ProvisioningRegistry.Hash(l_C)
        && eSyncMate.Processor.Provisioning.ProvisioningRegistry.Hash(l_A).Length == 64);
}

// ── Task 00011 [P3-04..11]: the eight marketplace templates (shipped files; database checks read only on dev) ──
void MarketplaceTemplateTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P3-04..11] Marketplace templates ==");

    eSyncMate.Processor.Provisioning.TemplateLoader.Reload();
    var l_Templates = eSyncMate.Processor.Provisioning.TemplateLoader.Marketplaces().ToList();
    string[] l_Expected = { "amazon", "knot", "lowes", "macys", "michaels", "shopify", "target", "walmart" };

    Check("the eight marketplace templates are shipped", l_Templates.Select(t => t.Key).OrderBy(k => k).SequenceEqual(l_Expected), string.Join(", ", l_Templates.Select(t => t.Key)));

    string l_ConnectionString = Golden.DevConnection();
    HashSet<string> l_Codes = new(StringComparer.OrdinalIgnoreCase);
    using (var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString))
    using (var l_Command = new System.Data.SqlClient.SqlCommand("SELECT Code FROM dbo.Marketplaces", l_Connection))
    {
        l_Connection.Open();
        using var l_Reader = l_Command.ExecuteReader();
        while (l_Reader.Read()) l_Codes.Add(l_Reader.GetString(0));
    }

    foreach (var l_Template in l_Templates.OrderBy(t => t.Key))
    {
        var l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Template, l_ConnectionString);
        Check($"{l_Template.Key}: passes the validator against dev ({l_Template.Connectors.Count} connectors, {l_Template.Routes.Count} routes, {l_Template.Flows.Count} flows, {l_Template.Fields.Count} fields)",
            l_Problems.Count == 0, string.Join(" | ", l_Problems));
        Check($"{l_Template.Key}: marketplace code {l_Template.MarketplaceCode} is in the Marketplaces table", l_Codes.Contains(l_Template.MarketplaceCode));
        Check($"{l_Template.Key}: includes erp-common and has a Place Orders route with an order map", l_Template.Include.Contains("erp-common")
            && !string.IsNullOrWhiteSpace(l_Template.Routes.SingleOrDefault(r => r.Id == "placeOrder")?.Map?.Name));
        Check($"{l_Template.Key}: has a connection probe and every secret is a field", l_Template.Probes.Count > 0
            && l_Template.Fields.Where(f => f.Type == "secret").All(f => string.IsNullOrEmpty(f.Default)));
    }
}

// ── Task 00011 [P3-03]: the erp-common block (shipped file; database checks read only on dev) ──
void ErpCommonTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P3-03] erp-common block and routeOverrides ==");

    string l_Shipped = Path.Combine(AppContext.BaseDirectory, "Provisioning", "Templates");
    Check("erp-common.json is copied next to the application", File.Exists(Path.Combine(l_Shipped, "erp-common.json")), l_Shipped);

    eSyncMate.Processor.Provisioning.TemplateLoader.Reload();
    var l_Block = eSyncMate.Processor.Provisioning.TemplateLoader.Get("erp-common");
    Check("the default folder serves erp-common as a block, not as a marketplace", l_Block != null && l_Block.IsBlock && !eSyncMate.Processor.Provisioning.TemplateLoader.Marketplaces().Any(t => t.Key == "erp-common"));
    if (l_Block == null) return;

    string l_ConnectionString = Golden.DevConnection();
    var l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Block, l_ConnectionString);
    Check("erp-common passes the validator (file + dev database: route types, procedures, named parameters)", l_Problems.Count == 0, string.Join(" | ", l_Problems));
    Check("erp-common has the 5 SPARS routes", l_Block.Routes.Select(r => r.RouteType).OrderBy(x => x).SequenceEqual(new[] { "SCSASN", "SCSCancelOrder", "SCSDifferentialInventoryFeed", "SCSFullInventoryFeed", "SCSPlaceOrder" }));
    Check("every erp-common connector is copied from the platform (no keys in the block)", l_Block.Connectors.All(c => c.CopyFrom == "platform.spars" || c.CopyFrom == "platform.db"));
    Check("the order command keeps the runtime tokens the routes replace (@DATATYPE@ @ORDERSTATUS@ @ORDERDATASTATUS@)",
        new[] { "@DATATYPE@", "@ORDERSTATUS@", "@ORDERDATASTATUS@" }.All(x => ((string?)l_Block.Connectors.Single(c => c.Id == "dbGetOrders").Data["Command"] ?? "").Contains(x)));

    Check("NamedParameters reads @p_ names, not the @TOKEN@ values", eSyncMate.Processor.Provisioning.TemplateValidator.NamedParameters("EXEC P @p_CustomerID = '@CUSTOMERID@', @p_BatchID = @BATCHID@").SequenceEqual(new[] { "@p_CustomerID", "@p_BatchID" }));

    // a template that includes the block and overrides two routes
    string l_Folder = Path.Combine(Path.GetTempPath(), "esm-erpcommon-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(l_Folder);
    try
    {
        File.Copy(Path.Combine(l_Shipped, "erp-common.json"), Path.Combine(l_Folder, "erp-common.json"));
        File.WriteAllText(Path.Combine(l_Folder, "demo.json"), @"{
  ""key"": ""demo"", ""version"": ""1.0.0"", ""marketplaceCode"": ""KNOT"", ""displayName"": ""Demo"", ""include"": [ ""erp-common"" ],
  ""routeOverrides"": {
    ""placeOrder"": { ""map"": { ""name"": ""Knot Order Transformation"" } },
    ""fetchAsn"": { ""schedule"": { ""frequency"": ""Hourly"", ""repeat"": 3 } }
  },
  ""flows"": [
    { ""id"": ""inv"", ""title"": ""{{marketplaceLabel}} - Inventory Sync"", ""routes"": [ ""fullInventory"", ""differentialInventory"" ] },
    { ""id"": ""ord"", ""title"": ""{{marketplaceLabel}} - Order Processing"", ""routes"": [ ""placeOrder"" ] },
    { ""id"": ""asn"", ""title"": ""{{marketplaceLabel}} - Shipment & ASN"", ""routes"": [ ""fetchAsn"" ] },
    { ""id"": ""cxl"", ""title"": ""{{marketplaceLabel}} - Cancellation Processing"", ""routes"": [ ""fetchCancellations"" ] }
  ]
}");
        var l_Demo = eSyncMate.Processor.Provisioning.TemplateLoader.Get("demo", l_Folder)!;
        Check("routeOverrides: placeOrder gets the marketplace's order map", l_Demo.Routes.Single(r => r.Id == "placeOrder").Map?.Name == "Knot Order Transformation");
        Check("routeOverrides: fetchAsn gets its own schedule, the rest of the route is kept", l_Demo.Routes.Single(r => r.Id == "fetchAsn").Schedule.Frequency == "Hourly"
            && l_Demo.Routes.Single(r => r.Id == "fetchAsn").Schedule.Repeat == 3 && l_Demo.Routes.Single(r => r.Id == "fetchAsn").Destination.Connector == "sparsGetAsn");
        Check("the block itself is not changed by the overrides", eSyncMate.Processor.Provisioning.TemplateLoader.Get("erp-common", l_Folder)!.Routes.Single(r => r.Id == "fetchAsn").Schedule.Frequency == "Minutely");
        l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Demo, l_ConnectionString);
        Check("a template made of the block alone passes the validator against dev", l_Problems.Count == 0, string.Join(" | ", l_Problems));

        File.WriteAllText(Path.Combine(l_Folder, "demo.json"), @"{ ""key"": ""demo"", ""include"": [ ""erp-common"" ], ""routeOverrides"": { ""nope"": { ""group"": ""x"" } } }");
        eSyncMate.Processor.Provisioning.TemplateLoader.Reload(l_Folder);
        string l_Error = "no error";
        try { eSyncMate.Processor.Provisioning.TemplateLoader.LoadAll(l_Folder); } catch (InvalidDataException ex) { l_Error = ex.Message; }
        Check("routeOverrides for an unknown route is refused", l_Error.Contains("\"nope\""), l_Error);

        File.WriteAllText(Path.Combine(l_Folder, "demo.json"), @"{ ""key"": ""demo"", ""include"": [ ""erp-common"" ], ""routeOverrides"": { ""placeOrder"": { ""shedule"": {} } } }");
        eSyncMate.Processor.Provisioning.TemplateLoader.Reload(l_Folder);
        l_Error = "no error";
        try { eSyncMate.Processor.Provisioning.TemplateLoader.LoadAll(l_Folder); } catch (Exception ex) { l_Error = ex.Message; }
        Check("a misspelt property in routeOverrides is refused", l_Error.Contains("shedule"), l_Error);

        // a wrong parameter name in a command is found against the database
        var l_Wrong = Newtonsoft.Json.JsonConvert.DeserializeObject<eSyncMate.Processor.Provisioning.MarketplaceTemplate>(Newtonsoft.Json.JsonConvert.SerializeObject(l_Block))!;
        l_Wrong.Connectors.Single(c => c.Id == "dbCreateAsns").Data["Command"] = "EXEC SP_GETSCSASN @p_Customer = '@CUSTOMERID@'";
        Check("a parameter the procedure does not have is refused", string.Join(" | ", eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Wrong, l_ConnectionString)).Contains("has no parameter @p_Customer"));
    }
    finally
    {
        try { Directory.Delete(l_Folder, true); } catch (IOException) { }
    }
}

// ── Task 00011 [P3-02]: draft a template from an existing customer (dev database, read only, nothing written) ──
void ExtractorTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P3-02] Template extractor ==");

    string l_ConnectionString;
    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    foreach (string l_Customer in new[] { "AMA1006", "WAL4001MPCA", "WKE1000", "TAR6266P", "TAR6266PAH" })
    {
        eSyncMate.Processor.Provisioning.TemplateExtractor.Result l_Draft;

        try { l_Draft = eSyncMate.Processor.Provisioning.TemplateExtractor.Extract(l_ConnectionString, CommonUtils.EncryptionKey, l_Customer, "test-" + l_Customer.ToLowerInvariant()); }
        catch (Exception ex) { Check($"{l_Customer}: draft extracted", false, ex.Message); continue; }

        var l_Template = l_Draft.Template;

        // every decrypted secret of the customer's connectors must be absent from the draft
        List<string> l_Secrets = new();
        using (var l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString))
        using (var l_Command = new System.Data.SqlClient.SqlCommand(@"SELECT DISTINCT C.Data FROM Connectors C INNER JOIN Routes R ON C.Id IN (R.SourceConnectorId, R.DestinationConnectorId) WHERE R.CustomerName = @c", l_Connection))
        {
            l_Command.Parameters.AddWithValue("@c", l_Customer);
            l_Connection.Open();
            using var l_Reader = l_Command.ExecuteReader();
            while (l_Reader.Read())
            {
                Newtonsoft.Json.Linq.JObject l_Data;
                try { l_Data = Newtonsoft.Json.Linq.JObject.Parse(eSyncMate.Processor.Helpers.EncryptionHelper.DecryptConnectorData(Convert.ToString(l_Reader[0]) ?? "{}", CommonUtils.EncryptionKey) ?? "{}"); }
                catch { continue; }
                foreach (string l_Property in new[] { "ConsumerKey", "ConsumerSecret", "Token", "TokenSecret", "Password", "ConnectionString" })
                    if ((string?)l_Data.GetValue(l_Property, StringComparison.OrdinalIgnoreCase) is string l_Value && l_Value.Length >= 6) l_Secrets.Add(l_Value);
                // headers in both spellings ("Name"/"Value" and "name"/"value"): every value of 16+ characters is a secret here
                foreach (var l_Header in (l_Data.GetValue("Headers", StringComparison.OrdinalIgnoreCase) as Newtonsoft.Json.Linq.JArray)?.OfType<Newtonsoft.Json.Linq.JObject>() ?? Enumerable.Empty<Newtonsoft.Json.Linq.JObject>())
                    if ((string?)l_Header.GetValue("Value", StringComparison.OrdinalIgnoreCase) is string l_Value && l_Value.Length >= 16) l_Secrets.Add(l_Value);
            }
        }

        Check($"{l_Customer}: draft extracted ({l_Template.Connectors.Count} connectors, {l_Template.Routes.Count} routes, {l_Template.Flows.Count} flows, {l_Template.Fields.Count} fields)", l_Template.Routes.Count > 0 && l_Template.Connectors.Count > 0);
        Check($"{l_Customer}: none of its {l_Secrets.Count} connector secrets is in the draft", l_Secrets.Count > 0 && l_Secrets.All(s => !l_Draft.Json.Contains(s)));
        Check($"{l_Customer}: the customer id is a placeholder everywhere", !System.Text.RegularExpressions.Regex.IsMatch(l_Draft.Json.Replace(l_Template.Description, ""), @"(?<![A-Za-z0-9])" + l_Customer + @"(?![A-Za-z0-9])"));   // the description names the source on purpose
        Check($"{l_Customer}: SPARS and database connectors are copied from the platform", l_Template.Connectors.Where(c => c.Data.Value<string>("ConnectivityType") == "SqlServer").All(c => c.CopyFrom == "platform.db")
            && l_Template.Routes.Where(r => r.Source.Party == "SPARS" && r.RouteType.StartsWith("SCS")).All(r => l_Template.Connectors.Single(c => c.Id == r.Source.Connector).CopyFrom != null));

        var l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Template, l_ConnectionString)
            .Where(p => !p.Contains("is in no flow") && !p.Contains("has no placeholder")).ToList();     // a draft keeps the old names and flows of its customer; the generator fixes them
        Check($"{l_Customer}: the draft passes the validator (file + database)", l_Problems.Count == 0, string.Join(" | ", l_Problems));
    }

    bool l_Refused = false;
    try { eSyncMate.Processor.Provisioning.TemplateExtractor.Extract(l_ConnectionString, CommonUtils.EncryptionKey, "NO-SUCH-CUSTOMER", "x"); }
    catch (InvalidOperationException) { l_Refused = true; }
    Check("an unknown customer is refused", l_Refused);

    // the validator finds secrets under any secret-like name, in either spelling
    var l_Leaky = new eSyncMate.Processor.Provisioning.MarketplaceTemplate { Key = "leaky", IsBlock = true };
    l_Leaky.Connectors.Add(new eSyncMate.Processor.Provisioning.TemplateConnector { Id = "c", Name = "c", ConnectorType = "eSyncMate",
        Data = Newtonsoft.Json.Linq.JObject.Parse(@"{ ""ConnectivityType"": ""Rest"", ""Headers"": [ { ""name"": ""x-api-key"", ""value"": ""0123456789abcdef0123"" } ], ""Parmeters"": [ { ""Name"": ""client_secret"", ""Value"": ""abcdef12"" } ], ""Extra"": { ""apiKey"": ""zzzzzzzz"" } }") });
    string l_LeakProblems = string.Join(" | ", eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Leaky));
    Check("validator: a lowercase header \"value\" with a key is refused", l_LeakProblems.Contains("header \"x-api-key\""));
    Check("validator: a secret parameter is refused", l_LeakProblems.Contains("\"client_secret\" holds a value"));
    Check("validator: a secret-like name deeper in the data is refused", l_LeakProblems.Contains("Extra.apiKey holds a value"));
    Check("IsSecretName: keys and tokens yes, KeyFieldName / AuthType no", eSyncMate.Processor.Provisioning.TemplateExtractor.IsSecretName("x-seller-token")
        && eSyncMate.Processor.Provisioning.TemplateExtractor.IsSecretName("ClientSecret") && !eSyncMate.Processor.Provisioning.TemplateExtractor.IsSecretName("KeyFieldName")
        && !eSyncMate.Processor.Provisioning.TemplateExtractor.IsSecretName("AuthType") && !eSyncMate.Processor.Provisioning.TemplateExtractor.IsSecretName("x-seller-id"));

    Check("CamelCase makes valid ids", eSyncMate.Processor.Provisioning.TemplateExtractor.CamelCase("SCSFullInventoryFeed") == "scsFullInventoryFeed"
        && eSyncMate.Processor.Provisioning.TemplateExtractor.CamelCase("Amazon - Get Token") == "amazonGetToken");
}

// ── Task 00011 [P3-01]: template format, loader and validator (files in a temp folder; database checks read only on dev) ──
void TemplateTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P3-01] Templates: loader and validator ==");

    string l_Folder = Path.Combine(Path.GetTempPath(), "esm-templates-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(l_Folder);

    string l_Block = @"{
  ""key"": ""erp-common"", ""isBlock"": true,
  ""connectors"": [
    { ""id"": ""db"", ""name"": ""{{prefix}} - eSyncMate DB"", ""connectorType"": ""eSyncMate"", ""copyFrom"": ""platform.db"",
      ""data"": { ""ConnectivityType"": ""SqlServer"", ""CommandType"": ""SP"", ""Command"": ""EXEC Sp_SCS_GetProductCatalog @CUSTOMERID@,@ROUTETYPEID@,@USERNO@"" } },
    { ""id"": ""spars"", ""name"": ""{{prefix}} - SPARS"", ""connectorType"": ""SPARS"", ""copyFrom"": ""platform.spars"",
      ""data"": { ""ConnectivityType"": ""Rest"", ""BaseUrl"": ""{{platform.spars.baseUrl}}"", ""ConsumerKey"": ""{{platform.spars.consumerKey}}"" } }
  ],
  ""routes"": [
    { ""id"": ""fullInv"", ""name"": ""{{marketplaceLabel}} - Fetch Full Inventory from ERP"", ""routeType"": ""SCSFullInventoryFeed"",
      ""source"": { ""party"": ""SPARS"", ""connector"": ""spars"" }, ""destination"": { ""party"": ""eSyncMate"", ""connector"": ""db"" },
      ""partnerGroup"": ""customer-SPARS"", ""group"": ""Inventory Feed"", ""module"": ""inventory"",
      ""schedule"": { ""frequency"": ""Daily"", ""executionTime"": ""02:00"" } },
    { ""id"": ""shared"", ""name"": ""block version"", ""routeType"": ""SCSPlaceOrder"",
      ""source"": { ""party"": ""eSyncMate"", ""connector"": ""db"" }, ""destination"": { ""party"": ""SPARS"", ""connector"": ""spars"" },
      ""partnerGroup"": ""customer-SPARS"", ""group"": ""Orders"", ""module"": ""orders"", ""schedule"": { ""frequency"": ""Minutely"", ""repeat"": 15 } }
  ]
}";

    string l_Knot = @"{
  ""key"": ""knot"", ""version"": ""1.0.0"", ""marketplaceCode"": ""KNOT"", ""displayName"": ""The Knot (Mirakl)"", ""include"": [ ""erp-common"" ],
  ""fields"": [
    { ""key"": ""apiKey"", ""label"": ""Mirakl API key"", ""type"": ""secret"", ""required"": true },
    { ""key"": ""baseUrl"", ""label"": ""Mirakl URL"", ""type"": ""url"", ""required"": true, ""default"": ""https://theknot-prod.mirakl.net"" }
  ],
  ""connectors"": [
    { ""id"": ""mirakl"", ""name"": ""{{prefix}} - Mirakl"", ""connectorType"": ""eSyncMate"",
      ""data"": { ""ConnectivityType"": ""Rest"", ""BaseUrl"": ""{{baseUrl}}"", ""Headers"": [ { ""Name"": ""Authorization"", ""Value"": ""{{apiKey}}"" } ] } }
  ],
  ""routes"": [
    { ""id"": ""getOrders"", ""name"": ""{{marketplaceLabel}} - Get Orders"", ""routeType"": ""KnotGetOrders"",
      ""source"": { ""party"": ""customer"", ""connector"": ""mirakl"" }, ""destination"": { ""party"": ""eSyncMate"", ""connector"": ""db"" },
      ""partnerGroup"": ""customer-eSyncMate"", ""group"": ""Orders"", ""module"": ""orders"", ""schedule"": { ""frequency"": ""Minutely"", ""repeat"": 30 } },
    { ""id"": ""shared"", ""name"": ""{{marketplaceLabel}} - Place Orders in ERP"", ""routeType"": ""SCSPlaceOrder"",
      ""source"": { ""party"": ""eSyncMate"", ""connector"": ""db"" }, ""destination"": { ""party"": ""SPARS"", ""connector"": ""spars"" },
      ""partnerGroup"": ""customer-SPARS"", ""group"": ""Orders"", ""module"": ""orders"", ""schedule"": { ""frequency"": ""Minutely"", ""repeat"": 15 } }
  ],
  ""flows"": [
    { ""id"": ""inv"", ""title"": ""{{marketplaceLabel}} - Inventory"", ""routes"": [ ""fullInv"" ] },
    { ""id"": ""ord"", ""title"": ""{{marketplaceLabel}} - Orders"", ""routes"": [ ""getOrders"", ""shared"" ] }
  ],
  ""probes"": [ { ""connector"": ""mirakl"", ""kind"": ""miraklAccount"" } ]
}";

    File.WriteAllText(Path.Combine(l_Folder, "erp-common.json"), l_Block);
    File.WriteAllText(Path.Combine(l_Folder, "knot.json"), l_Knot);

    try
    {
        var l_All = eSyncMate.Processor.Provisioning.TemplateLoader.LoadAll(l_Folder);
        var l_Template = l_All["knot"];

        Check("loader reads every file (template + block)", l_All.Count == 2);
        Check("only templates are offered, blocks are not", eSyncMate.Processor.Provisioning.TemplateLoader.Marketplaces(l_Folder).Select(x => x.Key).SequenceEqual(new[] { "knot" }));
        Check("include merges the block's connectors and routes", l_Template.Connectors.Select(c => c.Id).OrderBy(x => x).SequenceEqual(new[] { "db", "mirakl", "spars" }) && l_Template.Routes.Count == 3);
        Check("same id in block and template = the template's item wins", l_Template.Routes.Single(r => r.Id == "shared").Name.Contains("Place Orders"));
        Check("the block read from disk is not changed by the merge", l_All["erp-common"].Routes.Single(r => r.Id == "shared").Name == "block version");

        List<string> l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Template);
        Check("a correct template has no problems (file checks)", l_Problems.Count == 0, string.Join(" | ", l_Problems));

        string l_ConnectionString = Golden.DevConnection();
        l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Template, l_ConnectionString);
        Check("... and none against the dev database (route types, connector types, procedures)", l_Problems.Count == 0, string.Join(" | ", l_Problems));

        // wrong templates: every mistake is reported
        var l_Bad = Newtonsoft.Json.JsonConvert.DeserializeObject<eSyncMate.Processor.Provisioning.MarketplaceTemplate>(Newtonsoft.Json.JsonConvert.SerializeObject(l_Template))!;
        l_Bad.Connectors.Single(c => c.Id == "mirakl").Data["Password"] = "RealPassword123";
        l_Bad.Routes.Single(r => r.Id == "getOrders").RouteType = "NoSuchRouteType";
        l_Bad.Routes.Single(r => r.Id == "getOrders").Name = "{{unknownValue}} - Get Orders";
        l_Bad.Routes.Single(r => r.Id == "getOrders").Destination.Connector = "nothere";
        l_Bad.Flows.Single(f => f.Id == "inv").Routes.Add("ghost");
        l_Bad.Flows.Single(f => f.Id == "ord").Routes.Remove("shared");
        l_Bad.Fields.Add(new eSyncMate.Processor.Provisioning.TemplateField { Key = "token", Type = "secret", Default = "abc" });
        l_Bad.Fields.Add(new eSyncMate.Processor.Provisioning.TemplateField { Key = "tokenA", Label = "Same Label", Type = "secret" });
        l_Bad.Fields.Add(new eSyncMate.Processor.Provisioning.TemplateField { Key = "tokenB", Label = "same label", Type = "secret" });
        l_Bad.Routes.Add(new eSyncMate.Processor.Provisioning.TemplateRoute { Id = "getOrders", Name = "x", RouteType = "KnotGetOrders", PartnerGroup = "customer-SPARS", Module = "orders",
            Source = l_Template.Routes[0].Source, Destination = l_Template.Routes[0].Destination, Schedule = new eSyncMate.Processor.Provisioning.TemplateSchedule { Frequency = "Daily" } });
        l_Bad.Routes.Single(r => r.Name == "x").Map = new eSyncMate.Processor.Provisioning.TemplateMap { Name = "No Such Map" };

        l_Problems = eSyncMate.Processor.Provisioning.TemplateValidator.Validate(l_Bad, l_ConnectionString);
        string l_All2 = string.Join(" | ", l_Problems);

        Check("a fixed secret in connector data is refused", l_All2.Contains("data.Password holds a value"));
        Check("an unknown route type is refused", l_All2.Contains("\"NoSuchRouteType\" is not a RouteTypesEnum name"));
        Check("an unknown placeholder is refused", l_All2.Contains("{{unknownValue}}"));
        Check("a route pointing at a missing connector is refused", l_All2.Contains("destination.connector \"nothere\""));
        Check("a flow with an unknown route is refused", l_All2.Contains("route \"ghost\" is not a route"));
        Check("a route in no flow is refused", l_All2.Contains("route \"shared\" is in no flow"));
        Check("a secret field with a default is refused", l_All2.Contains("a secret must not have a default"));
        Check("two fields with the same label are refused", l_All2.Contains("have the same label"));
        Check("a duplicate route id is refused", l_All2.Contains("route id \"getOrders\" is used twice"));
        Check("a map missing in the database is refused", l_All2.Contains("map \"No Such Map\" is not in table Maps"));

        Check("ProcedureOf reads the procedure name of a command", eSyncMate.Processor.Provisioning.TemplateValidator.ProcedureOf("EXEC [dbo].[Sp_SCS_GetProductCatalog] 'X'") == "Sp_SCS_GetProductCatalog"
            && eSyncMate.Processor.Provisioning.TemplateValidator.ProcedureOf("SELECT 1") == null);

        // loader errors
        string LoadError(params (string File, string Json)[] files)
        {
            string l_Dir = Path.Combine(l_Folder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(l_Dir);
            foreach (var f in files) File.WriteAllText(Path.Combine(l_Dir, f.File), f.Json);
            try { eSyncMate.Processor.Provisioning.TemplateLoader.LoadAll(l_Dir); return "no error"; }
            catch (InvalidDataException ex) { return ex.Message; }
        }

        Check("an include of a missing block is refused", LoadError(("a.json", @"{ ""key"": ""a"", ""include"": [ ""nope"" ] }")).Contains("\"nope\", which does not exist"));
        Check("a template including itself (a -> b -> a) is refused", LoadError(("a.json", @"{ ""key"": ""a"", ""include"": [ ""b"" ] }"), ("b.json", @"{ ""key"": ""b"", ""include"": [ ""a"" ] }")).Contains("includes itself"));
        Check("two files with the same key are refused", LoadError(("a.json", @"{ ""key"": ""a"" }"), ("b.json", @"{ ""key"": ""a"" }")).Contains("is used by two files"));
        Check("a misspelt property is refused (not silently ignored)", LoadError(("a.json", @"{ ""key"": ""a"", ""rotues"": [] }")).Contains("rotues"));
        Check("a missing folder gives no templates (no error)", eSyncMate.Processor.Provisioning.TemplateLoader.LoadAll(Path.Combine(l_Folder, "missing")).Count == 0);
    }
    finally
    {
        try { Directory.Delete(l_Folder, true); } catch (IOException) { }
    }
}

// ── Task 00011 [P2-05]: Knot price branch, Walmart ship nodes per customer (dev database, read only) ──
void SmallFixTests()
{
    Console.WriteLine();
    Console.WriteLine("== [P2-05] Small fixes ==");

    string l_ConnectionString;

    try { l_ConnectionString = Golden.DevConnection(); }
    catch (Exception ex) { Console.WriteLine("SKIP  " + ex.Message); return; }

    // the Knot price route now asks for the price branch; it returns every column the route reads
    string[] l_KnotPriceColumns = { "CustomerId", "CustomerItemCode", "ItemID", "ItemId", "ListPrice", "Total_ATS", "id" };
    System.Data.DataTable l_Knot = new System.Data.DataTable();

    using (System.Data.SqlClient.SqlConnection l_Connection = new System.Data.SqlClient.SqlConnection(l_ConnectionString))
    using (System.Data.SqlClient.SqlCommand l_Command = new System.Data.SqlClient.SqlCommand("EXEC dbo.Sp_SCS_GetProductCatalog @p_CustomerID = 'KNO8068', @p_RouteTypeID = @t, @p_UserNo = 1", l_Connection) { CommandTimeout = 300 })
    {
        l_Command.Parameters.AddWithValue("@t", RouteTypesEnum.KnotBulkItemPrices.ToString());
        l_Connection.Open();
        new System.Data.SqlClient.SqlDataAdapter(l_Command).Fill(l_Knot);   // the real result: FillSchema misreads this many-branch procedure
    }

    string[] l_Missing = l_KnotPriceColumns.Where(c => !l_Knot.Columns.Contains(c)).ToArray();

    Check("Knot price branch (KnotBulkItemPrices) returns every column the Knot price route reads", l_Knot.Columns.Count > 0 && l_Missing.Length == 0, "missing: " + string.Join(", ", l_Missing));
    Check("... and it is the price branch (has MapPrice / SyncStatus, the inventory branch has not)", l_Knot.Columns.Contains("MapPrice") && l_Knot.Columns.Contains("SyncStatus"));

    // Walmart ship nodes: only the customer's own rows
    eSyncMate.DB.Entities.SCSInventoryFeed l_Feed = new eSyncMate.DB.Entities.SCSInventoryFeed();
    l_Feed.UseConnection(l_ConnectionString);

    System.Data.DataTable l_Us = new System.Data.DataTable(), l_Ca = new System.Data.DataTable();

    l_Feed.APIShipNode("WalmartAPI", "WAL4001MP", ref l_Us);
    l_Feed.APIShipNode("WalmartAPI", "WAL4001MPCA", ref l_Ca);

    Check("Walmart US gets only its own ship nodes", l_Us.Rows.Count > 0 && l_Us.Rows.Cast<System.Data.DataRow>().All(r => Convert.ToString(r["CustomerID"]) == "WAL4001MP"), $"{l_Us.Rows.Count} rows");
    Check("Walmart Canada gets only its own ship nodes", l_Ca.Rows.Cast<System.Data.DataRow>().All(r => Convert.ToString(r["CustomerID"]) == "WAL4001MPCA"), $"{l_Ca.Rows.Count} rows");
}

// ── Task 00011 [P2-03]: Amazon token per customer, marketplace / seller id from the connector ──────────────────
async Task AmazonTokenTests()
{
    Console.WriteLine("== [P2-03] Amazon token cache and connector settings ==");

    const string l_Root = "http://localhost:5199/";
    ConcurrentDictionary<string, int> l_TokenCalls = new();
    ConcurrentQueue<(string Token, string Query)> l_ApiCalls = new();

    using HttpListener l_Server = new HttpListener();

    l_Server.Prefixes.Add(l_Root);
    l_Server.Start();

    using CancellationTokenSource l_Stop = new CancellationTokenSource();

    Task l_Loop = Task.Run(async () =>
    {
        while (!l_Stop.IsCancellationRequested)
        {
            HttpListenerContext l_Context;

            try { l_Context = await l_Server.GetContextAsync(); }
            catch { break; }

            _ = Task.Run(async () =>
            {
                string l_Path = l_Context.Request.Url?.AbsolutePath ?? "";
                string l_Json;

                if (l_Path == "/token")
                {
                    using StreamReader l_Reader = new StreamReader(l_Context.Request.InputStream, Encoding.UTF8);
                    var l_Form = HttpUtility.ParseQueryString(await l_Reader.ReadToEndAsync());
                    string l_Client = l_Form["client_id"] ?? "";
                    int l_Count = l_TokenCalls.AddOrUpdate(l_Client, 1, (_, v) => v + 1);

                    // slow answer, so parallel callers overlap the way two routes would
                    await Task.Delay(300);

                    if (l_Client == "BAD")
                    {
                        l_Context.Response.StatusCode = 400;
                        l_Json = "{\"error\":\"invalid_grant\"}";
                    }
                    else
                    {
                        l_Json = $"{{\"access_token\":\"TOKEN-{l_Client}-{l_Count}\",\"token_type\":\"bearer\",\"expires_in\":3600}}";
                    }
                }
                else
                {
                    l_ApiCalls.Enqueue((l_Context.Request.Headers["x-amz-access-token"] ?? "", l_Context.Request.Url?.Query ?? ""));
                    l_Json = "{\"payload\":{}}";
                }

                byte[] l_Bytes = Encoding.UTF8.GetBytes(l_Json);

                l_Context.Response.ContentType = "application/json";
                await l_Context.Response.OutputStream.WriteAsync(l_Bytes);
                l_Context.Response.Close();
            });
        }
    });

    string l_RealEndpoint = AmazonConnector.TokenEndpoint;

    AmazonConnector.TokenEndpoint = l_Root + "token";

    try
    {
        // 1. Two Amazon customers at the same time: each gets its own token
        List<Task<(string Client, string Token)>> l_Tasks = new();

        for (int i = 0; i < 40; i++)
        {
            string l_Client = i % 2 == 0 ? "CLIENT-A" : "CLIENT-B";

            l_Tasks.Add(Task.Run(async () => (l_Client, await AmazonConnector.GetAccessToken(l_Client, "secret", "app", "refresh-" + l_Client))));
        }

        var l_Results = await Task.WhenAll(l_Tasks);
        int l_Wrong = l_Results.Count(r => !r.Token.StartsWith("TOKEN-" + r.Client + "-"));

        Check("40 parallel calls, 2 customers: nobody received the other customer's token", l_Wrong == 0, $"{l_Wrong} wrong of {l_Results.Length}");

        // 2. Cached: Amazon was asked once per customer
        Check("token is cached: one request to Amazon per customer",
            l_TokenCalls.GetValueOrDefault("CLIENT-A") == 1 && l_TokenCalls.GetValueOrDefault("CLIENT-B") == 1,
            $"A={l_TokenCalls.GetValueOrDefault("CLIENT-A")} B={l_TokenCalls.GetValueOrDefault("CLIENT-B")}");

        // 3. Same application, another seller authorization (refresh token) = another cache entry
        string l_Other = await AmazonConnector.GetAccessToken("CLIENT-A", "secret", "app", "refresh-of-another-seller");

        Check("same client id with another refresh token gets its own token", l_Other == "TOKEN-CLIENT-A-2", l_Other);

        // 4. A refused token request is an error and is not cached
        string l_Error = "";

        try { await AmazonConnector.GetAccessToken("BAD", "secret", "app", "refresh-bad"); }
        catch (Exception ex) { l_Error = ex.Message; }

        Check("refused token request throws with Amazon's answer", l_Error.Contains("HTTP 400") && l_Error.Contains("invalid_grant"), l_Error);

        try { await AmazonConnector.GetAccessToken("BAD", "secret", "app", "refresh-bad"); } catch { }

        Check("a failed request is not cached (asked again)", l_TokenCalls.GetValueOrDefault("BAD") == 2, $"calls={l_TokenCalls.GetValueOrDefault("BAD")}");

        // 5. Marketplace / seller id settings
        ConnectorDataModel l_Plain = new ConnectorDataModel();
        ConnectorDataModel l_Configured = new ConnectorDataModel
        {
            Parmeters = new List<Parameter>
            {
                new Parameter { Name = "marketplaceId", Value = "A2EUQ1WTGCTBG2" },
                new Parameter { Name = "sellerId", Value = "SELLER-CA" }
            }
        };

        Check("no parameter: US marketplace as before", AmazonConnector.GetMarketplaceId(l_Plain) == "ATVPDKIKX0DER", AmazonConnector.GetMarketplaceId(l_Plain));
        Check("no parameter: seller id empty, so the route keeps its own source", AmazonConnector.GetSellerId(l_Plain) == "");
        Check("marketplaceId parameter is used", AmazonConnector.GetMarketplaceId(l_Configured) == "A2EUQ1WTGCTBG2");
        Check("sellerId parameter is used", AmazonConnector.GetSellerId(l_Configured) == "SELLER-CA");

        // 6. Through RestConnector (the path of Get Orders / ASN / status): own token in the header,
        //    the two settings are not sent to Amazon, a normal parameter still is
        async Task<RestResponse> Call(string client)
        {
            return await RestConnector.Execute(new ConnectorDataModel
            {
                AuthType = "AmazonGetToken",
                BaseUrl = l_Root.TrimEnd('/'),
                Url = "/orders/v0/orders",
                Method = "GET",
                ConsumerKey = client,
                ConsumerSecret = "secret",
                Realm = "app",
                TokenSecret = "refresh-" + client,
                Parmeters = new List<Parameter>
                {
                    new Parameter { Name = "marketplaceId", Value = "A2EUQ1WTGCTBG2" },
                    new Parameter { Name = "sellerId", Value = "SELLER-X" },
                    new Parameter { Name = "OrderStatuses", Value = "Unshipped" }
                }
            }, string.Empty);
        }

        await Task.WhenAll(Call("CLIENT-A"), Call("CLIENT-B"), Call("CLIENT-A"), Call("CLIENT-B"));

        var l_Calls = l_ApiCalls.ToArray();

        Check("RestConnector: 4 calls reached the API", l_Calls.Length == 4, $"calls={l_Calls.Length}");
        Check("RestConnector: header carries a cached token of customer A or B",
            l_Calls.All(c => c.Token == "TOKEN-CLIENT-A-1" || c.Token == "TOKEN-CLIENT-B-1"),
            string.Join(", ", l_Calls.Select(c => c.Token).Distinct()));
        Check("RestConnector: both customers' tokens were used",
            l_Calls.Count(c => c.Token == "TOKEN-CLIENT-A-1") == 2 && l_Calls.Count(c => c.Token == "TOKEN-CLIENT-B-1") == 2);
        Check("RestConnector: marketplaceId / sellerId are not sent as query parameters",
            l_Calls.All(c => !c.Query.Contains("marketplaceId") && !c.Query.Contains("sellerId")), l_Calls.FirstOrDefault().Query);
        Check("RestConnector: a normal parameter is still sent", l_Calls.All(c => c.Query.Contains("OrderStatuses=Unshipped")));
    }
    finally
    {
        AmazonConnector.TokenEndpoint = l_RealEndpoint;
        l_Stop.Cancel();
        l_Server.Stop();
    }
}

/// <summary>Task 00011 [P4-06]: a fake network for the connection checks - every request is answered here, nothing leaves the machine.</summary>
class FakeHttp : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _answer;
    public int Calls;
    public FakeHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) { _answer = answer; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { Interlocked.Increment(ref Calls); return _answer(request); }
}
