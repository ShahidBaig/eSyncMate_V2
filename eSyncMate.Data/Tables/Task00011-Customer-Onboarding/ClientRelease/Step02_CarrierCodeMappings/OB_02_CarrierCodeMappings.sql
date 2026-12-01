/* ==================================================================================================
   Task 00011 [P1-02a]  CarrierCodeMappings + fn_ResolveCarrierCode   (APPLY)

   Why
     SP_OrdersData (ASN mode) turns the ERP ship method of a shipment (OrderDetail.ShippingMethod, e.g.
     "FEDEX GROUND") into the carrier codes a marketplace expects. Today that is one hard-coded CASE per
     CUSTOMER inside the procedure. This script moves the same values into a table, one set of rows per
     MARKETPLACE, with optional rows for a single customer.

   What this script does (only adds)
     1. Creates table CarrierCodeMappings.
     2. Inserts the rows that reproduce today's CASE expressions exactly (missing rows only).
     3. Creates the function fn_ResolveCarrierCode (marketplace, customer, ERP ship method) -> codes.
   Nothing uses them until OB_03 changes SP_OrdersData, so this script changes no behaviour.

   How a row is matched (first match wins)
     - rows of the customer come before rows of the marketplace (ErpCustomerID NULL = marketplace row)
     - then lowest Priority first
     - MatchType EQUALS: ERP ship method = ErpShipMethod      (same comparison as the old CASE)
       MatchType LIKE:   ERP ship method LIKE ErpShipMethod   (e.g. 'UPS %')
       MatchType DEFAULT: everything else (also an empty ship method)
     - ShippingMethod NULL in a row = the marketplace gets the ERP text as it is (Shopify) or does not use it (Walmart)

   Prerequisite: OB_01_Marketplaces.sql applied.   Safe to re-run.

   HOW TO RUN
     1. As it is (@Apply = 0): dry run.   2. @Apply = 1.   3. OB_02_CarrierCodeMappings_Verify.sql
     Undo: OB_02_CarrierCodeMappings_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

IF OBJECT_ID('dbo.Marketplaces') IS NULL
BEGIN
    PRINT 'STOPPED: table Marketplaces is missing. Run OB_01_Marketplaces.sql first. Nothing was changed.';
    RETURN;
END

DECLARE @Seed TABLE (MarketplaceCode VARCHAR(30), ErpShipMethod VARCHAR(100), MatchType VARCHAR(10), LevelOfService VARCHAR(50), ShippingMethod VARCHAR(100), Priority INT);

/* The values below are today's CASE expressions of SP_OrdersData (client definition of 2026-11-30), in the same order. */
INSERT INTO @Seed (MarketplaceCode, ErpShipMethod, MatchType, LevelOfService, ShippingMethod, Priority)
VALUES
    -- Walmart (WAL4001MP, WAL4001MPCA): the method code sent is the order's own (Orders.ShipToAddress2)
    ('WALMART',    'FEDEX HOME DELIVERY',        'EQUALS',  'FH',    NULL,                      10),
    ('WALMART',    'FEDEX GROUND',               'EQUALS',  'G2',    NULL,                      20),
    ('WALMART',    '*',                          'DEFAULT', 'FH',    NULL,                      10000),
    -- Macy's (MAC0149M)
    ('MACYS',      'FEDEX HOME DELIVERY',        'EQUALS',  'fedex', 'FedExGroundHomeDelivery', 10),
    ('MACYS',      'FEDEX GROUND',               'EQUALS',  'fedex', 'FedExGround',             20),
    ('MACYS',      'UPS %',                      'LIKE',    'ups',   'FedExGround',             30),
    ('MACYS',      '*',                          'DEFAULT', 'fedex', 'FedExGround',             10000),
    -- Lowe's (LOW2221MP)
    ('LOWES',      'FEDEX HOME DELIVERY',        'EQUALS',  'FDEG',  'FedExGroundHomeDelivery', 10),
    ('LOWES',      'FEDEX GROUND',               'EQUALS',  'FDEG',  'FedExGround',             20),
    ('LOWES',      'UPS %',                      'LIKE',    'UPSG',  'FedExGround',             30),
    ('LOWES',      '*',                          'DEFAULT', 'FDEG',  'FedExGround',             10000),
    -- Knot (KNO8068)
    ('KNOT',       'FEDEX HOME DELIVERY',        'EQUALS',  'FEDEX', 'FedExGroundHomeDelivery', 10),
    ('KNOT',       'FEDEX GROUND',               'EQUALS',  'FEDEX', 'FedExGround',             20),
    ('KNOT',       'UPS %',                      'LIKE',    'UPS',   'FedExGround',             30),
    ('KNOT',       '*',                          'DEFAULT', 'FEDEX', 'FedExGround',             10000),
    -- Amazon (AMA1005, AMA1000, MOR4778, AMA1006: four identical branches)
    ('AMAZON',     'FEDEX HOME DELIVERY',        'EQUALS',  'FedEx', 'FedExGroundHomeDelivery', 10),
    ('AMAZON',     'FEDEX GROUND',               'EQUALS',  'FedEx', 'FedEx Ground',            20),
    ('AMAZON',     'UPS %',                      'LIKE',    'UPSG',  'FedEx Ground',            30),
    ('AMAZON',     '*',                          'DEFAULT', 'FedEx', 'FedEx Ground',            10000),
    -- Michaels (MIC1300MP)
    ('MICHAELS',   'FEDEX HOME DELIVERY',        'EQUALS',  'FEDEX', 'FedExGroundHomeDelivery', 10),
    ('MICHAELS',   'FEDEX GROUND',               'EQUALS',  'FEDEX', 'FedExGround',             20),
    ('MICHAELS',   'UPS %',                      'LIKE',    'UPS',   'FedExGround',             30),
    ('MICHAELS',   '*',                          'DEFAULT', 'FEDEX', 'FedExGround',             10000),
    -- Target Plus (TAR6266P, TAR6266PAH, and any customer without a marketplace code)
    ('TARGETPLUS', 'FEDEX HOME DELIVERY',        'EQUALS',  'FH',    'FedExGroundHomeDelivery', 10),
    ('TARGETPLUS', 'FEDEX GROUND',               'EQUALS',  'G2',    'FedExGround',             20),
    ('TARGETPLUS', 'UPS SurePost USPS Delivery', 'EQUALS',  'SP',    'UPSSurePost',             30),
    ('TARGETPLUS', 'Fedex Smartpost',            'EQUALS',  'FP',    'FedExSmartPost',          40),
    ('TARGETPLUS', 'UPS Ground Service',         'EQUALS',  'G2',    'UPSGround',               50),
    ('TARGETPLUS', '*',                          'DEFAULT', 'FH',    'FedExGround',             10000),
    -- Shopify (WKE1000): LevelOfService = Shopify tracking company; the shipping method is the ERP text as it is
    ('SHOPIFY',    'FEDEX%',                     'LIKE',    'FedEx',         NULL, 10),
    ('SHOPIFY',    'FED EX%',                    'LIKE',    'FedEx',         NULL, 20),
    ('SHOPIFY',    'FDX%',                       'LIKE',    'FedEx',         NULL, 30),
    ('SHOPIFY',    'UPS%',                       'LIKE',    'UPS',           NULL, 40),
    ('SHOPIFY',    'USPS%',                      'LIKE',    'USPS',          NULL, 50),
    ('SHOPIFY',    'DHL%',                       'LIKE',    'DHL Express',   NULL, 60),
    ('SHOPIFY',    'Canada Post%',               'LIKE',    'Canada Post',   NULL, 70),
    ('SHOPIFY',    'Purolator%',                 'LIKE',    'Purolator',     NULL, 80),
    ('SHOPIFY',    'Canpar%',                    'LIKE',    'Canpar',        NULL, 90),
    ('SHOPIFY',    'R+L%',                       'LIKE',    'R+L Carriers',  NULL, 100),
    ('SHOPIFY',    'R&L%',                       'LIKE',    'R+L Carriers',  NULL, 110),
    ('SHOPIFY',    'R and L%',                   'LIKE',    'R+L Carriers',  NULL, 120),
    ('SHOPIFY',    'RL Carrier%',                'LIKE',    'R+L Carriers',  NULL, 130),
    ('SHOPIFY',    'Estes%',                     'LIKE',    'Estes',         NULL, 140),
    ('SHOPIFY',    'XPO%',                       'LIKE',    'XPO Logistics', NULL, 150),
    ('SHOPIFY',    'Pilot%',                     'LIKE',    'Pilot Freight', NULL, 160),
    ('SHOPIFY',    '*',                          'DEFAULT', 'FedEx',         NULL, 10000);

DECLARE @HasTable BIT = CASE WHEN OBJECT_ID('dbo.CarrierCodeMappings') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @Existing TABLE (MarketplaceCode VARCHAR(30), ErpShipMethod VARCHAR(100), MatchType VARCHAR(10));

IF @HasTable = 1
    INSERT INTO @Existing EXEC sys.sp_executesql N'SELECT MarketplaceCode, ErpShipMethod, MatchType FROM dbo.CarrierCodeMappings WHERE ErpCustomerID IS NULL';

SELECT 'Plan 1 - objects' AS Step, 'Table CarrierCodeMappings' AS [Object], CASE WHEN @HasTable = 1 THEN 'already there' ELSE 'will be created' END AS [Plan]
UNION ALL
SELECT 'Plan 1 - objects', 'Function fn_ResolveCarrierCode', CASE WHEN OBJECT_ID('dbo.fn_ResolveCarrierCode') IS NOT NULL THEN 'will be replaced (same definition)' ELSE 'will be created' END;

SELECT 'Plan 2 - rows per marketplace' AS Step, S.MarketplaceCode, COUNT(*) AS RowsInScript,
       SUM(CASE WHEN E.MarketplaceCode IS NULL THEN 1 ELSE 0 END) AS WillBeInserted,
       SUM(CASE WHEN E.MarketplaceCode IS NULL THEN 0 ELSE 1 END) AS AlreadyThere
FROM @Seed S
    LEFT JOIN @Existing E ON E.MarketplaceCode = S.MarketplaceCode AND E.ErpShipMethod = S.ErpShipMethod AND E.MatchType = S.MatchType
GROUP BY S.MarketplaceCode
ORDER BY S.MarketplaceCode;

SELECT 'Plan 3 - marketplace check' AS Step, S.MarketplaceCode, 'code is not in table Marketplaces' AS Problem
FROM (SELECT DISTINCT MarketplaceCode FROM @Seed) S
WHERE NOT EXISTS (SELECT 1 FROM dbo.Marketplaces M WHERE M.Code = S.MarketplaceCode);

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

BEGIN TRY
    BEGIN TRANSACTION;

    IF @HasTable = 0
        EXEC sys.sp_executesql N'
            CREATE TABLE dbo.CarrierCodeMappings
            (
                Id              INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CarrierCodeMappings PRIMARY KEY,
                MarketplaceCode VARCHAR(30)  NOT NULL,
                ErpCustomerID   VARCHAR(50)  NULL,                 -- NULL = row of the marketplace; a value = that customer only
                ErpShipMethod   VARCHAR(100) NOT NULL,             -- ERP ship method, a LIKE pattern, or * for the default
                MatchType       VARCHAR(10)  NOT NULL CONSTRAINT DF_CarrierCodeMappings_MatchType DEFAULT ''EQUALS'',
                LevelOfService  VARCHAR(50)  NULL,
                ShippingMethod  VARCHAR(100) NULL,
                Priority        INT          NOT NULL CONSTRAINT DF_CarrierCodeMappings_Priority DEFAULT 100,
                IsActive        BIT          NOT NULL CONSTRAINT DF_CarrierCodeMappings_IsActive DEFAULT 1,
                CreatedDate     DATETIME     NOT NULL CONSTRAINT DF_CarrierCodeMappings_CreatedDate DEFAULT GETDATE(),
                CONSTRAINT CK_CarrierCodeMappings_MatchType CHECK (MatchType IN (''EQUALS'', ''LIKE'', ''DEFAULT''))
            );

            CREATE INDEX IX_CarrierCodeMappings_Marketplace ON dbo.CarrierCodeMappings (MarketplaceCode, ErpCustomerID, Priority);';

    DECLARE @Json NVARCHAR(MAX) = (SELECT S.MarketplaceCode, S.ErpShipMethod, S.MatchType, S.LevelOfService, S.ShippingMethod, S.Priority
                                   FROM @Seed S
                                   WHERE NOT EXISTS (SELECT 1 FROM @Existing E WHERE E.MarketplaceCode = S.MarketplaceCode AND E.ErpShipMethod = S.ErpShipMethod AND E.MatchType = S.MatchType)
                                   FOR JSON PATH, INCLUDE_NULL_VALUES);

    IF @Json IS NOT NULL
        EXEC sys.sp_executesql N'
            INSERT INTO dbo.CarrierCodeMappings (MarketplaceCode, ErpCustomerID, ErpShipMethod, MatchType, LevelOfService, ShippingMethod, Priority)
            SELECT MarketplaceCode, NULL, ErpShipMethod, MatchType, LevelOfService, ShippingMethod, Priority
            FROM OPENJSON(@j) WITH (MarketplaceCode VARCHAR(30), ErpShipMethod VARCHAR(100), MatchType VARCHAR(10), LevelOfService VARCHAR(50), ShippingMethod VARCHAR(100), Priority INT)
            ORDER BY MarketplaceCode, Priority;', N'@j NVARCHAR(MAX)', @j = @Json;

    EXEC sys.sp_executesql N'
        CREATE OR ALTER FUNCTION dbo.fn_ResolveCarrierCode
        (
            @p_MarketplaceCode VARCHAR(30),
            @p_CustomerID      VARCHAR(50),
            @p_ShippingMethod  VARCHAR(50)
        )
        RETURNS TABLE
        AS
        RETURN
        (
            -- Task 00011 [P1-02]: carrier codes of one ERP ship method. Customer rows first, then the marketplace rows, lowest Priority first.
            SELECT TOP 1 M.LevelOfService, M.ShippingMethod
            FROM dbo.CarrierCodeMappings M
            WHERE M.IsActive = 1
              AND M.MarketplaceCode = @p_MarketplaceCode
              AND (M.ErpCustomerID IS NULL OR M.ErpCustomerID = @p_CustomerID)
              AND (   M.MatchType = ''DEFAULT''
                   OR (M.MatchType = ''EQUALS'' AND @p_ShippingMethod = M.ErpShipMethod)
                   OR (M.MatchType = ''LIKE''   AND @p_ShippingMethod LIKE M.ErpShipMethod))
            ORDER BY CASE WHEN M.ErpCustomerID IS NULL THEN 1 ELSE 0 END, M.Priority, M.Id
        );';

    COMMIT TRANSACTION;

    PRINT 'APPLIED. Now run OB_02_CarrierCodeMappings_Verify.sql';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
