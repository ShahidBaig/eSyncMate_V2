/* ==================================================================================================
   Task 00011 [P1-03]  Per-customer feed tables, feed view and nightly cleanup   (REVERT)

   Puts the view and the two cleanup procedures back to the definitions saved by OB_04 (the FIRST saved row of
   each in ZDB_OB_04_Definitions = the hand-maintained version) and drops the three new objects.
   No table is dropped: tables created meanwhile by Sp_EnsureCustomerFeedTables stay, but after the revert the
   old view and the old cleanup lists do not know them.

   HOW TO RUN:  1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = revert

IF OBJECT_ID('dbo.ZDB_OB_04_Definitions') IS NULL
BEGIN
    PRINT 'No backup table: OB_04 was never applied here. Nothing to revert.';
    RETURN;
END

DECLARE @Restore TABLE (ObjectName SYSNAME, Definition NVARCHAR(MAX), BackupDate DATETIME);

INSERT INTO @Restore (ObjectName, Definition, BackupDate)
SELECT B.ObjectName, B.Definition, B.BackupDate
FROM dbo.ZDB_OB_04_Definitions B
WHERE B.Id = (SELECT MIN(X.Id) FROM dbo.ZDB_OB_04_Definitions X WHERE X.ObjectName = B.ObjectName);

SELECT R.ObjectName, R.BackupDate, LEN(R.Definition) AS SavedLength, 'will be restored' AS [Plan] FROM @Restore R
UNION ALL
SELECT v.n, NULL, NULL, CASE WHEN OBJECT_ID('dbo.' + v.n) IS NOT NULL THEN 'will be dropped' ELSE 'not there' END
FROM (VALUES ('Sp_EnsureCustomerFeedTables'), ('Sp_RebuildAllFeedDataView'), ('fn_CustomerFeedTables')) v(n);

-- data tables that exist now but are unknown to the saved view (they would disappear from the Inventory screen)
SELECT F.DataTable AS [Data table NOT in the saved view]
FROM sys.tables T
    CROSS APPLY (SELECT T.name AS DataTable) F
WHERE T.name LIKE 'SCSInventoryFeedData[_]%'
  AND EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d WHERE d.referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData') AND d.referenced_entity_name = T.name)
  AND NOT EXISTS (SELECT 1 FROM @Restore R WHERE R.ObjectName = 'VW_AllSCSInventoryFeedData'
                    AND (R.Definition LIKE '%dbo.' + T.name + '[^A-Za-z0-9_]%' OR R.Definition LIKE '%dbo.[[]' + T.name + ']%'));

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

DECLARE @Name SYSNAME, @Def NVARCHAR(MAX), @Pos INT, @Next INT;

DECLARE r CURSOR LOCAL FAST_FORWARD FOR SELECT ObjectName, Definition FROM @Restore;
OPEN r;
FETCH NEXT FROM r INTO @Name, @Def;

WHILE @@FETCH_STATUS = 0
BEGIN
    -- CREATE [OR ALTER] PROCEDURE / VIEW -> ALTER
    SET @Pos = PATINDEX('%CREATE%' + @Name + '%', @Def);
    SET @Next = CASE WHEN CHARINDEX('PROC', UPPER(@Def), @Pos) BETWEEN 1 AND @Pos + 30 THEN CHARINDEX('PROC', UPPER(@Def), @Pos) ELSE CHARINDEX('VIEW', UPPER(@Def), @Pos) END;

    IF @Pos = 0 OR @Next = 0 OR @Next - @Pos > 30
    BEGIN
        CLOSE r; DEALLOCATE r;
        THROW 51410, 'CREATE PROCEDURE / VIEW not found where expected in a saved definition. Stopped; check which objects were restored.', 1;
    END

    SET @Def = STUFF(@Def, @Pos, @Next - @Pos, 'ALTER ');

    EXEC sys.sp_executesql @Def;

    FETCH NEXT FROM r INTO @Name, @Def;
END

CLOSE r;
DEALLOCATE r;

IF OBJECT_ID('dbo.Sp_EnsureCustomerFeedTables') IS NOT NULL DROP PROCEDURE dbo.Sp_EnsureCustomerFeedTables;
IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView') IS NOT NULL DROP PROCEDURE dbo.Sp_RebuildAllFeedDataView;
IF OBJECT_ID('dbo.fn_CustomerFeedTables') IS NOT NULL DROP FUNCTION dbo.fn_CustomerFeedTables;

PRINT 'REVERTED: view and cleanup procedures are back to the saved definitions; the three new objects are dropped.';
