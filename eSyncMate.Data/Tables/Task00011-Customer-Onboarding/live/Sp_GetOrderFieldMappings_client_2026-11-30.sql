ALTER PROCEDURE [dbo].[Sp_GetOrderFieldMappings]
    @p_CustomerID VARCHAR(50) = NULL   -- NULL returns every customer, for caching
AS
BEGIN
    SET NOCOUNT ON;

    SELECT CustomerID,
           FieldName,
           ReadPath,
           ISNULL(NULLIF(WritePath, ''), ReadPath) AS WritePath,
           ValueType,
           Priority
    FROM dbo.OrderFieldMappings
    WHERE IsActive = 1
      AND (@p_CustomerID IS NULL OR CustomerID = @p_CustomerID)
    ORDER BY CustomerID, FieldName, Priority;
END
