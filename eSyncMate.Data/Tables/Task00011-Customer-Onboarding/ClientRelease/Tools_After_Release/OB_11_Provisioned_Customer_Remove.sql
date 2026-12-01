/* ==================================================================================================
   Task 00011 [P7]  Remove ONE customer that onboarding CREATED (rollback of a new customer)

   For a customer made by the wizard (Mode 'Provisioned') that turned out wrong BEFORE it went live: deletes every row
   onboarding created for it (customer, partner groups, connectors, routes, flows, flow rows, ship nodes, settings),
   what its runs left (RouteLog, RouteData, Notifications, FlowHistory, feed batches), its two inventory feed tables
   (SCSInventoryFeedData_<id>, SCSInventoryFeed_<id>_Log - the feed view is rebuilt without them) and the registry entry.
   The history (ProvisioningRuns) is kept, unlinked.

   It REFUSES when:
     - the customer is not under onboarding, or was ADOPTED (use OB_10_Adopt_Revert.sql - an adopt is undone, not deleted);
     - a route or flow of the customer is Active, or a route has a job (deactivate the flows on the customer page first);
     - the customer has orders (it was used: then it is not a rollback any more - deactivate it instead);
     - a row onboarding recorded is used by another customer (a connector in another customer's route).

   HOW TO RUN: 1. set @ERPCustomerID, run as it is (@Apply = 0) = dry run: shows every row and the counts
               2. @Apply = 1  (one transaction: all or nothing)
   ================================================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ERPCustomerID VARCHAR(50) = '';     -- e.g. 'ZZDEMO01'
DECLARE @Apply         BIT         = 0;      -- 0 = dry run (default), 1 = remove the customer

DECLARE @pc INT, @Mode VARCHAR(20), @CustomerId INT;
SELECT @pc = Id, @Mode = Mode, @CustomerId = CustomerId FROM dbo.ProvisionedCustomers WHERE ERPCustomerID = @ERPCustomerID;

IF @pc IS NULL
BEGIN
    PRINT 'REFUSED: ' + ISNULL(NULLIF(@ERPCustomerID, ''), '(no customer set)') + ' is not under onboarding.';
    RETURN;
END
IF @Mode <> 'Provisioned'
BEGIN
    PRINT 'REFUSED: ' + @ERPCustomerID + ' was adopted (Mode ' + @Mode + '). Use OB_10_Adopt_Revert.sql: an adopted customer is never deleted.';
    RETURN;
END

DECLARE @Rows TABLE (ObjectTable SYSNAME, ObjectId INT, Origin VARCHAR(20));
INSERT INTO @Rows SELECT ObjectTable, ObjectId, Origin FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc AND ObjectId IS NOT NULL;

SELECT O.ItemKey, O.ObjectType, O.ObjectTable, O.ObjectId, O.Origin,
       CASE WHEN O.Origin = 'Created' THEN 'DELETE' ELSE 'keep (adopted row)' END AS [Plan], R.Status AS RouteStatus, R.JobID AS RouteJob
FROM dbo.ProvisionedObjects O LEFT JOIN dbo.Routes R ON O.ObjectTable = 'Routes' AND R.Id = O.ObjectId
WHERE O.ProvisionedCustomerId = @pc
ORDER BY O.ObjectType, O.ItemKey;

SELECT (SELECT COUNT(*) FROM dbo.RouteLog WHERE RouteId IN (SELECT ObjectId FROM @Rows WHERE ObjectTable = 'Routes')) AS RouteLogRows,
       (SELECT COUNT(*) FROM dbo.RouteData WHERE RouteId IN (SELECT ObjectId FROM @Rows WHERE ObjectTable = 'Routes')) AS RouteDataRows,
       (SELECT COUNT(*) FROM dbo.InventoryBatchWise WHERE CustomerID = @ERPCustomerID) AS FeedBatches,
       (SELECT COUNT(*) FROM dbo.Orders WHERE CustomerId = @CustomerId) AS Orders;

DECLARE @Problems TABLE (Problem NVARCHAR(400));

INSERT INTO @Problems
SELECT CONCAT('route ', R.Id, ' "', R.Name, '" is ', R.Status, CASE WHEN R.JobID IS NOT NULL THEN ' with a job' ELSE '' END, ' - deactivate its flow first')
FROM dbo.Routes R WHERE R.Id IN (SELECT ObjectId FROM @Rows WHERE ObjectTable = 'Routes') AND (R.Status = 'Active' OR R.JobID IS NOT NULL);

INSERT INTO @Problems
SELECT CONCAT('flow ', F.Id, ' "', F.Title, '" is Active - deactivate it first')
FROM dbo.Flows F WHERE F.Id IN (SELECT ObjectId FROM @Rows WHERE ObjectTable = 'Flows') AND F.Status = 'Active';

IF EXISTS (SELECT 1 FROM dbo.Orders WHERE CustomerId = @CustomerId)
    INSERT INTO @Problems VALUES (N'the customer has orders - it was used; deactivate it instead of removing it');

INSERT INTO @Problems
SELECT CONCAT('connector ', C.ObjectId, ' is used by route ', R.Id, ' "', R.Name, '" of ', R.CustomerName)
FROM @Rows C JOIN dbo.Routes R ON C.ObjectId IN (R.SourceConnectorId, R.DestinationConnectorId)
WHERE C.ObjectTable = 'Connectors' AND C.Origin = 'Created' AND R.Id NOT IN (SELECT ObjectId FROM @Rows WHERE ObjectTable = 'Routes');

IF EXISTS (SELECT 1 FROM @Problems)
BEGIN
    SELECT Problem FROM @Problems;
    PRINT 'REFUSED: see the problems above. Nothing was changed.';
    RETURN;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to remove ' + @ERPCustomerID + ' and everything onboarding created for it.';
    RETURN;
END

BEGIN TRANSACTION;

DECLARE @Created TABLE (ObjectTable SYSNAME, ObjectId INT);
INSERT INTO @Created SELECT ObjectTable, ObjectId FROM @Rows WHERE Origin = 'Created';

-- what test runs left
DELETE FROM dbo.RouteLog      WHERE RouteId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Routes');
DELETE FROM dbo.RouteData     WHERE RouteId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Routes');
DELETE FROM dbo.Notifications WHERE RouteId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Routes');
DELETE FROM dbo.FlowHistory   WHERE FlowId  IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Flows');
DELETE FROM dbo.InventoryBatchWiseFeedDetail WHERE CustomerID = @ERPCustomerID;
DELETE FROM dbo.InventoryBatchWise           WHERE CustomerID = @ERPCustomerID;
DELETE FROM dbo.SCSInventoryFeed             WHERE CustomerID = @ERPCustomerID;

-- the rows, children first
DELETE FROM dbo.FlowDetails         WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'FlowDetails');
DELETE FROM dbo.FlowDetails         WHERE FlowId IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Flows');
DELETE FROM dbo.Flows               WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Flows');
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
DELETE FROM dbo.Customers           WHERE Id IN (SELECT ObjectId FROM @Created WHERE ObjectTable = 'Customers');

-- the customer's two inventory feed tables (made by onboarding with the customer) and the feed view without them
DECLARE @FeedTables NVARCHAR(MAX) = N'';
SELECT @FeedTables = @FeedTables + N'DROP TABLE dbo.' + QUOTENAME(t.name) + N'; '
FROM sys.tables t WHERE t.name IN (N'SCSInventoryFeedData_' + @ERPCustomerID, N'SCSInventoryFeed_' + @ERPCustomerID + N'_Log');
IF @FeedTables <> N''
BEGIN
    EXEC sys.sp_executesql @FeedTables;
    IF OBJECT_ID('dbo.Sp_RebuildAllFeedDataView', 'P') IS NOT NULL EXEC dbo.Sp_RebuildAllFeedDataView @p_Silent = 1;
END

-- the registry entry; the history stays (unlinked)
DELETE FROM dbo.ProvisionedObjects WHERE ProvisionedCustomerId = @pc;
UPDATE dbo.ProvisioningRuns SET ProvisionedCustomerId = NULL WHERE ProvisionedCustomerId = @pc;
DELETE FROM dbo.ProvisionedCustomers WHERE Id = @pc;

COMMIT;

PRINT 'REMOVED: ' + @ERPCustomerID + ' and every row onboarding created for it.';
