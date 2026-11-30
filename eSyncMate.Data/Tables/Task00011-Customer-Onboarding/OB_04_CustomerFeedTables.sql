/* ==================================================================================================
   Task 00011 [P1-03]  Per-customer feed tables, feed view and nightly cleanup without hand edits   (APPLY)

   Today, for every new customer somebody has to
     - create two tables (SCSInventoryFeedData_<id> and SCSInventoryFeed_<id>_Log)
     - add the data table to the view VW_AllSCSInventoryFeedData by hand
     - add the customer id to the lists inside the two nightly cleanup procedures
   Forget one and the Inventory screen misses the customer, or its tables grow without limit.

   What this script installs
     fn_CustomerFeedTables()          the customers and their two tables (all customers + whatever the view reads today)
     Sp_RebuildAllFeedDataView        writes the view again as one UNION ALL over those data tables
     Sp_EnsureCustomerFeedTables      creates the two tables of ONE customer when missing, then rebuilds the view
     Sp_NightlyCleanup_DeleteCustomerFeedData / ...LogTables
                                      same logic and same 7 days as today; the customer list comes from the function

   What stays the same
     - no table is created, changed or emptied by this script
     - the view keeps every table it reads today (the rebuild never removes one); it only gains the data table of a
       customer that exists and was forgotten (the Plan grid shows any)
     - the cleanup procedures clean the same tables as today, plus tables of customers missing from the old lists

   Safe to re-run.

   HOW TO RUN
     1. As it is (@Apply = 0): dry run. Read the Plan grid: "View" and "Cleanup" columns must show no surprise.
     2. Set @Apply = 1 and run again. The current view and cleanup definitions are saved in ZDB_OB_04_Definitions first.
     3. Run OB_04_CustomerFeedTables_Verify.sql.
     Undo: OB_04_CustomerFeedTables_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;
SET NOEXEC OFF;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

DECLARE @ViewDef NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.VW_AllSCSInventoryFeedData'));
DECLARE @FeedDef NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_NightlyCleanup_DeleteCustomerFeedData'));
DECLARE @LogDef  NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_NightlyCleanup_DeleteCustomerLogTables'));
DECLARE @Stop NVARCHAR(400) = NULL;

IF @ViewDef IS NULL
    SET @Stop = 'view VW_AllSCSInventoryFeedData not found (or no permission to read its definition).';
ELSE IF OBJECT_ID('dbo.Sp_NightlyCleanup_PurgeOldRows') IS NULL
    SET @Stop = 'procedure Sp_NightlyCleanup_PurgeOldRows not found (the cleanup procedures call it).';

IF @Stop IS NOT NULL
BEGIN
    PRINT 'STOPPED: ' + @Stop + ' Nothing was changed.';
    SET NOEXEC ON;
END

/* ---- plan: one row per customer / table ---- */
;WITH Ids AS
(
    SELECT CAST(C.ERPCustomerID AS VARCHAR(50)) COLLATE DATABASE_DEFAULT AS CustomerID, 1 AS IsCustomer
    FROM dbo.Customers C WITH (NOLOCK)
    WHERE C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer') AND ISNULL(C.ERPCustomerID, '') <> '' AND C.ERPCustomerID NOT LIKE '%[^A-Za-z0-9_]%'
    UNION ALL
    SELECT CAST(STUFF(d.referenced_entity_name, 1, LEN('SCSInventoryFeedData_'), '') AS VARCHAR(50)) COLLATE DATABASE_DEFAULT, 0
    FROM sys.sql_expression_dependencies d
    WHERE d.referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData') AND d.referenced_entity_name LIKE 'SCSInventoryFeedData[_]%'
),
One AS
(
    SELECT CustomerID, MAX(IsCustomer) AS IsCustomer FROM Ids GROUP BY CustomerID
)
SELECT 'Plan' AS Step, O.CustomerID,
       CASE WHEN O.IsCustomer = 1 THEN 'customer' ELSE 'not in Customers (read by the view today)' END AS Kind,
       CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeedData_' + O.CustomerID), 'U') IS NOT NULL THEN 'yes' ELSE 'NO' END AS DataTable,
       CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeed_' + O.CustomerID + '_Log'), 'U') IS NOT NULL THEN 'yes' ELSE 'NO' END AS LogTable,
       CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeedData_' + O.CustomerID), 'U') IS NULL THEN 'no table - not in the view'
            WHEN EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d WHERE d.referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData')
                           AND d.referenced_entity_name = 'SCSInventoryFeedData_' + O.CustomerID COLLATE DATABASE_DEFAULT) THEN 'in the view - stays'
            ELSE 'WILL BE ADDED to the view' END AS [View],
       CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeedData_' + O.CustomerID), 'U') IS NULL THEN 'no table'
            WHEN CHARINDEX('(''' + O.CustomerID + ''')', ISNULL(@FeedDef, '')) > 0 OR ISNULL(@FeedDef, '') LIKE '%fn_CustomerFeedTables%' THEN 'cleaned today - stays'
            ELSE 'WILL BE CLEANED (data older than 7 days)' END AS [Cleanup data table],
       CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeed_' + O.CustomerID + '_Log'), 'U') IS NULL THEN 'no table'
            WHEN CHARINDEX('(''' + O.CustomerID + ''')', ISNULL(@LogDef, '')) > 0 OR ISNULL(@LogDef, '') LIKE '%fn_CustomerFeedTables%' THEN 'cleaned today - stays'
            ELSE 'WILL BE CLEANED (log older than 7 days)' END AS [Cleanup log table]
FROM One O
ORDER BY O.CustomerID;

SELECT 'Plan' AS Step, v.[Object],
       CASE WHEN OBJECT_ID('dbo.' + v.[Object]) IS NULL THEN 'will be created' ELSE 'will be replaced' END AS [Plan]
FROM (VALUES ('fn_CustomerFeedTables'), ('Sp_RebuildAllFeedDataView'), ('Sp_EnsureCustomerFeedTables'),
             ('Sp_NightlyCleanup_DeleteCustomerFeedData'), ('Sp_NightlyCleanup_DeleteCustomerLogTables'), ('VW_AllSCSInventoryFeedData')) v([Object]);

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    SET NOEXEC ON;
END

/* ---- apply: save the current definitions (only while they are still the hand-maintained versions) ---- */
IF OBJECT_ID('dbo.ZDB_OB_04_Definitions') IS NULL
    CREATE TABLE dbo.ZDB_OB_04_Definitions (Id INT IDENTITY PRIMARY KEY, ObjectName SYSNAME NOT NULL, BackupDate DATETIME NOT NULL DEFAULT GETDATE(),
                                            BackupBy NVARCHAR(128) NOT NULL DEFAULT SUSER_SNAME(), Definition NVARCHAR(MAX) NOT NULL);

IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView') IS NULL
    INSERT INTO dbo.ZDB_OB_04_Definitions (ObjectName, Definition) VALUES ('VW_AllSCSInventoryFeedData', @ViewDef);

IF @FeedDef IS NOT NULL AND @FeedDef NOT LIKE '%fn_CustomerFeedTables%'
    INSERT INTO dbo.ZDB_OB_04_Definitions (ObjectName, Definition) VALUES ('Sp_NightlyCleanup_DeleteCustomerFeedData', @FeedDef);

IF @LogDef IS NOT NULL AND @LogDef NOT LIKE '%fn_CustomerFeedTables%'
    INSERT INTO dbo.ZDB_OB_04_Definitions (ObjectName, Definition) VALUES ('Sp_NightlyCleanup_DeleteCustomerLogTables', @LogDef);
GO

CREATE OR ALTER FUNCTION dbo.fn_CustomerFeedTables()
RETURNS TABLE
AS
RETURN
(
    /* Task 00011 [P1-03]: the per-customer inventory tables. One row per customer id:
         - every customer of table Customers (not the two internal parties; ids with letters, digits and _ only)
         - plus every data table the view VW_AllSCSInventoryFeedData reads today, so nothing is ever dropped from it */
    WITH Ids AS
    (
        SELECT CAST(C.ERPCustomerID AS VARCHAR(50)) COLLATE DATABASE_DEFAULT AS CustomerID
        FROM dbo.Customers C WITH (NOLOCK)
        WHERE C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer') AND ISNULL(C.ERPCustomerID, '') <> '' AND C.ERPCustomerID NOT LIKE '%[^A-Za-z0-9_]%'
        UNION
        SELECT CAST(STUFF(d.referenced_entity_name, 1, LEN('SCSInventoryFeedData_'), '') AS VARCHAR(50)) COLLATE DATABASE_DEFAULT
        FROM sys.sql_expression_dependencies d
        WHERE d.referencing_id = OBJECT_ID('dbo.VW_AllSCSInventoryFeedData') AND d.referenced_entity_name LIKE 'SCSInventoryFeedData[_]%'
    )
    SELECT I.CustomerID,
           CAST('SCSInventoryFeedData_' + I.CustomerID AS SYSNAME) AS DataTable,
           CAST('SCSInventoryFeed_' + I.CustomerID + '_Log' AS SYSNAME) AS LogTable,
           CAST(CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeedData_' + I.CustomerID), 'U') IS NOT NULL THEN 1 ELSE 0 END AS BIT) AS HasDataTable,
           CAST(CASE WHEN OBJECT_ID('dbo.' + QUOTENAME('SCSInventoryFeed_' + I.CustomerID + '_Log'), 'U') IS NOT NULL THEN 1 ELSE 0 END AS BIT) AS HasLogTable
    FROM Ids I
);
GO

CREATE OR ALTER PROCEDURE dbo.Sp_RebuildAllFeedDataView
    @p_Silent       BIT = 0,              -- 1 = no result grid (for a caller that reads @p_TablesInView)
    @p_TablesInView INT = NULL OUTPUT
AS
BEGIN
    /* Task 00011 [P1-03]: writes VW_AllSCSInventoryFeedData again as UNION ALL over every per-customer data table
       (dbo.fn_CustomerFeedTables). A table without the eight expected columns is left out and reported. */
    SET NOCOUNT ON;

    DECLARE @Sql NVARCHAR(MAX) = NULL, @Count INT = 0, @Skipped NVARCHAR(MAX) = NULL;

    SELECT @Sql = ISNULL(@Sql + CHAR(13) + CHAR(10) + N'UNION ALL' + CHAR(13) + CHAR(10), N'')
                + N'SELECT Id, CustomerId, ItemId, [Type], [Data], BatchID, CreatedDate, CreatedBy FROM dbo.' + QUOTENAME(F.DataTable) + N' WITH (NOLOCK)',
           @Count = @Count + 1
    FROM dbo.fn_CustomerFeedTables() F
    WHERE F.HasDataTable = 1
      AND (SELECT COUNT(*) FROM sys.columns c
           WHERE c.object_id = OBJECT_ID('dbo.' + QUOTENAME(F.DataTable))
             AND c.name IN ('Id', 'CustomerId', 'ItemId', 'Type', 'Data', 'BatchID', 'CreatedDate', 'CreatedBy')) = 8
    ORDER BY F.CustomerID;

    SELECT @Skipped = STRING_AGG(CAST(F.DataTable AS NVARCHAR(MAX)), ', ')
    FROM dbo.fn_CustomerFeedTables() F
    WHERE F.HasDataTable = 1
      AND (SELECT COUNT(*) FROM sys.columns c
           WHERE c.object_id = OBJECT_ID('dbo.' + QUOTENAME(F.DataTable))
             AND c.name IN ('Id', 'CustomerId', 'ItemId', 'Type', 'Data', 'BatchID', 'CreatedDate', 'CreatedBy')) <> 8;

    IF @Count = 0
        THROW 51401, 'Sp_RebuildAllFeedDataView: no per-customer data table found. The view was not changed.', 1;

    SET @Sql = N'CREATE OR ALTER VIEW [dbo].[VW_AllSCSInventoryFeedData] AS' + CHAR(13) + CHAR(10) + @Sql;

    EXEC sys.sp_executesql @Sql;

    SET @p_TablesInView = @Count;

    IF ISNULL(@p_Silent, 0) = 0
        SELECT @Count AS TablesInView, ISNULL(@Skipped, '') AS SkippedTablesWithOtherColumns;
END
GO

CREATE OR ALTER PROCEDURE dbo.Sp_EnsureCustomerFeedTables
    @p_CustomerID VARCHAR(50)
AS
BEGIN
    /* Task 00011 [P1-03]: the two inventory tables of ONE customer. Creates what is missing (nothing when both exist),
       then rebuilds the view. The customer must exist in table Customers; its id becomes part of the table names, so
       only letters, digits and _ are accepted. */
    SET NOCOUNT ON;

    DECLARE @Id VARCHAR(50) = LTRIM(RTRIM(ISNULL(@p_CustomerID, '')));

    IF @Id = '' OR LEN(@Id) > 30 OR @Id LIKE '%[^A-Za-z0-9_]%'
        THROW 51402, 'Sp_EnsureCustomerFeedTables: customer id is empty, longer than 30 characters, or has characters other than letters, digits and _.', 1;

    IF NOT EXISTS (SELECT 1 FROM dbo.Customers C WITH (NOLOCK) WHERE C.ERPCustomerID = @Id)
        THROW 51403, 'Sp_EnsureCustomerFeedTables: this customer id is not in table Customers.', 1;

    DECLARE @Data SYSNAME = N'SCSInventoryFeedData_' + @Id;
    DECLARE @Log  SYSNAME = N'SCSInventoryFeed_' + @Id + N'_Log';
    DECLARE @Sql  NVARCHAR(MAX);
    DECLARE @DataCreated BIT = 0, @LogCreated BIT = 0;

    IF OBJECT_ID(N'dbo.' + QUOTENAME(@Data), 'U') IS NULL
    BEGIN
        SET @Sql = N'CREATE TABLE dbo.' + QUOTENAME(@Data) + N' (
            Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY, CustomerId VARCHAR(50) NULL, ItemId VARCHAR(50) NULL,
            [Type] VARCHAR(25) NULL, [Data] NVARCHAR(MAX) NULL, BatchID NVARCHAR(500) NULL,
            CreatedDate DATETIME NOT NULL DEFAULT GETDATE(), CreatedBy INT NOT NULL DEFAULT 1);
        CREATE NONCLUSTERED INDEX ' + QUOTENAME(N'IX_' + @Id + N'_FeedData_BatchID') + N' ON dbo.' + QUOTENAME(@Data) + N' (BatchID);
        CREATE NONCLUSTERED INDEX ' + QUOTENAME(N'IX_' + @Id + N'_FeedData_ItemId') + N' ON dbo.' + QUOTENAME(@Data) + N' (CustomerId, ItemId);';

        EXEC sys.sp_executesql @Sql;
        SET @DataCreated = 1;
    END

    IF OBJECT_ID(N'dbo.' + QUOTENAME(@Log), 'U') IS NULL
    BEGIN
        SET @Sql = N'CREATE TABLE dbo.' + QUOTENAME(@Log) + N' (
            LogID BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY, BatchID NVARCHAR(500) NOT NULL, LogType VARCHAR(20) NOT NULL,
            CustomerID VARCHAR(50) NULL, ItemId VARCHAR(50) NULL, CustomerItemCode VARCHAR(50) NULL,
            ETA_Date NVARCHAR(30) NULL, ETA_Qty INT NULL, Total_ATS INT NULL,
            ATS_L10 INT NULL, ATS_L21 INT NULL, ATS_L28 INT NULL, ATS_L29 INT NULL, ATS_L30 INT NULL, ATS_L34 INT NULL,
            ATS_L35 INT NULL, ATS_L36 INT NULL, ATS_L37 INT NULL, ATS_L40 INT NULL, ATS_L41 INT NULL, ATS_L55 INT NULL,
            ATS_L56 INT NULL, ATS_L57 INT NULL, ATS_L60 INT NULL, ATS_L65 INT NULL, ATS_L70 INT NULL, ATS_L91 INT NULL,
            LogDate DATETIME NOT NULL DEFAULT GETDATE(), [Status] VARCHAR(20) NULL);
        CREATE NONCLUSTERED INDEX ' + QUOTENAME(N'IX_' + @Id + N'_Log_BatchID') + N' ON dbo.' + QUOTENAME(@Log) + N' (BatchID);
        CREATE NONCLUSTERED INDEX ' + QUOTENAME(N'IX_' + @Id + N'_Log_ItemId') + N' ON dbo.' + QUOTENAME(@Log) + N' (ItemId);';

        EXEC sys.sp_executesql @Sql;
        SET @LogCreated = 1;
    END

    DECLARE @TablesInView INT;

    EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1, @p_TablesInView = @TablesInView OUTPUT;

    SELECT @Id AS CustomerID,
           @Data AS DataTable, CASE WHEN @DataCreated = 1 THEN 'created' ELSE 'already there' END AS DataTableState,
           @Log AS LogTable, CASE WHEN @LogCreated = 1 THEN 'created' ELSE 'already there' END AS LogTableState,
           @TablesInView AS TablesInView;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[Sp_NightlyCleanup_DeleteCustomerFeedData]
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Total      BIGINT = 0;
    DECLARE @Deleted    BIGINT;
    DECLARE @Failed     INT = 0;
    DECLARE @StepStart  DATETIME = GETDATE();
    DECLARE @Cutoff     DATETIME = DATEADD(DAY, -7, GETDATE());
    DECLARE @CustomerID SYSNAME;
    DECLARE @TableName  SYSNAME;
    DECLARE @Msg        NVARCHAR(400);

    SET @Msg = CONCAT('[', CONVERT(VARCHAR, GETDATE(), 120), '] Sp_NightlyCleanup_DeleteCustomerFeedData - START | Cutoff: ', CONVERT(VARCHAR, @Cutoff, 120));
    RAISERROR(@Msg, 0, 1) WITH NOWAIT;

    DECLARE @Customers TABLE (Seq INT IDENTITY(1,1), CustomerID SYSNAME);
    -- Task 00011 [P1-03]: no hard-coded customer list. Every customer whose table exists is cleaned, also a customer
    -- added later (dbo.fn_CustomerFeedTables = all customers + the tables the feed view already reads).
    INSERT INTO @Customers (CustomerID)
    SELECT F.CustomerID FROM dbo.fn_CustomerFeedTables() F WHERE F.HasDataTable = 1 ORDER BY F.CustomerID;

    DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT CustomerID FROM @Customers ORDER BY Seq;
    OPEN cur;
    FETCH NEXT FROM cur INTO @CustomerID;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @TableName = N'SCSInventoryFeedData_' + @CustomerID;

        IF OBJECT_ID(N'dbo.' + QUOTENAME(@TableName), N'U') IS NULL
        BEGIN
            SET @Msg = CONCAT('  ', @TableName, ': table not found - skipped.');
            RAISERROR(@Msg, 0, 1) WITH NOWAIT;
        END
        ELSE
        BEGIN
            BEGIN TRY
                EXEC dbo.Sp_NightlyCleanup_PurgeOldRows
                     @TableName = @TableName, @KeyColumn = N'Id', @DateColumn = N'CreatedDate',
                     @Cutoff = @Cutoff, @Deleted = @Deleted OUTPUT;
                SET @Total += @Deleted;
                SET @Msg = CONCAT('  ', @TableName, ': deleted ', @Deleted, ' rows.');
                RAISERROR(@Msg, 0, 1) WITH NOWAIT;
            END TRY
            BEGIN CATCH
                SET @Failed += 1;
                SET @Msg = CONCAT('  [ERROR] ', @TableName, ': ', ERROR_MESSAGE());
                RAISERROR(@Msg, 0, 1) WITH NOWAIT;
            END CATCH
        END

        FETCH NEXT FROM cur INTO @CustomerID;
    END

    CLOSE cur;
    DEALLOCATE cur;

    SET @Msg = CONCAT('[', CONVERT(VARCHAR, GETDATE(), 120), '] Sp_NightlyCleanup_DeleteCustomerFeedData - DONE. '
        , 'Total deleted: ', @Total, ' | Failed tables: ', @Failed
        , ' | Duration: ', DATEDIFF(SECOND, @StepStart, GETDATE()), 's');
    RAISERROR(@Msg, 0, 1) WITH NOWAIT;

    IF @Failed > 0
        THROW 50001, 'Sp_NightlyCleanup_DeleteCustomerFeedData: one or more tables failed - see messages.', 1;
END
GO

CREATE OR ALTER PROCEDURE [dbo].[Sp_NightlyCleanup_DeleteCustomerLogTables]
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @Total      BIGINT = 0;
    DECLARE @Deleted    BIGINT;
    DECLARE @Failed     INT = 0;
    DECLARE @StepStart  DATETIME = GETDATE();
    DECLARE @Cutoff     DATETIME = DATEADD(DAY, -7, GETDATE());
    DECLARE @CustomerID SYSNAME;
    DECLARE @TableName  SYSNAME;
    DECLARE @Msg        NVARCHAR(400);

    SET @Msg = CONCAT('[', CONVERT(VARCHAR, GETDATE(), 120), '] Sp_NightlyCleanup_DeleteCustomerLogTables - START | Cutoff: ', CONVERT(VARCHAR, @Cutoff, 120));
    RAISERROR(@Msg, 0, 1) WITH NOWAIT;

    DECLARE @Customers TABLE (Seq INT IDENTITY(1,1), CustomerID SYSNAME);
    -- Task 00011 [P1-03]: no hard-coded customer list. Every customer whose table exists is cleaned, also a customer
    -- added later (dbo.fn_CustomerFeedTables = all customers + the tables the feed view already reads).
    INSERT INTO @Customers (CustomerID)
    SELECT F.CustomerID FROM dbo.fn_CustomerFeedTables() F WHERE F.HasLogTable = 1 ORDER BY F.CustomerID;

    DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT CustomerID FROM @Customers ORDER BY Seq;
    OPEN cur;
    FETCH NEXT FROM cur INTO @CustomerID;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @TableName = N'SCSInventoryFeed_' + @CustomerID + N'_Log';

        IF OBJECT_ID(N'dbo.' + QUOTENAME(@TableName), N'U') IS NULL
        BEGIN
            SET @Msg = CONCAT('  ', @TableName, ': table not found - skipped.');
            RAISERROR(@Msg, 0, 1) WITH NOWAIT;
        END
        ELSE
        BEGIN
            BEGIN TRY
                EXEC dbo.Sp_NightlyCleanup_PurgeOldRows
                     @TableName = @TableName, @KeyColumn = N'LogID', @DateColumn = N'LogDate',
                     @Cutoff = @Cutoff, @Deleted = @Deleted OUTPUT;
                SET @Total += @Deleted;
                SET @Msg = CONCAT('  ', @TableName, ': deleted ', @Deleted, ' rows.');
                RAISERROR(@Msg, 0, 1) WITH NOWAIT;
            END TRY
            BEGIN CATCH
                SET @Failed += 1;
                SET @Msg = CONCAT('  [ERROR] ', @TableName, ': ', ERROR_MESSAGE());
                RAISERROR(@Msg, 0, 1) WITH NOWAIT;
            END CATCH
        END

        FETCH NEXT FROM cur INTO @CustomerID;
    END

    CLOSE cur;
    DEALLOCATE cur;

    SET @Msg = CONCAT('[', CONVERT(VARCHAR, GETDATE(), 120), '] Sp_NightlyCleanup_DeleteCustomerLogTables - DONE. '
        , 'Total deleted: ', @Total, ' | Failed tables: ', @Failed
        , ' | Duration: ', DATEDIFF(SECOND, @StepStart, GETDATE()), 's');
    RAISERROR(@Msg, 0, 1) WITH NOWAIT;

    IF @Failed > 0
        THROW 50001, 'Sp_NightlyCleanup_DeleteCustomerLogTables: one or more tables failed - see messages.', 1;
END
GO

-- the view once, so it follows the function from now on (keeps every table it reads today)
EXEC dbo.Sp_RebuildAllFeedDataView;
GO

SET NOEXEC OFF;
GO

SELECT CASE WHEN OBJECT_ID('dbo.Sp_EnsureCustomerFeedTables') IS NOT NULL AND OBJECT_DEFINITION(OBJECT_ID('dbo.Sp_NightlyCleanup_DeleteCustomerFeedData')) LIKE '%fn_CustomerFeedTables%'
            THEN 'OB_04 is APPLIED. Run OB_04_CustomerFeedTables_Verify.sql'
            ELSE 'OB_04 is NOT applied (dry run, or stopped).' END AS Result;
