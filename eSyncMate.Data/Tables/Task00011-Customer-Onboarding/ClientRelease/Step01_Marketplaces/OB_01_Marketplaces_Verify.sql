/* ==================================================================================================
   Task 00011 [P1-01]  Marketplaces table + Customers.MarketplaceCode   (VERIFY, read only)

   Grid 1: the two objects exist.
   Grid 2: the marketplaces (8 rows expected).
   Grid 3: every customer with its code and the warehouse mapping table that follows from it.
           Check = OK for all marketplace customers; eSyncMate and SPARS Customer have no code (correct).
   ================================================================================================== */

SET NOCOUNT ON;

SELECT 'Table Marketplaces' AS [Object], CASE WHEN OBJECT_ID('dbo.Marketplaces') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS State
UNION ALL
SELECT 'Column Customers.MarketplaceCode', CASE WHEN COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NOT NULL THEN 'OK' ELSE 'MISSING' END;

IF OBJECT_ID('dbo.Marketplaces') IS NULL OR COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NULL
BEGIN
    PRINT 'Not applied yet: run OB_01_Marketplaces.sql with @Apply = 1 first.';
    RETURN;
END

EXEC sys.sp_executesql N'SELECT Code, Name, ShipNodeTable, AsnShape, AutoApprovePrices, IsActive FROM dbo.Marketplaces ORDER BY Code;';

EXEC sys.sp_executesql N'
    SELECT C.ERPCustomerID, C.Marketplace AS MarketplaceText, C.MarketplaceCode, M.ShipNodeTable, M.AsnShape,
           CASE WHEN C.ERPCustomerID IN (''eSyncMate'', ''SPARS Customer'') THEN ''internal party - no code''
                WHEN C.MarketplaceCode IS NULL THEN ''NO CODE''
                WHEN M.Code IS NULL THEN ''CODE NOT IN Marketplaces''
                ELSE ''OK'' END AS [Check]
    FROM dbo.Customers C WITH (NOLOCK)
        LEFT JOIN dbo.Marketplaces M ON M.Code = C.MarketplaceCode
    ORDER BY C.MarketplaceCode, C.ERPCustomerID;';
