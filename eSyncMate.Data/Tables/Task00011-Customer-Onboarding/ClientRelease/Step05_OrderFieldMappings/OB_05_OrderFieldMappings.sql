/* ==================================================================================================
   Task 00011 [P1-04]  OrderFieldMappings - marketplace defaults   (APPLY)

   What the table is for
     OrderFieldMappings tells the Orders screen where the four sales order shipping fields (WarehouseCode,
     ShippingCode, ShippingAgentCode, ShipDate) sit inside a marketplace's order payload. Today every row
     belongs to ONE customer. A customer without rows has no such fields on the screen: at the client that is
     AMA1006, WAL4001MPCA and WKE1000, although the other customers of the same marketplaces have them.

   What this script does
     1. Adds column MarketplaceCode and allows CustomerID to be empty (NULL) = a row of the whole marketplace.
     2. Inserts the marketplace rows (21 rows: Amazon, Target Plus, Knot, Lowe's, Macy's, Walmart, Michaels).
        They are the values every customer of that marketplace has today (script 64). Shopify has none.
     3. Creates fn_OrderFieldMappingsFor(customer): the customer's own rows when it has any, otherwise the rows
        of its marketplace.
     4. Sp_GetOrderFieldMappings reads through that rule.

   What stays the same
     - no existing row is changed or deleted; a customer WITH rows gets exactly its own rows, as before
   What changes (intended)
     - a customer WITHOUT own rows gets the rows of its marketplace. The Plan grid lists those customers:
       their orders then show the shipping fields on the Orders screen, like the sibling customers' orders.
       To keep such a customer without the fields, tell the developer before applying.

   Prerequisite: OB_01_Marketplaces.sql applied.   Safe to re-run.

   HOW TO RUN
     1. As it is (@Apply = 0): dry run.   2. @Apply = 1.   3. OB_05_OrderFieldMappings_Verify.sql
     Undo: OB_05_OrderFieldMappings_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

IF OBJECT_ID('dbo.Marketplaces') IS NULL OR COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NULL
BEGIN
    PRINT 'STOPPED: OB_01_Marketplaces.sql is not applied. Nothing was changed.';
    RETURN;
END

IF OBJECT_ID('dbo.OrderFieldMappings') IS NULL
BEGIN
    PRINT 'STOPPED: table OrderFieldMappings does not exist (script 64 was never run here). Nothing was changed.';
    RETURN;
END

DECLARE @Seed TABLE (MarketplaceCode VARCHAR(30), FieldName VARCHAR(50), ReadPath VARCHAR(400), WritePath VARCHAR(400) NULL, ValueType VARCHAR(30), Priority INT);

INSERT INTO @Seed (MarketplaceCode, FieldName, ReadPath, WritePath, ValueType, Priority)
VALUES
    ('AMAZON',     'WarehouseCode',     '$.DefaultShipFromLocationAddress.Name', '$.DefaultShipFromLocationAddress.Name', 'FIRST_TOKEN', 1),
    ('AMAZON',     'ShippingAgentCode', '$.ShipmentServiceLevelCategory',        NULL,                                    'TEXT',        1),
    ('AMAZON',     'ShipDate',          '$.LatestShipDate',                      NULL,                                    'ISO_DATE',    1),
    ('TARGETPLUS', 'WarehouseCode',     '$.distribution_center_id',              NULL,                                    'TARGET_SHIPNODE', 1),
    ('TARGETPLUS', 'ShipDate',          '$.requested_shipment_date',             NULL,                                    'ISO_DATE',    1),
    ('KNOT',       'WarehouseCode',     '$.order_lines[0].shipping_from.warehouse.code', '$.order_lines[*].shipping_from.warehouse.code', 'TEXT',     1),
    ('KNOT',       'ShippingCode',      '$.shipping_type_standard_code',                 NULL,                                            'TEXT',     1),
    ('KNOT',       'ShippingAgentCode', '$.shipping_type_label',                         NULL,                                            'TEXT',     1),
    ('KNOT',       'ShipDate',          '$.order_lines[0].shipped_date',                 '$.order_lines[*].shipped_date',                 'ISO_DATE', 1),
    ('LOWES',      'WarehouseCode',     '$.order_lines[0].shipping_from.warehouse.code', '$.order_lines[*].shipping_from.warehouse.code', 'TEXT',     1),
    ('LOWES',      'ShippingCode',      '$.shipping_type_standard_code',                 NULL,                                            'TEXT',     1),
    ('LOWES',      'ShippingAgentCode', '$.shipping_type_label',                         NULL,                                            'TEXT',     1),
    ('LOWES',      'ShipDate',          '$.order_lines[0].shipped_date',                 '$.order_lines[*].shipped_date',                 'ISO_DATE', 1),
    ('MACYS',      'WarehouseCode',     '$.order_lines[0].shipping_from.warehouse.code', '$.order_lines[*].shipping_from.warehouse.code', 'TEXT',     1),
    ('MACYS',      'ShippingCode',      '$.shipping_type_standard_code',                 NULL,                                            'TEXT',     1),
    ('MACYS',      'ShippingAgentCode', '$.shipping_type_label',                         NULL,                                            'TEXT',     1),
    ('MACYS',      'ShipDate',          '$.order_lines[0].shipped_date',                 '$.order_lines[*].shipped_date',                 'ISO_DATE', 1),
    ('WALMART',    'ShippingCode',      '$.orderLines.orderLine[0].orderLineStatuses.orderLineStatus[0].trackingInfo.carrierName.carrier',
                                        '$.orderLines.orderLine[*].orderLineStatuses.orderLineStatus[*].trackingInfo.carrierName.carrier', 'TEXT', 1),
    ('WALMART',    'ShippingAgentCode', '$.orderLines.orderLine[0].orderLineStatuses.orderLineStatus[0].trackingInfo.methodCode',
                                        '$.orderLines.orderLine[*].orderLineStatuses.orderLineStatus[*].trackingInfo.methodCode',          'TEXT', 1),
    ('WALMART',    'ShipDate',          '$.shippingInfo.estimatedShipDate', NULL, 'EPOCH_MS_NUM', 1),
    ('MICHAELS',   'ShippingAgentCode', '$.orderLines[0].serviceLevel', '$.orderLines[*].serviceLevel', 'TEXT', 1);

DECLARE @HasColumn BIT = CASE WHEN COL_LENGTH('dbo.OrderFieldMappings', 'MarketplaceCode') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @Nullable  BIT = ISNULL((SELECT c.is_nullable FROM sys.columns c WHERE c.object_id = OBJECT_ID('dbo.OrderFieldMappings') AND c.name = 'CustomerID'), 0);

DECLARE @ExistingDefaults TABLE (MarketplaceCode VARCHAR(30), FieldName VARCHAR(50), Priority INT);

IF @HasColumn = 1
    INSERT INTO @ExistingDefaults EXEC sys.sp_executesql N'SELECT MarketplaceCode, FieldName, Priority FROM dbo.OrderFieldMappings WHERE CustomerID IS NULL AND MarketplaceCode IS NOT NULL';

/* ---- plan ---- */
SELECT 'Plan 1 - objects' AS Step, v.[Object], v.[Plan]
FROM (VALUES ('Column OrderFieldMappings.MarketplaceCode', CASE WHEN @HasColumn = 1 THEN 'already there' ELSE 'will be added' END),
             ('Column OrderFieldMappings.CustomerID',      CASE WHEN @Nullable = 1 THEN 'already allows NULL' ELSE 'will allow NULL (= row of a marketplace)' END),
             ('Function fn_OrderFieldMappingsFor',         CASE WHEN OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NULL THEN 'will be created' ELSE 'will be replaced (same definition)' END),
             ('Procedure Sp_GetOrderFieldMappings',        CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_GetOrderFieldMappings')) LIKE '%fn_OrderFieldMappingsFor%' THEN 'already the new version' ELSE 'will be replaced (old text saved first)' END)) v([Object], [Plan]);

SELECT 'Plan 2 - marketplace rows' AS Step, S.MarketplaceCode, COUNT(*) AS RowsInScript,
       SUM(CASE WHEN E.MarketplaceCode IS NULL THEN 1 ELSE 0 END) AS WillBeInserted
FROM @Seed S
    LEFT JOIN @ExistingDefaults E ON E.MarketplaceCode = S.MarketplaceCode AND E.FieldName = S.FieldName AND E.Priority = S.Priority
GROUP BY S.MarketplaceCode
ORDER BY S.MarketplaceCode;

-- every customer: own rows today, and what it gets after the change
SELECT 'Plan 3 - customers' AS Step, C.ERPCustomerID, C.MarketplaceCode,
       (SELECT COUNT(*) FROM dbo.OrderFieldMappings F WHERE F.CustomerID = C.ERPCustomerID AND F.IsActive = 1) AS OwnRows,
       (SELECT COUNT(*) FROM @Seed S WHERE S.MarketplaceCode = C.MarketplaceCode) AS MarketplaceRows,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.OrderFieldMappings F WHERE F.CustomerID = C.ERPCustomerID AND F.IsActive = 1)
                 THEN CASE WHEN NOT EXISTS (SELECT F.FieldName, F.ReadPath, ISNULL(F.WritePath, ''), F.ValueType, F.Priority FROM dbo.OrderFieldMappings F WHERE F.CustomerID = C.ERPCustomerID AND F.IsActive = 1
                                            EXCEPT
                                            SELECT S.FieldName, S.ReadPath, ISNULL(S.WritePath, ''), S.ValueType, S.Priority FROM @Seed S WHERE S.MarketplaceCode = C.MarketplaceCode)
                            AND NOT EXISTS (SELECT S.FieldName, S.ReadPath, ISNULL(S.WritePath, ''), S.ValueType, S.Priority FROM @Seed S WHERE S.MarketplaceCode = C.MarketplaceCode
                                            EXCEPT
                                            SELECT F.FieldName, F.ReadPath, ISNULL(F.WritePath, ''), F.ValueType, F.Priority FROM dbo.OrderFieldMappings F WHERE F.CustomerID = C.ERPCustomerID AND F.IsActive = 1)
                           THEN 'unchanged: keeps its own rows (equal to the marketplace rows)'
                           ELSE 'unchanged: keeps its own rows (they DIFFER from the marketplace rows - stays a customer setting)' END
            WHEN EXISTS (SELECT 1 FROM @Seed S WHERE S.MarketplaceCode = C.MarketplaceCode)
                 THEN 'CHANGES: has no rows today -> gets the marketplace rows (shipping fields appear on its orders)'
            ELSE 'unchanged: no rows and no marketplace rows' END AS [Plan]
FROM dbo.Customers C WITH (NOLOCK)
WHERE C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')
ORDER BY C.MarketplaceCode, C.ERPCustomerID;

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

/* ---- apply ---- */
BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID('dbo.ZDB_OB_05_Definitions') IS NULL
        CREATE TABLE dbo.ZDB_OB_05_Definitions (Id INT IDENTITY PRIMARY KEY, ObjectName SYSNAME NOT NULL, BackupDate DATETIME NOT NULL DEFAULT GETDATE(),
                                                BackupBy NVARCHAR(128) NOT NULL DEFAULT SUSER_SNAME(), Definition NVARCHAR(MAX) NOT NULL);

    DECLARE @OldSp NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_GetOrderFieldMappings'));

    IF @OldSp IS NOT NULL AND @OldSp NOT LIKE '%fn_OrderFieldMappingsFor%'
        INSERT INTO dbo.ZDB_OB_05_Definitions (ObjectName, Definition) VALUES ('Sp_GetOrderFieldMappings', @OldSp);

    IF @HasColumn = 0
        EXEC sys.sp_executesql N'ALTER TABLE dbo.OrderFieldMappings ADD MarketplaceCode VARCHAR(30) NULL;';

    IF @Nullable = 0
        EXEC sys.sp_executesql N'ALTER TABLE dbo.OrderFieldMappings ALTER COLUMN CustomerID VARCHAR(50) NULL;';

    DECLARE @Json NVARCHAR(MAX) = (SELECT S.MarketplaceCode, S.FieldName, S.ReadPath, S.WritePath, S.ValueType, S.Priority
                                   FROM @Seed S
                                   WHERE NOT EXISTS (SELECT 1 FROM @ExistingDefaults E WHERE E.MarketplaceCode = S.MarketplaceCode AND E.FieldName = S.FieldName AND E.Priority = S.Priority)
                                   FOR JSON PATH, INCLUDE_NULL_VALUES);

    IF @Json IS NOT NULL
        EXEC sys.sp_executesql N'
            INSERT INTO dbo.OrderFieldMappings (CustomerID, MarketplaceCode, FieldName, ReadPath, WritePath, ValueType, Priority)
            SELECT NULL, MarketplaceCode, FieldName, ReadPath, WritePath, ValueType, Priority
            FROM OPENJSON(@j) WITH (MarketplaceCode VARCHAR(30), FieldName VARCHAR(50), ReadPath VARCHAR(400), WritePath VARCHAR(400), ValueType VARCHAR(30), Priority INT)
            ORDER BY MarketplaceCode, FieldName;', N'@j NVARCHAR(MAX)', @j = @Json;

    EXEC sys.sp_executesql N'
        CREATE OR ALTER FUNCTION dbo.fn_OrderFieldMappingsFor (@p_CustomerID VARCHAR(50))
        RETURNS TABLE
        AS
        RETURN
        (
            /* Task 00011 [P1-04]: the order field mappings that apply to one customer:
               its own active rows when it has any, otherwise the active rows of its marketplace (CustomerID NULL). */
            SELECT F.FieldName, F.ReadPath, F.WritePath, F.ValueType, F.Priority
            FROM dbo.OrderFieldMappings F
            WHERE F.IsActive = 1 AND F.CustomerID = @p_CustomerID

            UNION ALL

            SELECT F.FieldName, F.ReadPath, F.WritePath, F.ValueType, F.Priority
            FROM dbo.Customers C
                INNER JOIN dbo.OrderFieldMappings F ON F.CustomerID IS NULL AND F.MarketplaceCode = C.MarketplaceCode AND F.IsActive = 1
            WHERE C.ERPCustomerID = @p_CustomerID
              AND NOT EXISTS (SELECT 1 FROM dbo.OrderFieldMappings O WHERE O.CustomerID = @p_CustomerID AND O.IsActive = 1)
        );';

    EXEC sys.sp_executesql N'
        CREATE OR ALTER PROCEDURE dbo.Sp_GetOrderFieldMappings
            @p_CustomerID VARCHAR(50) = NULL   -- NULL returns every customer, for caching
        AS
        BEGIN
            /* Task 00011 [P1-04]: a customer without own rows gets the rows of its marketplace (dbo.fn_OrderFieldMappingsFor).
               Same columns and order as before. */
            SET NOCOUNT ON;

            IF @p_CustomerID IS NOT NULL
            BEGIN
                SELECT @p_CustomerID AS CustomerID, M.FieldName, M.ReadPath,
                       ISNULL(NULLIF(M.WritePath, ''''), M.ReadPath) AS WritePath, M.ValueType, M.Priority
                FROM dbo.fn_OrderFieldMappingsFor(@p_CustomerID) M
                ORDER BY M.FieldName, M.Priority;

                RETURN;
            END

            -- every customer: the ids that have own rows, and every customer of table Customers
            SELECT K.CustomerID, M.FieldName, M.ReadPath,
                   ISNULL(NULLIF(M.WritePath, ''''), M.ReadPath) AS WritePath, M.ValueType, M.Priority
            FROM (SELECT DISTINCT F.CustomerID FROM dbo.OrderFieldMappings F WHERE F.IsActive = 1 AND F.CustomerID IS NOT NULL
                  UNION
                  SELECT CAST(C.ERPCustomerID AS VARCHAR(50)) FROM dbo.Customers C WHERE C.MarketplaceCode IS NOT NULL) K
                CROSS APPLY dbo.fn_OrderFieldMappingsFor(K.CustomerID) M
            ORDER BY K.CustomerID, M.FieldName, M.Priority;
        END';

    COMMIT TRANSACTION;

    PRINT 'APPLIED. Now run OB_05_OrderFieldMappings_Verify.sql';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
