/* ==================================================================================================
   Task 00011 [P4-07]  Developer role: table DeveloperUsers   (APPLY)

   Why
     Onboarding (api/onboarding, later the Onboarding screen) creates connectors, routes and flows for a customer
     and runs connection checks with its keys. Only developers may do that - not Admins.

   Design
     The role is NOT a row in Roles: a user has one role (UserRoles), and the Role / User screens and APIs can change
     roles. Developer is a separate table that no screen and no existing API reads or writes:
       - granted and removed ONLY with OB_09_Developer_Grant.sql (dry run first, by name / e-mail of the user),
       - the onboarding API checks it on every call (removing someone works at once, without a new login),
       - the login puts it in the token (claim isDeveloper) so the screen can show the menu,
       - deleting a user who is a developer is refused by the API (remove the role first).

   What this script does (only adds): table DeveloperUsers (UserId -> Users.Id, granted date / by / note).
   Safe to re-run.

   HOW TO RUN: 1. as it is (@Apply = 0) = dry run   2. @Apply = 1   3. OB_09_Developer_Role_Verify.sql
   Then grant: OB_09_Developer_Grant.sql.   Undo: OB_09_Developer_Role_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

SELECT 'Plan' AS Step, 'Table DeveloperUsers' AS [Object],
       CASE WHEN OBJECT_ID('dbo.DeveloperUsers') IS NULL THEN 'will be created' ELSE 'already there' END AS [Plan];

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

IF OBJECT_ID('dbo.DeveloperUsers') IS NULL
    EXEC sys.sp_executesql N'
    CREATE TABLE dbo.DeveloperUsers
    (
        UserId       INT            NOT NULL CONSTRAINT PK_DeveloperUsers PRIMARY KEY
                                             CONSTRAINT FK_DeveloperUsers_Users REFERENCES dbo.Users (Id),
        GrantedDate  DATETIME       NOT NULL CONSTRAINT DF_DeveloperUsers_GrantedDate DEFAULT (GETDATE()),
        GrantedBy    NVARCHAR(128)  NOT NULL CONSTRAINT DF_DeveloperUsers_GrantedBy DEFAULT (SUSER_SNAME()),
        Note         NVARCHAR(400)  NULL
    );';

PRINT 'APPLIED. Run OB_09_Developer_Role_Verify.sql, then grant with OB_09_Developer_Grant.sql.';
