/* ==================================================================================================
   Task 00011 [P1-05]  Customer settings (Amazon seller id) and price auto-approve by marketplace   (APPLY)

   1. Amazon seller id
      Sp_GetAmazonSellerId holds the seller id of each Amazon customer as a literal, so a new Amazon customer
      means editing the procedure. This script creates table CustomerSettings, stores the four seller ids there
      (key amazon.sellerId) and makes the procedure read the table first. The four literals stay as the fallback.

   2. Price auto-approve
      Sp_ProductPrices approves uploaded prices at once for a fixed list of customers:
      MAC0149M, LOW2221MP, MIC1300MP, KNO8068. The rule becomes a flag of the marketplace
      (Marketplaces.AutoApprovePrices = 1 for MACYS, LOWES, MICHAELS, KNOT). Everything else in the procedure
      is the client's text, unchanged.

   What stays the same: the same four customers are auto-approved, all others are not; every Amazon customer
   gets the same seller id as today. The Plan grid proves it per customer and the script STOPS if a customer
   would change.

   Not needed (checked in the client's Sp_SCS_GetProductCatalog of 2026-11-30): a table for excluded SKUs.
   The live procedure has no customer id and no exclusion list.

   Prerequisite: OB_01_Marketplaces.sql applied.   Safe to re-run.

   HOW TO RUN
     1. As it is (@Apply = 0): dry run.   2. @Apply = 1.   3. OB_06_CustomerSettings_PriceRule_Verify.sql
     Undo: OB_06_CustomerSettings_PriceRule_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

IF OBJECT_ID('dbo.Marketplaces') IS NULL OR COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NULL
BEGIN
    PRINT 'STOPPED: OB_01_Marketplaces.sql is not applied. Nothing was changed.';
    RETURN;
END

DECLARE @Seller TABLE (CustomerID VARCHAR(50) PRIMARY KEY, SellerId VARCHAR(50));
INSERT INTO @Seller VALUES ('AMA1005', 'A3NX96R6O9JSG4'), ('AMA1000', 'A2MYQVBOMVK2ZL'), ('MOR4778', 'AG2W7DRNJVDV7'), ('AMA1006', 'AAFU50LW1NJ5N');

DECLARE @AutoMarket TABLE (Code VARCHAR(30) PRIMARY KEY);
INSERT INTO @AutoMarket VALUES ('MACYS'), ('LOWES'), ('MICHAELS'), ('KNOT');

DECLARE @OldPrices NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_ProductPrices'));
DECLARE @OldSeller NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_GetAmazonSellerId'));
DECLARE @HasSettings BIT = CASE WHEN OBJECT_ID('dbo.CustomerSettings') IS NOT NULL THEN 1 ELSE 0 END;

DECLARE @ExistingSettings TABLE (CustomerID VARCHAR(50), SettingValue NVARCHAR(MAX));

IF @HasSettings = 1
    INSERT INTO @ExistingSettings EXEC sys.sp_executesql N'SELECT CustomerID, SettingValue FROM dbo.CustomerSettings WHERE SettingKey = ''amazon.sellerId''';

/* ---- plan ---- */
SELECT 'Plan 1 - objects' AS Step, v.[Object], v.[Plan]
FROM (VALUES ('Table CustomerSettings',          CASE WHEN @HasSettings = 1 THEN 'already there' ELSE 'will be created' END),
             ('Procedure Sp_GetAmazonSellerId',  CASE WHEN @OldSeller LIKE '%CustomerSettings%' THEN 'already the new version' WHEN @OldSeller IS NULL THEN 'will be created' ELSE 'will be replaced (old text saved first)' END),
             ('Procedure Sp_ProductPrices',      CASE WHEN @OldPrices LIKE '%AutoApprovePrices%' THEN 'already the new version' WHEN @OldPrices IS NULL THEN 'does not exist - will be created' ELSE 'will be replaced (old text saved first)' END)) v([Object], [Plan]);

-- seller ids: what the procedure returns today and what the setting will hold
SELECT 'Plan 2 - Amazon seller ids' AS Step, S.CustomerID, S.SellerId AS SellerIdInScript,
       E.SettingValue AS SettingNow,
       CASE WHEN E.CustomerID IS NULL THEN 'setting will be inserted'
            WHEN E.SettingValue = S.SellerId THEN 'setting already there'
            ELSE 'setting has ANOTHER value - left as it is (it wins over the procedure)' END AS [Plan],
       CASE WHEN @OldSeller IS NULL OR @OldSeller LIKE '%''' + S.CustomerID + '''%THEN%''' + S.SellerId + '''%' THEN 'OK - same id as in the procedure today'
            ELSE 'STOP: the procedure today has another seller id (or none) for this customer' END AS [Check]
FROM @Seller S
    LEFT JOIN @ExistingSettings E ON E.CustomerID = S.CustomerID
ORDER BY S.CustomerID;

-- price rule: old rule (fixed list) against new rule (marketplace flag) for the customers that existed when the old rule was
-- written (the 13 customers of OB_01). A customer added later (e.g. by onboarding) simply follows its marketplace - not a change.
DECLARE @KnownCustomers TABLE (ERPCustomerID VARCHAR(50) PRIMARY KEY);
INSERT INTO @KnownCustomers SELECT v FROM (VALUES ('AMA1005'), ('AMA1000'), ('AMA1006'), ('MOR4778'), ('WAL4001MP'), ('WAL4001MPCA'), ('TAR6266P'), ('TAR6266PAH'), ('LOW2221MP'), ('KNO8068'), ('MAC0149M'), ('MIC1300MP'), ('WKE1000')) X(v);

SELECT 'Plan 3 - price auto-approve' AS Step, C.ERPCustomerID, C.MarketplaceCode,
       CASE WHEN C.ERPCustomerID IN ('MAC0149M', 'LOW2221MP', 'MIC1300MP', 'KNO8068') THEN 'auto-approve' ELSE 'normal' END AS RuleToday,
       CASE WHEN A.Code IS NOT NULL THEN 'auto-approve' ELSE 'normal' END AS RuleAfter,
       CASE WHEN C.ERPCustomerID NOT IN (SELECT ERPCustomerID FROM @KnownCustomers) THEN 'OK - new customer, follows its marketplace'
            WHEN (CASE WHEN C.ERPCustomerID IN ('MAC0149M', 'LOW2221MP', 'MIC1300MP', 'KNO8068') THEN 1 ELSE 0 END) = (CASE WHEN A.Code IS NOT NULL THEN 1 ELSE 0 END)
            THEN 'OK - same' ELSE 'STOP: this customer would change' END AS [Check]
FROM dbo.Customers C WITH (NOLOCK)
    LEFT JOIN @AutoMarket A ON A.Code = C.MarketplaceCode
WHERE C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')
ORDER BY C.MarketplaceCode, C.ERPCustomerID;

SELECT 'Plan 4 - marketplace flags' AS Step, M.Code, M.AutoApprovePrices AS FlagNow, CASE WHEN A.Code IS NOT NULL THEN 1 ELSE 0 END AS FlagAfter,
       CASE WHEN M.AutoApprovePrices = (CASE WHEN A.Code IS NOT NULL THEN 1 ELSE 0 END) THEN 'no change' ELSE 'will be set' END AS [Plan]
FROM dbo.Marketplaces M
    LEFT JOIN @AutoMarket A ON A.Code = M.Code
ORDER BY M.Code;

DECLARE @Stops INT =
      (SELECT COUNT(*) FROM @Seller S WHERE @OldSeller IS NOT NULL AND @OldSeller NOT LIKE '%CustomerSettings%'
                                        AND @OldSeller NOT LIKE '%''' + S.CustomerID + '''%THEN%''' + S.SellerId + '''%')
    + (SELECT COUNT(*) FROM dbo.Customers C WITH (NOLOCK) LEFT JOIN @AutoMarket A ON A.Code = C.MarketplaceCode
       WHERE C.ERPCustomerID IN (SELECT ERPCustomerID FROM @KnownCustomers)
         AND (CASE WHEN C.ERPCustomerID IN ('MAC0149M', 'LOW2221MP', 'MIC1300MP', 'KNO8068') THEN 1 ELSE 0 END) <> (CASE WHEN A.Code IS NOT NULL THEN 1 ELSE 0 END));

IF @OldPrices IS NOT NULL AND @OldPrices NOT LIKE '%AutoApprovePrices%' AND @OldPrices NOT LIKE '%IN (''MAC0149M'',''LOW2221MP'',''MIC1300MP'',''KNO8068'')%'
BEGIN
    SET @Stops += 1;
    SELECT 'Plan 3 - price auto-approve' AS Step, 'STOP: Sp_ProductPrices here does not have the expected customer list - it differs from the client definition of 2026-11-30' AS Problem;
END

IF @Stops > 0
BEGIN
    PRINT 'STOPPED: ' + CAST(@Stops AS VARCHAR(10)) + ' check(s) with STOP. Nothing was changed. Send the grids to the developer.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

/* ---- apply ---- */
BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID('dbo.ZDB_OB_06_Definitions') IS NULL
        CREATE TABLE dbo.ZDB_OB_06_Definitions (Id INT IDENTITY PRIMARY KEY, ObjectName SYSNAME NOT NULL, BackupDate DATETIME NOT NULL DEFAULT GETDATE(),
                                                BackupBy NVARCHAR(128) NOT NULL DEFAULT SUSER_SNAME(), Definition NVARCHAR(MAX) NOT NULL);

    IF @OldSeller IS NOT NULL AND @OldSeller NOT LIKE '%CustomerSettings%'
        INSERT INTO dbo.ZDB_OB_06_Definitions (ObjectName, Definition) VALUES ('Sp_GetAmazonSellerId', @OldSeller);

    IF @OldPrices IS NOT NULL AND @OldPrices NOT LIKE '%AutoApprovePrices%'
        INSERT INTO dbo.ZDB_OB_06_Definitions (ObjectName, Definition) VALUES ('Sp_ProductPrices', @OldPrices);

    IF @HasSettings = 0
        EXEC sys.sp_executesql N'
            CREATE TABLE dbo.CustomerSettings
            (
                Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CustomerSettings PRIMARY KEY,
                CustomerID   VARCHAR(50)   NOT NULL,          -- ERP customer id
                SettingKey   VARCHAR(100)  NOT NULL,          -- e.g. amazon.sellerId
                SettingValue NVARCHAR(MAX) NULL,
                CreatedDate  DATETIME      NOT NULL CONSTRAINT DF_CustomerSettings_CreatedDate DEFAULT GETDATE(),
                ModifiedDate DATETIME      NULL,
                CONSTRAINT UQ_CustomerSettings UNIQUE (CustomerID, SettingKey)
            );';

    DECLARE @Json NVARCHAR(MAX) = (SELECT S.CustomerID, S.SellerId FROM @Seller S WHERE NOT EXISTS (SELECT 1 FROM @ExistingSettings E WHERE E.CustomerID = S.CustomerID) FOR JSON PATH);

    IF @Json IS NOT NULL
        EXEC sys.sp_executesql N'
            INSERT INTO dbo.CustomerSettings (CustomerID, SettingKey, SettingValue)
            SELECT CustomerID, ''amazon.sellerId'', SellerId FROM OPENJSON(@j) WITH (CustomerID VARCHAR(50), SellerId VARCHAR(50));', N'@j NVARCHAR(MAX)', @j = @Json;

    UPDATE M
    SET M.AutoApprovePrices = CASE WHEN A.Code IS NOT NULL THEN 1 ELSE 0 END
    FROM dbo.Marketplaces M
        LEFT JOIN @AutoMarket A ON A.Code = M.Code
    WHERE M.AutoApprovePrices <> CASE WHEN A.Code IS NOT NULL THEN 1 ELSE 0 END;

    EXEC sys.sp_executesql N'CREATE OR ALTER PROCEDURE [dbo].[Sp_GetAmazonSellerId]
    @p_CustomerID VARCHAR(50)
AS
BEGIN
    /* Task 00011 [P1-05]: the Amazon seller id of a customer is a setting (CustomerSettings, key amazon.sellerId).
       A new Amazon customer needs a row there, not a change of this procedure. The four ids that were hard-coded
       here stay as the fallback for one release. */
    SET NOCOUNT ON;

    DECLARE @l_CustomerID VARCHAR(50) = UPPER(LTRIM(RTRIM(@p_CustomerID)));

    SELECT ISNULL(
               (SELECT TOP 1 NULLIF(LTRIM(RTRIM(S.SettingValue)), '''')
                FROM dbo.CustomerSettings S WITH (NOLOCK)
                WHERE S.CustomerID = @l_CustomerID AND S.SettingKey = ''amazon.sellerId''),
               CASE @l_CustomerID
                    WHEN ''AMA1005'' THEN ''A3NX96R6O9JSG4''
                    WHEN ''AMA1000'' THEN ''A2MYQVBOMVK2ZL''
                    WHEN ''MOR4778'' THEN ''AG2W7DRNJVDV7''
                    WHEN ''AMA1006'' THEN ''AAFU50LW1NJ5N''
                    ELSE NULL
               END) AS SellerId;
END';

    EXEC sys.sp_executesql N'CREATE OR ALTER PROCEDURE [dbo].[Sp_ProductPrices]
    @p_CustomerID        NVARCHAR(500) = '''',
    @p_UserNo        INT = 0
AS
BEGIN
    DECLARE @l_CustomerID		 NVARCHAR(500)
    DECLARE @l_UserNo		     INT
	DECLARE @Success BIT
	DECLARE @Message NVARCHAR(255)
	DECLARE @Description NVARCHAR(255)
    
    BEGIN TRY
        SET @l_CustomerID = @p_CustomerID;
        SET @l_UserNo = @p_UserNo;

		-- Task 00011 [P1-05]: prices are approved at once for the marketplaces flagged Marketplaces.AutoApprovePrices
		-- (Macy''s, Lowe''s, Michaels, Knot today). Before: a fixed list of four customer ids.
		IF EXISTS (SELECT 1 FROM Customers C WITH (NOLOCK)
						INNER JOIN Marketplaces M WITH (NOLOCK) ON M.Code = C.MarketplaceCode
				   WHERE C.ERPCustomerID = @l_CustomerID AND M.AutoApprovePrices = 1)
		BEGIN
			
				INSERT INTO CustomerProductCatalogPrices (CustomerID, ItemID, ProductID, Status)
				SELECT temp.CustomerID, temp.ItemID, temp.ID, ''APPROVED''
				FROM Temp_SCS_ProductPrices temp
					LEFT JOIN CustomerProductCatalogPrices CPC ON temp.CustomerID = CPC.CustomerID AND temp.ItemID = CPC.ItemID
				WHERE CPC.ItemID IS NULL;

				UPDATE CPC
				SET 
					CPC.ListPrice = temp.ListPrice,
					CPC.MapPrice = temp.MapPrice,
					CPC.OffPrice = temp.OffPrice,
					CPC.SyncStatus = CASE WHEN CPC.SyncStatus NOT IN (''NEW'',''UPDATED'',''Pending'') THEN ''APPROVED'' ELSE CPC.SyncStatus END,
					CPC.ModifiedDate = GETDATE()
				FROM SCS_ProductPrices CPC
					INNER JOIN Temp_SCS_ProductPrices temp  ON temp.CustomerID = CPC.CustomerID AND temp.ItemID = CPC.ItemID
				WHERE temp.CustomerID = @l_CustomerID  

				INSERT INTO [SCS_ProductPrices] ([CustomerID],[ItemID],[ListPrice],[MapPrice],[OffPrice],[CreatedDate],    
															[CreatedBy],SyncStatus,Id
															)
				SELECT temp.[CustomerID],temp.[ItemID],temp.[ListPrice],temp.[MapPrice],temp.[OffPrice],GETDATE(),   
															@l_UserNo,''APPROVED'',C.ProductID
				FROM Temp_SCS_ProductPrices temp
					LEFT OUTER JOIN SCS_ProductPrices CPC ON temp.CustomerID = CPC.CustomerID AND temp.ItemID = CPC.ItemID
					LEFT JOIN CustomerProductCatalogPrices C ON temp.CustomerID = C.CustomerID AND temp.ItemID = C.ItemId
				WHERE temp.CustomerID = @l_CustomerID AND CPC.SyncStatus IS NULL

				SET @Success = 1
				SET @Message = ''File has been processed successfully!.''
				SET @Description = ''''


		END
		ELSE
		BEGIN
				IF EXISTS ( 
							SELECT temp.ItemID
							FROM  Temp_SCS_ProductPrices temp
								LEFT JOIN  CustomerProductCatalogPrices CPC  ON CPC.CustomerID = temp.CustomerID AND CPC.ItemID = temp.ItemID
							WHERE CPC.ItemID IS NULL
					  )

			BEGIN
					SELECT @Description = STRING_AGG(temp.ItemID, '','')
					FROM  Temp_SCS_ProductPrices temp
						LEFT JOIN  CustomerProductCatalogPrices CPC  ON CPC.CustomerID = temp.CustomerID AND CPC.ItemID = temp.ItemID
					WHERE CPC.ItemID IS NULL

				SET @Success = 0
				SET @Message = ''Item ID is missing.''
						
			END
			ELSE 
			BEGIN
				UPDATE CPC
				SET 
					CPC.ListPrice = temp.ListPrice,
					CPC.MapPrice = temp.MapPrice,
					CPC.OffPrice = temp.OffPrice,
					CPC.SyncStatus = CASE WHEN ISNULL(CPC.SyncStatus, '''') NOT IN (''NEW'',''UPDATED'',''Pending'') THEN ''APPROVED'' ELSE CPC.SyncStatus END,
					CPC.ModifiedDate = GETDATE()
				FROM SCS_ProductPrices CPC
					INNER JOIN Temp_SCS_ProductPrices temp  ON temp.CustomerID = CPC.CustomerID AND temp.ItemID = CPC.ItemID
				WHERE temp.CustomerID = @l_CustomerID  

				INSERT INTO [SCS_ProductPrices] ([CustomerID],[ItemID],[ListPrice],[MapPrice],[OffPrice],[CreatedDate],    
														  [CreatedBy],SyncStatus,Id
														  )
				SELECT temp.[CustomerID],temp.[ItemID],temp.[ListPrice],temp.[MapPrice],temp.[OffPrice],GETDATE(),   
														  @l_UserNo,''APPROVED'',C.ProductID
				FROM Temp_SCS_ProductPrices temp
					LEFT OUTER JOIN SCS_ProductPrices CPC ON temp.CustomerID = CPC.CustomerID AND temp.ItemID = CPC.ItemID
					LEFT JOIN CustomerProductCatalogPrices C ON temp.CustomerID = C.CustomerID AND temp.ItemID = C.ItemId
				WHERE temp.CustomerID = @l_CustomerID AND CPC.SyncStatus IS NULL

				SET @Success = 1
				SET @Message = ''File has been processed successfully!.''
				SET @Description = ''''
			END
		END

		DELETE FROM [Temp_SCS_ProductPrices] WHERE CustomerID = @l_CustomerID

		SELECT @Success AS Success, @Message AS [Message],@Description [Description] 
			
    END TRY
    BEGIN CATCH        
        DECLARE @ErrorMessage NVARCHAR(MAX);
        DECLARE @ErrorSeverity INT;
        DECLARE @ErrorState INT;

        SELECT
            @ErrorMessage = ERROR_MESSAGE(),
            @ErrorSeverity = ERROR_SEVERITY(),
            @ErrorState = ERROR_STATE();
        
        PRINT ''Error Message: '' + @ErrorMessage;
        THROW;
    END CATCH;
END';

    COMMIT TRANSACTION;

    PRINT 'APPLIED. Now run OB_06_CustomerSettings_PriceRule_Verify.sql';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
