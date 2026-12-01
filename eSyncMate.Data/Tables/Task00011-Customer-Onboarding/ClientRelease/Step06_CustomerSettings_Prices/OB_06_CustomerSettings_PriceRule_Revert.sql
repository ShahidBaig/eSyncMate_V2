/* ==================================================================================================
   Task 00011 [P1-05]  Customer settings (Amazon seller id) and price auto-approve by marketplace   (REVERT)

   Puts Sp_GetAmazonSellerId and Sp_ProductPrices back to the definitions saved by OB_06 (first saved row of each).
   The table CustomerSettings is dropped only when it holds nothing but the amazon.sellerId rows; otherwise it stays.
   The marketplace flags (Marketplaces.AutoApprovePrices) are left as they are: the restored procedure does not read them.

   HOW TO RUN:  1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = revert

IF OBJECT_ID('dbo.ZDB_OB_06_Definitions') IS NULL
BEGIN
    PRINT 'No backup table: OB_06 was never applied here. Nothing to revert.';
    RETURN;
END

DECLARE @Restore TABLE (ObjectName SYSNAME, Definition NVARCHAR(MAX), BackupDate DATETIME);

INSERT INTO @Restore (ObjectName, Definition, BackupDate)
SELECT B.ObjectName, B.Definition, B.BackupDate
FROM dbo.ZDB_OB_06_Definitions B
WHERE B.Id = (SELECT MIN(X.Id) FROM dbo.ZDB_OB_06_Definitions X WHERE X.ObjectName = B.ObjectName);

DECLARE @OtherSettings INT = 0;

IF OBJECT_ID('dbo.CustomerSettings') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT @n = COUNT(*) FROM dbo.CustomerSettings WHERE SettingKey <> ''amazon.sellerId''', N'@n INT OUTPUT', @n = @OtherSettings OUTPUT;

SELECT R.ObjectName AS [Object], 'will be restored (saved ' + CONVERT(VARCHAR(19), R.BackupDate, 120) + ')' AS [Plan] FROM @Restore R
UNION ALL
SELECT 'Table CustomerSettings', CASE WHEN OBJECT_ID('dbo.CustomerSettings') IS NULL THEN 'not there'
                                      WHEN @OtherSettings > 0 THEN 'STAYS: it holds ' + CAST(@OtherSettings AS VARCHAR(10)) + ' other setting(s)'
                                      ELSE 'will be dropped' END;

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

DECLARE @Name SYSNAME, @Def NVARCHAR(MAX), @Pos INT, @ProcPos INT, @NamePos INT, @Back INT, @Head NVARCHAR(MAX);

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE r CURSOR LOCAL FAST_FORWARD FOR SELECT ObjectName, Definition FROM @Restore;
    OPEN r;
    FETCH NEXT FROM r INTO @Name, @Def;

    WHILE @@FETCH_STATUS = 0
    BEGIN
        -- The header is the CREATE that stands right before "PROCEDURE [dbo].[<name>]". A comment above it may contain
        -- the words CREATE / ALTER / PROCEDURE too, so the search starts at the name and goes backwards.
        SET @NamePos = CHARINDEX('[dbo].[' + @Name + ']', @Def);
        IF @NamePos = 0 SET @NamePos = CHARINDEX('dbo.' + @Name, @Def);

        IF @NamePos = 0
            THROW 51601, 'Procedure name not found in a saved definition. Nothing was changed.', 1;

        SET @Head = UPPER(LEFT(@Def, @NamePos - 1));
        SET @Back = CHARINDEX('ETAERC', REVERSE(@Head));                      -- "CREATE" backwards

        IF @Back = 0 OR @Back > 40
            THROW 51602, 'CREATE not found right before the procedure name in a saved definition. Nothing was changed.', 1;

        SET @Pos = (DATALENGTH(@Head) / 2) - @Back - 5 + 1;                   -- start of CREATE
        SET @ProcPos = CHARINDEX('PROC', @Head, @Pos);

        IF @ProcPos = 0
            THROW 51603, 'PROCEDURE not found after CREATE in a saved definition. Nothing was changed.', 1;

        SET @Def = STUFF(@Def, @Pos, @ProcPos - @Pos, 'ALTER ');

        EXEC sys.sp_executesql @Def;

        FETCH NEXT FROM r INTO @Name, @Def;
    END

    CLOSE r;
    DEALLOCATE r;

    IF OBJECT_ID('dbo.CustomerSettings') IS NOT NULL AND @OtherSettings = 0
        EXEC sys.sp_executesql N'DROP TABLE dbo.CustomerSettings;';

    COMMIT TRANSACTION;

    PRINT 'REVERTED.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    PRINT 'FAILED: nothing was changed.';
    THROW;
END CATCH
