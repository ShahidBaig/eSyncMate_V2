/* ==================================================================================================
   Task 00011 [P4-07]  Grant or remove the Developer role of ONE user   (the only way to change it)

   @User   : the user's login (Users.USERID) or e-mail
   @Action : 'GRANT' or 'REMOVE'
   @Note   : why (kept with the grant)

   Refused: user not found, more than one user found, user not Active (GRANT), table DeveloperUsers missing (OB_09).
   The change works at once for the onboarding API (it checks on every call); the screen menu follows at the next login.

   HOW TO RUN: 1. set the three values, run as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @User   NVARCHAR(200) = N'';          -- login (USERID) or e-mail
DECLARE @Action VARCHAR(10)   = 'GRANT';      -- GRANT | REMOVE
DECLARE @Note   NVARCHAR(400) = N'';          -- why
DECLARE @Apply  BIT           = 0;            -- 0 = dry run (default), 1 = change

IF OBJECT_ID('dbo.DeveloperUsers') IS NULL
BEGIN
    PRINT 'REFUSED: table DeveloperUsers is missing - run OB_09_Developer_Role.sql first.';
    RETURN;
END

IF @Action NOT IN ('GRANT', 'REMOVE')
BEGIN
    PRINT 'REFUSED: @Action must be GRANT or REMOVE.';
    RETURN;
END

DECLARE @Found TABLE (Id INT, USERID NVARCHAR(200), Email NVARCHAR(200), Name NVARCHAR(400), Status NVARCHAR(50), IsDeveloper BIT);

INSERT INTO @Found (Id, USERID, Email, Name, Status, IsDeveloper)
SELECT U.Id, U.USERID, U.Email, CONCAT(U.FirstName, ' ', U.LastName), U.Status,
       CASE WHEN D.UserId IS NULL THEN 0 ELSE 1 END
FROM dbo.Users U
    LEFT JOIN dbo.DeveloperUsers D ON D.UserId = U.Id
WHERE (U.USERID = @User OR U.Email = @User) AND ISNULL(U.Status, '') <> 'DELETED';

DECLARE @Count INT = (SELECT COUNT(*) FROM @Found);
DECLARE @Id INT = (SELECT TOP 1 Id FROM @Found);
DECLARE @IsDeveloper BIT = (SELECT TOP 1 IsDeveloper FROM @Found);
DECLARE @Status NVARCHAR(50) = (SELECT TOP 1 Status FROM @Found);

SELECT 'User' AS Step, Id, USERID, Email, Name, Status, CASE WHEN IsDeveloper = 1 THEN 'yes' ELSE 'no' END AS IsDeveloperNow,
       CASE WHEN @Action = 'GRANT' AND IsDeveloper = 1 THEN 'already a developer - nothing to do'
            WHEN @Action = 'GRANT' AND Status <> 'Active' THEN 'REFUSED: the user is not Active'
            WHEN @Action = 'GRANT' THEN 'will be GRANTED the Developer role'
            WHEN IsDeveloper = 0 THEN 'is not a developer - nothing to do'
            ELSE 'the Developer role will be REMOVED' END AS [Plan]
FROM @Found;

IF @Count = 0 BEGIN PRINT 'REFUSED: no user with this login or e-mail.'; RETURN; END
IF @Count > 1 BEGIN PRINT 'REFUSED: more than one user found - use the login (USERID).'; RETURN; END
IF @Action = 'GRANT' AND @IsDeveloper = 1 RETURN;
IF @Action = 'REMOVE' AND @IsDeveloper = 0 RETURN;
IF @Action = 'GRANT' AND @Status <> 'Active' RETURN;

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to change.';
    RETURN;
END

IF @Action = 'GRANT'
    INSERT INTO dbo.DeveloperUsers (UserId, Note) VALUES (@Id, NULLIF(@Note, N''));
ELSE
    DELETE FROM dbo.DeveloperUsers WHERE UserId = @Id;

PRINT CONCAT('DONE: ', @Action, ' for user ', @Id, '.');

SELECT 'Developers now' AS Step, D.UserId, U.USERID, U.Email, U.Status, D.GrantedDate, D.GrantedBy, D.Note
FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId
ORDER BY D.GrantedDate;
