/* ==================================================================================================
   Task 00011 [P4-01]  Provisioning registry   (VERIFY - reads only)
   Every line must say OK.
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Check TABLE (Seq INT IDENTITY, [Check] NVARCHAR(200), Result VARCHAR(10), Detail NVARCHAR(400));

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Table ' + T.Name + ' exists', CASE WHEN OBJECT_ID('dbo.' + T.Name) IS NOT NULL THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES ('ProvisionedCustomers'), ('ProvisionedObjects'), ('ProvisioningRuns')) T(Name);

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Column ProvisionedCustomers.FieldValues', CASE WHEN COL_LENGTH('dbo.ProvisionedCustomers', 'FieldValues') IS NOT NULL THEN 'OK' ELSE 'MISSING' END, '';

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Constraint ' + C.Name, CASE WHEN OBJECT_ID('dbo.' + C.Name) IS NOT NULL THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES ('UQ_ProvisionedCustomers_ERPCustomerID'), ('CK_ProvisionedCustomers_Mode'), ('UQ_ProvisionedObjects_Item'),
             ('FK_ProvisionedObjects_Customer'), ('CK_ProvisionedObjects_Origin'), ('FK_ProvisioningRuns_Customer'),
             ('CK_ProvisioningRuns_Action'), ('CK_ProvisioningRuns_Result')) C(Name);

INSERT INTO @Check ([Check], Result, Detail)
SELECT 'Index ' + I.Name, CASE WHEN EXISTS (SELECT 1 FROM sys.indexes x WHERE x.name = I.Name) THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES ('IX_ProvisionedObjects_Object'), ('IX_ProvisioningRuns_Customer')) I(Name);

IF OBJECT_ID('dbo.ProvisioningRuns') IS NOT NULL
    INSERT INTO @Check ([Check], Result, Detail)
    SELECT 'Rows (information)', 'OK',
           CONCAT((SELECT COUNT(*) FROM dbo.ProvisionedCustomers), ' customers, ', (SELECT COUNT(*) FROM dbo.ProvisionedObjects), ' objects, ',
                  (SELECT COUNT(*) FROM dbo.ProvisioningRuns), ' runs');

SELECT [Check], Result, Detail FROM @Check ORDER BY Seq;

SELECT CASE WHEN EXISTS (SELECT 1 FROM @Check WHERE Result <> 'OK') THEN 'NOT OK - see the lines above' ELSE 'ALL OK' END AS Verdict;
