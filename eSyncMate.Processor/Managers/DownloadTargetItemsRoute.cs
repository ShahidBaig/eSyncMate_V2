using eSyncMate.DB;
using eSyncMate.DB.Entities;
using eSyncMate.Processor.Connections;
using eSyncMate.Processor.Models;
using Intercom.Core;
using Intercom.Data;
using JUST;
using Newtonsoft.Json;
using RestSharp;
using RestSharp.Authenticators.OAuth;
using RestSharp.Authenticators;
using System.Data;
using static eSyncMate.DB.Declarations;
using Microsoft.SqlServer.Server;
using Nancy;
using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Json;
using MySqlX.XDevAPI.Relational;
using static eSyncMate.Processor.Models.WalmartInventoryInputModel;
using System.ComponentModel.DataAnnotations;
using System.Text;
using static eSyncMate.Processor.Models.ProductCatalogModel;
using System.Data.SqlClient;
using System.Text.Json.Serialization;
using System.Text.Json;
using static eSyncMate.Processor.Models.WalmartGetOrderResponseModel;
using CsvHelper;
using Microsoft.VisualBasic;
using Nancy.Routing;
using ClosedXML.Excel;
using DevLab.JmesPath.Functions;
using Microsoft.IdentityModel.Tokens;

namespace eSyncMate.Processor.Managers
{
    public class DownloadTargetItemsRoute
    {
        public static void Execute(IConfiguration config, Routes route)
        {
            int userNo = 1;
            string destinationData = string.Empty;
            string sourceData = string.Empty;
            string Body = string.Empty;
            int l_ID = 0;
            DataTable l_data = new DataTable();
            RestResponse sourceResponse = new RestResponse();
            InventoryBatchWise l_InventoryBatchWise = new InventoryBatchWise();
            l_InventoryBatchWise.BatchID = Guid.NewGuid().ToString();
            DB.Entities.CustomerProductCatalog l_CustomerProductCatalog = new DB.Entities.CustomerProductCatalog();
            DB.Entities.SCS_ItemsType l_SCS_ItemsType = new DB.Entities.SCS_ItemsType();
            DataTable dataTable = null;
            DataTable l_PrepareData = new DataTable();
            DataTable l_SCS_ItemTypeAttributeDataTable = new DataTable ();
            StringBuilder csvContent = new StringBuilder();
            DataTable l_CustomerProductCatalogPricesDT = new DataTable();


            try
            {
                ConnectorDataModel? l_SourceConnector = ConnectorDataModel.Deserialize(route.SourceConnectorObject.Data);
                ConnectorDataModel? l_DestinationConnector = ConnectorDataModel.Deserialize(route.DestinationConnectorObject.Data);

                route.SaveLog(LogTypeEnum.Info, $"Started executing route [{route.Id}]", string.Empty, userNo);

                if (l_SourceConnector == null)
                {
                    
                    route.SaveLog(LogTypeEnum.Error, "Source Connector is not setup properly", string.Empty, userNo);
                    return;
                }

                if (l_DestinationConnector == null)
                {
                    
                    route.SaveLog(LogTypeEnum.Error, "Destination Connector is not setup properly", string.Empty, userNo);
                    return;
                }

                if (l_SourceConnector.ConnectivityType == ConnectorTypesEnum.SqlServer.ToString())
                {
                    route.SaveLog(LogTypeEnum.Debug, $"Source connector processing start...", string.Empty, userNo);

                    l_CustomerProductCatalog.UseConnection(l_SourceConnector.ConnectionString);
                    
                    l_CustomerProductCatalog.GetPrepareItemDataNewStatus(l_SourceConnector.CustomerID, ref l_data);
                    l_CustomerProductCatalog.GetCustomerProductCatalogPrices(l_SourceConnector.CustomerID, ref l_CustomerProductCatalogPricesDT);

                    route.SaveLog(LogTypeEnum.Debug, $"Source connector processing completed.", string.Empty, userNo);
                }

                if (l_data.Rows.Count > 0)
                {
                    route.SaveLog(LogTypeEnum.Debug, $"Destination connector processing start...", string.Empty, userNo);

                    dataTable = new DataTable();

                    GetAlItems(l_DestinationConnector, "", route.Id, ref dataTable, ref l_CustomerProductCatalogPricesDT, l_SourceConnector.CustomerID, BrandOf(l_SourceConnector));

                    //if (dataTable.Rows.Count > 0)
                    //{
                    //    //route.SaveLog(LogTypeEnum.Debug, $"Total items fetched from API: {dataTable.Rows.Count}. Inserting into SCS_TargetItemsData...", string.Empty, userNo);
                    //    BulkInsertTargetItems(dataTable, l_SourceConnector.ConnectionString, l_SourceConnector.CustomerID);
                    //    //route.SaveLog(LogTypeEnum.Debug, $"Bulk insert completed for customer [{l_SourceConnector.CustomerID}].", string.Empty, userNo);
                    //}

                    foreach (DataRow row in l_data.Rows)
                    {

                        if (dataTable.Rows.Count > 0)
                        {
                            csvContent = new StringBuilder();

                            if (l_PrepareData != null)
                            {
                                l_PrepareData.Dispose();
                            }

                            dataTable.DefaultView.RowFilter = "ItemTypeName = '" + row["ItemTypeID"].ToString() + "'";
                            l_PrepareData = dataTable.DefaultView.ToTable();

                            l_SCS_ItemsType.UseConnection(l_SourceConnector.ConnectionString);

                            if(l_SCS_ItemTypeAttributeDataTable != null)
                            {
                                l_SCS_ItemTypeAttributeDataTable.Dispose();
                                l_SCS_ItemTypeAttributeDataTable = new DataTable();
                            }

                            l_SCS_ItemsType.GetItemTypeAttribute(row["ItemTypeID"].ToString(), l_SourceConnector.CustomerID, ref l_SCS_ItemTypeAttributeDataTable);

                            if (l_PrepareData.Rows.Count > 0)
                            {
                                var columnNames = l_PrepareData.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToList();
                                columnNames.Remove("JsonFields"); 

                                DataTable l_File = new DataTable();
                                foreach (var columnName in columnNames)
                                {
                                    l_File.Columns.Add(columnName);
                                }

                                foreach(DataRow colRow in l_SCS_ItemTypeAttributeDataTable.Rows)
                                {
                                    string name = (Convert.ToBoolean(colRow["Required"].ToString()) ? "*" : "") + colRow["Name"].ToString();

                                    if (!l_File.Columns.Contains(name))
                                    {
                                        l_File.Columns.Add(name);
                                    }
                                }

                                foreach (DataRow l_Row in l_PrepareData.Rows)
                                {
                                    DataRow line = l_File.NewRow();

                                    foreach (var columnName in columnNames)
                                    {
                                        line[columnName] = l_Row[columnName].ToString();
                                    }

                                    if (l_Row["JsonFields"] != DBNull.Value)
                                    {
                                        var jsonString = l_Row["JsonFields"]?.ToString();
                                        
                                        if (!string.IsNullOrEmpty(jsonString))
                                        {
                                            var jsonFields = JsonConvert.DeserializeObject<List<ProductCatalogModel.Field>>(jsonString);
                                            foreach (var field in jsonFields)
                                            {
                                                string name = GetItemTypeMappedName(field.name, l_SCS_ItemTypeAttributeDataTable);
                                                if (l_File.Columns.Contains(name))
                                                {
                                                    line[name] =  $"{(string.IsNullOrEmpty(line[name].ToString()) ? field.value : line[name] + "|" + field.value)}" ;
                                                    
                                                }

                                            }
                                        }
                                    }

                                    l_File.Rows.Add(line);
                                }

                                var first12ColumnNames = l_File.Columns.Cast<DataColumn>()
                                .Select(column => column.ColumnName)
                                .Take(16)
                                .ToList();

                                var remainingSortedColumnNames = l_File.Columns.Cast<DataColumn>()
                                .Select(column => column.ColumnName)
                                .Skip(16)
                                .OrderBy(name => name.TrimStart('*')) 
                                .ThenBy(name => name) 
                                .ToList();

                                var finalColumnOrder = first12ColumnNames.Concat(remainingSortedColumnNames).ToList();

                                DataTable sortedDataTable = new DataTable();

                                foreach (var columnName in finalColumnOrder)
                                {
                                    sortedDataTable.Columns.Add(columnName);
                                }

                                foreach (DataRow l_Row in l_File.Rows)
                                {
                                    DataRow sortedRow = sortedDataTable.NewRow();
                                    foreach (var columnName in finalColumnOrder)
                                    {
                                        sortedRow[columnName] = l_Row[columnName];
                                    }
                                    sortedDataTable.Rows.Add(sortedRow);
                                }


                                string base64String;

                                using (var wb = new XLWorkbook())
                                {
                                    var sheet = wb.AddWorksheet(sortedDataTable, "Items Data");

                                    using (var ms = new MemoryStream())
                                    {
                                        wb.SaveAs(ms);

                                        base64String = Convert.ToBase64String(ms.ToArray());
                                    }
                                }

                                l_CustomerProductCatalog.UpdateItemsDataStatus(row["ItemTypeID"].ToString(), l_SourceConnector.CustomerID, $"{l_SourceConnector.CustomerID}-{row["ItemTypeID"].ToString()}.xlsx", base64String);
                                l_SCS_ItemTypeAttributeDataTable.Dispose();
                                l_SCS_ItemTypeAttributeDataTable = null;
                                l_PrepareData.Dispose();
                                sortedDataTable.Dispose(); 
                                l_File.Dispose();
                                l_PrepareData = null;
                            }
                        }

                    }

                    dataTable.Dispose();

                    route.SaveLog(LogTypeEnum.Debug, $"Destination connector processing completed.", string.Empty, userNo);
                }

                route.SaveLog(LogTypeEnum.Info, $"Completed execution of route [{route.Id}]", string.Empty, userNo);
            }
            catch (Exception ex)
            {
                route.SaveLog(LogTypeEnum.Exception, $"Error executing the route [{route.Id}]", ex.ToString(), userNo);
            }
            finally
            {
                l_data.Dispose();

                if(dataTable != null)
                    dataTable.Dispose();
                if (l_PrepareData != null)
                    l_PrepareData.Dispose();
                if(l_SCS_ItemTypeAttributeDataTable != null)
                    l_SCS_ItemTypeAttributeDataTable.Dispose();
                if (l_CustomerProductCatalogPricesDT != null)
                    l_CustomerProductCatalogPricesDT.Dispose();
            }
        }

        // Task 00011 [P2-02]: brand of the customer's items = parameter "brand" of the route's source connector. Without it the
        // former rule applies (TAR6266PAH = SEI, every other customer = Safavieh).
        public static string BrandOf(ConnectorDataModel? sourceConnector)
        {
            string? l_Brand = sourceConnector?.Parmeters?.FirstOrDefault(p => string.Equals(p?.Name, "brand", StringComparison.OrdinalIgnoreCase))?.Value?.Trim();

            if (!string.IsNullOrEmpty(l_Brand))
                return l_Brand;

            return sourceConnector?.CustomerID == "TAR6266PAH" ? "SEI" : "Safavieh";
        }

        static DataTable GetAlItems(ConnectorDataModel connector,string ItemTypeID,int Id,ref DataTable l_data,ref DataTable l_ProductCatalogData, string CustomerID, string brand)
        {
            string after_id = string.Empty;
            StringBuilder data = new StringBuilder();
            DataTable dt = new DataTable();

            AddStaticColumns(ref l_data);

            do
            {
                int retryCount = 0;

            retryGetItems:
                string json = GetItems(connector, after_id, ItemTypeID, Id, CustomerID);

                if (!string.IsNullOrEmpty(json))
                {
                    TargetItems[] items = JsonConvert.DeserializeObject<TargetItems[]>(json);

                    if (items == null)
                    {
                        DB.Entities.Routes l_route = new DB.Entities.Routes();
                        l_route.Id = Id;
                        l_route.UseConnection(CommonUtils.ConnectionString);
                        l_route.SaveLog(LogTypeEnum.Error, $"Items response could not be parsed for customer [{CustomerID}]. Stopping pagination.", json, 1);

                        after_id = string.Empty;
                        continue;
                    }

                    if (items.Length > 0)
                    {
                        foreach (TargetItems item in items)
                        {
                            AddToDataTable(l_data, item, Id, l_ProductCatalogData ,CustomerID, brand);
                        }
                    }

                    after_id = string.Empty;
                    if (items.Length > 0)
                        after_id = items[items.Length - 1].id;
                }
                else
                {
                    if (retryCount == 0)
                    {
                        retryCount++;
                        goto retryGetItems;
                    }

                    retryCount = 0;
                }
            }
            while (!string.IsNullOrEmpty(after_id));

            return l_data;
        }

        static string GetItems(ConnectorDataModel connector, string after_id, string ItemTypeID, int id, string CustomerID)
        {
            // Deep-clone the connector for thread safety and per-page parameter mutation.
            ConnectorDataModel l_Connector = JsonConvert.DeserializeObject<ConnectorDataModel>(JsonConvert.SerializeObject(connector));

            if (l_Connector.Parmeters == null)
                l_Connector.Parmeters = new List<eSyncMate.Processor.Models.Parameter>();

            // after_id drives pagination; only sent from the second page onwards.
            if (!string.IsNullOrEmpty(after_id))
            {
                eSyncMate.Processor.Models.Parameter afterParam = l_Connector.Parmeters.FirstOrDefault(p => p.Name == "after_id");

                if (afterParam != null)
                    afterParam.Value = after_id;
                else
                    l_Connector.Parmeters.Add(new eSyncMate.Processor.Models.Parameter { Name = "after_id", Value = after_id });
            }

            RestResponse response = RestConnector.Execute(l_Connector, "").GetAwaiter().GetResult();

            if (response.StatusCode == System.Net.HttpStatusCode.OK)
            {
                DB.Entities.Routes l_route = new DB.Entities.Routes();
                l_route.Id = id;
                l_route.UseConnection(CommonUtils.ConnectionString);
                l_route.SaveData("JSON-RVD", 0, response.Content, 1);
            }

            return response.Content?.ToString();
        }

        static void AddStaticColumns(ref DataTable l_data)
        {
            l_data.Columns.Add("Brand", typeof(string));
            l_data.Columns.Add("ItemID", typeof(string));
            l_data.Columns.Add("UPC", typeof(string));
            l_data.Columns.Add("ItemTypeName", typeof(string));
            l_data.Columns.Add("ProductRelation", typeof(string));
            l_data.Columns.Add("ParentID", typeof(string)); 
            l_data.Columns.Add("ListPrice", typeof(decimal)); 
            l_data.Columns.Add("MapPrice", typeof(decimal));
            l_data.Columns.Add("OffPrice", typeof(decimal)); 
            l_data.Columns.Add("Type", typeof(string));
            l_data.Columns.Add("VariationType", typeof(string));
            l_data.Columns.Add("UnListed", typeof(string));
            l_data.Columns.Add("is_add_on", typeof(string));
            l_data.Columns.Add("two_day_shipping_eligible", typeof(string));
            l_data.Columns.Add("shipping_exclusion", typeof(string));
            l_data.Columns.Add("seller_return_policy", typeof(string));
            l_data.Columns.Add("JsonFields", typeof(string));

        }

        static void AddDynamicColumns(ref DataTable l_data, Field[] fields)
        {
            foreach(Field field in fields)
            {
                if(!l_data.Columns.Contains(field.name))
                    l_data.Columns.Add(field.name, typeof(string));
            }
        }

        static void AddToDataTable(DataTable table, TargetItems item, int Id,DataTable l_DT, string CustomerID, string brand)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));

            DataRow row = table.NewRow();

            row["Brand"] = brand;
            row["ItemID"] = item.external_id ;
            row["UPC"] = "";
            row["ItemTypeName"] = item.item_type_id;
            row["ProductRelation"] = item.relationship_type;

            if (!string.IsNullOrEmpty(item.parent_id))
            {
                DataRow[] filteredRows = l_DT.Select($"ProductID = '{item.parent_id}'");

                if (filteredRows.Length > 0)
                {
                    row["ParentID"] = filteredRows[0]["ItemId"];
                }
                else
                {
                    row["ParentID"] = DBNull.Value;
                }
            }
            else
            {
                row["ParentID"] = DBNull.Value;
            }

            if (item.price != null)
            {
                row["ListPrice"] = item.price.list_price;
                row["OffPrice"] = item.price.offer_price;
                row["MapPrice"] = DBNull.Value;

            }
            else
            {
                row["ListPrice"] = DBNull.Value;
                row["OffPrice"] = DBNull.Value;
                row["MapPrice"] = DBNull.Value;
            }

            row["Type"] = item.relationship_type;
            row["VariationType"] = item.relationship_type;

            string jsonString = System.Text.Json.JsonSerializer.Serialize(item.fields);
            row["JsonFields"] = jsonString;

            table.Rows.Add(row);
        }

        static void BulkInsertIntoSqlServer(DataTable table,string connectionString)
        {
            using (SqlConnection connection = new SqlConnection(connectionString))
            {
                connection.Open();
                using (SqlBulkCopy bulkCopy = new SqlBulkCopy(connection))
                {
                    bulkCopy.DestinationTableName = "SCS_ItemData";

                    bulkCopy.ColumnMappings.Add("PortalID", "PortalID");
                    bulkCopy.ColumnMappings.Add("external_id", "external_id");
                    bulkCopy.ColumnMappings.Add("relationship_type", "relationship_type");
                    bulkCopy.ColumnMappings.Add("parent_id", "parent_id");
                    bulkCopy.ColumnMappings.Add("seller_id", "seller_id");
                    bulkCopy.ColumnMappings.Add("quantity", "quantity");
                    bulkCopy.ColumnMappings.Add("distribution_center_id", "distribution_center_id");
                    bulkCopy.ColumnMappings.Add("list_price", "list_price");
                    bulkCopy.ColumnMappings.Add("offer_price", "offer_price");
                    bulkCopy.ColumnMappings.Add("tcin", "tcin");
                    bulkCopy.ColumnMappings.Add("item_type_id", "item_type_id");
                    bulkCopy.ColumnMappings.Add("JsonFields", "JsonFields");

                    bulkCopy.WriteToServer(table);
                }
                connection.Close();
            }
        }

        static void BulkInsertTargetItems(DataTable dataTable, string connectionString, string customerID)
        {
            using (SqlConnection connection = new SqlConnection(connectionString))
            {
                connection.Open();

                using (SqlCommand cmd = new SqlCommand("DELETE TOP (20000) FROM SCS_TargetItemsData WHERE CustomerID = @CustomerID", connection))
                {
                    cmd.CommandTimeout = 600;
                    cmd.Parameters.AddWithValue("@CustomerID", customerID);

                    while (cmd.ExecuteNonQuery() > 0)
                    {
                    }
                }

                DataTable bulkTable = dataTable.Copy();

                if (!bulkTable.Columns.Contains("CustomerID"))
                {
                    bulkTable.Columns.Add("CustomerID", typeof(string));
                }

                foreach (DataRow row in bulkTable.Rows)
                {
                    row["CustomerID"] = customerID;
                }

                using (SqlBulkCopy bulkCopy = new SqlBulkCopy(connection))
                {
                    bulkCopy.DestinationTableName = "SCS_TargetItemsData";
                    bulkCopy.BulkCopyTimeout = 600;

                    bulkCopy.ColumnMappings.Add("CustomerID", "CustomerID");
                    bulkCopy.ColumnMappings.Add("Brand", "Brand");
                    bulkCopy.ColumnMappings.Add("ItemID", "ItemID");
                    bulkCopy.ColumnMappings.Add("UPC", "UPC");
                    bulkCopy.ColumnMappings.Add("ItemTypeName", "ItemTypeName");
                    bulkCopy.ColumnMappings.Add("ProductRelation", "ProductRelation");
                    bulkCopy.ColumnMappings.Add("ParentID", "ParentID");
                    bulkCopy.ColumnMappings.Add("ListPrice", "ListPrice");
                    bulkCopy.ColumnMappings.Add("MapPrice", "MapPrice");
                    bulkCopy.ColumnMappings.Add("OffPrice", "OffPrice");
                    bulkCopy.ColumnMappings.Add("Type", "Type");
                    bulkCopy.ColumnMappings.Add("VariationType", "VariationType");
                    bulkCopy.ColumnMappings.Add("UnListed", "UnListed");
                    bulkCopy.ColumnMappings.Add("is_add_on", "is_add_on");
                    bulkCopy.ColumnMappings.Add("two_day_shipping_eligible", "two_day_shipping_eligible");
                    bulkCopy.ColumnMappings.Add("shipping_exclusion", "shipping_exclusion");
                    bulkCopy.ColumnMappings.Add("seller_return_policy", "seller_return_policy");
                    bulkCopy.ColumnMappings.Add("JsonFields", "JsonFields");

                    bulkCopy.WriteToServer(bulkTable);
                }

                bulkTable.Dispose();
            }
        }

        public static string GetItemTypeMappedName(string p_Name, DataTable p_ItemTypeAttributeDataTable)
        {
            var Name = (from row in p_ItemTypeAttributeDataTable.AsEnumerable()
                        where row.Field<string>("Mapped_Property") == p_Name
                        let isRequired = bool.TryParse(row.Field<string>("Required"), out bool required) && required
                        select (isRequired ? "*" : "") + row.Field<string>("Name")).FirstOrDefault();

            return Name ?? p_Name;
        }
    }
}
