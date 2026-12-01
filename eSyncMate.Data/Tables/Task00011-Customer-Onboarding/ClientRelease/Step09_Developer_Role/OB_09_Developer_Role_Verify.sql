/* ==================================================================================================
   Task 00011 [P4-07]  Developer role   (VERIFY - reads only). Every line must say OK.
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Check TABLE (Seq INT IDENTITY, [Check] NVARCHAR(200), Result VARCHAR(10), Detail NVARCHAR(400));

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Table DeveloperUsers exists', CASE WHEN OBJECT_ID('dbo.DeveloperUsers') IS NOT NULL THEN 'OK' ELSE 'MISSING' END, '';

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Constraint ' + C.Name, CASE WHEN OBJECT_ID('dbo.' + C.Name) IS NOT NULL THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES ('PK_DeveloperUsers'), ('FK_DeveloperUsers_Users')) C(Name);

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Developer is NOT a row of Roles (screens never list it)', CASE WHEN EXISTS (SELECT 1 FROM dbo.Roles WHERE Name = 'Developer') THEN 'WRONG' ELSE 'OK' END, '';

IF OBJECT_ID('dbo.DeveloperUsers') IS NOT NULL
BEGIN
    INSERT INTO @Check ([Check], Result, Detail)
    EXEC sys.sp_executesql N'
        SELECT ''Developers (information)'', ''OK'', ISNULL(STRING_AGG(CONCAT(U.USERID, '' ('', U.Status, '')''), '', ''), ''none'')
        FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId';

    INSERT INTO @Check ([Check], Result, Detail)
    EXEC sys.sp_executesql N'
        SELECT ''No developer is a deleted user'', CASE WHEN COUNT(*) = 0 THEN ''OK'' ELSE ''CHECK'' END, ISNULL(STRING_AGG(U.USERID, '', ''), '''')
        FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId WHERE U.Status = ''DELETED''';
END

SELECT [Check], Result, Detail FROM @Check ORDER BY Seq;
SELECT CASE WHEN EXISTS (SELECT 1 FROM @Check WHERE Result <> 'OK') THEN 'NOT OK - see the lines above' ELSE 'ALL OK' END AS Verdict;
