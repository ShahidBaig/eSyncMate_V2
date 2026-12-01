/* ==================================================================================================
   Task 00011 [P1-02a]  CarrierCodeMappings + fn_ResolveCarrierCode   (REVERT)

   Drops the function and the table again. It stops while SP_OrdersData (or anything else) still calls the
   function: revert OB_03 first.

   HOW TO RUN:  1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = revert

DECLARE @UsedBy NVARCHAR(MAX) =
    (SELECT STRING_AGG(CAST(OBJECT_NAME(m.object_id) AS NVARCHAR(MAX)), ', ')
     FROM sys.sql_modules m
     WHERE (m.definition LIKE '%fn_ResolveCarrierCode%' OR m.definition LIKE '%CarrierCodeMappings%')
       AND m.object_id <> ISNULL(OBJECT_ID('dbo.fn_ResolveCarrierCode'), 0));

SELECT 'Function fn_ResolveCarrierCode' AS [Object], CASE WHEN OBJECT_ID('dbo.fn_ResolveCarrierCode') IS NOT NULL THEN 'will be dropped' ELSE 'not there' END AS [Plan]
UNION ALL
SELECT 'Table CarrierCodeMappings', CASE WHEN OBJECT_ID('dbo.CarrierCodeMappings') IS NOT NULL THEN 'will be dropped (with its rows)' ELSE 'not there' END
UNION ALL
SELECT 'Used by procedures / views', ISNULL(@UsedBy, 'none');

IF @UsedBy IS NOT NULL
BEGIN
    PRINT 'STOPPED: other objects still use them. Revert OB_03 first. Nothing was changed.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID('dbo.fn_ResolveCarrierCode') IS NOT NULL
        EXEC sys.sp_executesql N'DROP FUNCTION dbo.fn_ResolveCarrierCode;';

    IF OBJECT_ID('dbo.CarrierCodeMappings') IS NOT NULL
        EXEC sys.sp_executesql N'DROP TABLE dbo.CarrierCodeMappings;';

    COMMIT TRANSACTION;

    PRINT 'REVERTED: function and table removed.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
