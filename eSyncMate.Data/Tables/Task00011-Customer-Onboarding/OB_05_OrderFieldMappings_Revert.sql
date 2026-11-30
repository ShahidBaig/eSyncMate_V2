/* ==================================================================================================
   Task 00011 [P1-04]  OrderFieldMappings - marketplace defaults   (REVERT)

   Puts Sp_GetOrderFieldMappings back to the saved definition, drops fn_OrderFieldMappingsFor, deletes the
   marketplace rows (CustomerID NULL), makes CustomerID NOT NULL again and drops the column MarketplaceCode.
   Customer rows are not touched. After the revert a customer without own rows has no shipping fields again.
   The API of this task works with and without these objects.

   HOW TO RUN:  1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = revert

IF COL_LENGTH('dbo.OrderFieldMappings', 'MarketplaceCode') IS NULL AND OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NULL
BEGIN
    PRINT 'OB_05 is not applied here. Nothing to revert.';
    RETURN;
END

DECLARE @OldSp NVARCHAR(MAX) = NULL, @Defaults INT = 0;

IF OBJECT_ID('dbo.ZDB_OB_05_Definitions') IS NOT NULL
    SELECT TOP 1 @OldSp = Definition FROM dbo.ZDB_OB_05_Definitions WHERE ObjectName = 'Sp_GetOrderFieldMappings' ORDER BY Id;

IF COL_LENGTH('dbo.OrderFieldMappings', 'MarketplaceCode') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT @n = COUNT(*) FROM dbo.OrderFieldMappings WHERE CustomerID IS NULL', N'@n INT OUTPUT', @n = @Defaults OUTPUT;

SELECT v.[Object], v.[Plan]
FROM (VALUES ('Procedure Sp_GetOrderFieldMappings', CASE WHEN @OldSp IS NULL THEN 'NO saved definition - cannot be restored' ELSE 'will be restored from the saved definition' END),
             ('Function fn_OrderFieldMappingsFor',  CASE WHEN OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NULL THEN 'not there' ELSE 'will be dropped' END),
             ('Marketplace rows (CustomerID NULL)', CAST(@Defaults AS VARCHAR(10)) + ' row(s) will be deleted'),
             ('Column CustomerID',                  'NOT NULL again'),
             ('Column MarketplaceCode',             'will be dropped')) v([Object], [Plan]);

IF @OldSp IS NULL
BEGIN
    PRINT 'STOPPED: no saved definition of Sp_GetOrderFieldMappings. Nothing was changed.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

DECLARE @Pos INT = PATINDEX('%CREATE%PROC%Sp_GetOrderFieldMappings%', @OldSp);
DECLARE @ProcPos INT = CHARINDEX('PROC', UPPER(@OldSp), @Pos);

IF @Pos = 0 OR @ProcPos = 0 OR @ProcPos - @Pos > 30
    THROW 51501, 'CREATE PROCEDURE not found where expected in the saved definition. Nothing was changed.', 1;

SET @OldSp = STUFF(@OldSp, @Pos, @ProcPos - @Pos, 'ALTER ');

BEGIN TRY
    BEGIN TRANSACTION;

    EXEC sys.sp_executesql @OldSp;

    IF OBJECT_ID('dbo.fn_OrderFieldMappingsFor') IS NOT NULL
        EXEC sys.sp_executesql N'DROP FUNCTION dbo.fn_OrderFieldMappingsFor;';

    IF COL_LENGTH('dbo.OrderFieldMappings', 'MarketplaceCode') IS NOT NULL
    BEGIN
        EXEC sys.sp_executesql N'DELETE FROM dbo.OrderFieldMappings WHERE CustomerID IS NULL;';

        -- SQL Server does not change a column back to NOT NULL while an index uses it: drop the index, change, create it again
        DECLARE @HadIndex BIT = CASE WHEN EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.OrderFieldMappings') AND name = 'IX_OrderFieldMappings_Customer_Field') THEN 1 ELSE 0 END;

        IF @HadIndex = 1
            EXEC sys.sp_executesql N'DROP INDEX IX_OrderFieldMappings_Customer_Field ON dbo.OrderFieldMappings;';

        EXEC sys.sp_executesql N'ALTER TABLE dbo.OrderFieldMappings ALTER COLUMN CustomerID VARCHAR(50) NOT NULL;';

        IF @HadIndex = 1
            EXEC sys.sp_executesql N'CREATE INDEX IX_OrderFieldMappings_Customer_Field ON dbo.OrderFieldMappings (CustomerID, FieldName, Priority) INCLUDE (ReadPath, WritePath, ValueType, IsActive);';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.OrderFieldMappings DROP COLUMN MarketplaceCode;';
    END

    COMMIT TRANSACTION;

    PRINT 'REVERTED.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
