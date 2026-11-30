/* Task 00011 [P0-02]: this is the LIVE definition at the client (ESYNCMATE), scripted in SSMS on 2026-11-30.
   It replaced the older repo copy. Keep it equal to production: change it only together with a deployment script. */

-- ============================================================
-- 2 of 2 : Sp_NightlyCleanup_DeleteCustomerLogTables
-- ============================================================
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

    SET @Msg = CONCAT('[', CONVERT(VARCHAR, GETDATE(), 120), '] Sp_NightlyCleanup_DeleteCustomerLogTables — START | Cutoff: ', CONVERT(VARCHAR, @Cutoff, 120));
    RAISERROR(@Msg, 0, 1) WITH NOWAIT;

    DECLARE @Customers TABLE (Seq INT IDENTITY(1,1), CustomerID SYSNAME);
    INSERT INTO @Customers (CustomerID) VALUES
        ('TAR6266P'), ('TAR6266PAH'), ('WAL4001MP'), ('WAL4001MPCA'), ('MAC0149M'),
        ('LOW2221MP'), ('AMA1005'), ('AMA1006'), ('AMA1000'), ('KNO8068'),
        ('MIC1300MP'), ('MOR4778'), ('WKE1000');

    DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
        SELECT CustomerID FROM @Customers ORDER BY Seq;
    OPEN cur;
    FETCH NEXT FROM cur INTO @CustomerID;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @TableName = N'SCSInventoryFeed_' + @CustomerID + N'_Log';

        IF OBJECT_ID(N'dbo.' + QUOTENAME(@TableName), N'U') IS NULL
        BEGIN
            SET @Msg = CONCAT('  ', @TableName, ': table not found — skipped.');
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

    SET @Msg = CONCAT('[', CONVERT(VARCHAR, GETDATE(), 120), '] Sp_NightlyCleanup_DeleteCustomerLogTables — DONE. '
        , 'Total deleted: ', @Total, ' | Failed tables: ', @Failed
        , ' | Duration: ', DATEDIFF(SECOND, @StepStart, GETDATE()), 's');
    RAISERROR(@Msg, 0, 1) WITH NOWAIT;

    IF @Failed > 0
        THROW 50001, 'Sp_NightlyCleanup_DeleteCustomerLogTables: one or more tables failed — see messages.', 1;
END
