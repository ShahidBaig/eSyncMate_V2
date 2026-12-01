/* ==================================================================================================
   Task 00011 [P4-04]  Check one onboarded customer   (READS ONLY - changes nothing)

   For a customer created or adopted by the onboarding engine:
     1. the registry entry (template, version, mode),
     2. every object onboarding owns: does the row still exist, its name, and for routes / flows / flow rows the
        Status and job, for connectors whether the data is stored encrypted (ENC:) - never the data itself,
     3. rows of the customer that onboarding does NOT own (made by hand on the Setup screens),
     4. the last 20 runs (plan / apply / re-apply / ...).

   HOW TO RUN: set @ERPCustomerID, run. Every line of grid 2 must say "row exists".
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @ERPCustomerID VARCHAR(50) = 'ZZDEMO01';      -- the customer to check

IF OBJECT_ID('dbo.ProvisionedCustomers') IS NULL
BEGIN
    PRINT 'The provisioning registry is not on this database (OB_08_Provisioning_Registry.sql).';
    RETURN;
END

DECLARE @pc INT = (SELECT Id FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @ERPCustomerID);

/* 1. registry entry */
SELECT '1 - registry' AS Grid, P.ERPCustomerID, P.CustomerId, C.Name AS CustomerName, P.TemplateKey, P.TemplateVersion, P.Mode, P.MarketplaceLabel,
       P.CreatedDate, P.ModifiedDate,
       CASE WHEN P.Id IS NULL THEN 'NOT under onboarding' WHEN C.Id IS NULL THEN 'CUSTOMER ROW MISSING' ELSE 'OK' END AS [Check]
FROM (SELECT @ERPCustomerID AS ERP) X
    LEFT JOIN dbo.ProvisionedCustomers P ON P.ERPCustomerID = X.ERP
    LEFT JOIN dbo.Customers C ON C.Id = P.CustomerId;

IF @pc IS NULL RETURN;

/* 2. objects owned by onboarding */
SELECT '2 - objects' AS Grid, O.ItemKey, O.ObjectType, O.ObjectTable, O.ObjectId, O.TemplateVersion, O.Origin,
       COALESCE(CU.Name, PG.Description, CN.Name, R.Name, F.Title, CAST(FD.RouteId AS VARCHAR(20)), TS.WHSID + ' -> ' + TS.ShipNode, WS.WHSID + ' -> ' + WS.ShipNode, CS.SettingKey) AS Name,
       COALESCE(R.Status, F.Status, FD.Status) AS Status,
       R.JobID,
       CASE WHEN CN.Id IS NULL THEN NULL WHEN CN.Data LIKE 'ENC:%' THEN 'encrypted' ELSE 'NOT ENCRYPTED' END AS ConnectorData,
       CASE WHEN COALESCE(CU.Id, PG.Id, CN.Id, R.Id, F.Id, FD.Id, TS.ID, WS.ID, CS.Id) IS NULL THEN 'ROW MISSING' ELSE 'row exists' END AS [Check]
FROM dbo.ProvisionedObjects O
    LEFT JOIN dbo.Customers CU          ON O.ObjectTable = 'Customers'           AND CU.Id = O.ObjectId
    LEFT JOIN dbo.PartnerGroups PG      ON O.ObjectTable = 'PartnerGroups'       AND PG.Id = O.ObjectId
    LEFT JOIN dbo.Connectors CN         ON O.ObjectTable = 'Connectors'          AND CN.Id = O.ObjectId
    LEFT JOIN dbo.Routes R              ON O.ObjectTable = 'Routes'              AND R.Id = O.ObjectId
    LEFT JOIN dbo.Flows F               ON O.ObjectTable = 'Flows'               AND F.Id = O.ObjectId
    LEFT JOIN dbo.FlowDetails FD        ON O.ObjectTable = 'FlowDetails'         AND FD.Id = O.ObjectId
    LEFT JOIN dbo.TargetPlusShipNodes TS ON O.ObjectTable = 'TargetPlusShipNodes' AND TS.ID = O.ObjectId
    LEFT JOIN dbo.WalmartShipNodes WS   ON O.ObjectTable = 'WalmartShipNodes'    AND WS.ID = O.ObjectId
    LEFT JOIN dbo.CustomerSettings CS   ON O.ObjectTable = 'CustomerSettings'    AND CS.Id = O.ObjectId
WHERE O.ProvisionedCustomerId = @pc
ORDER BY O.Id;

/* 3. rows of the customer onboarding does not own (made on the Setup screens) */
SELECT '3 - not owned' AS Grid, 'Route' AS ObjectType, R.Id, R.Name, R.Status
FROM dbo.Routes R
WHERE R.CustomerName = @ERPCustomerID
  AND NOT EXISTS (SELECT 1 FROM dbo.ProvisionedObjects O WHERE O.ProvisionedCustomerId = @pc AND O.ObjectTable = 'Routes' AND O.ObjectId = R.Id)
UNION ALL
SELECT '3 - not owned', 'Flow', CAST(F.Id AS INT), F.Title, F.Status
FROM dbo.Flows F
WHERE F.CustomerID = @ERPCustomerID AND ISNULL(F.Status, '') <> 'DELETED'
  AND NOT EXISTS (SELECT 1 FROM dbo.ProvisionedObjects O WHERE O.ProvisionedCustomerId = @pc AND O.ObjectTable = 'Flows' AND O.ObjectId = F.Id);

/* 4. last runs */
SELECT TOP 20 '4 - runs' AS Grid, Id, Action, Result, TemplateVersion, Summary, StartedDate, FinishedDate, UserNo
FROM dbo.ProvisioningRuns
WHERE ERPCustomerID = @ERPCustomerID
ORDER BY Id DESC;
