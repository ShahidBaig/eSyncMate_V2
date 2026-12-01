/* ==================================================================================================
   Task 00011 [P1-03]  Per-customer feed tables, feed view and nightly cleanup   (VERIFY, read only)

   Grid 1: the five objects are installed.
   Grid 2: one row per customer: its two tables, whether the view reads the data table, and whether the two
           nightly cleanups will clean its tables. Check = OK for every customer that has its tables.
   Grid 3: tables the view read BEFORE the change (saved definition) that it does not read now.
           Expected: no rows (the rebuild never removes a table).
   The cleanup procedures are NOT executed by this script.
   ================================================================================================== */

SET NOCOUNT ON;

SELECT v.[Object],
       CASE WHEN OBJECT_ID('dbo.' + v.[Object]) IS NULL THEN 'MISSING'
            WHEN v.NeedsFunction = 1 AND OBJECT_DEFINITION(OBJECT_ID('dbo.' + v.[Object])) NOT LIKE '%fn_CustomerFeedTables%' THEN 'OLD VERSION (hard-coded list)'
            ELSE 'OK' END AS State
FROM (VALUES ('fn_CustomerFeedTables', 0), ('Sp_RebuildAllFeedDataView', 0), ('Sp_EnsureCustomerFeedTables', 0),
             ('Sp_NightlyCleanup_DeleteCustomerFeedData', 1), ('Sp_NightlyCleanup_DeleteCustomerLogTables', 1)) v([Object], NeedsFunction);

IF OBJECT_ID('dbo.fn_CustomerFeedTables') IS NULL
BEGIN
    PRINT 'Not applied yet: run OB_04_CustomerFeedTables.sql with @Apply = 1 first.';
    RETURN;
END

EXEC sys.sp_executesql N'
    SELECT F.CustomerID,
           CASE WHEN F.HasDataTable = 1 THEN ''yes'' ELSE ''NO'' END AS DataTable,
           CASE WHEN F.HasLogTable = 1 THEN ''yes'' ELSE ''NO'' END AS LogTable,
           CASE WHEN EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d WHERE d.referencing_id = OBJECT_ID(''dbo.VW_AllSCSInventoryFeedData'')
                               AND d.referenced_entity_name = F.DataTable COLLATE DATABASE_DEFAULT) THEN ''yes'' ELSE ''NO'' END AS InView,
           CASE WHEN F.HasDataTable = 1 THEN ''yes'' ELSE ''-'' END AS CleanupData,
           CASE WHEN F.HasLogTable = 1 THEN ''yes'' ELSE ''-'' END AS CleanupLog,
           CASE WHEN F.HasDataTable = 0 AND F.HasLogTable = 0 THEN ''no tables yet (EXEC Sp_EnsureCustomerFeedTables creates them)''
                WHEN F.HasDataTable = 1 AND NOT EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d WHERE d.referencing_id = OBJECT_ID(''dbo.VW_AllSCSInventoryFeedData'')
                               AND d.referenced_entity_name = F.DataTable COLLATE DATABASE_DEFAULT) THEN ''DATA TABLE NOT IN THE VIEW - run EXEC Sp_RebuildAllFeedDataView''
                WHEN F.HasDataTable = 0 OR F.HasLogTable = 0 THEN ''one table missing (as before this change)''
                ELSE ''OK'' END AS [Check]
    FROM dbo.fn_CustomerFeedTables() F
    ORDER BY F.CustomerID;';

IF OBJECT_ID('dbo.ZDB_OB_04_Definitions') IS NOT NULL
    EXEC sys.sp_executesql N'
        DECLARE @Old NVARCHAR(MAX) = (SELECT TOP 1 Definition FROM dbo.ZDB_OB_04_Definitions WHERE ObjectName = ''VW_AllSCSInventoryFeedData'' ORDER BY Id);

        SELECT t.name AS [Table the view read before and does not read now]
        FROM sys.tables t
        WHERE t.name LIKE ''SCSInventoryFeedData[_]%''
          AND (@Old LIKE ''%dbo.'' + t.name + ''[^A-Za-z0-9_]%'' OR @Old LIKE ''%dbo.[[]'' + t.name + '']%'')
          AND NOT EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d WHERE d.referencing_id = OBJECT_ID(''dbo.VW_AllSCSInventoryFeedData'')
                            AND d.referenced_entity_name = t.name);';
