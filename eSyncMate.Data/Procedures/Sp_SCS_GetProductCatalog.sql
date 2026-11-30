/* Task 00011 [P0-02]: this is the LIVE definition at the client (ESYNCMATE), scripted in SSMS on 2026-11-30.
   It replaced the older repo copy. Keep it equal to production: change it only together with a deployment script. */

CREATE OR ALTER PROCEDURE [dbo].[Sp_SCS_GetProductCatalog]
    @p_CustomerID        VARCHAR(500) = '',
    @p_RouteTypeID       VARCHAR(500) = '',
    @p_UserNo        INT = 0
AS
BEGIN
    DECLARE @l_CustomerID			NVARCHAR(500)
    DECLARE @l_UserNo				INT
	DECLARE @l_RouteTypeID			VARCHAR(500)
	DECLARE @l_lastRecurrecnceDate	DATETIME
    
    BEGIN TRY
        SET @l_CustomerID = @p_CustomerID;
		SET @l_RouteTypeID = @p_RouteTypeID

		IF @l_RouteTypeID = 'ProductCatalog'
		BEGIN
			SELECT ProductId,Brand,ItemID,UPC,ItemTypeName,ProductRelation,ParentID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,Type,VariationType,JsonData,CustomerID,SyncStatus,id,UnListed,RetryCount
			FROM SCS_CustomerProductCatalog WITH (NOLOCK) 
			WHERE CustomerID  = @l_CustomerID AND SyncStatus IN ('UPDATED','NEW','UNLISTED')
			--WHERE CustomerID  = @l_CustomerID AND SyncStatus IN ('UPDATED','NEW','UNLISTED','PENDING')

		END
		ELSE IF  @l_RouteTypeID = 'ProductCatalogStatus'
		BEGIN
			SELECT ProductId,Brand,ItemID,UPC,ItemTypeName,ProductRelation,ParentID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,Type,VariationType,JsonData,CustomerID,SyncStatus,id,UnListed,
				is_add_on,two_day_shipping_eligible,shipping_exclusion,seller_return_policy,RetryCount
			FROM SCS_CustomerProductCatalog  WITH (NOLOCK)
			WHERE CustomerID  = @l_CustomerID AND SyncStatus IN ('PENDING')
		END
		ELSE IF  @l_RouteTypeID = 'SCSItemPrices'
		BEGIN
			SELECT ProductId,Brand,ItemID,UPC,ItemTypeName,ProductRelation,ParentID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,Type,VariationType,JsonData,CustomerID,SyncStatus,id,UnListed
			FROM SCS_CustomerProductCatalog WITH (NOLOCK)
			WHERE CustomerID  = @l_CustomerID AND SyncStatus IN ('APPROVED','APPROVED_PR') AND (VariationType IS NULL OR ISNULL(VariationType,'') NOT IN ('VAP'))
		END
		ELSE IF  @l_RouteTypeID = 'SCSBulkItemPrices'
		BEGIN
			SELECT SP.ProductId,SP.ItemID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,SP.CustomerID,SyncStatus,SP.id,UnListed
			FROM SCS_ProductPrices SP WITH (NOLOCK) 
				--INNER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON SP.CustomerID = PR.CustomerID AND SP.ItemId = PR.ItemId
			WHERE SP.CustomerID  = @l_CustomerID AND SyncStatus IN ('APPROVED') 
		END
		ELSE IF  @l_RouteTypeID = 'SCSUpdateInventory'
		BEGIN
			SELECT  INV.CustomerID,INV.ItemId,INV.CustomerItemCode,0 Total_ATS,INV.ATS_L10,INV.ATS_L21,INV.ATS_L28,INV.ATS_L30,INV.ATS_L34,INV.ATS_L35,INV.ATS_L36,INV.ATS_L37,INV.ATS_L40,
				   INV.ATS_L41,INV.ATS_L55,INV.ATS_L60,INV.ATS_L70,INV.ATS_L91,PR.Status SyncStatus,PR.id,PR.ProductId
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				INNER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
			WHERE INV.CustomerID  = @l_CustomerID AND PR.Status IN ('APPROVED','APPROVED_PR') AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'WalmartUploadInventory'
		BEGIN
			SELECT INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,INV.ATS_L10,INV.ATS_L21,INV.ATS_L28,INV.ATS_L30,INV.ATS_L34,INV.ATS_L35,INV.ATS_L36,INV.ATS_L37,INV.ATS_L40,
				   INV.ATS_L41,INV.ATS_L55,INV.ATS_L60,INV.ATS_L70,INV.ATS_L91,ISNULL(PR.id,-1) id,ISNULL(PR.ProductId,INV.CustomerItemCode) ProductId,INV.ATS_L29,INV.ATS_L65,INV.ATS_L56,
					INV.ATS_L57,ETA_Qty,ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
			LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'MacysInventoryUpload'
		BEGIN
			SELECT INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,PR.id,PR.ProductId,REPLACE(PP.ListPrice, '$', '') AS ListPrice,
			INV.ATS_L10,INV.ATS_L21,INV.ATS_L28,INV.ATS_L30,INV.ATS_L34,INV.ATS_L35,INV.ATS_L36,INV.ATS_L37,INV.ATS_L40,
				   INV.ATS_L41,INV.ATS_L55,INV.ATS_L60,INV.ATS_L70,INV.ATS_L91,INV.ATS_L29,INV.ATS_L65,INV.ATS_L56,
					INV.ATS_L57,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				INNER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'MacysBulkItemPrices'
		BEGIN
			SELECT SP.ProductId,SP.ItemID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,SP.CustomerID,SyncStatus,SP.id,UnListed,INV.Total_ATS,Inv.CustomerItemCode
			FROM SCS_ProductPrices SP WITH (NOLOCK) 
				INNER JOIN SCSInventoryFeed INV WITH (NOLOCK) ON SP.CustomerID = INV.CustomerID AND SP.ItemId = INV.ItemId
			WHERE SP.CustomerID  = @l_CustomerID AND SyncStatus IN ('APPROVED') 
		END
		ELSE IF  @l_RouteTypeID = 'TargetPlusInventoryFeedWHSWise'
		BEGIN
			SELECT  INV.CustomerID,INV.ItemId,INV.CustomerItemCode,PR.Status SyncStatus,PR.id,PR.ProductId,
			 INV.ATS_L10,
			 INV.ATS_L21,
			 INV.ATS_L28,
			 INV.ATS_L35,
			 INV.ATS_L36,
			 INV.ATS_L37,
			 INV.ATS_L40,
			 INV.ATS_L41,
			 INV.ATS_L55,
			 INV.ATS_L60,
			 INV.ATS_L70,
			 ISNULL(INV.ATS_L29,0) ATS_L29,
			 ISNULL(INV.ATS_L65,0) ATS_L65,
			 ISNULL(INV.ATS_L56,0) ATS_L56,
			 ISNULL(INV.ATS_L57,0) ATS_L57,
			 INV.Total_ATS,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				INNER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				--INNER JOIN TargetPlusShipNodes TPS WITH (NOLOCK) ON INV.CustomerID = TPS.CustomerID
			WHERE INV.CustomerID  = @l_CustomerID AND PR.Status IN ('APPROVED','APPROVED_PR') AND INV.[Status] IN ('UPDATED','NEW')

		END
		ELSE IF  @l_RouteTypeID = 'LowesInventoryUpload'
		BEGIN
			SELECT INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,PR.id,PR.ProductId,REPLACE(PP.ListPrice, '$', '') AS ListPrice
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				INNER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'LowesBulkItemPrices'
		BEGIN
			SELECT SP.ProductId,SP.ItemID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,SP.CustomerID,SyncStatus,SP.id,UnListed,INV.Total_ATS,Inv.CustomerItemCode
			FROM SCS_ProductPrices SP WITH (NOLOCK) 
				INNER JOIN SCSInventoryFeed INV WITH (NOLOCK) ON SP.CustomerID = INV.CustomerID AND SP.ItemId = INV.ItemId
			WHERE SP.CustomerID  = @l_CustomerID AND SyncStatus IN ('APPROVED') 
		END
		ELSE IF  @l_RouteTypeID = 'AmazonInventoryUpload'
		BEGIN
			SELECT INV.CustomerID,INV.CustomerItemCode AS CustomerItemCode,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,PR.id,PR.ProductId,0 AS ListPrice
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				--INNER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW') AND INV.CustomerItemCode IN ('B00BEU0NAW CY6937-26-2')
		END
		ELSE IF  @l_RouteTypeID = 'KnotInventoryUpload'
		BEGIN
			SELECT INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,PR.id,PR.ProductId,REPLACE(PP.ListPrice, '$', '') AS ListPrice,
			INV.ATS_L10,INV.ATS_L21,INV.ATS_L28,INV.ATS_L30,INV.ATS_L34,INV.ATS_L35,INV.ATS_L36,INV.ATS_L37,INV.ATS_L40,
				   INV.ATS_L41,INV.ATS_L55,INV.ATS_L60,INV.ATS_L70,INV.ATS_L91,INV.ATS_L29,INV.ATS_L65,INV.ATS_L56,
					INV.ATS_L57,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				INNER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'KnotBulkItemPrices'
		BEGIN
			SELECT SP.ProductId,SP.ItemID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,SP.CustomerID,SyncStatus,SP.id,UnListed,INV.Total_ATS,Inv.CustomerItemCode
			FROM SCS_ProductPrices SP WITH (NOLOCK) 
				INNER JOIN SCSInventoryFeed INV WITH (NOLOCK) ON SP.CustomerID = INV.CustomerID AND SP.ItemId = INV.ItemId
			WHERE SP.CustomerID  = @l_CustomerID AND SyncStatus IN ('APPROVED') 
		END
		ELSE IF  @l_RouteTypeID = 'MichealInventoryUpload'
		BEGIN
			SELECT INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,PR.id,PR.ProductId,
			INV.ATS_L10,INV.ATS_L21,INV.ATS_L28,INV.ATS_L30,INV.ATS_L34,INV.ATS_L35,INV.ATS_L36,INV.ATS_L37,INV.ATS_L40,
				   INV.ATS_L41,INV.ATS_L55,INV.ATS_L60,INV.ATS_L70,INV.ATS_L91,INV.ATS_L29,INV.ATS_L65,INV.ATS_L56,
					INV.ATS_L57,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				--INNER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'MichealBulkItemPrices'
		BEGIN
			SELECT SP.ProductId,SP.ItemID,REPLACE(REPLACE(CONVERT(VARCHAR,ListPrice), ',', ''), '$', '') ListPrice,REPLACE(REPLACE(CONVERT(VARCHAR,MapPrice), ',', ''), '$', '') MapPrice,
				REPLACE(REPLACE(CONVERT(VARCHAR,OffPrice), ',', ''), '$', '') OffPrice,SP.CustomerID,SyncStatus,SP.id,UnListed,INV.Total_ATS,Inv.CustomerItemCode
			FROM SCS_ProductPrices SP WITH (NOLOCK) 
				INNER JOIN SCSInventoryFeed INV WITH (NOLOCK) ON SP.CustomerID = INV.CustomerID AND SP.ItemId = INV.ItemId
			WHERE SP.CustomerID  = @l_CustomerID AND SyncStatus IN ('APPROVED') 
		END
		ELSE IF  @l_RouteTypeID = 'AmazonWHSWInventoryUpload'
		BEGIN
			SELECT INV.CustomerID,INV.CustomerItemCode AS CustomerItemCode,INV.ItemId,INV.CustomerItemCode,PR.id,PR.ProductId,0 AS ListPrice
			,Total_ATS,INV.ATS_L10,INV.ATS_L21,INV.ATS_L28,INV.ATS_L30,INV.ATS_L34,INV.ATS_L35,INV.ATS_L36,INV.ATS_L37,INV.ATS_L40,
				   INV.ATS_L41,INV.ATS_L55,INV.ATS_L60,INV.ATS_L70,INV.ATS_L91,INV.ATS_L56,INV.ATS_L57,INV.ATS_L65,INV.ATS_L29,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				--INNER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE  INV.CustomerID  = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW') AND ISNULL(INV.CustomerItemCode,'') <> '' --AND INV.CustomerItemCode IN ('B0BMB7WJDV FLU4095A','B07JJYN64G BER219G-8','B082PJZ6R2 EVK256E-8','B01M0FB151 ASG741A-8','B0CGBQV2RG TSN102B-7SQ')
		END
		ELSE IF  @l_RouteTypeID = 'AmazonInventoryStatus'
		BEGIN
			SELECT BatchID,Status,FeedDocumentID,CustomerID 
			FROM InventoryBatchWiseFeedDetail WITH (NOLOCK)
			WHERE CustomerID = @l_CustomerID AND Status = 'NEW'
		END
		ELSE IF  @l_RouteTypeID = 'LowesWHSWInventoryUpload'
		BEGIN
		 SELECT
			INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,
			PR.id,PR.ProductId,REPLACE(PP.ListPrice, ' ', '') AS ListPrice,
			INV.ATS_L37, INV.ATS_L10, INV.ATS_L21, INV.ATS_L28,
			INV.ATS_L30, INV.ATS_L35, INV.ATS_L36, INV.ATS_L40,
			INV.ATS_L41, INV.ATS_L55, INV.ATS_L60, INV.ATS_L65,
			INV.ATS_L70, INV.ATS_L29, INV.ATS_L56, INV.ATS_L57,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				LEFT OUTER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE INV.CustomerID = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'LowesWHSWInventoryStatus'
		BEGIN
			SELECT IBD.BatchID, IBD.Status, IBD.FeedDocumentID, IBD.CustomerID
			FROM InventoryBatchWiseFeedDetail IBD WITH (NOLOCK)
				 INNER JOIN InventoryBatchWise IBW WITH (NOLOCK) ON IBD.BatchID = IBW.BatchID
			WHERE IBD.CustomerID = @l_CustomerID AND IBD.[Status] = 'NEW'
			  AND IBW.RouteType = 'LowesWHSWInventoryUpload'
		END
		ELSE IF  @l_RouteTypeID = 'KnotWHSWInventoryUpload'
		BEGIN
		 SELECT
			INV.CustomerID,INV.ItemId,INV.CustomerItemCode,INV.Total_ATS,
			PR.id,PR.ProductId,REPLACE(PP.ListPrice, ' ', '') AS ListPrice,
			INV.ATS_L37, INV.ATS_L10, INV.ATS_L21, INV.ATS_L28,
			INV.ATS_L30, INV.ATS_L35, INV.ATS_L36, INV.ATS_L40,
			INV.ATS_L41, INV.ATS_L55, INV.ATS_L60, INV.ATS_L65,
			INV.ATS_L70, INV.ATS_L29, INV.ATS_L56, INV.ATS_L57,INV.ETA_Qty,INV.ETA_Date
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
				LEFT OUTER JOIN SCS_ProductPrices PP WITH (NOLOCK) ON INV.CustomerID = PP.CustomerID AND INV.ItemId = PP.ItemId
			WHERE INV.CustomerID = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'KnotWHSWInventoryStatus'
		BEGIN
			SELECT IBD.ID, IBD.BatchID, IBD.Status, IBD.FeedDocumentID, IBD.CustomerID
			FROM InventoryBatchWiseFeedDetail IBD WITH (NOLOCK)
				 INNER JOIN InventoryBatchWise IBW WITH (NOLOCK) ON IBD.BatchID = IBW.BatchID
			WHERE IBD.CustomerID = @l_CustomerID AND IBD.[Status] = 'NEW'
			  AND IBW.RouteType = 'KnotWHSWInventoryUpload'
		END
		ELSE IF  @l_RouteTypeID = 'KnotPriceImport'
		BEGIN
			  SELECT
				pp.CustomerID as CustomerId,
				pp.ItemID as ItemId,
				INV.CustomerItemCode,
				pp.ListPrice,
				pp.SyncStatus
			FROM SCS_ProductPrices pp
				LEFT OUTER JOIN SCSInventoryFeed INV WITH (NOLOCK) ON pp.CustomerID = INV.CustomerID AND pp.ItemId = INV.ItemId
			WHERE pp.CustomerID = @l_CustomerID
			  AND pp.SyncStatus IN ('APPROVED')
		END
		ELSE IF  @l_RouteTypeID = 'KnotPriceImportStatus'
		BEGIN
			SELECT IBD.ID, IBD.BatchID, IBD.Status, IBD.FeedDocumentID, IBD.CustomerID
			FROM InventoryBatchWiseFeedDetail IBD WITH (NOLOCK)
				 INNER JOIN InventoryBatchWise IBW WITH (NOLOCK) ON IBD.BatchID = IBW.BatchID
			WHERE IBD.CustomerID = @l_CustomerID AND IBD.[Status] = 'NEW'
			  AND IBW.RouteType = 'KnotPriceImport'
		END
		ELSE IF  @l_RouteTypeID = 'LowesPriceImport'
		BEGIN
			  SELECT
				pp.CustomerID as CustomerId,
				pp.ItemID as ItemId,
				pp.ListPrice,
				pp.SyncStatus
			FROM SCS_ProductPrices pp
			WHERE pp.CustomerID = @l_CustomerID
			  AND pp.SyncStatus IN ('APPROVED')
			 
		END
		ELSE IF  @l_RouteTypeID = 'LowesPriceImportStatus'
		BEGIN
			SELECT IBD.ID, IBD.BatchID, IBD.Status, IBD.FeedDocumentID, IBD.CustomerID
			FROM InventoryBatchWiseFeedDetail IBD WITH (NOLOCK)
				 INNER JOIN InventoryBatchWise IBW WITH (NOLOCK) ON IBD.BatchID = IBW.BatchID
			WHERE IBD.CustomerID = @l_CustomerID AND IBD.Status = 'NEW'
			  AND IBW.RouteType = 'LowesPriceImport'
		END

    ELSE IF  @l_RouteTypeID = 'ShopifyInventoryUpload'
		BEGIN
			-- Task 00006: Shopify warehouse-wise inventory
			SELECT INV.CustomerID, INV.ItemId, INV.CustomerItemCode,
				   ISNULL(NULLIF(LTRIM(RTRIM(INV.CustomerItemCode)), ''), INV.ItemId) AS SKU,
				   PR.id, PR.ProductId, INV.Total_ATS,
				   INV.ATS_L10, INV.ATS_L21, INV.ATS_L28, INV.ATS_L29, INV.ATS_L30, INV.ATS_L34, INV.ATS_L35, INV.ATS_L36,
				   INV.ATS_L37, INV.ATS_L40, INV.ATS_L41, INV.ATS_L55, INV.ATS_L56, INV.ATS_L57, INV.ATS_L60, INV.ATS_L65,
				   INV.ATS_L70, INV.ATS_L91
			FROM SCSInventoryFeed INV WITH (NOLOCK)
				LEFT OUTER JOIN CustomerProductCatalogPrices PR WITH (NOLOCK) ON INV.CustomerID = PR.CustomerID AND INV.ItemId = PR.ItemId
			WHERE INV.CustomerID = @l_CustomerID AND INV.[Status] IN ('UPDATED','NEW')
		END
		ELSE IF  @l_RouteTypeID = 'ShopifyProductSync'
		BEGIN
			-- Task 00006: values the Shopify SKU is compared with (ItemId and CustomerItemCode) -> ItemId
			SELECT INV.ItemId, LTRIM(RTRIM(INV.ItemId)) AS SKU
			FROM SCSInventoryFeed INV WITH (NOLOCK)
			WHERE INV.CustomerID = @l_CustomerID
			UNION
			SELECT INV.ItemId, LTRIM(RTRIM(INV.CustomerItemCode)) AS SKU
			FROM SCSInventoryFeed INV WITH (NOLOCK)
			WHERE INV.CustomerID = @l_CustomerID AND LTRIM(RTRIM(ISNULL(INV.CustomerItemCode, ''))) <> ''
		END
		END TRY
    BEGIN CATCH     
        DECLARE @ErrorMessage NVARCHAR(MAX);
        DECLARE @ErrorSeverity INT;
        DECLARE @ErrorState INT;

        SELECT
            @ErrorMessage = ERROR_MESSAGE(),
            @ErrorSeverity = ERROR_SEVERITY(),
            @ErrorState = ERROR_STATE();
        
        PRINT 'Error Message: ' + @ErrorMessage;
        THROW;
    END CATCH;
END
