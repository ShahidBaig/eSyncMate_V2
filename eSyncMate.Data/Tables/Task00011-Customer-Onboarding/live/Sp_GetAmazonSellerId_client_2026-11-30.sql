-- =============================================================
-- Amazon Seller ID resolver + DEFAULT ShipNode quantity setting
-- -------------------------------------------------------------
-- 1) Sp_GetAmazonSellerId : returns the Amazon SellerId for a given
--    CustomerID. Seller IDs are HARDCODED here (no mapping table) so
--    future changes / new customers are a simple ALTER of this SP.
-- 2) ApplicationSettings   : AmazonDefaultShipNodeSendZero toggle.
--    true  -> DEFAULT ShipNode quantity is sent as 0
--    false -> DEFAULT ShipNode quantity uses Total_ATS (old behaviour)
-- =============================================================

-- ---------- 1) Stored Procedure (hardcoded seller IDs) ----------
ALTER   PROCEDURE [dbo].[Sp_GetAmazonSellerId]
    @p_CustomerID VARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;

    SELECT CASE UPPER(LTRIM(RTRIM(@p_CustomerID)))
                WHEN 'AMA1005' THEN 'A3NX96R6O9JSG4'
                WHEN 'AMA1000' THEN 'A2MYQVBOMVK2ZL'
				WHEN 'MOR4778' THEN 'AG2W7DRNJVDV7'
				WHEN 'AMA1006' THEN 'AAFU50LW1NJ5N'
                -- Add new Amazon customers here, e.g.:
                -- WHEN 'MOR4778' THEN '<SellerId>'
                ELSE NULL
           END AS SellerId;
END
