/* ==================================================================================================
   Task 00011 [P4-01]  Provisioning registry   (REVERT)

   Drops the three registry tables. The customers, connectors, routes and flows the engine created stay
   (they are ordinary rows); only the record of which rows belong to which template is lost.
   While the tables hold rows the revert refuses, unless @DropWithRows = 1.

   HOW TO RUN: 1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply        BIT = 0;      -- 0 = dry run (default), 1 = revert
DECLARE @DropWithRows BIT = 0;      -- 1 = drop even when the tables hold rows

DECLARE @Rows INT = 0;

IF OBJECT_ID('dbo.ProvisionedCustomers') IS NOT NULL EXEC sys.sp_executesql N'SELECT @n = @n + COUNT(*) FROM dbo.ProvisionedCustomers', N'@n INT OUTPUT', @n = @Rows OUTPUT;
IF OBJECT_ID('dbo.ProvisionedObjects')   IS NOT NULL EXEC sys.sp_executesql N'SELECT @n = @n + COUNT(*) FROM dbo.ProvisionedObjects',   N'@n INT OUTPUT', @n = @Rows OUTPUT;
IF OBJECT_ID('dbo.ProvisioningRuns')     IS NOT NULL EXEC sys.sp_executesql N'SELECT @n = @n + COUNT(*) FROM dbo.ProvisioningRuns',     N'@n INT OUTPUT', @n = @Rows OUTPUT;

SELECT T.Name AS [Table], CASE WHEN OBJECT_ID('dbo.' + T.Name) IS NULL THEN 'not there' ELSE 'will be dropped' END AS [Plan], @Rows AS RowsInRegistry
FROM (VALUES ('ProvisioningRuns'), ('ProvisionedObjects'), ('ProvisionedCustomers')) T(Name);

IF @Rows > 0 AND @DropWithRows = 0
BEGIN
    PRINT 'REFUSED: the registry holds rows. Set @DropWithRows = 1 to drop anyway.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ProvisioningRuns')     IS NOT NULL DROP TABLE dbo.ProvisioningRuns;
IF OBJECT_ID('dbo.ProvisionedObjects')   IS NOT NULL DROP TABLE dbo.ProvisionedObjects;
IF OBJECT_ID('dbo.ProvisionedCustomers') IS NOT NULL DROP TABLE dbo.ProvisionedCustomers;
COMMIT;

PRINT 'REVERTED: registry tables dropped.';
