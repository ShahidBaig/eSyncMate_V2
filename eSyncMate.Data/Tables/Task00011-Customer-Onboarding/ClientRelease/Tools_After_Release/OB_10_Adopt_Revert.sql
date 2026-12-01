/* ==================================================================================================
   Task 00011 [P6]  Undo the adoption of ONE customer   (REVERT of an adopt)

   An adopt records the customer's existing rows (Origin = 'Adopted', never changed) and creates what the
   template has and the customer did not (Origin = 'Created': routes In-Active, flows / flow rows, partner
   group, ship nodes, settings). This script puts the customer back as it was before the adopt:
     - rows with Origin 'Created' are DELETED (the adopt made them),
     - rows with Origin 'Adopted' are NOT touched (they were the customer's before),
     - the registry entry of the customer is removed; its history (ProvisioningRuns) is kept, unlinked.

   It REFUSES when:
     - the customer is not under onboarding, or was made by onboarding (Mode 'Provisioned' - not an adopt);
     - a route the adopt created is Active or has a job (someone switched it on - deactivate it first);
     - a connector the adopt created is used by a route that the adopt did not create.

   HOW TO RUN: 1. set @ERPCustomerID, run as it is (@Apply = 0) = dry run: shows every row and what happens
               2. @Apply = 1  (one transaction: all or nothing)
   ================================================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ERPCustomerID VARCHAR(50) = '';     -- e.g. 'KNO8068'
DECLARE @Apply         BIT         = 0;      -- 0 = dry run (default), 1 = undo the adopt

DECLARE @pc INT, @Mode VARCHAR(20);
SELECT @pc = Id, @Mode = Mode FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @ERPCustomerID;

IF @pc IS NULL
BEGIN
    PRINT 'REFUSED: ' + ISNULL(NULLIF(@ERPCustomerID, ''), '(no customer set)') + ' is not under onboarding.';
    RETURN;
END
IF @Mode <> 'Adopted'
BEGIN
    PRINT 'REFUSED: ' + @ERPCustomerID + ' was made by onboarding (Mode ' + @Mode + '), not adopted. This script only undoes an adopt.';
    RETURN;
END

-- every registry row with the state of its row
SELECT O.ItemKey, O.ObjectType, O.ObjectTable, O.ObjectId, O.Origin,
       CASE WHEN O.Origin = 'Created' THEN 'DELETE (made by the adopt)' ELSE 'keep (the customer''s own row)' END AS [Plan],
       R.Status AS RouteStatus, R.JobID AS RouteJob
FROM dbo.ProvisionedObjects O
     LEFT JOIN dbo.Routes R ON O.ObjectTable = 'Routes' AND R.Id = O.ObjectId
WHERE O.ProvisionedCustomerId = @pc
ORDER BY CASE O.Origin WHEN 'Created' THEN 0 ELSE 1 END, O.ObjectType, O.ItemKey;

DECLARE @Problems TABLE (Problem NVARCHAR(400));

INSERT INTO @Problems
SELECT CONCAT('route ', R.Id, ' "', R.Name, '" was created by the adopt and is ', R.Status, CASE WHEN R.JobID IS NOT NULL THEN ' with a job' ELSE '' END, ' - deactivate it first')
FROM dbo.ProvisionedObjects O JOIN dbo.Routes R ON R.Id = O.ObjectId
WHERE O.ProvisionedCustomerId = @pc AND O.Origin = 'Created' AND O.ObjectTable = 'Routes'
  AND (R.Status = 'Active' OR R.JobID IS NOT NULL);

INSERT INTO @Problems
SELECT CONCAT('connector ', O.ObjectId, ' was created by the adopt but route ', R.Id, ' "', R.Name, '" (not created by the adopt) uses it')
FROM dbo.ProvisionedObjects O
     JOIN dbo.Routes R ON O.ObjectId IN (R.SourceConnectorId, R.DestinationConnectorId)
WHERE O.ProvisionedCustomerId = @pc AND O.Origin = 'Created' AND O.ObjectTable = 'Connectors'
  AND NOT EXISTS (SELECT 1 FROM dbo.ProvisionedObjects X WHERE X.ProvisionedCustomerId = @pc AND X.Origin = 'Created'
                                                         AND X.ObjectTable = 'Routes' AND X.ObjectId = R.Id);

IF EXISTS (SELECT 1 FROM @Problems)
BEGIN
    SELECT Problem FROM @Problems;
    PRINT 'REFUSED: see the problems above. Nothing was changed.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Rows marked DELETE go, the others stay. Set @Apply = 1 to undo the adopt of ' + @ERPCustomerID + '.';
    RETURN;
END

BEGIN TRANSACTION;

DECLARE @Created TABLE (ObjectTable SYSNAME, ObjectId INT);
INSERT INTO @Created SELECT ObjectTable, ObjectId FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc AND Origin = 'Created' AND ObjectId IS NOT NULL;

-- children first
DELETE FROM dbo.FlowDetails         WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'FlowDetails');
DELETE FROM dbo.FlowDetails         WHERE FlowId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Flows');   -- rows a user added to a new flow
DELETE FROM dbo.FlowHistory         WHERE FlowId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Flows');
DELETE FROM dbo.Flows               WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Flows');
DELETE FROM dbo.RouteLog            WHERE RouteId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Routes');  -- test runs only
DELETE FROM dbo.RouteData           WHERE RouteId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Routes');
DELETE FROM dbo.Routes              WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Routes');
DELETE FROM dbo.Connectors          WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Connectors');
DELETE FROM dbo.PartnerGroups       WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'PartnerGroups');
DELETE FROM dbo.TargetPlusShipNodes WHERE ID IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'TargetPlusShipNodes');
DELETE FROM dbo.WalmartShipNodes    WHERE ID IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'WalmartShipNodes');
DELETE FROM dbo.CustomerSettings    WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'CustomerSettings');
-- AmazonWarehouseMap is not on every database (no template uses it yet): only when it exists
IF OBJECT_ID('dbo.AmazonWarehouseMap') IS NOT NULL
    EXEC sys.sp_executesql N'DELETE FROM dbo.AmazonWarehouseMap WHERE ID IN (SELECT ObjectId FROM dbo.ProvisionedObjects
                                 WHERE ProvisionedCustomerId = @pc AND Origin = ''Created'' AND ObjectTable = ''AmazonWarehouseMap'')', N'@pc INT', @pc = @pc;

-- the registry entry; the history stays (unlinked)
DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
UPDATE dbo.ProvisioningRuns SET ProvisionedCustomerId = NULL WHERE ProvisionedCustomerId = @pc;
DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;

COMMIT;

PRINT 'REVERTED: the adopt of ' + @ERPCustomerID + ' is undone (rows made by the adopt deleted, the customer''s own rows untouched).';
