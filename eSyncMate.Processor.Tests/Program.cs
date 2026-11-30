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

// Task 00011 [P0-04]: "golden capture" / "golden compare" = baseline of the procedures on the dev database (mock orders, rolled back)
if (args.Length > 0 && args[0].Equals("golden", StringComparison.OrdinalIgnoreCase))
{
    Golden.ShowAll = args.Contains("all", StringComparer.OrdinalIgnoreCase);
    Golden.Legacy = args.Contains("legacy", StringComparer.OrdinalIgnoreCase);
    return Golden.Run(args.Length > 1 ? args[1] : "");
}

await AmazonTokenTests();
MarketplaceTests();
FeedTableTests();

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");

return failures;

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
