/* ==================================================================================================
   Task 00011 [P7]  Onboarding platform connectors   (APPLY - optional)

   Why
     A new customer's SPARS connectors and its eSyncMate database connector are COPIES of two existing
     "platform" connectors (the SPARS keys / url and the database connection string are never typed in the
     wizard). Without these two settings the engine picks "the most used fitting connector" and every plan
     shows a warning. With them the choice is fixed and visible.

       Onboarding.PlatformSparsConnectorId  -> a connector that calls SPARS (e.g. "<any customer> - SPARS Full Inventory Feed")
       Onboarding.PlatformDbConnectorId     -> a connector with the eSyncMate database connection (SqlServer)

     An ADOPTED customer is never changed by these values (it keeps its own); they matter for NEW customers only.

   What this script does
     Inserts or updates the two ApplicationSettings rows. Nothing else.
     Refused when a connector id does not exist.

   HOW TO RUN
     1. Find the two connector ids (Setup > Connectors, or the plan warnings name the ones the engine picks today).
     2. Set @SparsConnectorId and @DbConnectorId, run as it is (@Apply = 0) = dry run.
     3. @Apply = 1.
     Undo: DELETE FROM dbo.ApplicationSettings WHERE TagName IN ('Onboarding.PlatformSparsConnectorId', 'Onboarding.PlatformDbConnectorId');
   ================================================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @SparsConnectorId INT = NULL;     -- e.g. 6
DECLARE @DbConnectorId    INT = NULL;     -- e.g. 23
DECLARE @Apply            BIT = 0;        -- 0 = dry run (default), 1 = apply

DECLARE @Rows TABLE (TagName VARCHAR(100), NewValue INT);
INSERT INTO @Rows VALUES ('Onboarding.PlatformSparsConnectorId', @SparsConnectorId), ('Onboarding.PlatformDbConnectorId', @DbConnectorId);

SELECT R.TagName, S.TagValue AS CurrentValue, R.NewValue, C.Name AS ConnectorName,
       CASE WHEN R.NewValue IS NULL THEN 'skipped (no id set)'
            WHEN C.Id IS NULL THEN 'REFUSED: connector does not exist'
            WHEN S.TagValue IS NULL THEN 'will be inserted'
            WHEN S.TagValue = CAST(R.NewValue AS NVARCHAR(50)) THEN 'already set'
            ELSE 'will be updated' END AS [Plan]
FROM @Rows R
     LEFT JOIN dbo.ApplicationSettings S ON S.TagName = R.TagName
     LEFT JOIN dbo.Connectors C ON C.Id = R.NewValue;

IF EXISTS (SELECT 1 FROM @Rows R WHERE R.NewValue IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Connectors C WHERE C.Id = R.NewValue))
BEGIN
    PRINT 'REFUSED: a connector id does not exist. Nothing was changed.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

BEGIN TRANSACTION;

UPDATE S SET TagValue = CAST(R.NewValue AS NVARCHAR(50))
FROM dbo.ApplicationSettings S JOIN @Rows R ON R.TagName = S.TagName
WHERE R.NewValue IS NOT NULL;

INSERT INTO dbo.ApplicationSettings (TagName, TagValue, CreatedDate, CreatedUser)
SELECT R.TagName, CAST(R.NewValue AS NVARCHAR(50)), GETDATE(), 1
FROM @Rows R
WHERE R.NewValue IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.ApplicationSettings S WHERE S.TagName = R.TagName);

COMMIT;

PRINT 'APPLIED.';
SELECT TagName, TagValue FROM dbo.ApplicationSettings WHERE TagName LIKE 'Onboarding.%';
