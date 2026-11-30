using Microsoft.VisualBasic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace eSyncMate.DB.Entities
{
    public class Orders : DBEntity, IDBEntity, IDisposable, IEqualityComparer
    {
        public int Id { get; set; }
        public string Status { get; set; }
        public int CustomerId { get; set; }
        public int InboundEDIId { get; set; }
        public DateTime OrderDate { get; set; }
        public string OrderNumber { get; set; }
        public string VendorNumber { get; set; }
        public string OrderType { get; set; }
        public string ReferenceNo { get; set; }
        public string CustomerOrderNo { get; set; }
        public string ExternalId { get; set; }
        public string ShippingMethod { get; set; }
        public string ShipToId { get; set; }
        public string ShipToName { get; set; }
        public string ShipToAddress1 { get; set; }
        public string ShipToAddress2 { get; set; }
        public string ShipToCompanyName { get; set; }
        public string ShipToCity { get; set; }
        public string ShipToState { get; set; }
        public string ShipToZip { get; set; }
        public string ShipToCountry { get; set; }
        public string ShipToEmail { get; set; }
        public string ShipToPhone { get; set; }
        public string BillToId { get; set; }
        public string BillToName { get; set; }
        public string BillToAddress1 { get; set; }
        public string BillToAddress2 { get; set; }
        public string BillToCity { get; set; }
        public string BillToState { get; set; }
        public string BillToZip { get; set; }
        public string BillToCountry { get; set; }
        public string BillToEmail { get; set; }
        public string BillToPhone { get; set; }
        public string BuyerId { get; set; }
        public string BuyerName { get; set; }
        public string BuyerAddress1 { get; set; }
        public string BuyerAddress2 { get; set; }
        public string BuyerCity { get; set; }
        public string BuyerState { get; set; }
        public string BuyerZip { get; set; }
        public string BuyerCountry { get; set; }
        public string BuyerEmail { get; set; }
        public string BuyerPhone { get; set; }
        public bool IsStoreOrder { get; set; }
        public DateTime CreatedDate { get; set; }
        public int CreatedBy { get; set; }
        public string CustomerName { get; set; }

        public List<OrderData> Files { get; set; }
        public InboundEDI Inbound { get; set; }
        public List<OutboundEDI> Outbound { get; set; }

        public List<OrderDetail> Details { get; set; }

        private static string TableName { get; set; }
        private static string ViewName { get; set; }
        private static string PrimaryKeyName { get; set; }
        private static string InsertQueryStart { get; set; }
        private static string EndingPropertyName { get; set; }
        public static List<PropertyInfo> DBProperties { get; set; }

        /// <summary>
        /// TODO: Update summary.
        /// </summary>
        public Orders() : base()
        {
            SetupDBEntity();
        }

        /// <summary>
        /// TODO: Update summary.
        /// </summary>
        public Orders(DBConnector p_Connection) : base(p_Connection)
        {
            SetupDBEntity();
        }

        /// <summary>
        /// TODO: Update summary.
        /// </summary>
        public Orders(string p_ConnectionString) : base(p_ConnectionString)
        {
            SetupDBEntity();
        }

        /// <summary>
        /// TODO: Update summary.
        /// </summary>
        private void SetupDBEntity()
        {
            string l_Query = string.Empty;

            if (string.IsNullOrEmpty(Orders.TableName))
            {
                Orders.TableName = "Orders";
            }

            if (string.IsNullOrEmpty(Orders.ViewName))
            {
                Orders.ViewName = "VW_Orders";
            }

            if (string.IsNullOrEmpty(Orders.PrimaryKeyName))
            {
                Orders.PrimaryKeyName = "Id";
            }

            if (string.IsNullOrEmpty(Orders.EndingPropertyName))
            {
                Orders.EndingPropertyName = "CreatedBy";
            }

            if (Orders.DBProperties == null)
            {
                Orders.DBProperties = new List<PropertyInfo>(this.GetType().GetProperties());
            }

            if (string.IsNullOrEmpty(Orders.InsertQueryStart))
            {
                Orders.InsertQueryStart = PrepareQueries(this, Orders.TableName, Orders.EndingPropertyName, ref l_Query, Orders.DBProperties);
            }
        }

        public void UseConnection(string p_ConnectionString, DBConnector p_Connection = null)
        {
            if (string.IsNullOrEmpty(p_ConnectionString))
            {
                Connection = p_Connection;
            }
            else
            {
                Connection = new DBConnector(p_ConnectionString);
            }
        }

        /// <summary>
        /// TODO: Update summary.
        /// </summary>
        public bool GetList(string p_Criteria, string p_Fields, ref DataTable p_Data, string p_OrderBy = "")
        {
            string l_Query = string.Empty;

            if (string.IsNullOrEmpty(p_Fields))
            {
                l_Query = "SELECT * FROM [" + Orders.TableName + "]";
            }
            else
            {
                l_Query = "SELECT " + p_Fields + " FROM [" + Orders.TableName + "]";
            }

            if (!string.IsNullOrEmpty(p_Criteria))
            {
                l_Query += " WHERE " + p_Criteria;
            }

            if (!string.IsNullOrEmpty(p_OrderBy))
            {
                l_Query += " ORDER BY " + p_OrderBy;
            }

            return Connection.GetData(l_Query, ref p_Data);
        }

        public bool GetViewList(string p_Criteria, string p_Fields, ref DataTable p_Data, string p_OrderBy = "")
        {
            string l_Query = string.Empty;

            if (string.IsNullOrEmpty(p_Fields))
            {
                l_Query = "SELECT * FROM [" + Orders.ViewName + "]";
            }
            else
            {
                l_Query = "SELECT " + p_Fields + " FROM [" + Orders.ViewName + "]";
            }

            if (!string.IsNullOrEmpty(p_Criteria))
            {
                l_Query += " WHERE " + p_Criteria;
            }

            if (!string.IsNullOrEmpty(p_OrderBy))
            {
                l_Query += " ORDER BY " + p_OrderBy;
            }

            return Connection.GetData(l_Query, ref p_Data);
        }

        public bool GetViewListPaged(string p_Criteria, string p_Fields, ref DataTable p_Data, string p_OrderBy, int pageNumber, int pageSize, out int totalCount)
        {
            totalCount = 0;

            // Count query
            string l_CountQuery = "SELECT COUNT(*) FROM [" + Orders.ViewName + "]";
            if (!string.IsNullOrEmpty(p_Criteria))
                l_CountQuery += " WHERE " + p_Criteria;

            var l_CountData = new DataTable();
            Connection.GetData(l_CountQuery, ref l_CountData);
            if (l_CountData.Rows.Count > 0)
                totalCount = Convert.ToInt32(l_CountData.Rows[0][0]);
            l_CountData.Dispose();

            // Paged data query
            string l_Query = string.IsNullOrEmpty(p_Fields)
                ? "SELECT * FROM [" + Orders.ViewName + "]"
                : "SELECT " + p_Fields + " FROM [" + Orders.ViewName + "]";

            if (!string.IsNullOrEmpty(p_Criteria))
                l_Query += " WHERE " + p_Criteria;

            l_Query += !string.IsNullOrEmpty(p_OrderBy)
                ? " ORDER BY " + p_OrderBy
                : " ORDER BY Id DESC";

            int offset = (pageNumber - 1) * pageSize;
            l_Query += $" OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY";

            return Connection.GetData(l_Query, ref p_Data);
        }

        public bool GetViewListPagedWithErpInfo(string p_Criteria, ref DataTable p_Data, string p_OrderBy, int pageNumber, int pageSize, out int totalCount)
        {
            totalCount = 0;

            string l_CountQuery = "SELECT COUNT(*) FROM [" + Orders.ViewName + "]";
            if (!string.IsNullOrEmpty(p_Criteria))
                l_CountQuery += " WHERE " + p_Criteria;

            var l_CountData = new DataTable();
            Connection.GetData(l_CountQuery, ref l_CountData);
            if (l_CountData.Rows.Count > 0)
                totalCount = Convert.ToInt32(l_CountData.Rows[0][0]);
            l_CountData.Dispose();

            string l_OrderBy = !string.IsNullOrEmpty(p_OrderBy) ? p_OrderBy : "Id DESC";
            int offset = (pageNumber - 1) * pageSize;

            // Page first, then look up the ERP columns for the current page only
            string l_Query = "WITH PagedOrders AS (SELECT * FROM [" + Orders.ViewName + "]";

            if (!string.IsNullOrEmpty(p_Criteria))
                l_Query += " WHERE " + p_Criteria;

            l_Query += $" ORDER BY {l_OrderBy} OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY)";

            l_Query += " SELECT P.*, ERP.ERPCreatedDate, SHP.ShippedDate, ERR.ErrorData, ERR.ErrorDate, ERR.ErrorType,"
                    + " SHIPF.WarehouseCode, SHIPF.ShippingCode, SHIPF.ShippingAgentCode, SHIPF.ShipDate"
                    + " FROM PagedOrders P";

            // Date the order was created in the ERP = when the ERP place-order response was stored
            l_Query += " OUTER APPLY (SELECT TOP 1 OD.CreatedDate AS ERPCreatedDate FROM [OrderData] OD"
                    + " WHERE OD.OrderId = P.Id AND OD.Type = 'ERP-JSON' ORDER BY OD.CreatedDate DESC) ERP";

            // Shipped date returned by the ERP after the ASN = latest shipped line
            l_Query += " OUTER APPLY (SELECT COALESCE(CONVERT(VARCHAR(30), TRY_CONVERT(DATETIME, MAX(D.ShippedDate)), 126), MAX(D.ShippedDate)) AS ShippedDate"
                    + " FROM [OrderDetail] D WHERE D.OrderId = P.Id AND ISNULL(D.ShippedDate, '') <> '') SHP";

            // Latest error payload (order / ASN / ACK) or Walmart cancellation message — shown on hover over the status badge.
            // Two raw SPARS failures are rewritten into wording an operator can act on. The same two are
            // rewritten by VW_OrderData, which feeds the Files dialog, so the tooltip and that dialog must
            // keep saying the same thing — change one and change the other.
            l_Query += " OUTER APPLY (SELECT TOP 1 CASE"
                    + " WHEN OD.Data LIKE '%String or binary data%' THEN '{\"OutPut\":{\"Success\":false,\"Message\":\"There may be more characters than allowed in the Shipping Name or Address fields in SPARS. Please check and correct the information, then reprocess the Order.\",\"ErrorDetail\":[],\"ObjectID\":\"-10\"}}'"
                    + " WHEN OD.Data LIKE '%timeout%' THEN '{\"OutPut\":{\"Success\":false,\"Message\":\"There is no response from SPARS, please reprocess the order in a few minutes.\",\"ErrorDetail\":[],\"ObjectID\":\"-10\"}}'"
                    + " ELSE LEFT(OD.Data, 4000) END AS ErrorData, OD.CreatedDate AS ErrorDate, OD.Type AS ErrorType FROM [OrderData] OD"
                    + " WHERE OD.OrderId = P.Id AND OD.Type IN ('ERP-ERROR', 'ERPASN-ERR', 'ASN-ERR', 'WMCANCEL-MSG') ORDER BY OD.CreatedDate DESC) ERR";

            // Shipping instructions live on the stored marketplace payload — the same copy the
            // transformation map reads — so screen and ERP can never drift apart.
            // Which field of which partner holds which value is configuration, not code:
            // OrderFieldMappings carries a path per customer and the code walks it. A partner
            // changing their JSON is a row change; a partner with no row simply shows nothing.
            l_Query += " OUTER APPLY (SELECT TOP 1 OD.Data FROM [OrderData] OD"
                    + " WHERE OD.OrderId = P.Id AND OD.Type = 'API-JSON' ORDER BY OD.Id DESC) PAY";

            l_Query += " OUTER APPLY (SELECT"
                    + "   MAX(CASE WHEN R.FieldName = 'WarehouseCode'     THEN R.Val END) AS WarehouseCode,"
                    + "   MAX(CASE WHEN R.FieldName = 'ShippingCode'      THEN R.Val END) AS ShippingCode,"
                    + "   MAX(CASE WHEN R.FieldName = 'ShippingAgentCode' THEN R.Val END) AS ShippingAgentCode,"
                    + "   MAX(CASE WHEN R.FieldName = 'ShipDate'          THEN R.Val END) AS ShipDate"
                    + " FROM (SELECT V.FieldName, V.Val,"
                    + "         ROW_NUMBER() OVER (PARTITION BY V.FieldName ORDER BY V.Priority) AS Rn"
                    + "       FROM (SELECT FM.FieldName, FM.Priority,"
                    + "               CASE FM.ValueType"
                    // plain value
                    + "                 WHEN 'TEXT' THEN NULLIF(JSON_VALUE(PAY.Data, FM.ReadPath), '')"
                    // "L55 Whitestown IN" / "L65, Patterson CA" -> the code in front
                    + "                 WHEN 'FIRST_TOKEN' THEN NULLIF(REPLACE(LEFT(JSON_VALUE(PAY.Data, FM.ReadPath),"
                    + "                      CHARINDEX(' ', JSON_VALUE(PAY.Data, FM.ReadPath) + ' ') - 1), ',', ''), '')"
                    + "                 WHEN 'ISO_DATE' THEN CONVERT(VARCHAR(10), TRY_CONVERT(DATETIME, JSON_VALUE(PAY.Data, FM.ReadPath)), 101)"
                    + "                 WHEN 'EPOCH_MS_NUM' THEN CONVERT(VARCHAR(10), DATEADD(SECOND,"
                    + "                      TRY_CONVERT(BIGINT, JSON_VALUE(PAY.Data, FM.ReadPath)) / 1000, '1970-01-01'), 101)"
                    + "                 WHEN 'EPOCH_MS_STR' THEN CONVERT(VARCHAR(10), DATEADD(SECOND,"
                    + "                      TRY_CONVERT(BIGINT, JSON_VALUE(PAY.Data, FM.ReadPath)) / 1000, '1970-01-01'), 101)"
                    // Target sends a distribution centre; the warehouse behind it lives in the ship node table
                    + "                 WHEN 'TARGET_SHIPNODE' THEN (SELECT TOP 1 T.WHSID FROM [TargetPlusShipNodes] T"
                    + "                      WHERE T.ShipNode = JSON_VALUE(PAY.Data, FM.ReadPath) AND T.CustomerID = P.ERPCustomerID)"
                    + "               END AS Val"
                    // Task 00011 [P1-04]: the customer's own rows, or the rows of its marketplace when it has none
                    // (dbo.fn_OrderFieldMappingsFor). Databases without that function keep the former customer-only rule.
                    + (HasFieldMappingFunction()
                        ? "             FROM dbo.fn_OrderFieldMappingsFor(P.ERPCustomerID) FM) V"
                        : "             FROM [OrderFieldMappings] FM"
                        + "             WHERE FM.IsActive = 1 AND FM.CustomerID = P.ERPCustomerID) V")
                    + "       WHERE V.Val IS NOT NULL) R"
                    + " WHERE R.Rn = 1) SHIPF";

            l_Query += $" ORDER BY {l_OrderBy}";

            return Connection.GetData(l_Query, ref p_Data);
        }

        /// <summary>
        /// TODO: Update summary.
        /// </summary>
        public Result GetObject(int p_PrimaryKey)
        {
            SetProperty(Orders.PrimaryKeyName, p_PrimaryKey);
            return GetObjectFromQuery(PrepareGetObjectQuery(this, Orders.ViewName, Orders.PrimaryKeyName));
        }

        public int GetMax()
        {
            DataTable l_Data = new DataTable();
            int l_MaxNo = 1;
            Common l_Common = new Common();

            l_Common.UseConnection(string.Empty, Connection);
            if (!l_Common.GetList("SELECT MAX(CONVERT(INT, ISNULL(" + Orders.PrimaryKeyName + ", '0'))) FROM " + Orders.TableName, ref l_Data))
            {
                return l_MaxNo;
            }

            l_MaxNo = PublicFunctions.ConvertNullAsInteger(l_Data.Rows[0][0], 0) + 1;

            l_Data.Dispose();

            return l_MaxNo;
        }

        public Result GetObjectFromQuery(string p_Query, bool isOnlyObject = false)
        {
            string l_Query = string.Empty;
            string l_Param = string.Empty;
            string l_Criteria = string.Empty;
            DataTable l_Data = new DataTable();
            OrderData l_Files = new OrderData();
            OutboundEDI l_Outbound = new OutboundEDI();

            if (!Connection.GetData(p_Query, ref l_Data))
            {
                return Result.GetNoRecordResult();
            }

            PopulateObject(this, l_Data, DBProperties, string.Empty);

            l_Data.Dispose();
            if (isOnlyObject)
            {
                return Result.GetSuccessResult();
            }

            l_Data = new DataTable();

            this.Files = new List<OrderData>();

            l_Files.UseConnection(string.Empty, this.Connection);
            l_Files.GetViewList("OrderId = " + PublicFunctions.FieldToParam(this.Id, Declarations.FieldTypes.Number), "*", ref l_Data);

            foreach (DataRow l_Row in l_Data.Rows)
            {
                OrderData l_File = new OrderData();

                l_File.PopulateObjectFromRow(l_File, l_Data, OrderData.DBProperties, string.Empty, l_Row);

                this.Files.Add(l_File);
            }

            l_Data.Dispose();

            this.Inbound = new InboundEDI();
            this.Inbound.UseConnection(string.Empty, this.Connection);
            this.Inbound.GetObject(this.InboundEDIId);

            l_Data = new DataTable();

            this.Outbound = new List<OutboundEDI>();

            l_Outbound.UseConnection(string.Empty, this.Connection);
            l_Outbound.GetViewList("OrderId = " + PublicFunctions.FieldToParam(this.Id, Declarations.FieldTypes.Number), "*", ref l_Data);

            foreach (DataRow l_Row in l_Data.Rows)
            {
                OutboundEDI l_OutboundEDI = new OutboundEDI();

                l_OutboundEDI.PopulateObjectFromRow(l_OutboundEDI, l_Data, OutboundEDI.DBProperties, string.Empty, l_Row);

                this.Outbound.Add(l_OutboundEDI);
            }

            l_Data.Dispose();

            return Result.GetSuccessResult();
        }

        public Result GetObject()
        {
            return GetObjectFromQuery(PrepareGetObjectQuery(this, Orders.ViewName, Orders.PrimaryKeyName));
        }

        public Result GetObjectOnly()
        {
            return GetObjectFromQuery(PrepareGetObjectQuery(this, Orders.ViewName, Orders.PrimaryKeyName), true);
        }

        public Result GetObject(string propertyName, object propertyValue)
        {
            var l_Property = this.GetType().GetProperties().Where(p => p.Name == propertyName);

            foreach (PropertyInfo l_Prop in l_Property)
            {
                l_Prop.SetValue(this, propertyValue);
            }

            return GetObjectFromQuery(PrepareGetObjectQuery(this, Orders.ViewName, propertyName));
        }

        public Result SaveNew()
        {
            Result l_Result = Result.GetFailureResult();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = string.Empty;

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                this.Id = this.GetMax();

                l_Query = this.PrepareInsertQuery(this, Orders.InsertQueryStart, Orders.EndingPropertyName, Orders.DBProperties);

                l_Process = this.Connection.Execute(l_Query);

                if (l_Trans)
                {
                    if (l_Process)
                    {
                        this.Connection.CommitTransaction();
                        l_Result = Result.GetSuccessResult();
                    }
                    else
                    {
                        this.Connection.RollbackTransaction();
                    }
                }
            }
            catch (Exception)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                throw;
            }
            finally
            {
            }

            return l_Result;
        }

        public Result Modify()
        {
            Result l_Result = Result.GetFailureResult();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = string.Empty;

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                l_Query = this.PrepareUpdateQuery(this, Orders.TableName, Orders.PrimaryKeyName, Orders.EndingPropertyName, Orders.DBProperties);

                l_Process = this.Connection.Execute(l_Query);

                if (l_Trans)
                {
                    if (l_Process)
                    {
                        this.Connection.CommitTransaction();
                        l_Result = Result.GetSuccessResult();
                    }
                    else
                    {
                        this.Connection.RollbackTransaction();
                    }
                }
            }
            catch (Exception)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                throw;
            }
            finally
            {
            }

            return l_Result;
        }

        public Result Delete()
        {
            Result l_Result = Result.GetFailureResult();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = string.Empty;

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                l_Query = this.PrepareDeleteQuery(this, Orders.TableName, Orders.PrimaryKeyName);

                l_Process = this.Connection.Execute(l_Query);

                if (l_Trans)
                {
                    if (l_Process)
                    {
                        this.Connection.CommitTransaction();
                        l_Result = Result.GetSuccessResult();
                    }
                    else
                    {
                        this.Connection.RollbackTransaction();
                    }
                }
            }
            catch (Exception)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                throw;
            }
            finally
            {
            }

            return l_Result;
        }

        public Result SetOrderStatus(int orderId, string status)
        {
            Result l_Result = Result.GetFailureResult();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = string.Empty;

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                l_Query = $"UPDATE Orders SET Status = '{status}' WHERE Id = {orderId}";

                l_Process = this.Connection.Execute(l_Query);

                if (l_Process && status == "CANCELLED")
                {
                    l_Query = $"UPDATE OrderDetail SET Status = 'CANRVD', CancelQty = 1 WHERE OrderId = {orderId} AND Status = 'NEW'";

                    l_Process = this.Connection.Execute(l_Query);
                }

                if (l_Trans)
                {
                    if (l_Process)
                    {
                        this.Connection.CommitTransaction();
                        l_Result = Result.GetSuccessResult();
                    }
                    else
                    {
                        this.Connection.RollbackTransaction();
                    }
                }
            }
            catch (Exception)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                throw;
            }
            finally
            {
            }

            return l_Result;
        }

        public Result SetOrderStatusSync(int orderId, string status)
        {
            Result l_Result = Result.GetFailureResult();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = string.Empty;

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                l_Query = $"UPDATE Orders SET Status = '{status}' WHERE Id = {orderId}";

                l_Process = this.Connection.Execute(l_Query);

                if (l_Trans)
                {
                    if (l_Process)
                    {
                        this.Connection.CommitTransaction();
                        l_Result = Result.GetSuccessResult();
                    }
                    else
                    {
                        this.Connection.RollbackTransaction();
                    }
                }
            }
            catch (Exception)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                throw;
            }
            finally
            {
            }

            return l_Result;
        }

        public bool GetDetailData(string p_Criteria, ref DataTable p_Data)
        {
            string l_Query = string.Empty;

            l_Query = "SELECT * FROM VW_OrderDetail WHERE" + p_Criteria;

            return Connection.GetData(l_Query, ref p_Data);
        }

        public Result UpdateShippingInfo(int orderId, string address1, string address2, string city, string state, string postalCode, string country, string ShipToName, string ShipToCompanyName = "")
        {
            Result l_Result = new Result();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = string.Empty;
            DataTable dataTable = new DataTable();

            try
            {
                // Begin the transaction
                l_Trans = this.Connection.BeginTransaction();

                // Define the query to select the JSON data using string interpolation for parameter values
                l_Query = $"SELECT Data FROM OrderData WHERE OrderId = {orderId} AND Type = 'API-JSON'";

                // Fetch the existing JSON data using GetData method
                bool isDataRetrieved = this.Connection.GetData(l_Query, ref dataTable, p_Timeout: 0, p_IsSetRole: true, p_IsConnectionCheck: true);

                // Check if data is retrieved and not empty
                if (isDataRetrieved && dataTable.Rows.Count > 0)
                {
                    string jsonData = dataTable.Rows[0]["Data"].ToString();

                    if (!string.IsNullOrWhiteSpace(jsonData))
                    {
                        JObject orderJson = null;

                        // Attempt to parse the JSON data
                        try
                        {
                            orderJson = JObject.Parse(jsonData);
                        }
                        catch (JsonReaderException ex)
                        {
                            l_Result.IsSuccess = false;
                            l_Result.Description = $"Error parsing JSON data: {ex.Message}";
                            return l_Result;
                        }

                        // Update the JSON based on the address object present
                        if (orderJson != null)
                        {
                            if (orderJson["addresses"]?["shipping_address"] != null)
                            {
                                // For JSON with 'shipping_address'
                                
                                orderJson["addresses"]["shipping_address"]["first_name"] = ShipToName;
                                orderJson["addresses"]["shipping_address"]["address1"] = address1;
                                orderJson["addresses"]["shipping_address"]["address2"] = address2;
                                orderJson["addresses"]["shipping_address"]["city"] = city;
                                orderJson["addresses"]["shipping_address"]["state"] = state;
                                orderJson["addresses"]["shipping_address"]["postal_code"] = postalCode;
                                orderJson["addresses"]["shipping_address"]["country_code"] = country;
                            }
                            else if (orderJson["shippingInfo"]?["postalAddress"] != null)
                            {
                                // For JSON with 'postalAddress'
                                orderJson["shippingInfo"]["postalAddress"]["name"] = ShipToName;
                                orderJson["shippingInfo"]["postalAddress"]["address1"] = address1;
                                orderJson["shippingInfo"]["postalAddress"]["address2"] = address2;
                                orderJson["shippingInfo"]["postalAddress"]["city"] = city;
                                orderJson["shippingInfo"]["postalAddress"]["state"] = state;
                                orderJson["shippingInfo"]["postalAddress"]["postalCode"] = postalCode;
                                orderJson["shippingInfo"]["postalAddress"]["country"] = country;
                            }
                            else if (orderJson["customer"]?["shipping_address"] != null)
                            {
                                // For JSON with 'postalAddress'
                                orderJson["customer"]["shipping_address"]["firstname"] = ShipToName;
                                orderJson["customer"]["shipping_address"]["company"] = ShipToCompanyName;
                                orderJson["customer"]["shipping_address"]["street_1"] = address1;
                                orderJson["customer"]["shipping_address"]["street_2"] = address2;
                                orderJson["customer"]["shipping_address"]["city"] = city;
                                orderJson["customer"]["shipping_address"]["state"] = state;
                                orderJson["customer"]["shipping_address"]["zip_code"] = postalCode;
                                orderJson["customer"]["shipping_address"]["country"] = country;
                            }
                            else if (orderJson["OrderAddress"]?["payload"]?["ShippingAddress"] != null)
                            {
                                // For JSON with 'postalAddress'
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["Name"] = ShipToName;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["CompanyName"] = ShipToCompanyName;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["AddressLine1"] = address1;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["AddressLine2"] = address2;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["City"] = city;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["StateOrRegion"] = state;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["PostalCode"] = postalCode;
                                orderJson["OrderAddress"]["payload"]["ShippingAddress"]["CountryCode"] = country; 
                            }
                            else if (orderJson["orderNumber"] != null) // single order shape
                            {
                                orderJson["firstName"] = ShipToName;
                                orderJson["address1"] = address1;
                                orderJson["address2"] = address2;
                                orderJson["city"] = city;
                                orderJson["state"] = state;
                                orderJson["zipCode"] = postalCode;
                                orderJson["countryCode"] = country;
                            }
                            else
                            {
                                l_Result.IsSuccess = false;
                                l_Result.Description = "Address fields not found in JSON.";
                                return l_Result;
                            }

                            // Define the query to update the JSON data with parameterized query
                            l_Query = "UPDATE OrderData SET Data = @UpdatedData WHERE OrderId = @OrderId AND Type = 'API-JSON'";

                            // Prepare SQL parameters for the update
                            SqlParameter[] updateParams = new SqlParameter[]
                            {
                                new SqlParameter("@UpdatedData", orderJson.ToString()),
                                new SqlParameter("@OrderId", orderId)
                            };

                            // Execute the update using Execute method
                            l_Process = this.Connection.Execute(l_Query, p_Timeout: 0, p_SQLParams: updateParams);

                            // Handle transaction commit or rollback based on the result
                            if (l_Trans)
                            {
                                if (l_Process)
                                {
                                    // Commit the transaction if successful
                                    this.Connection.CommitTransaction();
                                    l_Result.IsSuccess = true;
                                    l_Result.Description = "Shipping info updated successfully.";
                                }
                                else
                                {
                                    // Rollback the transaction if failed
                                    this.Connection.RollbackTransaction();
                                    l_Result.IsSuccess = false;
                                    l_Result.Description = "Failed to update shipping info.";
                                }
                            }
                        }
                    }
                    else
                    {
                        l_Result.IsSuccess = false;
                        l_Result.Description = "Order data not found or is empty.";
                    }
                }
                else
                {
                    l_Result.IsSuccess = false;
                    l_Result.Description = "Failed to retrieve order data.";
                }
            }
            catch (Exception ex)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                l_Result.IsSuccess = false;
                l_Result.Description = $"Error updating shipping info: {ex.Message}";
            }

            return l_Result;
        }

        //public Result UpdateShippingAddress(int orderId, string address1, string address2, string city, string state, string postalCode, string country,string ShipToName,string ShipViaCode)
        /// <summary>
        /// Configured paths for one customer, straight from Sp_GetOrderFieldMappings.
        /// A customer with no rows has no editable shipping fields at all.
        /// </summary>
        // Task 00011 [P1-04]: true once the function of OB_05_OrderFieldMappings.sql exists (then it is not asked again)
        private static bool s_HasFieldMappingFunction;

        private bool HasFieldMappingFunction()
        {
            if (s_HasFieldMappingFunction) return true;

            try
            {
                DataTable l_Data = new DataTable();

                this.Connection.GetData("SELECT CASE WHEN OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NULL THEN 0 ELSE 1 END AS HasFunction", ref l_Data);

                s_HasFieldMappingFunction = l_Data.Rows.Count > 0 && Convert.ToInt32(l_Data.Rows[0][0]) == 1;
            }
            catch (Exception)
            {
                // not readable: the former rule applies
            }

            return s_HasFieldMappingFunction;
        }

        private DataTable GetFieldMappings(string p_CustomerID)
        {
            DataTable l_Data = new DataTable();

            string l_Query = "EXEC [Sp_GetOrderFieldMappings] @p_CustomerID = '"
                           + PublicFunctions.ConvertNullAsString(p_CustomerID, string.Empty).Replace("'", "''") + "'";

            this.Connection.GetData(l_Query, ref l_Data);

            return l_Data;
        }

        /// <summary>
        /// Writes one edited value back to the path the mapping names, in the shape the partner
        /// sent it. A path the payload does not have is left alone — nothing is invented.
        /// </summary>
        private void ApplyMappedValue(Newtonsoft.Json.Linq.JObject p_Json, int p_OrderId, DataRow p_Mapping, string p_Value)
        {
            if (string.IsNullOrWhiteSpace(p_Value)) return;

            string l_Path = PublicFunctions.ConvertNullAsString(p_Mapping["WritePath"], string.Empty);
            string l_Type = PublicFunctions.ConvertNullAsString(p_Mapping["ValueType"], "TEXT").ToUpper();
            string l_Value = p_Value.Trim();

            if (string.IsNullOrWhiteSpace(l_Path)) return;

            switch (l_Type)
            {
                case "ISO_DATE":
                case "EPOCH_MS_NUM":
                case "EPOCH_MS_STR":

                    if (!DateTime.TryParse(l_Value, System.Globalization.CultureInfo.InvariantCulture,
                                           System.Globalization.DateTimeStyles.None, out DateTime l_Date))
                    {
                        return;
                    }

                    // The screen edits a date only, so the partner's own time of day is carried over
                    SetJsonValue(p_Json, l_Path, l_Existing =>
                        l_Type == "ISO_DATE" ? (Newtonsoft.Json.Linq.JToken)IsoWithOriginalTime(l_Existing, l_Date)
                        : l_Type == "EPOCH_MS_NUM" ? EpochWithOriginalTime(l_Existing, l_Date)
                        : EpochWithOriginalTime(l_Existing, l_Date).ToString());
                    break;

                case "TARGET_SHIPNODE":

                    // The payload holds a distribution centre, the screen shows a warehouse
                    string l_ShipNode = GetShipNodeForWarehouse(p_OrderId, l_Value);

                    if (!string.IsNullOrWhiteSpace(l_ShipNode))
                        SetJsonValue(p_Json, l_Path, l_Existing => l_ShipNode);

                    break;

                default:
                    SetJsonValue(p_Json, l_Path, l_Existing => l_Value);
                    break;
            }
        }

        /// <summary>
        /// Sets every match of a JSON path — '[*]' covers all elements of an array. A container the
        /// partner sent as null (a Mirakl line's empty warehouse) is filled in; a path that is not
        /// part of this payload at all writes nothing.
        /// </summary>
        private static void SetJsonValue(Newtonsoft.Json.Linq.JObject p_Json, string p_Path,
                                         Func<Newtonsoft.Json.Linq.JToken, Newtonsoft.Json.Linq.JToken> p_Value)
        {
            int l_Split = p_Path.LastIndexOf('.');

            if (l_Split <= 0) return;

            string l_ParentPath = p_Path.Substring(0, l_Split);
            string l_Leaf = p_Path.Substring(l_Split + 1);

            foreach (var l_Parent in p_Json.SelectTokens(l_ParentPath).ToList())
            {
                if (l_Parent is Newtonsoft.Json.Linq.JObject l_Object)
                {
                    l_Object[l_Leaf] = p_Value(l_Object[l_Leaf]);
                }
                else if (l_Parent.Type == Newtonsoft.Json.Linq.JTokenType.Null)
                {
                    // e.g. "warehouse": null — give it the object it is meant to hold
                    l_Parent.Replace(new Newtonsoft.Json.Linq.JObject { [l_Leaf] = p_Value(null) });
                }
            }
        }

        /// <summary>
        /// The screen edits a date only, so the time of day the marketplace sent (a cut-off such
        /// as 06:59:59Z) is carried over instead of being reset to midnight.
        /// </summary>
        private static string IsoWithOriginalTime(Newtonsoft.Json.Linq.JToken p_Existing, DateTime p_NewDate)
        {
            TimeSpan l_Time = TimeSpan.Zero;

            if (DateTime.TryParse(p_Existing?.ToString(), System.Globalization.CultureInfo.InvariantCulture,
                                  System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime l_Original))
            {
                l_Time = l_Original.TimeOfDay;
            }

            return p_NewDate.Date.Add(l_Time).ToString("yyyy-MM-ddTHH:mm:ssZ");
        }

        private static long EpochWithOriginalTime(Newtonsoft.Json.Linq.JToken p_Existing, DateTime p_NewDate)
        {
            TimeSpan l_Time = TimeSpan.Zero;

            if (long.TryParse(p_Existing?.ToString(), out long l_OriginalEpoch) && l_OriginalEpoch > 0)
            {
                l_Time = DateTimeOffset.FromUnixTimeMilliseconds(l_OriginalEpoch).UtcDateTime.TimeOfDay;
            }

            DateTime l_Result = DateTime.SpecifyKind(p_NewDate.Date.Add(l_Time), DateTimeKind.Utc);

            return new DateTimeOffset(l_Result).ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// Target ship node for a warehouse code, scoped to the order's customer.
        /// Returns an empty string when the pair is not mapped in TargetPlusShipNodes.
        /// </summary>
        private string GetShipNodeForWarehouse(int orderId, string warehouseCode)
        {
            DataTable l_Data = new DataTable();

            string l_Query = "SELECT TOP 1 T.ShipNode FROM [TargetPlusShipNodes] T"
                           + " JOIN [VW_Orders] O ON O.ERPCustomerID = T.CustomerID"
                           + $" WHERE O.Id = {orderId} AND T.WHSID = '{warehouseCode.Replace("'", "''")}'";

            if (!this.Connection.GetData(l_Query, ref l_Data) || l_Data.Rows.Count == 0)
            {
                l_Data.Dispose();
                return string.Empty;
            }

            string l_ShipNode = PublicFunctions.ConvertNullAsString(l_Data.Rows[0]["ShipNode"], string.Empty);
            l_Data.Dispose();

            return l_ShipNode;
        }

        /// <summary>
        /// Writes the four edited values back into the stored marketplace payload
        /// (OrderData 'API-JSON') — into that customer's own fields, at the paths configured in
        /// OrderFieldMappings. The payload keeps its shape: nothing is added to it, and a field the
        /// partner does not send is simply not written.
        /// Mirrors UpdateShippingInfo, which does this for the shipping address.
        /// </summary>
        public Result UpdateShippingFieldsInfo(int orderId, string warehouseCode, string shippingCode, string shippingAgentCode, string shipDate)
        {
            Result l_Result = new Result();
            bool l_Trans = false;
            DataTable l_Data = new DataTable();
            DataTable l_Mappings = null;

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                string l_Query = "SELECT TOP 1 O.ERPCustomerID, D.Data FROM [OrderData] D"
                               + " JOIN [VW_Orders] O ON O.Id = D.OrderId"
                               + $" WHERE D.OrderId = {orderId} AND D.Type = 'API-JSON' ORDER BY D.Id DESC";

                bool l_Retrieved = this.Connection.GetData(l_Query, ref l_Data, p_Timeout: 0, p_IsSetRole: true, p_IsConnectionCheck: true);

                if (!l_Retrieved || l_Data.Rows.Count == 0)
                {
                    // No stored payload (e.g. an order created outside the marketplace flow)
                    if (l_Trans) this.Connection.CommitTransaction();
                    return Result.GetSuccessResult();
                }

                string l_Json = l_Data.Rows[0]["Data"].ToString();

                if (string.IsNullOrWhiteSpace(l_Json))
                {
                    if (l_Trans) this.Connection.CommitTransaction();
                    return Result.GetSuccessResult();
                }

                Newtonsoft.Json.Linq.JObject l_OrderJson;

                try
                {
                    l_OrderJson = Newtonsoft.Json.Linq.JObject.Parse(l_Json);
                }
                catch (Newtonsoft.Json.JsonReaderException ex)
                {
                    if (l_Trans) this.Connection.RollbackTransaction();

                    l_Result.IsSuccess = false;
                    l_Result.Description = $"Error parsing JSON data: {ex.Message}";

                    return l_Result;
                }

                // Where each value belongs is configuration — one row per field, per customer
                l_Mappings = GetFieldMappings(PublicFunctions.ConvertNullAsString(l_Data.Rows[0]["ERPCustomerID"], string.Empty));

                foreach (DataRow l_Mapping in l_Mappings.Rows)
                {
                    string l_Field = PublicFunctions.ConvertNullAsString(l_Mapping["FieldName"], string.Empty);

                    string l_Edited = l_Field == "WarehouseCode" ? warehouseCode
                                    : l_Field == "ShippingCode" ? shippingCode
                                    : l_Field == "ShippingAgentCode" ? shippingAgentCode
                                    : l_Field == "ShipDate" ? shipDate
                                    : string.Empty;

                    ApplyMappedValue(l_OrderJson, orderId, l_Mapping, l_Edited);
                }

                string l_Updated = l_OrderJson.ToString(Newtonsoft.Json.Formatting.None).Replace("'", "''");

                bool l_Process = this.Connection.Execute(
                    $"UPDATE OrderData SET Data = '{l_Updated}' WHERE OrderId = {orderId} AND Type = 'API-JSON'");

                if (l_Trans)
                {
                    if (l_Process)
                    {
                        this.Connection.CommitTransaction();
                        l_Result = Result.GetSuccessResult();
                    }
                    else
                    {
                        this.Connection.RollbackTransaction();
                        l_Result = Result.GetFailureResult();
                    }
                }
            }
            catch (Exception)
            {
                if (l_Trans) this.Connection.RollbackTransaction();
                throw;
            }
            finally
            {
                l_Data.Dispose();
                if (l_Mappings != null) l_Mappings.Dispose();
            }

            return l_Result;
        }

        public Result UpdateShippingAddress(int orderId, string address1, string address2, string city, string state, string postalCode, string country, string ShipToName, string ShipToCompanyName = "")

        {
            Result l_Result = Result.GetFailureResult();
            bool l_Trans = false;
            bool l_Process = false;
            string l_Query = "UPDATE Orders SET ";
            List<string> updates = new List<string>();

            try
            {
                l_Trans = this.Connection.BeginTransaction();

                if (!string.IsNullOrWhiteSpace(address1))
                    updates.Add($"ShipToAddress1 = '{address1}'");

                if (!string.IsNullOrWhiteSpace(address2))
                    updates.Add($"ShipToAddress2 = '{address2}'");

                if (!string.IsNullOrWhiteSpace(ShipToCompanyName))
                    updates.Add($"ShipToCompanyName = '{ShipToCompanyName}'");

                if (!string.IsNullOrWhiteSpace(city))
                    updates.Add($"ShipToCity = '{city}'");

                if (!string.IsNullOrWhiteSpace(state))
                    updates.Add($"ShipToState = '{state}'");

                if (!string.IsNullOrWhiteSpace(postalCode))
                    updates.Add($"ShipToZip = '{postalCode}'");

                if (!string.IsNullOrWhiteSpace(country))
                    updates.Add($"ShipToCountry = '{country}'");

                if (!string.IsNullOrWhiteSpace(ShipToName))
                    updates.Add($"ShipToName = '{ShipToName}'");

                if (updates.Count > 0)
                {
                    l_Query += string.Join(", ", updates) + $" WHERE Id = {orderId}";

                    l_Process = this.Connection.Execute(l_Query);

                    if (l_Trans)
                    {
                        if (l_Process)
                        {
                            this.Connection.CommitTransaction();
                            l_Result = Result.GetSuccessResult();
                        }
                        else
                        {
                            this.Connection.RollbackTransaction();
                        }
                    }
                }
                else
                {
                    l_Result = Result.GetSuccessResult();
                }
            }
            catch (Exception)
            {
                if (l_Trans)
                {
                    this.Connection.RollbackTransaction();
                }

                throw;
            }

            return l_Result;
        }

        public bool UpdateStatusAndExternalID(int id, string orderNumber, string externalId, string status)
        {
            bool isUpdated = false;
            Orders l_Orders = new Orders();
            l_Orders.UseConnection(string.Empty, this.Connection); // Reuse existing DB connection

            try
            {
                using (SqlConnection connection = new SqlConnection(l_Orders.Connection.ConnectionString))
                {
                    if (connection.State != ConnectionState.Open)
                        connection.Open();

                    string query = @"
                                    UPDATE [Orders]
                                    SET [ExternalId] = @ExternalId,
                                        [Status] = @Status
                                    WHERE [Id] = @Id AND [OrderNumber] = @OrderNumber";

                    using (SqlCommand command = new SqlCommand(query, connection))
                    {
                        command.Parameters.AddWithValue("@ExternalId", externalId);
                        command.Parameters.AddWithValue("@Status", status);
                        command.Parameters.AddWithValue("@Id", id);
                        command.Parameters.AddWithValue("@OrderNumber", orderNumber);

                        int rowsAffected = command.ExecuteNonQuery();
                        isUpdated = rowsAffected > 0;
                    }

                    if (connection.State == ConnectionState.Open)
                        connection.Close();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error occurred while updating order: " + ex.Message);
            }

            return isUpdated;
        }


        #region IDisposable Support
        private bool disposedValue; // To detect redundant calls

        // IDisposable
        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                }

                // TODO: free unmanaged resources (unmanaged objects) and override Finalize() below.
                // TODO: set large fields to null.
            }

            disposedValue = true;
        }

        // TODO: override Finalize() only if Dispose(ByVal disposing As Boolean) above has code to free unmanaged resources.
        // Protected Overrides Sub Finalize()
        // ' Do not change this code.  Put cleanup code in Dispose(ByVal disposing As Boolean) above.
        // Dispose(False)
        // MyBase.Finalize()
        // End Sub

        // This code added by Visual Basic to correctly implement the disposable pattern.
        public void Dispose()
        {
            // Do not change this code.  Put cleanup code in Dispose(disposing As Boolean) above.
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        #endregion

        #region IEqualityComparer Support
        public new bool Equals(object x, object y)
        {
            return ((Orders)x).Id == ((Orders)y).Id;
        }

        public new int GetHashCode(object obj)
        {
            return this.Id;
        }
        #endregion


        public bool GetDistributionID(string value, ref DataTable p_Data)
        {
            string l_SQL = string.Empty;
            string l_Param = string.Empty;
            string l_criteria = string.Empty;
            var l_dt = new DataTable();

            l_SQL = "SELECT ID,WHSID,ShipNode,CustomerID FROM TargetPlusShipNodes";
            PublicFunctions.FieldToParam(value, ref l_Param, Declarations.FieldTypes.String);
            l_SQL += " WHERE ShipNode = " + l_Param;

            return Connection.GetData(l_SQL, ref p_Data);
        }

        public bool GetAmazonWarehouseID(string value, string customerID, ref DataTable p_Data)
        {
            string l_SQL = string.Empty;
            string l_LocationParam = string.Empty;
            string l_CustomerParam = string.Empty;

            string l_TrimmedValue = (value ?? string.Empty).Trim();
            string l_TrimmedCustomer = (customerID ?? string.Empty).Trim();

            l_SQL = "SELECT ID,WHSID,ShipFromLocationName,CustomerID FROM AmazonWarehouseMap";

            PublicFunctions.FieldToParam(l_TrimmedValue, ref l_LocationParam, Declarations.FieldTypes.String);

            PublicFunctions.FieldToParam(l_TrimmedCustomer, ref l_CustomerParam, Declarations.FieldTypes.String);

            l_SQL += " WHERE LTRIM(RTRIM(ShipFromLocationName)) = " + l_LocationParam
                  + " AND CustomerID = " + l_CustomerParam;

            return Connection.GetData(l_SQL, ref p_Data);
        }

         public bool ProcessAPIMissingOrders(string CustomerID, ref DataTable p_dataTable)
        {
            string l_Query = string.Empty;
            string l_Param = string.Empty;

            l_Query = "SELECT * FROM MissingOrders WHERE Processed = 0";
            PublicFunctions.FieldToParam(CustomerID, ref l_Param, Declarations.FieldTypes.String);
            l_Query += " AND CustomerID = " + l_Param;


            return this.Connection.GetData(l_Query, ref p_dataTable);
        }

    }
}
