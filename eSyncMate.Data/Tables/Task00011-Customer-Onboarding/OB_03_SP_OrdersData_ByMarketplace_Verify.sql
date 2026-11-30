/* ==================================================================================================
   Task 00011 [P1-02b]  SP_OrdersData - ASN mode by marketplace   (VERIFY, read only)

   Grid 1: which version of the procedure is installed, and the fallback setting.
   Grid 2: THE PROOF ON REAL DATA. For every customer the procedure is called twice in ASN mode, exactly as
           the ASN routes call it (order status SYNCED): once with the former customer-id branches
           (@p_Legacy = 1) and once with the marketplace version (@p_Legacy = 0). Both results are compared.
              Result = SAME        the shipments waiting to be sent get the same rows and codes
              Result = DIFFERENT   stop: send the grid to the developer (the row counts show how many differ)
           WAL4001MP: the former procedure returned its rows and, as a second result set, the same shipments in the
           Target format. The route never read the second set. It is reported as SAME with a note.
           Customers with 0 waiting rows are "SAME (nothing waiting)": run it again when shipments are waiting.
   The calls only SELECT. Nothing is sent to a marketplace and no order is changed.
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @OrderStatus VARCHAR(25) = 'SYNCED';   -- what the ASN routes pass. Another status (e.g. 'SHIPPED') compares more history rows.

DECLARE @Def NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.SP_OrdersData'));

SELECT CASE WHEN @Def LIKE '%fn_ResolveCarrierCode%' THEN 'marketplace version (OB_03 applied)' ELSE 'customer-id version (OB_03 NOT applied)' END AS [SP_OrdersData],
       ISNULL((SELECT TOP 1 TagValue FROM ApplicationSettings WITH (NOLOCK) WHERE TagName = 'OrdersDataLegacyAsn'), '(not set = new mode)') AS [Setting OrdersDataLegacyAsn],
       CASE WHEN EXISTS (SELECT 1 FROM ApplicationSettings WITH (NOLOCK) WHERE TagName = 'OrdersDataLegacyAsn' AND LTRIM(RTRIM(TagValue)) IN ('1', 'true'))
            THEN 'FORMER customer-id branches are in use' ELSE 'marketplace mode is in use' END AS [In use now];

IF @Def IS NULL OR @Def NOT LIKE '%fn_ResolveCarrierCode%'
BEGIN
    PRINT 'OB_03 is not applied: nothing to compare.';
    RETURN;
END

CREATE TABLE #Result (ERPCustomerID VARCHAR(50), MarketplaceCode VARCHAR(30), AsnShape VARCHAR(30), RowsOld INT, RowsNew INT, OnlyInOld INT, OnlyInNew INT, Result NVARCHAR(400));

DECLARE @Customer VARCHAR(50), @Market VARCHAR(30), @Shape VARCHAR(30), @Cols INT, @ColList NVARCHAR(MAX), @Sql NVARCHAR(MAX), @i INT;

DECLARE c CURSOR LOCAL FAST_FORWARD FOR
    SELECT C.ERPCustomerID, C.MarketplaceCode, ISNULL(M.AsnShape, 'TARGETPLUS')
    FROM dbo.Customers C WITH (NOLOCK)
        LEFT JOIN dbo.Marketplaces M ON M.Code = C.MarketplaceCode
    WHERE C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')
    ORDER BY C.ERPCustomerID;

OPEN c;
FETCH NEXT FROM c INTO @Customer, @Market, @Shape;

WHILE @@FETCH_STATUS = 0
BEGIN
    -- number of columns of the ASN result for this shape
    SET @Cols = CASE @Shape WHEN 'WALMART' THEN 10 WHEN 'MIRAKL_BASIC' THEN 11 WHEN 'KNOT' THEN 12 WHEN 'AMAZON' THEN 13 WHEN 'MICHAELS' THEN 13 WHEN 'SHOPIFY' THEN 13 ELSE 10 END;
    SET @ColList = N''; SET @i = 1;

    WHILE @i <= @Cols
    BEGIN
        SET @ColList += CASE WHEN @i > 1 THEN N', ' ELSE N'' END + N'c' + CAST(@i AS NVARCHAR(5)) + N' NVARCHAR(500) NULL';
        SET @i += 1;
    END

    SET @Sql = N'
        CREATE TABLE #o (' + @ColList + N');
        CREATE TABLE #n (' + @ColList + N');

        INSERT INTO #o EXEC dbo.SP_OrdersData @p_CustomerID = @c, @p_DataType = ''ERPASN-JSON'', @p_OrderStatus = @st, @p_OrderDataStatus = ''ASNGEN'', @p_Legacy = 1;
        INSERT INTO #n EXEC dbo.SP_OrdersData @p_CustomerID = @c, @p_DataType = ''ERPASN-JSON'', @p_OrderStatus = @st, @p_OrderDataStatus = ''ASNGEN'', @p_Legacy = 0;

        -- the former WAL4001MP branch returned its rows twice (own branch + Target branch): compare distinct rows
        INSERT INTO #Result (ERPCustomerID, MarketplaceCode, AsnShape, RowsOld, RowsNew, OnlyInOld, OnlyInNew)
        SELECT @c, @m, @s,
               (SELECT COUNT(*) FROM (SELECT DISTINCT * FROM #o) x),
               (SELECT COUNT(*) FROM (SELECT DISTINCT * FROM #n) x),
               (SELECT COUNT(*) FROM (SELECT * FROM #o EXCEPT SELECT * FROM #n) x),
               (SELECT COUNT(*) FROM (SELECT * FROM #n EXCEPT SELECT * FROM #o) x);';

    BEGIN TRY
        EXEC sys.sp_executesql @Sql, N'@c VARCHAR(50), @m VARCHAR(30), @s VARCHAR(30), @st VARCHAR(25)', @c = @Customer, @m = @Market, @s = @Shape, @st = @OrderStatus;
    END TRY
    BEGIN CATCH
        INSERT INTO #Result (ERPCustomerID, MarketplaceCode, AsnShape, Result)
        VALUES (@Customer, @Market, @Shape, N'DIFFERENT: could not compare - ' + LEFT(ERROR_MESSAGE(), 300));
    END CATCH

    FETCH NEXT FROM c INTO @Customer, @Market, @Shape;
END

CLOSE c;
DEALLOCATE c;

UPDATE #Result
SET Result = CASE WHEN OnlyInOld = 0 AND OnlyInNew = 0 AND RowsOld = 0 THEN N'SAME (nothing waiting)'
                  WHEN OnlyInOld = 0 AND OnlyInNew = 0 THEN N'SAME'
                  -- known: for WAL4001MP the former procedure returned a SECOND result set (the Target branch ran as well).
                  -- The ASN route reads the first one only. Those extra rows show up here as "OnlyInOld" = one per row.
                  WHEN ERPCustomerID = 'WAL4001MP' AND OnlyInNew = 0 AND OnlyInOld = RowsNew AND RowsOld = 2 * RowsNew
                       THEN N'SAME (the former 2nd result set of the Target branch is gone, as intended)'
                  ELSE N'DIFFERENT' END
WHERE Result IS NULL;

SELECT ERPCustomerID, MarketplaceCode, AsnShape, RowsOld AS [Waiting rows (former)], RowsNew AS [Waiting rows (marketplace)], OnlyInOld, OnlyInNew, Result
FROM #Result
ORDER BY CASE WHEN Result LIKE 'DIFFERENT%' THEN 0 ELSE 1 END, ERPCustomerID;

DROP TABLE #Result;
