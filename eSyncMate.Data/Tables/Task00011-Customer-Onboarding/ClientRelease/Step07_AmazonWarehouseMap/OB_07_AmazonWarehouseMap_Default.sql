/* ==================================================================================================
   Task 00011 [P2-05]  AmazonWarehouseMap - remove the default customer AMA1005   (APPLY)

   AmazonWarehouseMap.CustomerID has the default value 'AMA1005'. A row added without a customer silently
   becomes a row of AMA1005. With four Amazon customers that is wrong, so the default is removed: a row then
   has to name its customer. No row is changed; the code always reads the rows by customer and never relies
   on the default.

   Safe to re-run.   HOW TO RUN: 1. as it is (@Apply = 0) = dry run   2. @Apply = 1   3. run the dry run again: "not there"
   Undo: OB_07_AmazonWarehouseMap_Default_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

IF OBJECT_ID('dbo.AmazonWarehouseMap') IS NULL
BEGIN
    PRINT 'Table AmazonWarehouseMap does not exist here. Nothing to do.';
    RETURN;
END

DECLARE @Name SYSNAME, @Definition NVARCHAR(400);

SELECT @Name = dc.name, @Definition = dc.definition
FROM sys.default_constraints dc
    INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE dc.parent_object_id = OBJECT_ID('dbo.AmazonWarehouseMap') AND c.name = 'CustomerID';

SELECT 'AmazonWarehouseMap.CustomerID default' AS [Object], ISNULL(@Name, '-') AS ConstraintName, ISNULL(@Definition, '-') AS [Definition],
       CASE WHEN @Name IS NULL THEN 'not there - nothing to do'
            WHEN @Definition LIKE '%AMA1005%' THEN 'will be dropped'
            ELSE 'another default - left as it is' END AS [Plan],
       (SELECT COUNT(*) FROM dbo.AmazonWarehouseMap) AS RowsInTable;

IF @Name IS NULL OR @Definition NOT LIKE '%AMA1005%'
    RETURN;

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    RETURN;
END

DECLARE @Sql NVARCHAR(400) = N'ALTER TABLE dbo.AmazonWarehouseMap DROP CONSTRAINT ' + QUOTENAME(@Name) + N';';

EXEC sys.sp_executesql @Sql;

PRINT 'APPLIED: default ' + @Name + ' dropped.';
