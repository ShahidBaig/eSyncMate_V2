using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;

/// <summary>
/// Task 00011 [P0-04]: golden-output baseline of the procedures that the clean-up stages rewrite.
///
///   dotnet run -c Release --project eSyncMate.Processor.Tests -- golden capture   (saves Golden\&lt;customer&gt;.json)
///   dotnet run -c Release --project eSyncMate.Processor.Tests -- golden compare   (runs again and compares)
///
/// It works on the DEV database only (it refuses any other connection) and with mock orders: the orders are inserted
/// inside a transaction, the procedures are called, and the transaction is ALWAYS rolled back. Nothing stays in the
/// database and no marketplace, SPARS or production system is called.
/// </summary>
public static class Golden
{
    private const string DevServer = "203.99.180.246";
    private const string DevDatabase = "eSyncmate_Dev";
    private const int MockIdFrom = 99000000;

    private static readonly string[] Customers =
    {
        "AMA1005", "AMA1000", "AMA1006", "MOR4778", "WAL4001MP", "WAL4001MPCA", "TAR6266P", "TAR6266PAH",
        "LOW2221MP", "KNO8068", "MAC0149M", "MIC1300MP", "WKE1000",
        // P1-02: customers that exist nowhere - a new Amazon customer (marketplace code only, no procedure change)
        // and a customer without a marketplace code (Target Plus shape, as any unknown customer before)
        "ZZNEWAMZ", "ZZNOCODE"
    };

    // marketplace code of the customers that are inserted as mock customers (not on dev)
    private static readonly Dictionary<string, string?> MockCustomerCode = new()
    {
        ["MOR4778"] = "AMAZON", ["ZZNEWAMZ"] = "AMAZON", ["ZZNOCODE"] = null
    };

    // Every ERP ship method the current CASE expressions know, plus unknown ones (the ELSE defaults)
    private static readonly string[] ShipMethods =
    {
        "FEDEX HOME DELIVERY", "FEDEX GROUND", "UPS Ground Service", "UPS SurePost USPS Delivery", "Fedex Smartpost",
        "UPS 2ND DAY AIR", "FED EX FREIGHT", "FDX EXPRESS", "USPS PRIORITY", "DHL EXPRESS", "Canada Post Regular",
        "Purolator Ground", "Canpar", "R+L Carriers", "R&L CARRIERS", "Estes Express", "XPO Logistics", "Pilot Freight",
        "SOME UNKNOWN CARRIER", ""
    };

    /// <summary>"golden compare all" prints every difference, not only the first 12 per customer.</summary>
    public static bool ShowAll { get; set; }

    /// <summary>"golden capture legacy" / "golden compare legacy": the same run with the ApplicationSettings tag
    /// OrdersDataLegacyAsn = 1 (set inside the transaction only), against the baseline in Golden/legacy. It proves that
    /// the fallback switch of SP_OrdersData gives the output of the former customer-id branches.</summary>
    public static bool Legacy { get; set; }

    public static int Run(string mode)
    {
        bool l_Capture = string.Equals(mode, "capture", StringComparison.OrdinalIgnoreCase);

        if (!l_Capture && !string.Equals(mode, "compare", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("usage: golden capture | golden compare");
            return 2;
        }

        string l_TestsDir = FindUp("eSyncMate.Processor.Tests.csproj");
        string l_GoldenDir = Legacy ? Path.Combine(l_TestsDir, "Golden", "legacy") : Path.Combine(l_TestsDir, "Golden");
        string l_ConnectionString = ReadDevConnection(Path.Combine(Directory.GetParent(l_TestsDir)!.FullName, "eSyncMate.Processor", "appsettings.json"));

        Directory.CreateDirectory(l_GoldenDir);

        int l_Differences = 0;

        using SqlConnection l_Connection = new SqlConnection(l_ConnectionString);

        l_Connection.Open();

        using SqlTransaction l_Transaction = l_Connection.BeginTransaction();

        try
        {
            for (int i = 0; i < Customers.Length; i++)
                InsertMockOrders(l_Connection, l_Transaction, Customers[i], i);

            if (Legacy)
            {
                Execute(l_Connection, l_Transaction, "DELETE FROM ApplicationSettings WHERE TagName = 'OrdersDataLegacyAsn'");
                Execute(l_Connection, l_Transaction, "INSERT INTO ApplicationSettings (TagName, TagValue, CreatedDate, CreatedUser) VALUES ('OrdersDataLegacyAsn', '1', GETDATE(), 1)");
            }

            for (int i = 0; i < Customers.Length; i++)
            {
                string l_Customer = Customers[i];
                JObject l_Now = CaptureCustomer(l_Connection, l_Transaction, l_Customer, i);
                string l_File = Path.Combine(l_GoldenDir, l_Customer + ".json");

                if (l_Capture)
                {
                    File.WriteAllText(l_File, l_Now.ToString(Formatting.Indented) + Environment.NewLine);
                    Console.WriteLine($"captured  {l_Customer}  ({l_Now.Properties().Sum(p => ((JArray)p.Value).Sum(rs => ((JArray)rs["rows"]!).Count))} rows in {l_Now.Count} outputs)");
                    continue;
                }

                if (!File.Exists(l_File) && Legacy)
                {
                    Console.WriteLine($"-         {l_Customer}  (no legacy baseline: this customer did not exist for the former procedure)");
                    continue;
                }

                if (!File.Exists(l_File))
                {
                    Console.WriteLine($"MISSING   {l_Customer}  (no baseline file - run 'golden capture' first)");
                    l_Differences++;
                    continue;
                }

                // dates stay text: Json.NET would otherwise turn "2026-01-16T00:00:00.000Z" into a date and print it differently
                JObject l_Before = JsonConvert.DeserializeObject<JObject>(File.ReadAllText(l_File), new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })!;
                List<string> l_Diff = Compare(l_Before, l_Now);

                Console.WriteLine($"{(l_Diff.Count == 0 ? "SAME     " : "DIFFERENT")} {l_Customer}");

                foreach (string l_Line in l_Diff.Take(ShowAll ? int.MaxValue : 12))
                    Console.WriteLine("            " + l_Line);

                if (!ShowAll && l_Diff.Count > 12)
                    Console.WriteLine($"            ... and {l_Diff.Count - 12} more");

                l_Differences += l_Diff.Count;
            }
        }
        finally
        {
            // the mock orders never stay in the database
            l_Transaction.Rollback();
        }

        Console.WriteLine();
        Console.WriteLine(l_Capture ? $"Baseline saved in {l_GoldenDir}" : (l_Differences == 0 ? "GOLDEN COMPARE: NO DIFFERENCES" : $"GOLDEN COMPARE: {l_Differences} DIFFERENCE(S)"));

        return l_Differences == 0 ? 0 : 1;
    }

    // ── mock data ──────────────────────────────────────────────────────────────────────────────────────────────
    private static void InsertMockOrders(SqlConnection connection, SqlTransaction transaction, string customer, int index)
    {
        int l_Base = MockIdFrom + index * 1000;

        object? l_CustomerId = Scalar(connection, transaction, "SELECT Id FROM Customers WITH (NOLOCK) WHERE ERPCustomerID = @c", ("@c", customer));

        if (l_CustomerId == null || l_CustomerId == DBNull.Value)
        {
            // a customer that exists at the client but not on dev (MOR4778): present only inside this transaction
            l_CustomerId = 990000 + index;
            Execute(connection, transaction, "INSERT INTO Customers (Id, Name, ERPCustomerID, Marketplace, CreatedBy) VALUES (@id, @c, @c, 'GOLDEN MOCK', 1)",
                ("@id", l_CustomerId), ("@c", customer));

            // from P1-01 on the marketplace decides the ASN shape: the mock customer needs its code (MOR4778 is an Amazon customer)
            Execute(connection, transaction, "IF COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NOT NULL EXEC sys.sp_executesql N'UPDATE dbo.Customers SET MarketplaceCode = @code WHERE Id = @id', N'@id INT, @code VARCHAR(30)', @id = @id, @code = @code",
                ("@id", l_CustomerId), ("@code", (object?)MockCustomerCode.GetValueOrDefault(customer, "AMAZON") ?? DBNull.Value));

            // a carrier code row of ONE customer wins over the marketplace rows (only for that customer)
            if (customer == "ZZNEWAMZ")
                Execute(connection, transaction, "IF OBJECT_ID('dbo.CarrierCodeMappings') IS NOT NULL EXEC sys.sp_executesql N'INSERT INTO dbo.CarrierCodeMappings (MarketplaceCode, ErpCustomerID, ErpShipMethod, MatchType, LevelOfService, ShippingMethod, Priority) VALUES (''AMAZON'', ''ZZNEWAMZ'', ''FEDEX GROUND'', ''EQUALS'', ''OVR'', ''Override Ground'', 10)'");
        }

        const string l_OrderSql = @"INSERT INTO Orders (Id, Status, CustomerId, OrderDate, OrderNumber, ExternalId, ShipToAddress2)
                                    VALUES (@id, @status, @customer, @date, @number, @external, @method)";
        const string l_DetailSql = @"INSERT INTO OrderDetail (Id, OrderId, [LineNo], UnitPrice, LineQty, ASNQty, CancelQty, Status, TrackingNo, ShippingMethod, ShippedDate, ItemID, order_line_id)
                                     VALUES (@id, @order, @line, 10, @qty, @asn, @cancel, @status, @tracking, @method, @shipped, @item, @lineId)";

        void Order(int id, string status, string suffix, string date)
        {
            Execute(connection, transaction, l_OrderSql, ("@id", id), ("@status", status), ("@customer", l_CustomerId), ("@date", DateTime.Parse(date, CultureInfo.InvariantCulture)),
                ("@number", $"GOLD-{customer}-{suffix}"), ("@external", $"EXT-{customer}-{suffix}"), ("@method", $"MethodOf-{suffix}"));
        }

        void Detail(int id, int order, int line, int qty, int? asn, int? cancel, string? status, string? tracking, string? method, string? shipped)
        {
            Execute(connection, transaction, l_DetailSql, ("@id", id), ("@order", order), ("@line", line), ("@qty", qty), ("@asn", (object?)asn ?? DBNull.Value),
                ("@cancel", (object?)cancel ?? DBNull.Value), ("@status", (object?)status ?? DBNull.Value), ("@tracking", (object?)tracking ?? DBNull.Value),
                ("@method", (object?)method ?? DBNull.Value), ("@shipped", (object?)shipped ?? DBNull.Value), ("@item", $"ITEM-{line:00}"), ("@lineId", $"OL-{order}-{line}"));
        }

        // A: one shipped line per ship method (every carrier mapping), SYNCED
        Order(l_Base + 1, "SYNCED", "A", "2026-01-15 10:30:00");

        for (int k = 0; k < ShipMethods.Length; k++)
            Detail(l_Base + 100 + k, l_Base + 1, k + 1, k % 3 + 1, k % 3 + 1, null, "ASNRVD", $"TRK{index:00}{k:000}", ShipMethods[k], k % 2 == 0 ? "2026-01-15 08:59" : "2026-01-16 09:10");

        // two details on one line + tracking number (quantities are summed)
        Detail(l_Base + 190, l_Base + 1, 1, 2, 2, null, "ASNRVD", $"TRK{index:00}000", ShipMethods[0], "2026-01-15 08:59");

        // B: partly shipped - one line waiting, one not shipped, one already sent, one cancelled
        Order(l_Base + 2, "SYNCED", "B", "2026-01-20 23:10:00");
        Detail(l_Base + 200, l_Base + 2, 1, 2, 2, null, "ASNRVD", $"TRK{index:00}B01", "FEDEX GROUND", "2026-01-21 07:00");
        Detail(l_Base + 201, l_Base + 2, 2, 1, null, null, null, null, null, null);
        Detail(l_Base + 202, l_Base + 2, 3, 1, 1, null, "ASNSNT", $"TRK{index:00}B03", "UPS Ground Service", "2026-01-20 07:00");
        Detail(l_Base + 203, l_Base + 2, 4, 3, null, 3, "CANCELLED", null, null, null);

        // C: fully shipped and already sent (only a single order re-transmit may return it)
        Order(l_Base + 3, "SHIPPED", "C", "2026-02-01 08:00:00");
        Detail(l_Base + 300, l_Base + 3, 1, 1, 1, null, "ASNSNT", $"TRK{index:00}C01", "FEDEX HOME DELIVERY", "2026-02-02 10:00");
        Detail(l_Base + 301, l_Base + 3, 2, 4, 4, null, "ASNSNT", $"TRK{index:00}C02", "UPS Ground Service", "2026-02-02 10:00");

        // D: new order with its API data (the non-ASN mode of SP_OrdersData)
        Order(l_Base + 4, "New", "D", "2026-02-10 12:00:00");
        Execute(connection, transaction, "INSERT INTO OrderData (OrderId, Type, OrderNumber, Data, Status, CreatedDate, CreatedBy) VALUES (@order, 'API-JSON', @number, @data, NULL, '2026-02-10 12:00:01', 1)",
            ("@order", l_Base + 4), ("@number", $"GOLD-{customer}-D"), ("@data", "{\"mock\":true,\"customer\":\"" + customer + "\"}"));
    }

    // ── capture ────────────────────────────────────────────────────────────────────────────────────────────────
    private static JObject CaptureCustomer(SqlConnection connection, SqlTransaction transaction, string customer, int index)
    {
        int l_Base = MockIdFrom + index * 1000;
        JObject l_Result = new JObject();

        l_Result["SP_OrdersData.ASN.batch"] = Query(connection, transaction, true,
            "EXEC dbo.SP_OrdersData @p_CustomerID = @c, @p_OrderStatus = 'SYNCED', @p_OrderDataStatus = 'ASN'", ("@c", customer));
        l_Result["SP_OrdersData.ASN.singleOrder.B"] = Query(connection, transaction, true,
            "EXEC dbo.SP_OrdersData @p_CustomerID = @c, @p_OrderStatus = 'SYNCED', @p_OrderDataStatus = 'ASN', @p_OrderId = @o", ("@c", customer), ("@o", l_Base + 2));
        l_Result["SP_OrdersData.ASN.singleOrder.C"] = Query(connection, transaction, true,
            "EXEC dbo.SP_OrdersData @p_CustomerID = @c, @p_OrderStatus = 'SYNCED', @p_OrderDataStatus = 'ASN', @p_OrderId = @o", ("@c", customer), ("@o", l_Base + 3));
        l_Result["SP_OrdersData.orders.New"] = Query(connection, transaction, true,
            "EXEC dbo.SP_OrdersData @p_CustomerID = @c, @p_DataType = 'API-JSON', @p_OrderStatus = 'New'", ("@c", customer));
        l_Result["Sp_GetOrderFieldMappings"] = Query(connection, transaction, false,
            "EXEC dbo.Sp_GetOrderFieldMappings @p_CustomerID = @c", ("@c", customer));

        if (customer.StartsWith("AMA") || customer == "MOR4778")
            l_Result["Sp_GetAmazonSellerId"] = Query(connection, transaction, false, "EXEC dbo.Sp_GetAmazonSellerId @p_CustomerID = @c", ("@c", customer));

        return l_Result;
    }

    /// <summary>All result sets of a call: column names + rows as text, rows sorted. mockOnly keeps the mock orders only
    /// (column Id from 99000000), so real dev orders of the customer do not make the baseline unstable.</summary>
    private static JArray Query(SqlConnection connection, SqlTransaction transaction, bool mockOnly, string sql, params (string Name, object? Value)[] parameters)
    {
        JArray l_Sets = new JArray();

        using SqlCommand l_Command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 600 };

        foreach (var l_Parameter in parameters)
            l_Command.Parameters.AddWithValue(l_Parameter.Name, l_Parameter.Value ?? DBNull.Value);

        using SqlDataReader l_Reader = l_Command.ExecuteReader();

        do
        {
            if (l_Reader.FieldCount == 0)
                continue;

            List<string> l_Columns = Enumerable.Range(0, l_Reader.FieldCount).Select(l_Reader.GetName).ToList();
            int l_IdColumn = l_Columns.FindIndex(c => string.Equals(c, "Id", StringComparison.OrdinalIgnoreCase));
            List<string[]> l_Rows = new List<string[]>();

            while (l_Reader.Read())
            {
                if (mockOnly && l_IdColumn >= 0 && Convert.ToInt64(l_Reader.GetValue(l_IdColumn)) < MockIdFrom)
                    continue;

                // OrderDataId is an identity value: different on every run, so it is not part of the baseline
                l_Rows.Add(Enumerable.Range(0, l_Reader.FieldCount).Select(i => l_Columns[i] == "OrderDataId" ? "<generated>" : Text(l_Reader.GetValue(i))).ToArray());
            }

            l_Rows.Sort((a, b) => string.CompareOrdinal(string.Join("\u0001", a), string.Join("\u0001", b)));

            l_Sets.Add(new JObject
            {
                ["columns"] = new JArray(l_Columns),
                ["rows"] = new JArray(l_Rows.Select(r => (JToken)new JArray(r)))
            });
        }
        while (l_Reader.NextResult());

        return l_Sets;
    }

    private static string Text(object value)
    {
        return value switch
        {
            DBNull => "<NULL>",
            DateTime l_Date => l_Date.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            bool l_Bool => l_Bool ? "1" : "0",
            IFormattable l_Number => l_Number.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    // ── compare ────────────────────────────────────────────────────────────────────────────────────────────────
    private static List<string> Compare(JObject before, JObject now)
    {
        List<string> l_Diff = new List<string>();

        foreach (string l_Name in before.Properties().Select(p => p.Name).Union(now.Properties().Select(p => p.Name)))
        {
            JArray? l_Old = before[l_Name] as JArray, l_New = now[l_Name] as JArray;

            if (l_Old == null) { l_Diff.Add($"{l_Name}: new output (not in the baseline)"); continue; }
            if (l_New == null) { l_Diff.Add($"{l_Name}: output is gone"); continue; }

            if (l_Old.Count != l_New.Count)
                l_Diff.Add($"{l_Name}: result sets {l_Old.Count} -> {l_New.Count}");

            for (int s = 0; s < Math.Min(l_Old.Count, l_New.Count); s++)
            {
                string l_OldColumns = string.Join(", ", l_Old[s]["columns"]!.Select(c => (string)c!)), l_NewColumns = string.Join(", ", l_New[s]["columns"]!.Select(c => (string)c!));

                if (l_OldColumns != l_NewColumns)
                {
                    l_Diff.Add($"{l_Name}[{s}]: columns [{l_OldColumns}] -> [{l_NewColumns}]");
                    continue;
                }

                List<string> l_OldRows = l_Old[s]["rows"]!.Select(r => string.Join(" | ", r.Select(v => (string)v!))).ToList();
                List<string> l_NewRows = l_New[s]["rows"]!.Select(r => string.Join(" | ", r.Select(v => (string)v!))).ToList();

                foreach (string l_Row in l_OldRows.Except(l_NewRows))
                    l_Diff.Add($"{l_Name}[{s}]: missing row  {l_Row}");

                foreach (string l_Row in l_NewRows.Except(l_OldRows))
                    l_Diff.Add($"{l_Name}[{s}]: new row      {l_Row}");

                if (l_OldRows.Count != l_NewRows.Count && !l_OldRows.Except(l_NewRows).Any() && !l_NewRows.Except(l_OldRows).Any())
                    l_Diff.Add($"{l_Name}[{s}]: row count {l_OldRows.Count} -> {l_NewRows.Count}");
            }
        }

        return l_Diff;
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>The task folder (eSyncMate.Data/Tables/Task00011-Customer-Onboarding).</summary>
    public static string TaskFolder()
    {
        string l_TestsDir = FindUp("eSyncMate.Processor.Tests.csproj");

        return Path.Combine(Directory.GetParent(l_TestsDir)!.FullName, "eSyncMate.Data", "Tables", "Task00011-Customer-Onboarding");
    }

    /// <summary>Connection string of the dev database from the Processor's appsettings.json; throws when it is not the dev database.</summary>
    public static string DevConnection()
    {
        string l_TestsDir = FindUp("eSyncMate.Processor.Tests.csproj");

        return ReadDevConnection(Path.Combine(Directory.GetParent(l_TestsDir)!.FullName, "eSyncMate.Processor", "appsettings.json"));
    }

    private static string ReadDevConnection(string appSettingsPath)
    {
        JObject l_Settings = JObject.Parse(File.ReadAllText(appSettingsPath));
        string l_ConnectionString = (string?)l_Settings.SelectToken("ConnectionStrings.DefaultConnection") ?? string.Empty;
        SqlConnectionStringBuilder l_Builder = new SqlConnectionStringBuilder(l_ConnectionString);

        if (!l_Builder.DataSource.StartsWith(DevServer, StringComparison.OrdinalIgnoreCase) || !string.Equals(l_Builder.InitialCatalog, DevDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"REFUSED: appsettings.json points at {l_Builder.DataSource} / {l_Builder.InitialCatalog}. The golden baseline runs on the dev database ({DevServer} / {DevDatabase}) only.");

        return l_ConnectionString;
    }

    private static string FindUp(string fileName)
    {
        DirectoryInfo? l_Dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (l_Dir != null && !File.Exists(Path.Combine(l_Dir.FullName, fileName)))
            l_Dir = l_Dir.Parent;

        return l_Dir?.FullName ?? throw new InvalidOperationException($"{fileName} not found above {AppContext.BaseDirectory}");
    }

    private static object? Scalar(SqlConnection connection, SqlTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqlCommand l_Command = new SqlCommand(sql, connection, transaction);

        foreach (var l_Parameter in parameters)
            l_Command.Parameters.AddWithValue(l_Parameter.Name, l_Parameter.Value ?? DBNull.Value);

        return l_Command.ExecuteScalar();
    }

    private static void Execute(SqlConnection connection, SqlTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqlCommand l_Command = new SqlCommand(sql, connection, transaction);

        foreach (var l_Parameter in parameters)
            l_Command.Parameters.AddWithValue(l_Parameter.Name, l_Parameter.Value ?? DBNull.Value);

        l_Command.ExecuteNonQuery();
    }
}
