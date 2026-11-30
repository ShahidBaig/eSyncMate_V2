using System;
using System.Data;
using System.Data.SqlClient;

namespace eSyncMate.DB.Entities
{
    /// <summary>
    /// Task 00011 [P2-01 / P2-02]: find the route of a customer by route type, instead of lists of customer ids or route
    /// names in the code. A customer's routes carry its ERP id in Routes.CustomerName.
    /// </summary>
    public static class RouteLookup
    {
        /// <summary>Route found for a customer and route type.</summary>
        public class Found
        {
            public int RouteId { get; set; }
            public string RouteName { get; set; }
            public string Status { get; set; }
            public int SourceConnectorId { get; set; }
            public int DestinationConnectorId { get; set; }
            public string SourceConnectorData { get; set; }
            public string DestinationConnectorData { get; set; }
        }

        /// <summary>
        /// The customer's route of this type: an Active one first, then the lowest id. Null when the customer has none
        /// (or the database cannot be read).
        /// </summary>
        public static Found Find(string connectionString, string erpCustomerId, int routeTypeId)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(erpCustomerId))
                return null;

            const string l_Sql = @"
                SELECT TOP 1 R.Id, R.Name, R.Status, R.SourceConnectorId, R.DestinationConnectorId, SC.Data AS SourceData, DC.Data AS DestinationData
                FROM Routes R WITH (NOLOCK)
                    LEFT JOIN Connectors SC WITH (NOLOCK) ON SC.Id = R.SourceConnectorId
                    LEFT JOIN Connectors DC WITH (NOLOCK) ON DC.Id = R.DestinationConnectorId
                WHERE R.CustomerName = @CustomerID AND R.TypeId = @TypeId AND ISNULL(R.Status, '') <> 'DELETED'
                ORDER BY CASE WHEN R.Status = 'Active' THEN 0 ELSE 1 END, R.Id";

            try
            {
                using (SqlConnection l_Connection = new SqlConnection(connectionString))
                using (SqlCommand l_Command = new SqlCommand(l_Sql, l_Connection))
                {
                    l_Command.Parameters.AddWithValue("@CustomerID", erpCustomerId.Trim());
                    l_Command.Parameters.AddWithValue("@TypeId", routeTypeId);
                    l_Connection.Open();

                    using (SqlDataReader l_Reader = l_Command.ExecuteReader())
                    {
                        if (!l_Reader.Read())
                            return null;

                        return new Found
                        {
                            RouteId = Convert.ToInt32(l_Reader["Id"]),
                            RouteName = Convert.ToString(l_Reader["Name"]),
                            Status = Convert.ToString(l_Reader["Status"]),
                            SourceConnectorId = l_Reader["SourceConnectorId"] == DBNull.Value ? 0 : Convert.ToInt32(l_Reader["SourceConnectorId"]),
                            DestinationConnectorId = l_Reader["DestinationConnectorId"] == DBNull.Value ? 0 : Convert.ToInt32(l_Reader["DestinationConnectorId"]),
                            SourceConnectorData = l_Reader["SourceData"] == DBNull.Value ? null : Convert.ToString(l_Reader["SourceData"]),
                            DestinationConnectorData = l_Reader["DestinationData"] == DBNull.Value ? null : Convert.ToString(l_Reader["DestinationData"])
                        };
                    }
                }
            }
            catch (SqlException)
            {
                return null;
            }
        }

        /// <summary>ERP customer id of an order (Orders -> Customers); null when the order is unknown.</summary>
        public static string CustomerOfOrder(string connectionString, int orderId)
        {
            try
            {
                using (SqlConnection l_Connection = new SqlConnection(connectionString))
                using (SqlCommand l_Command = new SqlCommand("SELECT C.ERPCustomerID FROM Orders O WITH (NOLOCK) INNER JOIN Customers C WITH (NOLOCK) ON C.Id = O.CustomerId WHERE O.Id = @Id", l_Connection))
                {
                    l_Command.Parameters.AddWithValue("@Id", orderId);
                    l_Connection.Open();

                    object l_Value = l_Command.ExecuteScalar();

                    return l_Value == null || l_Value == DBNull.Value ? null : Convert.ToString(l_Value);
                }
            }
            catch (SqlException)
            {
                return null;
            }
        }
    }
}
