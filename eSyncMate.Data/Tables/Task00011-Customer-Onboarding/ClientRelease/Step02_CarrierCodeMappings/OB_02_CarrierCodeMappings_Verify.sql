/* ==================================================================================================
   Task 00011 [P1-02a]  CarrierCodeMappings + fn_ResolveCarrierCode   (VERIFY, read only)

   Grid 1: objects exist, rows per marketplace.
   Grid 2: the proof. For every marketplace and a list of ERP ship methods (known ones, unknown ones, empty,
           NULL) the table result is compared with the OLD hard-coded CASE of SP_OrdersData.
           Expected: one row "ALL EQUAL". Any other row is a difference and must be fixed before OB_03.
   ================================================================================================== */

SET NOCOUNT ON;

SELECT 'Table CarrierCodeMappings' AS [Object], CASE WHEN OBJECT_ID('dbo.CarrierCodeMappings') IS NOT NULL THEN 'OK' ELSE 'MISSING' END AS State
UNION ALL
SELECT 'Function fn_ResolveCarrierCode', CASE WHEN OBJECT_ID('dbo.fn_ResolveCarrierCode') IS NOT NULL THEN 'OK' ELSE 'MISSING' END;

IF OBJECT_ID('dbo.CarrierCodeMappings') IS NULL OR OBJECT_ID('dbo.fn_ResolveCarrierCode') IS NULL
BEGIN
    PRINT 'Not applied yet: run OB_02_CarrierCodeMappings.sql with @Apply = 1 first.';
    RETURN;
END

EXEC sys.sp_executesql N'
    SELECT MarketplaceCode, COUNT(*) AS Rows, SUM(CASE WHEN ErpCustomerID IS NULL THEN 0 ELSE 1 END) AS CustomerRows,
           SUM(CASE WHEN MatchType = ''DEFAULT'' AND ErpCustomerID IS NULL AND IsActive = 1 THEN 1 ELSE 0 END) AS DefaultRows
    FROM dbo.CarrierCodeMappings GROUP BY MarketplaceCode ORDER BY MarketplaceCode;';

EXEC sys.sp_executesql N'
    DECLARE @Methods TABLE (M VARCHAR(50) NULL);

    INSERT INTO @Methods (M)
    VALUES (''FEDEX HOME DELIVERY''), (''FEDEX GROUND''), (''fedex ground''), (''FEDEX GROUND ''), (''UPS Ground Service''), (''UPS SurePost USPS Delivery''),
           (''Fedex Smartpost''), (''UPS 2ND DAY AIR''), (''UPS''), (''UPSN''), (''FED EX FREIGHT''), (''FDX EXPRESS''), (''USPS PRIORITY''), (''DHL EXPRESS''),
           (''Canada Post Regular''), (''Purolator Ground''), (''Canpar''), (''R+L Carriers''), (''R&L CARRIERS''), (''R and L Freight''), (''RL Carriers''),
           (''Estes Express''), (''XPO Logistics''), (''Pilot Freight''), (''SOME UNKNOWN CARRIER''), (''''), (NULL);

    WITH Old AS
    (
        SELECT K.Code, X.M,
               CASE K.Code
                    WHEN ''WALMART''    THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' THEN ''FH'' WHEN X.M = ''FEDEX GROUND'' THEN ''G2'' ELSE ''FH'' END
                    WHEN ''MACYS''      THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' OR X.M = ''FEDEX GROUND'' THEN ''fedex'' WHEN X.M LIKE ''UPS %'' THEN ''ups'' ELSE ''fedex'' END
                    WHEN ''LOWES''      THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' OR X.M = ''FEDEX GROUND'' THEN ''FDEG'' WHEN X.M LIKE ''UPS %'' THEN ''UPSG'' ELSE ''FDEG'' END
                    WHEN ''KNOT''       THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' OR X.M = ''FEDEX GROUND'' THEN ''FEDEX'' WHEN X.M LIKE ''UPS %'' THEN ''UPS'' ELSE ''FEDEX'' END
                    WHEN ''AMAZON''     THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' OR X.M = ''FEDEX GROUND'' THEN ''FedEx'' WHEN X.M LIKE ''UPS %'' THEN ''UPSG'' ELSE ''FedEx'' END
                    WHEN ''MICHAELS''   THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' OR X.M = ''FEDEX GROUND'' THEN ''FEDEX'' WHEN X.M LIKE ''UPS %'' THEN ''UPS'' ELSE ''FEDEX'' END
                    WHEN ''TARGETPLUS'' THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' THEN ''FH'' WHEN X.M = ''FEDEX GROUND'' THEN ''G2'' WHEN X.M = ''UPS SurePost USPS Delivery'' THEN ''SP''
                                                  WHEN X.M = ''Fedex Smartpost'' THEN ''FP'' WHEN X.M = ''UPS Ground Service'' THEN ''G2'' ELSE ''FH'' END
                    WHEN ''SHOPIFY''    THEN CASE WHEN X.M LIKE ''FEDEX%'' OR X.M LIKE ''FED EX%'' OR X.M LIKE ''FDX%'' THEN ''FedEx'' WHEN X.M LIKE ''UPS%'' THEN ''UPS'' WHEN X.M LIKE ''USPS%'' THEN ''USPS''
                                                  WHEN X.M LIKE ''DHL%'' THEN ''DHL Express'' WHEN X.M LIKE ''Canada Post%'' THEN ''Canada Post'' WHEN X.M LIKE ''Purolator%'' THEN ''Purolator''
                                                  WHEN X.M LIKE ''Canpar%'' THEN ''Canpar''
                                                  WHEN X.M LIKE ''R+L%'' OR X.M LIKE ''R&L%'' OR X.M LIKE ''R and L%'' OR X.M LIKE ''RL Carrier%'' THEN ''R+L Carriers''
                                                  WHEN X.M LIKE ''Estes%'' THEN ''Estes'' WHEN X.M LIKE ''XPO%'' THEN ''XPO Logistics'' WHEN X.M LIKE ''Pilot%'' THEN ''Pilot Freight'' ELSE ''FedEx'' END
               END AS OldLevel,
               CASE K.Code
                    WHEN ''WALMART''    THEN NULL            -- Walmart sends Orders.ShipToAddress2
                    WHEN ''SHOPIFY''    THEN NULL            -- Shopify sends the ERP text as it is
                    WHEN ''AMAZON''     THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' THEN ''FedExGroundHomeDelivery'' WHEN X.M = ''FEDEX GROUND'' THEN ''FedEx Ground'' ELSE ''FedEx Ground'' END
                    WHEN ''TARGETPLUS'' THEN CASE WHEN X.M = ''FEDEX HOME DELIVERY'' THEN ''FedExGroundHomeDelivery'' WHEN X.M = ''FEDEX GROUND'' THEN ''FedExGround''
                                                  WHEN X.M = ''UPS SurePost USPS Delivery'' THEN ''UPSSurePost'' WHEN X.M = ''Fedex Smartpost'' THEN ''FedExSmartPost''
                                                  WHEN X.M = ''UPS Ground Service'' THEN ''UPSGround'' ELSE ''FedExGround'' END
                    ELSE                     CASE WHEN X.M = ''FEDEX HOME DELIVERY'' THEN ''FedExGroundHomeDelivery'' WHEN X.M = ''FEDEX GROUND'' THEN ''FedExGround'' ELSE ''FedExGround'' END
               END AS OldMethod
        FROM (VALUES (''WALMART''), (''MACYS''), (''LOWES''), (''KNOT''), (''AMAZON''), (''MICHAELS''), (''TARGETPLUS''), (''SHOPIFY'')) K(Code)
            CROSS JOIN @Methods X
    ),
    Cmp AS
    (
        SELECT O.Code, O.M, O.OldLevel, N.LevelOfService AS NewLevel, O.OldMethod, N.ShippingMethod AS NewMethod
        FROM Old O
            OUTER APPLY dbo.fn_ResolveCarrierCode(O.Code, ''NO-SUCH-CUSTOMER'', O.M) N
    )
    SELECT Code AS Marketplace, ISNULL(M, ''<NULL>'') AS ErpShipMethod, OldLevel, NewLevel, OldMethod, NewMethod, ''DIFFERENT'' AS Result
    FROM Cmp
    WHERE ISNULL(OldLevel, ''<n>'') <> ISNULL(NewLevel, ''<n>'') COLLATE Latin1_General_BIN OR ISNULL(OldMethod, ''<n>'') <> ISNULL(NewMethod, ''<n>'') COLLATE Latin1_General_BIN
    UNION ALL
    SELECT ''(all 8 marketplaces)'', CAST(COUNT(*) AS VARCHAR(10)) + '' combinations checked'', NULL, NULL, NULL, NULL, ''ALL EQUAL''
    FROM Cmp
    HAVING SUM(CASE WHEN ISNULL(OldLevel, ''<n>'') <> ISNULL(NewLevel, ''<n>'') COLLATE Latin1_General_BIN OR ISNULL(OldMethod, ''<n>'') <> ISNULL(NewMethod, ''<n>'') COLLATE Latin1_General_BIN THEN 1 ELSE 0 END) = 0;';
