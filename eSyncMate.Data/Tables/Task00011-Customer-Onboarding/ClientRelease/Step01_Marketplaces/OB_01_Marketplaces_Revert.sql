/* ==================================================================================================
   Task 00011 [P1-01]  Marketplaces table + Customers.MarketplaceCode   (REVERT)

   Removes what OB_01_Marketplaces.sql added: the column Customers.MarketplaceCode and the table Marketplaces.
   Run it only while nothing else uses them. It stops when a later script of this task already depends on
   them (SP_OrdersData or Sp_ProductPrices reading Marketplaces / MarketplaceCode).

   HOW TO RUN
     1. As it is (@Apply = 0): dry run.
     2. Set @Apply = 1 and run again.
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = revert

DECLARE @UsedBy NVARCHAR(MAX) =
    (SELECT STRING_AGG(CAST(OBJECT_NAME(m.object_id) AS NVARCHAR(MAX)), ', ')
     FROM sys.sql_modules m
     WHERE m.definition LIKE '%MarketplaceCode%' OR m.definition LIKE '%dbo.Marketplaces%' OR m.definition LIKE '%[[]Marketplaces]%');

SELECT 'Table Marketplaces' AS [Object], CASE WHEN OBJECT_ID('dbo.Marketplaces') IS NOT NULL THEN 'will be dropped' ELSE 'not there' END AS [Plan]
UNION ALL
SELECT 'Column Customers.MarketplaceCode', CASE WHEN COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NOT NULL THEN 'will be dropped' ELSE 'not there' END
UNION ALL
SELECT 'Used by procedures / views', ISNULL(@UsedBy, 'none');

IF @UsedBy IS NOT NULL
BEGIN
    PRINT 'STOPPED: procedures or views already read these objects. Revert those scripts first. Nothing was changed.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

BEGIN TRY
    BEGIN TRANSACTION;

    IF COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NOT NULL
        EXEC sys.sp_executesql N'ALTER TABLE dbo.Customers DROP COLUMN MarketplaceCode;';

    IF OBJECT_ID('dbo.Marketplaces') IS NOT NULL
        EXEC sys.sp_executesql N'DROP TABLE dbo.Marketplaces;';

    COMMIT TRANSACTION;

    PRINT 'REVERTED: column and table removed.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
