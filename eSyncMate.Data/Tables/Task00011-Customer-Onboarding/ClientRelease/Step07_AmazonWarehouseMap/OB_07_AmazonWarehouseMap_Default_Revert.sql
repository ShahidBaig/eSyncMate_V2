/* ==================================================================================================
   Task 00011 [P2-05]  AmazonWarehouseMap - put the default customer AMA1005 back   (REVERT)

   HOW TO RUN: 1. as it is (@Apply = 0) = dry run   2. @Apply = 1
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = revert

IF OBJECT_ID('dbo.AmazonWarehouseMap') IS NULL
BEGIN
    PRINT 'Table AmazonWarehouseMap does not exist here. Nothing to do.';
    RETURN;
END

DECLARE @Has BIT = CASE WHEN EXISTS (SELECT 1 FROM sys.default_constraints dc INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
                                     WHERE dc.parent_object_id = OBJECT_ID('dbo.AmazonWarehouseMap') AND c.name = 'CustomerID') THEN 1 ELSE 0 END;

SELECT 'AmazonWarehouseMap.CustomerID default' AS [Object], CASE WHEN @Has = 1 THEN 'has a default already - nothing to do' ELSE 'DEFAULT (''AMA1005'') will be added' END AS [Plan];

IF @Has = 1
    RETURN;

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to revert.';
    RETURN;
END

EXEC sys.sp_executesql N'ALTER TABLE dbo.AmazonWarehouseMap ADD CONSTRAINT DF_AmazonWarehouseMap_CustomerID DEFAULT (''AMA1005'') FOR CustomerID;';

PRINT 'REVERTED: default AMA1005 added again.';
