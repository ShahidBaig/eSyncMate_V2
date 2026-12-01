/* ==================================================================================================
   Task 00011 [P1-02b]  SP_OrdersData - ASN mode by marketplace   (REVERT)

   FIRST CHOICE - no script needed: the former branches are still inside the new procedure. Switch to them with
       INSERT INTO ApplicationSettings (TagName, TagValue, CreatedDate, CreatedUser) VALUES ('OrdersDataLegacyAsn', '1', GETDATE(), 1)
   (or UPDATE ... SET TagValue = '1' when the tag exists). It works at once, without a deployment.

   THIS SCRIPT puts the whole procedure back to the definition saved by OB_03 (newest row of
   ZDB_OB_03_SP_OrdersData). Use it only if nothing else changed SP_OrdersData after OB_03.

   HOW TO RUN:  1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = restore

IF OBJECT_ID('dbo.ZDB_OB_03_SP_OrdersData') IS NULL
BEGIN
    PRINT 'No backup table: OB_03 was never applied here. Nothing to revert.';
    RETURN;
END

DECLARE @Id INT, @OldDef NVARCHAR(MAX), @BackupDate DATETIME;

SELECT TOP 1 @Id = Id, @OldDef = Definition, @BackupDate = BackupDate FROM dbo.ZDB_OB_03_SP_OrdersData ORDER BY Id DESC;

IF @OldDef IS NULL
BEGIN
    PRINT 'The backup table is empty. Nothing to revert.';
    RETURN;
END

SELECT @Id AS BackupId, @BackupDate AS BackupDate, LEN(@OldDef) AS DefinitionLength,
       CASE WHEN @OldDef LIKE '%fn_ResolveCarrierCode%' THEN 'marketplace version (unexpected)' ELSE 'customer-id version' END AS [Backup is],
       CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.SP_OrdersData')) LIKE '%fn_ResolveCarrierCode%' THEN 'marketplace version' ELSE 'customer-id version' END AS [Installed now];

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to restore this backup.';
    RETURN;
END

DECLARE @Pos INT = PATINDEX('%CREATE%PROC%SP_OrdersData%', @OldDef);

IF @Pos = 0
    THROW 51302, 'CREATE PROCEDURE not found in the saved definition. Nothing was changed.', 1;

DECLARE @ProcPos INT = CHARINDEX('PROC', UPPER(@OldDef), @Pos);

-- only "CREATE" / "CREATE OR ALTER" may stand between the two positions
IF @ProcPos = 0 OR @ProcPos - @Pos > 30
    THROW 51303, 'Unexpected text before CREATE PROCEDURE (a comment containing CREATE?). Nothing was changed.', 1;

SET @OldDef = STUFF(@OldDef, @Pos, @ProcPos - @Pos, 'ALTER ');

EXEC sys.sp_executesql @OldDef;

PRINT 'REVERTED: SP_OrdersData is back to the saved customer-id definition. The backup row was kept.';
