/* ==================================================================================================
   Task 00011 [P1-04]  OrderFieldMappings - marketplace defaults   (VERIFY, read only)

   Grid 1: objects.
   Grid 2: marketplace rows (21 expected: AMAZON 3, KNOT 4, LOWES 4, MACYS 4, MICHAELS 1, TARGETPLUS 2, WALMART 3).
   Grid 3: per customer: own rows, the rows that apply now, and where they come from.
           Check = OK for every row. "own rows" customers must get exactly their own rows.
   ================================================================================================== */

SET NOCOUNT ON;

SELECT v.[Object], v.State
FROM (VALUES ('Column OrderFieldMappings.MarketplaceCode', CASE WHEN COL_LENGTH('dbo.OrderFieldMappings', 'MarketplaceCode') IS NOT NULL THEN 'OK' ELSE 'MISSING' END),
             ('Function fn_OrderFieldMappingsFor',         CASE WHEN OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NOT NULL THEN 'OK' ELSE 'MISSING' END),
             ('Procedure Sp_GetOrderFieldMappings',        CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_GetOrderFieldMappings')) LIKE '%fn_OrderFieldMappingsFor%' THEN 'OK (new version)' ELSE 'OLD VERSION' END)) v([Object], State);

IF COL_LENGTH('dbo.OrderFieldMappings', 'MarketplaceCode') IS NULL OR OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NULL
BEGIN
    PRINT 'Not applied yet: run OB_05_OrderFieldMappings.sql with @Apply = 1 first.';
    RETURN;
END

EXEC sys.sp_executesql N'
    SELECT MarketplaceCode, COUNT(*) AS MarketplaceRows, SUM(CASE WHEN IsActive = 1 THEN 1 ELSE 0 END) AS Active
    FROM dbo.OrderFieldMappings WHERE CustomerID IS NULL GROUP BY MarketplaceCode ORDER BY MarketplaceCode;

    SELECT C.ERPCustomerID, C.MarketplaceCode, X.OwnRows, X.RowsThatApply,
           CASE WHEN X.OwnRows > 0 THEN ''own rows'' WHEN X.RowsThatApply > 0 THEN ''marketplace rows'' ELSE ''none'' END AS Source,
           CASE WHEN X.OwnRows > 0 AND X.RowsThatApply <> X.OwnRows THEN ''PROBLEM: customer with own rows does not get exactly its own rows''
                WHEN X.OwnRows > 0 AND EXISTS (SELECT F.FieldName, F.ReadPath, ISNULL(F.WritePath, ''''), F.ValueType, F.Priority FROM dbo.OrderFieldMappings F WHERE F.CustomerID = C.ERPCustomerID AND F.IsActive = 1
                                               EXCEPT
                                               SELECT M.FieldName, M.ReadPath, ISNULL(M.WritePath, ''''), M.ValueType, M.Priority FROM dbo.fn_OrderFieldMappingsFor(C.ERPCustomerID) M)
                     THEN ''PROBLEM: own rows differ from the rows that apply''
                ELSE ''OK'' END AS [Check]
    FROM dbo.Customers C WITH (NOLOCK)
        CROSS APPLY (SELECT (SELECT COUNT(*) FROM dbo.OrderFieldMappings F WHERE F.CustomerID = C.ERPCustomerID AND F.IsActive = 1) AS OwnRows,
                            (SELECT COUNT(*) FROM dbo.fn_OrderFieldMappingsFor(C.ERPCustomerID)) AS RowsThatApply) X
    WHERE C.ERPCustomerID NOT IN (''eSyncMate'', ''SPARS Customer'')
    ORDER BY C.MarketplaceCode, C.ERPCustomerID;';
