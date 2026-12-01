using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Data.SqlClient;
using System.Security.Cryptography;
using System.Text;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>A customer under a template (table ProvisionedCustomers).</summary>
    public class ProvisionedCustomer
    {
        public const string ModeProvisioned = "Provisioned", ModeAdopted = "Adopted";

        public int Id { get; set; }
        public string ERPCustomerID { get; set; } = string.Empty;
        public int? CustomerId { get; set; }
        public string TemplateKey { get; set; } = string.Empty;
        public string TemplateVersion { get; set; } = string.Empty;
        public string Mode { get; set; } = ModeProvisioned;
        public string? Prefix { get; set; }
        public string? MarketplaceLabel { get; set; }

        /// <summary>Task 00011 [P7]: the non-secret field values typed in the wizard (key -> value); never a secret.</summary>
        public Dictionary<string, string> FieldValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>An object the engine owns (table ProvisionedObjects): template item key -> real row.</summary>
    public class ProvisionedObject
    {
        public const string OriginCreated = "Created", OriginAdopted = "Adopted";

        public int Id { get; set; }
        public int ProvisionedCustomerId { get; set; }
        public string ItemKey { get; set; } = string.Empty;
        public string ObjectType { get; set; } = string.Empty;
        public string ObjectTable { get; set; } = string.Empty;
        public int? ObjectId { get; set; }
        public string TemplateVersion { get; set; } = string.Empty;
        public string Origin { get; set; } = OriginCreated;
        public string? ContentHash { get; set; }
    }

    /// <summary>
    /// Task 00011 [P4-01]: reads and writes the provisioning registry (OB_08). Writes that belong to an apply take the
    /// caller's connection and transaction, so the registry rows commit or roll back with the objects they describe.
    /// The run log (ProvisioningRuns) is written on its own connection: a failed apply still leaves its run row.
    /// </summary>
    public class ProvisioningRegistry
    {
        public const string RunRunning = "Running", RunSuccess = "Success", RunConflict = "Conflict", RunFailed = "Failed";

        private readonly string _connectionString;

        public ProvisioningRegistry(string connectionString)
        {
            _connectionString = connectionString;
        }

        /// <summary>True when the three registry tables exist (OB_08 applied).</summary>
        public bool IsInstalled()
        {
            using SqlConnection l_Connection = new SqlConnection(_connectionString);
            using SqlCommand l_Command = new SqlCommand(@"SELECT CASE WHEN OBJECT_ID('dbo.ProvisionedCustomers') IS NOT NULL AND OBJECT_ID('dbo.ProvisionedObjects') IS NOT NULL
                                                                       AND OBJECT_ID('dbo.ProvisioningRuns') IS NOT NULL THEN 1 ELSE 0 END", l_Connection);
            l_Connection.Open();
            return Convert.ToInt32(l_Command.ExecuteScalar()) == 1;
        }

        // ---------------------------------------------------------------- reads

        public ProvisionedCustomer? GetCustomer(string erpCustomerId, SqlConnection? connection = null, SqlTransaction? transaction = null)
        {
            DataTable l_Table = Read(@"SELECT Id, ERPCustomerID, CustomerId, TemplateKey, TemplateVersion, Mode, Prefix, MarketplaceLabel, FieldValues
                                       FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp", connection, transaction, ("@erp", erpCustomerId));

            if (l_Table.Rows.Count == 0)
                return null;

            DataRow r = l_Table.Rows[0];

            return new ProvisionedCustomer
            {
                Id = Convert.ToInt32(r["Id"]),
                ERPCustomerID = Convert.ToString(r["ERPCustomerID"])!,
                CustomerId = r["CustomerId"] is DBNull ? null : Convert.ToInt32(r["CustomerId"]),
                TemplateKey = Convert.ToString(r["TemplateKey"])!,
                TemplateVersion = Convert.ToString(r["TemplateVersion"])!,
                Mode = Convert.ToString(r["Mode"])!,
                Prefix = r["Prefix"] as string,
                MarketplaceLabel = r["MarketplaceLabel"] as string,
                FieldValues = r["FieldValues"] is string l_Json && l_Json.Length > 0
                    ? new Dictionary<string, string>(Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, string>>(l_Json) ?? new(), StringComparer.OrdinalIgnoreCase)
                    : new(StringComparer.OrdinalIgnoreCase)
            };
        }

        public List<ProvisionedObject> GetObjects(int provisionedCustomerId, SqlConnection? connection = null, SqlTransaction? transaction = null)
        {
            DataTable l_Table = Read(@"SELECT Id, ProvisionedCustomerId, ItemKey, ObjectType, ObjectTable, ObjectId, TemplateVersion, Origin, ContentHash
                                       FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @id ORDER BY Id", connection, transaction, ("@id", provisionedCustomerId));

            return l_Table.Rows.Cast<DataRow>().Select(r => new ProvisionedObject
            {
                Id = Convert.ToInt32(r["Id"]),
                ProvisionedCustomerId = Convert.ToInt32(r["ProvisionedCustomerId"]),
                ItemKey = Convert.ToString(r["ItemKey"])!,
                ObjectType = Convert.ToString(r["ObjectType"])!,
                ObjectTable = Convert.ToString(r["ObjectTable"])!,
                ObjectId = r["ObjectId"] is DBNull ? null : Convert.ToInt32(r["ObjectId"]),
                TemplateVersion = Convert.ToString(r["TemplateVersion"])!,
                Origin = Convert.ToString(r["Origin"])!,
                ContentHash = r["ContentHash"] as string
            }).ToList();
        }

        /// <summary>The registry entry that owns a real row, if any (an object belongs to one customer only).</summary>
        public ProvisionedObject? GetOwner(string objectTable, int objectId, SqlConnection? connection = null, SqlTransaction? transaction = null)
        {
            DataTable l_Table = Read(@"SELECT TOP 1 Id, ProvisionedCustomerId, ItemKey, ObjectType, ObjectTable, ObjectId, TemplateVersion, Origin, ContentHash
                                       FROM dbo.ProvisionedObjects WHERE ObjectTable = @t AND ObjectId = @id", connection, transaction, ("@t", objectTable), ("@id", objectId));

            return l_Table.Rows.Count == 0 ? null : new ProvisionedObject
            {
                Id = Convert.ToInt32(l_Table.Rows[0]["Id"]),
                ProvisionedCustomerId = Convert.ToInt32(l_Table.Rows[0]["ProvisionedCustomerId"]),
                ItemKey = Convert.ToString(l_Table.Rows[0]["ItemKey"])!,
                ObjectType = Convert.ToString(l_Table.Rows[0]["ObjectType"])!,
                ObjectTable = Convert.ToString(l_Table.Rows[0]["ObjectTable"])!,
                ObjectId = objectId,
                TemplateVersion = Convert.ToString(l_Table.Rows[0]["TemplateVersion"])!,
                Origin = Convert.ToString(l_Table.Rows[0]["Origin"])!,
                ContentHash = l_Table.Rows[0]["ContentHash"] as string
            };
        }

        // ---------------------------------------------------------------- writes inside the caller's transaction

        /// <summary>Inserts the customer entry or updates its template version / ids. Returns ProvisionedCustomers.Id.</summary>
        public int SaveCustomer(ProvisionedCustomer customer, int userNo, SqlConnection connection, SqlTransaction transaction)
        {
            using SqlCommand l_Command = new SqlCommand(@"
                UPDATE dbo.ProvisionedCustomers
                   SET CustomerId = @cid, TemplateKey = @key, TemplateVersion = @ver, Mode = @mode, Prefix = @prefix, MarketplaceLabel = @label,
                       FieldValues = @values, ModifiedDate = GETDATE(), ModifiedBy = @user
                 WHERE ERPCustomerID = @erp;
                IF @@ROWCOUNT = 0
                    INSERT INTO dbo.ProvisionedCustomers (ERPCustomerID, CustomerId, TemplateKey, TemplateVersion, Mode, Prefix, MarketplaceLabel, FieldValues, CreatedBy)
                    VALUES (@erp, @cid, @key, @ver, @mode, @prefix, @label, @values, @user);
                SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @erp;", connection, transaction);

            l_Command.Parameters.AddWithValue("@erp", customer.ERPCustomerID);
            l_Command.Parameters.AddWithValue("@cid", (object?)customer.CustomerId ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@key", customer.TemplateKey);
            l_Command.Parameters.AddWithValue("@ver", customer.TemplateVersion);
            l_Command.Parameters.AddWithValue("@mode", customer.Mode);
            l_Command.Parameters.AddWithValue("@prefix", (object?)customer.Prefix ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@label", (object?)customer.MarketplaceLabel ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@user", userNo);
            l_Command.Parameters.AddWithValue("@values", customer.FieldValues.Count == 0 ? DBNull.Value : Newtonsoft.Json.JsonConvert.SerializeObject(customer.FieldValues));

            customer.Id = Convert.ToInt32(l_Command.ExecuteScalar());
            return customer.Id;
        }

        /// <summary>Records (or updates) the row behind a template item. The item key is unique per customer.</summary>
        public void SaveObject(ProvisionedObject item, SqlConnection connection, SqlTransaction transaction)
        {
            using SqlCommand l_Command = new SqlCommand(@"
                UPDATE dbo.ProvisionedObjects
                   SET ObjectType = @type, ObjectTable = @table, ObjectId = @oid, TemplateVersion = @ver, ContentHash = @hash, ModifiedDate = GETDATE()
                 WHERE ProvisionedCustomerId = @pc AND ItemKey = @item;
                IF @@ROWCOUNT = 0
                    INSERT INTO dbo.ProvisionedObjects (ProvisionedCustomerId, ItemKey, ObjectType, ObjectTable, ObjectId, TemplateVersion, Origin, ContentHash)
                    VALUES (@pc, @item, @type, @table, @oid, @ver, @origin, @hash);", connection, transaction);

            l_Command.Parameters.AddWithValue("@pc", item.ProvisionedCustomerId);
            l_Command.Parameters.AddWithValue("@item", item.ItemKey);
            l_Command.Parameters.AddWithValue("@type", item.ObjectType);
            l_Command.Parameters.AddWithValue("@table", item.ObjectTable);
            l_Command.Parameters.AddWithValue("@oid", (object?)item.ObjectId ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@ver", item.TemplateVersion);
            l_Command.Parameters.AddWithValue("@origin", item.Origin);
            l_Command.Parameters.AddWithValue("@hash", (object?)item.ContentHash ?? DBNull.Value);
            l_Command.ExecuteNonQuery();
        }

        // ---------------------------------------------------------------- run log (own connection)

        public int StartRun(string erpCustomerId, string action, string? templateKey, string? templateVersion, int userNo, int? provisionedCustomerId = null)
        {
            using SqlConnection l_Connection = new SqlConnection(_connectionString);
            using SqlCommand l_Command = new SqlCommand(@"
                INSERT INTO dbo.ProvisioningRuns (ProvisionedCustomerId, ERPCustomerID, TemplateKey, TemplateVersion, Action, Result, UserNo)
                VALUES (@pc, @erp, @key, @ver, @action, 'Running', @user);
                SELECT CAST(SCOPE_IDENTITY() AS INT);", l_Connection);

            l_Command.Parameters.AddWithValue("@pc", (object?)provisionedCustomerId ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@erp", erpCustomerId);
            l_Command.Parameters.AddWithValue("@key", (object?)templateKey ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@ver", (object?)templateVersion ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@action", action);
            l_Command.Parameters.AddWithValue("@user", userNo);

            l_Connection.Open();
            return Convert.ToInt32(l_Command.ExecuteScalar());
        }

        /// <summary>Closes a run. The plan must already have its secrets masked; the summary is cut to 1000 characters.</summary>
        public void FinishRun(int runId, string result, string? summary, string? planJson = null, string? errorText = null, int? provisionedCustomerId = null)
        {
            using SqlConnection l_Connection = new SqlConnection(_connectionString);
            using SqlCommand l_Command = new SqlCommand(@"
                UPDATE dbo.ProvisioningRuns
                   SET Result = @result, Summary = @summary, PlanJson = @plan, ErrorText = @error, FinishedDate = GETDATE(),
                       ProvisionedCustomerId = ISNULL(@pc, ProvisionedCustomerId)
                 WHERE Id = @id;", l_Connection);

            l_Command.Parameters.AddWithValue("@id", runId);
            l_Command.Parameters.AddWithValue("@result", result);
            l_Command.Parameters.AddWithValue("@summary", (object?)Cut(summary, 1000) ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@plan", (object?)planJson ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@error", (object?)errorText ?? DBNull.Value);
            l_Command.Parameters.AddWithValue("@pc", (object?)provisionedCustomerId ?? DBNull.Value);

            l_Connection.Open();
            l_Command.ExecuteNonQuery();
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>
        /// SHA-256 (hex) of a value in a fixed form: object properties sorted by name, no formatting. Two values that differ
        /// only in property order or white space get the same hash. Callers leave secrets out before hashing.
        /// </summary>
        public static string Hash(JToken value)
        {
            string l_Canonical = Canonical(value).ToString(Formatting.None);

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(l_Canonical))).ToLowerInvariant();
        }

        private static JToken Canonical(JToken token)
        {
            return token switch
            {
                JObject o => new JObject(o.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, Canonical(p.Value)))),
                JArray a => new JArray(a.Select(Canonical)),
                _ => token.DeepClone()
            };
        }

        private static string? Cut(string? text, int length) => text == null || text.Length <= length ? text : text.Substring(0, length - 3) + "...";

        private DataTable Read(string sql, SqlConnection? connection, SqlTransaction? transaction, params (string Name, object Value)[] parameters)
        {
            DataTable l_Table = new DataTable();
            SqlConnection l_Connection = connection ?? new SqlConnection(_connectionString);

            try
            {
                using SqlCommand l_Command = new SqlCommand(sql, l_Connection, transaction);
                foreach (var p in parameters) l_Command.Parameters.AddWithValue(p.Name, p.Value);
                new SqlDataAdapter(l_Command).Fill(l_Table);
            }
            finally
            {
                if (connection == null) l_Connection.Dispose();
            }

            return l_Table;
        }
    }
}
