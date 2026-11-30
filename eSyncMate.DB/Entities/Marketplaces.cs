using System;
using System.Data.SqlClient;

namespace eSyncMate.DB.Entities
{
    /// <summary>
    /// Task 00011 [P1-01]: marketplace of a customer (table Marketplaces, column Customers.MarketplaceCode).
    /// A customer's behaviour follows from its marketplace code, not from its customer id or from the free text in
    /// Customers.Marketplace. Every method returns null when the table / column is not deployed yet or the customer
    /// has no code, so the caller can keep its former rule.
    /// </summary>
    public static class Marketplaces
    {
        public const string WalmartShipNodeTable = "WalmartShipNodes";
        public const string TargetPlusShipNodeTable = "TargetPlusShipNodes";

        /// <summary>Marketplace code of the customer (e.g. AMAZON, WALMART); null when unknown.</summary>
        public static string GetCode(string connectionString, string erpCustomerId)
        {
            return ReadValue(connectionString, erpCustomerId,
                "SELECT C.MarketplaceCode FROM dbo.Customers C WITH (NOLOCK) WHERE C.ERPCustomerID = @CustomerID");
        }

        /// <summary>Warehouse mapping table of the customer's marketplace (Marketplaces.ShipNodeTable); null when unknown.</summary>
        public static string GetShipNodeTable(string connectionString, string erpCustomerId)
        {
            return ReadValue(connectionString, erpCustomerId,
                @"SELECT M.ShipNodeTable
                  FROM dbo.Customers C WITH (NOLOCK)
                      INNER JOIN dbo.Marketplaces M WITH (NOLOCK) ON M.Code = C.MarketplaceCode
                  WHERE C.ERPCustomerID = @CustomerID");
        }

        private static string ReadValue(string connectionString, string erpCustomerId, string sql)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(erpCustomerId))
                return null;

            try
            {
                using (SqlConnection l_Connection = new SqlConnection(connectionString))
                using (SqlCommand l_Command = new SqlCommand(sql, l_Connection))
                {
                    l_Command.Parameters.AddWithValue("@CustomerID", erpCustomerId);
                    l_Connection.Open();

                    object l_Value = l_Command.ExecuteScalar();
                    string l_Text = l_Value == null || l_Value == DBNull.Value ? null : Convert.ToString(l_Value).Trim();

                    return string.IsNullOrEmpty(l_Text) ? null : l_Text;
                }
            }
            catch (SqlException)
            {
                // table / column not deployed in this database yet: the caller keeps its former rule
                return null;
            }
        }
    }
}
