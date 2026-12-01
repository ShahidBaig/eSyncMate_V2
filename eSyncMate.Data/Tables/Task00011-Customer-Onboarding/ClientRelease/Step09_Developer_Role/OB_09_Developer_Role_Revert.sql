/* ==================================================================================================
   Task 00011 [P4-07]  Developer role   (REVERT): drops table DeveloperUsers.
   Refused while developers are listed, unless @DropWithRows = 1. Afterwards nobody can use onboarding.

   HOW TO RUN: 1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply        BIT = 0;      -- 0 = dry run (default), 1 = revert
DECLARE @DropWithRows BIT = 0;      -- 1 = drop even when developers are listed

DECLARE @Rows INT = 0;
IF OBJECT_ID('dbo.DeveloperUsers') IS NOT NULL EXEC sys.sp_executesql N'SELECT @n = COUNT(*) FROM dbo.DeveloperUsers', N'@n INT OUTPUT', @n = @Rows OUTPUT;

SELECT 'Table DeveloperUsers' AS [Object], CASE WHEN OBJECT_ID('dbo.DeveloperUsers') IS NULL THEN 'not there' ELSE 'will be dropped' END AS [Plan], @Rows AS Developers;

IF OBJECT_ID('dbo.DeveloperUsers') IS NULL RETURN;

IF @Rows > 0 AND @DropWithRows = 0
BEGIN
    PRINT 'REFUSED: developers are listed. Set @DropWithRows = 1 to drop anyway.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

DROP TABLE dbo.DeveloperUsers;
PRINT 'REVERTED: table DeveloperUsers dropped.';
