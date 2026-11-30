/* Task 00011 [P0-02]: this is the LIVE definition at the client (ESYNCMATE), scripted in SSMS on 2026-11-30.
   It replaced the older repo copy. Keep it equal to production: change it only together with a deployment script. */

CREATE OR ALTER PROCEDURE [dbo].[Sp_GetOrderFieldMappings]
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
