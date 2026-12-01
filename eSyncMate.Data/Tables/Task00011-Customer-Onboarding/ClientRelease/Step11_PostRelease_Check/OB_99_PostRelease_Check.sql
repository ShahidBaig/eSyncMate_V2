/* ==================================================================================================
   Task 00011  Post-release check   (READS ONLY - changes nothing)

   Run after all release scripts (Step01 ... Step09) and before deploying the API / RouteWorker / UI.
   Every line must say OK. Also run each step's own _Verify script - this one only proves that every
   object of the release is there, in one place.
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Check TABLE (Seq INT IDENTITY, Step VARCHAR(10), [Object] NVARCHAR(200), Result VARCHAR(10));

-- tables
INSERT INTO @Check (Step, [Object], Result)
SELECT T.Step, 'table ' + T.Name, CASE WHEN OBJECT_ID('dbo.' + T.Name, 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END
FROM (VALUES ('Step01', 'Marketplaces'), ('Step02', 'CarrierCodeMappings'), ('Step06', 'CustomerSettings'),
             ('Step08', 'ProvisionedCustomers'), ('Step08', 'ProvisionedObjects'), ('Step08', 'ProvisioningRuns'),
             ('Step09', 'DeveloperUsers')) T(Step, Name);

-- columns
INSERT INTO @Check (Step, [Object], Result)
SELECT C.Step, 'column ' + C.TableName + '.' + C.ColumnName, CASE WHEN COL_LENGTH('dbo.' + C.TableName, C.ColumnName) IS NOT NULL THEN 'OK' ELSE 'MISSING' END
FROM (VALUES ('Step01', 'Customers', 'MarketplaceCode'), ('Step05', 'OrderFieldMappings', 'MarketplaceCode'),
             ('Step08', 'ProvisionedCustomers', 'FieldValues')) C(Step, TableName, ColumnName);

-- functions and procedures
INSERT INTO @Check (Step, [Object], Result)
SELECT F.Step, F.Kind + ' ' + F.Name, CASE WHEN OBJECT_ID('dbo.' + F.Name) IS NOT NULL THEN 'OK' ELSE 'MISSING' END
FROM (VALUES ('Step02', 'function', 'fn_ResolveCarrierCode'), ('Step04', 'function', 'fn_CustomerFeedTables'),
             ('Step04', 'procedure', 'Sp_RebuildAllFeedDataView'), ('Step04', 'procedure', 'Sp_EnsureCustomerFeedTables'),
             ('Step05', 'function', 'fn_OrderFieldMappingsFor'), ('Step05', 'procedure', 'Sp_GetOrderFieldMappings')) F(Step, Kind, Name);

-- every customer with routes has a marketplace code that exists
INSERT INTO @Check (Step, [Object], Result)
SELECT 'Step01', 'customer ' + C.ERPCustomerID + ' -> ' + ISNULL(C.MarketplaceCode, '(none)'),
       CASE WHEN M.Code IS NOT NULL THEN 'OK' ELSE 'MISSING' END
FROM dbo.Customers C
     LEFT JOIN dbo.Marketplaces M ON M.Code = C.MarketplaceCode
WHERE EXISTS (SELECT 1 FROM dbo.Routes R WHERE R.CustomerName = C.ERPCustomerID AND ISNULL(R.Status, '') <> 'DELETED')
  AND C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')
  AND C.ERPCustomerID NOT LIKE 'ZZ%';

-- the old ASN fallback must be off (OB_03): the setting is absent or 0
INSERT INTO @Check (Step, [Object], Result)
SELECT 'Step03', 'ApplicationSettings OrdersDataLegacyAsn is off',
       CASE WHEN ISNULL((SELECT TOP 1 TagValue FROM dbo.ApplicationSettings WHERE TagName = 'OrdersDataLegacyAsn'), '0') = '0' THEN 'OK' ELSE 'CHECK' END;

-- nothing is under onboarding yet right after the release (adoption is Stage 7, from the screen)
INSERT INTO @Check (Step, [Object], Result)
SELECT 'Step08', CONCAT('registry rows (information): ', (SELECT COUNT(*) FROM dbo.ProvisionedCustomers), ' customers'), 'OK'
WHERE OBJECT_ID('dbo.ProvisionedCustomers') IS NOT NULL;

SELECT Step, [Object], Result FROM @Check ORDER BY Seq;

SELECT CASE WHEN EXISTS (SELECT 1 FROM @Check WHERE Result <> 'OK') THEN 'NOT ALL OK - see the lines above' ELSE 'ALL OK' END AS Verdict;
