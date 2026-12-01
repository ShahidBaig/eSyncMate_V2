/* ==================================================================================================
   Task 00011 [P1-01]  Marketplaces table + Customers.MarketplaceCode   (APPLY)

   Why
     Today a customer's marketplace is only free text (Customers.Marketplace, e.g. "AMAZON Home Trends"), and
     code decides by customer id or by searching that text (the Warehouse Mapping screen looks for the word
     "WALMART"). A fixed code per customer is the base for everything that follows: the ASN shape, the
     warehouse mapping table, the price rules and the onboarding templates.

   What this script does (only adds; no existing value is changed or removed)
     1. Creates table Marketplaces and inserts the 8 marketplaces that exist today (missing rows only).
     2. Adds column Customers.MarketplaceCode VARCHAR(30) NULL.
     3. Fills MarketplaceCode for the 13 known customers, only where it is still empty.

   Safe to re-run: every step checks first and skips what is already there.

   HOW TO RUN
     1. As it is (@Apply = 0): dry run. Read the "Plan" grids.
     2. Set @Apply = 1 and run again.
     3. Run OB_01_Marketplaces_Verify.sql.
     Undo: OB_01_Marketplaces_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

/* ---- what should exist ---- */
DECLARE @Market TABLE (Code VARCHAR(30) PRIMARY KEY, Name NVARCHAR(100), ShipNodeTable SYSNAME, AsnShape VARCHAR(30), AutoApprovePrices BIT);

INSERT INTO @Market (Code, Name, ShipNodeTable, AsnShape, AutoApprovePrices)
VALUES ('AMAZON',     N'Amazon',           'TargetPlusShipNodes', 'AMAZON',       0),
       ('WALMART',    N'Walmart',          'WalmartShipNodes',    'WALMART',      0),
       ('TARGETPLUS', N'Target Plus',      'TargetPlusShipNodes', 'TARGETPLUS',   0),
       ('LOWES',      N'Lowe''s (Mirakl)', 'TargetPlusShipNodes', 'MIRAKL_BASIC', 1),
       ('KNOT',       N'Knot (Mirakl)',    'TargetPlusShipNodes', 'KNOT',         1),
       ('MACYS',      N'Macy''s (Mirakl)', 'TargetPlusShipNodes', 'MIRAKL_BASIC', 1),   -- prices are auto-approved for Macy's, Lowe's, Knot and Michaels today (Sp_ProductPrices customer list)
       ('MICHAELS',   N'Michaels',         'TargetPlusShipNodes', 'MICHAELS',     1),
       ('SHOPIFY',    N'Shopify',          'TargetPlusShipNodes', 'SHOPIFY',      0);

DECLARE @Cust TABLE (ERPCustomerID VARCHAR(50) PRIMARY KEY, Code VARCHAR(30));

INSERT INTO @Cust (ERPCustomerID, Code)
VALUES ('AMA1005', 'AMAZON'), ('AMA1000', 'AMAZON'), ('AMA1006', 'AMAZON'), ('MOR4778', 'AMAZON'),
       ('WAL4001MP', 'WALMART'), ('WAL4001MPCA', 'WALMART'),
       ('TAR6266P', 'TARGETPLUS'), ('TAR6266PAH', 'TARGETPLUS'),
       ('LOW2221MP', 'LOWES'), ('KNO8068', 'KNOT'), ('MAC0149M', 'MACYS'), ('MIC1300MP', 'MICHAELS'), ('WKE1000', 'SHOPIFY');

/* ---- current state ---- */
DECLARE @HasTable  BIT = CASE WHEN OBJECT_ID('dbo.Marketplaces') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @HasColumn BIT = CASE WHEN COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NOT NULL THEN 1 ELSE 0 END;

DECLARE @Existing TABLE (Code VARCHAR(30) PRIMARY KEY);
DECLARE @Current  TABLE (ERPCustomerID NVARCHAR(250), MarketplaceCode VARCHAR(30));

IF @HasTable = 1
    INSERT INTO @Existing (Code) EXEC sys.sp_executesql N'SELECT Code FROM dbo.Marketplaces';

IF @HasColumn = 1
    INSERT INTO @Current (ERPCustomerID, MarketplaceCode) EXEC sys.sp_executesql N'SELECT ERPCustomerID, MarketplaceCode FROM dbo.Customers';

/* ---- plan ---- */
SELECT 'Plan 1 - objects' AS Step, 'Table Marketplaces' AS [Object], CASE WHEN @HasTable = 1 THEN 'already there' ELSE 'will be created' END AS [Plan]
UNION ALL
SELECT 'Plan 1 - objects', 'Column Customers.MarketplaceCode', CASE WHEN @HasColumn = 1 THEN 'already there' ELSE 'will be added (NULL allowed)' END;

SELECT 'Plan 2 - marketplaces' AS Step, M.Code, M.Name, M.ShipNodeTable, M.AsnShape, M.AutoApprovePrices,
       CASE WHEN E.Code IS NULL THEN 'will be inserted' ELSE 'already there - left as it is' END AS [Plan]
FROM @Market M LEFT JOIN @Existing E ON E.Code = M.Code
ORDER BY M.Code;

SELECT 'Plan 3 - customers' AS Step, C.ERPCustomerID, C.Marketplace AS MarketplaceText, K.MarketplaceCode AS CodeNow, X.Code AS CodeNew,
       CASE WHEN X.Code IS NULL THEN 'not in the list - stays empty'
            WHEN ISNULL(K.MarketplaceCode, '') <> '' AND K.MarketplaceCode <> X.Code THEN 'has another code - left as it is'
            WHEN ISNULL(K.MarketplaceCode, '') <> '' THEN 'already set'
            ELSE 'will be set' END AS [Plan]
FROM dbo.Customers C WITH (NOLOCK)
    LEFT JOIN @Cust X ON X.ERPCustomerID = C.ERPCustomerID
    LEFT JOIN @Current K ON K.ERPCustomerID = C.ERPCustomerID
ORDER BY CASE WHEN X.Code IS NULL THEN 1 ELSE 0 END, C.ERPCustomerID;

SELECT 'Plan 3 - customers' AS Step, X.ERPCustomerID, 'customer of the list does not exist in this database (skipped)' AS Note
FROM @Cust X
WHERE NOT EXISTS (SELECT 1 FROM dbo.Customers C WITH (NOLOCK) WHERE C.ERPCustomerID = X.ERPCustomerID);

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

/* ---- apply ---- */
BEGIN TRY
    BEGIN TRANSACTION;

    IF @HasTable = 0
        EXEC sys.sp_executesql N'
            CREATE TABLE dbo.Marketplaces
            (
                Code              VARCHAR(30)   NOT NULL CONSTRAINT PK_Marketplaces PRIMARY KEY,
                Name              NVARCHAR(100) NOT NULL,
                ShipNodeTable     SYSNAME       NOT NULL CONSTRAINT DF_Marketplaces_ShipNodeTable DEFAULT ''TargetPlusShipNodes'',
                AsnShape          VARCHAR(30)   NOT NULL,
                AutoApprovePrices BIT           NOT NULL CONSTRAINT DF_Marketplaces_AutoApprovePrices DEFAULT 0,
                IsActive          BIT           NOT NULL CONSTRAINT DF_Marketplaces_IsActive DEFAULT 1
            );';

    DECLARE @Json NVARCHAR(MAX) = (SELECT M.Code, M.Name, M.ShipNodeTable, M.AsnShape, M.AutoApprovePrices
                                   FROM @Market M WHERE NOT EXISTS (SELECT 1 FROM @Existing E WHERE E.Code = M.Code) FOR JSON PATH);

    IF @Json IS NOT NULL
        EXEC sys.sp_executesql N'
            INSERT INTO dbo.Marketplaces (Code, Name, ShipNodeTable, AsnShape, AutoApprovePrices)
            SELECT Code, Name, ShipNodeTable, AsnShape, AutoApprovePrices
            FROM OPENJSON(@j) WITH (Code VARCHAR(30), Name NVARCHAR(100), ShipNodeTable SYSNAME, AsnShape VARCHAR(30), AutoApprovePrices BIT);', N'@j NVARCHAR(MAX)', @j = @Json;

    IF @HasColumn = 0
        EXEC sys.sp_executesql N'ALTER TABLE dbo.Customers ADD MarketplaceCode VARCHAR(30) NULL;';

    DECLARE @CustJson NVARCHAR(MAX) = (SELECT ERPCustomerID, Code FROM @Cust FOR JSON PATH);

    EXEC sys.sp_executesql N'
        UPDATE C
        SET C.MarketplaceCode = X.Code
        FROM dbo.Customers C
            INNER JOIN OPENJSON(@j) WITH (ERPCustomerID VARCHAR(50), Code VARCHAR(30)) X ON X.ERPCustomerID = C.ERPCustomerID
        WHERE ISNULL(C.MarketplaceCode, '''') = '''';', N'@j NVARCHAR(MAX)', @j = @CustJson;

    COMMIT TRANSACTION;

    PRINT 'APPLIED. Now run OB_01_Marketplaces_Verify.sql';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
