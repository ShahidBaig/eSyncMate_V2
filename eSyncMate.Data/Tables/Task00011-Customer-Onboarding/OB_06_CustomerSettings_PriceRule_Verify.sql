/* ==================================================================================================
   Task 00011 [P1-05]  Customer settings (Amazon seller id) and price auto-approve by marketplace   (VERIFY, read only)

   Grid 1: objects.
   Grid 2: Amazon seller id per customer: the setting, what the procedure returns now, and the id the old
           procedure had. Check = OK for all four.
   Grid 3: price rule per customer: the old fixed list against the marketplace flag. Check = OK for all.
   Sp_ProductPrices is NOT executed by this script (it changes price data).
   ================================================================================================== */

SET NOCOUNT ON;

SELECT v.[Object], v.State
FROM (VALUES ('Table CustomerSettings',         CASE WHEN OBJECT_ID('dbo.CustomerSettings') IS NOT NULL THEN 'OK' ELSE 'MISSING' END),
             ('Procedure Sp_GetAmazonSellerId', CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_GetAmazonSellerId')) LIKE '%CustomerSettings%' THEN 'OK (new version)' ELSE 'OLD VERSION' END),
             ('Procedure Sp_ProductPrices',     CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_ProductPrices')) LIKE '%AutoApprovePrices%' THEN 'OK (new version)' ELSE 'OLD VERSION' END)) v([Object], State);

IF OBJECT_ID('dbo.CustomerSettings') IS NULL
BEGIN
    PRINT 'Not applied yet: run OB_06_CustomerSettings_PriceRule.sql with @Apply = 1 first.';
    RETURN;
END

DECLARE @Old TABLE (CustomerID VARCHAR(50) PRIMARY KEY, SellerId VARCHAR(50));
INSERT INTO @Old VALUES ('AMA1005', 'A3NX96R6O9JSG4'), ('AMA1000', 'A2MYQVBOMVK2ZL'), ('MOR4778', 'AG2W7DRNJVDV7'), ('AMA1006', 'AAFU50LW1NJ5N');

DECLARE @Now TABLE (CustomerID VARCHAR(50), SellerId VARCHAR(100));
DECLARE @c VARCHAR(50);
DECLARE @r TABLE (SellerId VARCHAR(100));

DECLARE cur CURSOR LOCAL FAST_FORWARD FOR SELECT CustomerID FROM @Old UNION ALL SELECT 'NO-SUCH-CUSTOMER';
OPEN cur;
FETCH NEXT FROM cur INTO @c;

WHILE @@FETCH_STATUS = 0
BEGIN
    DELETE FROM @r;
    INSERT INTO @r EXEC dbo.Sp_GetAmazonSellerId @p_CustomerID = @c;
    INSERT INTO @Now (CustomerID, SellerId) SELECT @c, SellerId FROM @r;
    FETCH NEXT FROM cur INTO @c;
END

CLOSE cur;
DEALLOCATE cur;

SELECT N.CustomerID, O.SellerId AS OldProcedure, N.SellerId AS ProcedureNow,
       (SELECT TOP 1 S.SettingValue FROM dbo.CustomerSettings S WHERE S.CustomerID = N.CustomerID AND S.SettingKey = 'amazon.sellerId') AS Setting,
       CASE WHEN N.CustomerID = 'NO-SUCH-CUSTOMER' AND N.SellerId IS NULL THEN 'OK (unknown customer: no id)'
            WHEN ISNULL(O.SellerId, '') = ISNULL(N.SellerId, '') THEN 'OK'
            ELSE 'DIFFERENT' END AS [Check]
FROM @Now N
    LEFT JOIN @Old O ON O.CustomerID = N.CustomerID
ORDER BY N.CustomerID;

SELECT C.ERPCustomerID, C.MarketplaceCode, M.AutoApprovePrices AS MarketplaceFlag,
       CASE WHEN C.ERPCustomerID IN ('MAC0149M', 'LOW2221MP', 'MIC1300MP', 'KNO8068') THEN 'auto-approve' ELSE 'normal' END AS OldRule,
       CASE WHEN M.AutoApprovePrices = 1 THEN 'auto-approve' ELSE 'normal' END AS RuleNow,
       CASE WHEN C.ERPCustomerID NOT IN ('AMA1005', 'AMA1000', 'AMA1006', 'MOR4778', 'WAL4001MP', 'WAL4001MPCA', 'TAR6266P', 'TAR6266PAH', 'LOW2221MP', 'KNO8068', 'MAC0149M', 'MIC1300MP', 'WKE1000') THEN 'OK (new customer: marketplace rule)'
            WHEN (CASE WHEN C.ERPCustomerID IN ('MAC0149M', 'LOW2221MP', 'MIC1300MP', 'KNO8068') THEN 1 ELSE 0 END) = ISNULL(M.AutoApprovePrices, 0) THEN 'OK' ELSE 'DIFFERENT' END AS [Check]
FROM dbo.Customers C WITH (NOLOCK)
    LEFT JOIN dbo.Marketplaces M ON M.Code = C.MarketplaceCode
WHERE C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')
ORDER BY C.MarketplaceCode, C.ERPCustomerID;
