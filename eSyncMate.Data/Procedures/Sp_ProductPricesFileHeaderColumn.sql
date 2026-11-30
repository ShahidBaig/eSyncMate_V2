/* Task 00011 [P0-02]: this is the LIVE definition at the client (ESYNCMATE), scripted in SSMS on 2026-11-30.
   It replaced the older repo copy. Keep it equal to production: change it only together with a deployment script. */

CREATE OR ALTER PROCEDURE [dbo].[Sp_ProductPricesFileHeaderColumn]
    @p_CustomerID        NVARCHAR(500) = '',
    @p_UserNo        INT = 0
AS
BEGIN
    DECLARE @l_CustomerID		 NVARCHAR(500)
    DECLARE @l_UserNo		 INT

	CREATE TABLE #l_HardCodeProperty
	(
		propertyName    VARCHAR(1000)
	)
    
    BEGIN TRY
        SET @l_CustomerID = @p_CustomerID;
        SET @l_UserNo = @p_UserNo;

		INSERT INTO #l_HardCodeProperty(propertyName)
		VALUES 
			   ('ItemID'),
			   ('ListPrice'),
			   ('MapPrice'),
			   ('OffPrice'),
			   ('ID')

		SELECT  STRING_AGG(propertyName, ',')  [Name]
		FROM #l_HardCodeProperty
	
    END TRY
    BEGIN CATCH
        
        DECLARE @ErrorMessage NVARCHAR(MAX);
        DECLARE @ErrorSeverity INT;
        DECLARE @ErrorState INT;

        SELECT
            @ErrorMessage = ERROR_MESSAGE(),
            @ErrorSeverity = ERROR_SEVERITY(),
            @ErrorState = ERROR_STATE();
        
        PRINT 'Error Message: ' + @ErrorMessage;
        THROW;
    END CATCH;

	DROP TABLE #l_HardCodeProperty
END
