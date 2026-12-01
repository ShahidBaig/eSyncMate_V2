/* ==================================================================================================
   Task 00011 [P4-01]  Provisioning registry: ProvisionedCustomers, ProvisionedObjects, ProvisioningRuns   (APPLY)

   Why
     The onboarding engine creates a customer from a template (connectors, routes, flows, warehouse rows,
     settings). It must remember which rows it created or adopted, from which template version, so that it can
     plan again ("No change"), re-apply a newer template version, and never touch a row that is not its own.
     Every plan / apply / check is written to a run log.

   What this script does (only adds; no existing table is changed)
     1. ProvisionedCustomers  - one row per customer under a template (ERP id, template key + version, mode).
     2. ProvisionedObjects    - one row per object the engine owns: item key from the template
                                ("connector.mirakl", "route.getOrders", "flow.orders", "shipNode.L10", ...)
                                -> table + id (or text key) of the real row, origin Created / Adopted, content hash.
     1b. ProvisionedCustomers.FieldValues (Task 00011 [P7]) - the NON-secret values typed in the wizard (JSON), so a
                                re-apply from the customer page can rebuild the rows without asking again. Never a secret.
     3. ProvisioningRuns      - one row per engine call (Plan, Apply, ReApply, Adopt, Check, TestRun, Activate,
                                Deactivate) with result and summary. NEVER holds a secret: the engine writes plans
                                with the secrets masked.

   Safe to re-run: every step checks first and skips what is already there.

   HOW TO RUN
     1. As it is (@Apply = 0): dry run. Read the "Plan" grid.
     2. Set @Apply = 1 and run again.
     3. Run OB_08_Provisioning_Registry_Verify.sql.
     Undo: OB_08_Provisioning_Registry_Revert.sql (refuses while the tables hold rows, unless told otherwise)
   ================================================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

DECLARE @HasCustomers BIT = CASE WHEN OBJECT_ID('dbo.ProvisionedCustomers') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @HasObjects   BIT = CASE WHEN OBJECT_ID('dbo.ProvisionedObjects')   IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @HasRuns      BIT = CASE WHEN OBJECT_ID('dbo.ProvisioningRuns')     IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @HasValues    BIT = CASE WHEN COL_LENGTH('dbo.ProvisionedCustomers', 'FieldValues') IS NOT NULL THEN 1 ELSE 0 END;

SELECT 'Plan' AS Step, 'Table ProvisionedCustomers' AS [Object], CASE WHEN @HasCustomers = 1 THEN 'already there' ELSE 'will be created' END AS [Plan]
UNION ALL SELECT 'Plan', 'Table ProvisionedObjects', CASE WHEN @HasObjects = 1 THEN 'already there' ELSE 'will be created' END
UNION ALL SELECT 'Plan', 'Table ProvisioningRuns',   CASE WHEN @HasRuns = 1 THEN 'already there' ELSE 'will be created' END
UNION ALL SELECT 'Plan', 'Column ProvisionedCustomers.FieldValues', CASE WHEN @HasValues = 1 THEN 'already there' WHEN @HasCustomers = 0 THEN 'created with the table' ELSE 'will be added' END;

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

BEGIN TRANSACTION;

IF @HasCustomers = 0
    EXEC sys.sp_executesql N'
    CREATE TABLE dbo.ProvisionedCustomers
    (
        Id               INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProvisionedCustomers PRIMARY KEY,
        ERPCustomerID    VARCHAR(50)    NOT NULL,
        CustomerId       INT            NULL,                       -- Customers.Id (NULL until the customer row exists)
        TemplateKey      VARCHAR(50)    NOT NULL,
        TemplateVersion  VARCHAR(20)    NOT NULL,
        Mode             VARCHAR(20)    NOT NULL,                   -- Provisioned | Adopted
        Prefix           NVARCHAR(100)  NULL,                       -- {{prefix}} used for the names
        MarketplaceLabel NVARCHAR(100)  NULL,                       -- {{marketplaceLabel}} used for the names
        FieldValues      NVARCHAR(MAX)  NULL,                       -- non-secret field values (JSON); never a secret
        CreatedDate      DATETIME       NOT NULL CONSTRAINT DF_ProvisionedCustomers_CreatedDate DEFAULT (GETDATE()),
        CreatedBy        INT            NOT NULL,
        ModifiedDate     DATETIME       NULL,
        ModifiedBy       INT            NULL,
        CONSTRAINT UQ_ProvisionedCustomers_ERPCustomerID UNIQUE (ERPCustomerID),
        CONSTRAINT CK_ProvisionedCustomers_Mode CHECK (Mode IN (''Provisioned'', ''Adopted''))
    );';

-- a registry made before [P7]: add the column
IF @HasCustomers = 1 AND @HasValues = 0
    EXEC sys.sp_executesql N'ALTER TABLE dbo.ProvisionedCustomers ADD FieldValues NVARCHAR(MAX) NULL;';

IF @HasObjects = 0
    EXEC sys.sp_executesql N'
    CREATE TABLE dbo.ProvisionedObjects
    (
        Id                     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProvisionedObjects PRIMARY KEY,
        ProvisionedCustomerId  INT            NOT NULL CONSTRAINT FK_ProvisionedObjects_Customer REFERENCES dbo.ProvisionedCustomers (Id),
        ItemKey                VARCHAR(150)   NOT NULL,             -- connector.<id>, route.<id>, flow.<id>, flowDetail.<route id>, shipNode.<WHSID>, setting.<key>, customer, partnerGroup.<SPARS|eSyncMate>
        ObjectType             VARCHAR(30)    NOT NULL,             -- Customer, PartnerGroup, Connector, Route, Flow, FlowDetail, ShipNode, Setting
        ObjectTable            SYSNAME        NOT NULL,
        ObjectId               INT            NULL,                 -- Id of the row (all tables used here have an INT Id)
        TemplateVersion        VARCHAR(20)    NOT NULL,
        Origin                 VARCHAR(20)    NOT NULL,             -- Created | Adopted
        ContentHash            VARCHAR(64)    NULL,                 -- SHA-256 of what the template produced (secrets left out); tells "No change" from "Update"
        CreatedDate            DATETIME       NOT NULL CONSTRAINT DF_ProvisionedObjects_CreatedDate DEFAULT (GETDATE()),
        ModifiedDate           DATETIME       NULL,
        CONSTRAINT UQ_ProvisionedObjects_Item UNIQUE (ProvisionedCustomerId, ItemKey),
        CONSTRAINT CK_ProvisionedObjects_Origin CHECK (Origin IN (''Created'', ''Adopted''))
    );
    CREATE INDEX IX_ProvisionedObjects_Object ON dbo.ProvisionedObjects (ObjectTable, ObjectId);';

IF @HasRuns = 0
    EXEC sys.sp_executesql N'
    CREATE TABLE dbo.ProvisioningRuns
    (
        Id                     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProvisioningRuns PRIMARY KEY,
        ProvisionedCustomerId  INT            NULL CONSTRAINT FK_ProvisioningRuns_Customer REFERENCES dbo.ProvisionedCustomers (Id),
        ERPCustomerID          VARCHAR(50)    NOT NULL,
        TemplateKey            VARCHAR(50)    NULL,
        TemplateVersion        VARCHAR(20)    NULL,
        Action                 VARCHAR(20)    NOT NULL,             -- Plan, Apply, ReApply, Adopt, Check, TestRun, Activate, Deactivate
        Result                 VARCHAR(20)    NOT NULL,             -- Running, Success, Conflict, Failed
        Summary                NVARCHAR(1000) NULL,
        PlanJson               NVARCHAR(MAX)  NULL,                 -- the plan, secrets masked
        ErrorText              NVARCHAR(MAX)  NULL,
        StartedDate            DATETIME       NOT NULL CONSTRAINT DF_ProvisioningRuns_StartedDate DEFAULT (GETDATE()),
        FinishedDate           DATETIME       NULL,
        UserNo                 INT            NOT NULL,
        CONSTRAINT CK_ProvisioningRuns_Action CHECK (Action IN (''Plan'', ''Apply'', ''ReApply'', ''Adopt'', ''Check'', ''TestRun'', ''Activate'', ''Deactivate'')),
        CONSTRAINT CK_ProvisioningRuns_Result CHECK (Result IN (''Running'', ''Success'', ''Conflict'', ''Failed''))
    );
    CREATE INDEX IX_ProvisioningRuns_Customer ON dbo.ProvisioningRuns (ERPCustomerID, StartedDate DESC);';

COMMIT;

PRINT 'APPLIED. Run OB_08_Provisioning_Registry_Verify.sql.';
