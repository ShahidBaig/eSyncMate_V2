/* ==================================================================================================
   Task 00011 [P1-02b]  SP_OrdersData - ASN mode by marketplace   (APPLY)

   What changes
     The ASN mode of SP_OrdersData no longer has one branch per customer id. It takes the customer's
     marketplace (Customers.MarketplaceCode -> Marketplaces.AsnShape) and the carrier codes from
     CarrierCodeMappings. A new customer of an existing marketplace needs NO change of this procedure.

   What stays the same
     - the order mode (@ORDERDATASTATUS@) is untouched
     - for a scheduled ASN run every customer gets the same rows, columns and codes as before
       (proved on dev with the golden compare, and at the client with OB_03_..._Verify.sql)

   Two intended differences
     1. Single order re-transmit (@p_OrderId): every marketplace now returns that order only, also when it is
        already sent. Before, only the Shopify branch did; the others ignored the order id and returned the
        whole waiting batch.
     2. WAL4001MP: the old procedure ran its own branch AND the Target branch (a second result set that
        nobody read). Now there is one result set.

   Safety net for one release
     The old branches are kept inside the procedure. To switch back without a deployment:
         INSERT INTO ApplicationSettings (TagName, TagValue, CreatedDate, CreatedUser) VALUES ('OrdersDataLegacyAsn', '1', GETDATE(), 1)
     and to use the new mode again:  UPDATE ApplicationSettings SET TagValue = '0' WHERE TagName = 'OrdersDataLegacyAsn'

   Prerequisites: OB_01_Marketplaces.sql and OB_02_CarrierCodeMappings.sql applied (this script checks).

   HOW TO RUN
     1. As it is (@Apply = 0): dry run. Read the "Plan" grids. The procedure text below is checked by SQL Server
        for errors but not executed.
     2. Set @Apply = 1 and run again. The current definition is saved in ZDB_OB_03_SP_OrdersData first.
     3. Run OB_03_SP_OrdersData_ByMarketplace_Verify.sql.
     Undo: OB_03_SP_OrdersData_ByMarketplace_Revert.sql
   ================================================================================================== */

SET NOCOUNT ON;
SET NOEXEC OFF;

DECLARE @Apply BIT = 0;      -- 0 = dry run (default), 1 = apply

DECLARE @Stop NVARCHAR(500) = NULL;

IF OBJECT_ID('dbo.Marketplaces') IS NULL OR COL_LENGTH('dbo.Customers', 'MarketplaceCode') IS NULL
    SET @Stop = 'OB_01_Marketplaces.sql is not applied (table Marketplaces / column Customers.MarketplaceCode missing).';
ELSE IF OBJECT_ID('dbo.CarrierCodeMappings') IS NULL OR OBJECT_ID('dbo.fn_ResolveCarrierCode') IS NULL
    SET @Stop = 'OB_02_CarrierCodeMappings.sql is not applied (table CarrierCodeMappings / function fn_ResolveCarrierCode missing).';

IF @Stop IS NOT NULL
BEGIN
    PRINT 'STOPPED: ' + @Stop + ' Nothing was changed.';
    SET NOEXEC ON;
END

DECLARE @Def NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.SP_OrdersData'));

SELECT 'Plan 1 - procedure' AS Step,
       CASE WHEN @Def IS NULL THEN 'SP_OrdersData does not exist: it will be created'
            WHEN @Def LIKE '%fn_ResolveCarrierCode%' THEN 'SP_OrdersData is already the marketplace version: it will be written again (same text)'
            ELSE 'SP_OrdersData is the customer-id version: it will be replaced (old text saved first)' END AS [Plan];

-- every customer: which ASN shape it had (own branch or Target) and which shape it gets
EXEC sys.sp_executesql N'
    SELECT ''Plan 2 - customers'' AS Step, C.ERPCustomerID, C.MarketplaceCode, ISNULL(M.AsnShape, ''TARGETPLUS'') AS NewAsnShape,
           CASE WHEN CHARINDEX('''''''' + C.ERPCustomerID + '''''''', @d) > 0 THEN ''own branch'' ELSE ''Target branch'' END AS OldBranch,
           (SELECT COUNT(*) FROM dbo.CarrierCodeMappings K WHERE K.MarketplaceCode = ISNULL(NULLIF(C.MarketplaceCode, ''''), ''TARGETPLUS'') AND K.IsActive = 1) AS CarrierRows,
           CASE WHEN NOT EXISTS (SELECT 1 FROM dbo.CarrierCodeMappings K WHERE K.MarketplaceCode = ISNULL(NULLIF(C.MarketplaceCode, ''''), ''TARGETPLUS'') AND K.MatchType = ''DEFAULT'' AND K.IsActive = 1 AND K.ErpCustomerID IS NULL)
                     THEN ''STOP: no DEFAULT carrier row for this marketplace''
                WHEN C.MarketplaceCode IS NOT NULL AND M.Code IS NULL THEN ''STOP: marketplace code is not in table Marketplaces''
                WHEN C.MarketplaceCode IS NULL AND CHARINDEX('''''''' + C.ERPCustomerID + '''''''', @d) > 0 AND @d NOT LIKE ''%fn_ResolveCarrierCode%''
                     THEN ''STOP: customer has an own branch today but no marketplace code''
                ELSE ''OK'' END AS [Check]
    FROM dbo.Customers C WITH (NOLOCK)
        LEFT JOIN dbo.Marketplaces M ON M.Code = C.MarketplaceCode
    WHERE C.ERPCustomerID NOT IN (''eSyncMate'', ''SPARS Customer'')
    ORDER BY C.MarketplaceCode, C.ERPCustomerID;', N'@d NVARCHAR(MAX)', @d = @Def;

DECLARE @Problems INT = 0;

EXEC sys.sp_executesql N'
    SELECT @n = COUNT(*)
    FROM dbo.Customers C WITH (NOLOCK)
        LEFT JOIN dbo.Marketplaces M ON M.Code = C.MarketplaceCode
    WHERE C.ERPCustomerID NOT IN (''eSyncMate'', ''SPARS Customer'')
      AND (   NOT EXISTS (SELECT 1 FROM dbo.CarrierCodeMappings K WHERE K.MarketplaceCode = ISNULL(NULLIF(C.MarketplaceCode, ''''), ''TARGETPLUS'') AND K.MatchType = ''DEFAULT'' AND K.IsActive = 1 AND K.ErpCustomerID IS NULL)
           OR (C.MarketplaceCode IS NOT NULL AND M.Code IS NULL)
           OR (C.MarketplaceCode IS NULL AND CHARINDEX('''''''' + C.ERPCustomerID + '''''''', @d) > 0 AND @d NOT LIKE ''%fn_ResolveCarrierCode%''));',
    N'@d NVARCHAR(MAX), @n INT OUTPUT', @d = @Def, @n = @Problems OUTPUT;

IF @Problems > 0
BEGIN
    PRINT 'STOPPED: ' + CAST(@Problems AS VARCHAR(10)) + ' customer(s) with a STOP in the Check column. Nothing was changed.';
    SET NOEXEC ON;
END

IF @Apply = 0
BEGIN
    PRINT 'DRY RUN: nothing was changed. Set @Apply = 1 to apply.';
    SET NOEXEC ON;
END

/* ---- apply: save the current definition (only when it is still the customer-id version) ---- */
IF OBJECT_ID('dbo.ZDB_OB_03_SP_OrdersData') IS NULL
    CREATE TABLE dbo.ZDB_OB_03_SP_OrdersData (Id INT IDENTITY PRIMARY KEY, BackupDate DATETIME NOT NULL DEFAULT GETDATE(),
                                              BackupBy NVARCHAR(128) NOT NULL DEFAULT SUSER_SNAME(), Definition NVARCHAR(MAX) NOT NULL);

IF @Def IS NOT NULL AND @Def NOT LIKE '%fn_ResolveCarrierCode%'
    INSERT INTO dbo.ZDB_OB_03_SP_OrdersData (Definition) VALUES (@Def);
GO

CREATE OR ALTER PROCEDURE [dbo].[SP_OrdersData]
    @p_CustomerID       VARCHAR(50)  =  '',
    @p_DataType         VARCHAR(25) =  'API-JSON',
    @p_OrderStatus      VARCHAR(25) =  'New',
    @p_OrderDataStatus  VARCHAR(25) =  '@ORDERDATASTATUS@',
    @p_OrderId            INT =  0,
    @p_Legacy           BIT = NULL          -- Task 00011: NULL = as the setting OrdersDataLegacyAsn says; 1 / 0 force the old / new ASN mode (verify script)
AS
BEGIN
    /* Task 00011 [P1-02]: ASN mode by MARKETPLACE instead of by customer id.
         - the customer's marketplace (Customers.MarketplaceCode -> Marketplaces.AsnShape) decides the columns
         - carrier codes come from CarrierCodeMappings (dbo.fn_ResolveCarrierCode): customer rows first, then marketplace rows
         - a customer without a marketplace code gets the Target Plus shape and codes, as any unknown customer did before
         - every shape honours @p_OrderId (single order re-transmit: that order only, also when it is already sent)
       The former customer-id branches are kept unchanged below for one release: they run when the ApplicationSettings
       tag OrdersDataLegacyAsn is 1 / true (or @p_Legacy = 1). The order mode (@ORDERDATASTATUS@) is not changed. */
    DECLARE @l_CustomerID   VARCHAR(50),
            @l_DataType     VARCHAR(25),
            @l_OrderStatus  VARCHAR(25),
            @l_OrderDataStatus  VARCHAR(25) =  @p_OrderDataStatus,
            @l_OrderId        INT = @p_OrderId,
            @l_UseLegacy      BIT = 0,
            @l_Market         VARCHAR(30) = NULL,
            @l_Shape          VARCHAR(30) = NULL

    BEGIN TRY
        SET @l_CustomerID = @p_CustomerID;
        SET @l_DataType = @p_DataType
        SET @l_OrderStatus = @p_OrderStatus

        IF @l_OrderDataStatus = '@ORDERDATASTATUS@'
        BEGIN
            SELECT O.Id, OD.Data,O.OrderNumber, OD.Id OrderDataId,O.ExternalId,O.Status
            FROM Orders O WITH (NOLOCK)
                INNER JOIN OrderData OD WITH (NOLOCK)  ON O.Id = OD.OrderId
                INNER JOIN Customers C WITH (NOLOCK)  ON O.CustomerId = C.Id
            WHERE C.ERPCustomerID = @l_CustomerID AND O.Status IN (
                            SELECT LTRIM(RTRIM(value))
                            FROM STRING_SPLIT(@l_OrderStatus, ',')
                          ) AND Type = @l_DataType
                AND O.Id = CASE WHEN @l_OrderId = 0 THEN O.Id ELSE @l_OrderId END
        END
        ELSE
        BEGIN
            IF @p_Legacy IS NOT NULL
                SET @l_UseLegacy = @p_Legacy;
            ELSE IF EXISTS (SELECT 1 FROM ApplicationSettings WITH (NOLOCK) WHERE TagName = 'OrdersDataLegacyAsn' AND LTRIM(RTRIM(TagValue)) IN ('1', 'true'))
                SET @l_UseLegacy = 1;

            IF @l_UseLegacy = 1
            BEGIN
                /* ===== former ASN mode: one branch per customer id (unchanged copy of the client definition of 2026-11-30) ===== */
                IF @l_CustomerID = 'WAL4001MP'
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FH' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'G2' ELSE 'FH' END) LevelOfService,
                        MAX(O.ShipToAddress2) ShippingMethod,
                        O.ExternalId AS  SellerOrderId
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                IF @l_CustomerID = 'WAL4001MPCA'
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FH' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'G2' ELSE 'FH' END) LevelOfService,
                        MAX(O.ShipToAddress2) ShippingMethod,
                        O.ExternalId AS  SellerOrderId
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('MAC0149M')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'fedex' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'ups' ELSE 'fedex' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedExGround' ELSE 'FedExGround' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('LOW2221MP')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FDEG' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPSG' ELSE 'FDEG' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedExGround' ELSE 'FedExGround' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('KNO8068')
                BEGIN
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                                MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FEDEX' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPS' ELSE 'FEDEX' END) LevelOfService,
                                MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedExGround' ELSE 'FedExGround' END) ShippingMethod,
                                O.ExternalId AS SellerOrderId, MAX(D.ItemID) ItemID,
                                -- Shipped = true when total ordered qty = total ASN qty (no remaining qty to ship)
                                CAST(CASE WHEN MAX(OD.RemainingQty) = 0 THEN 1 ELSE 0 END AS BIT) AS Shipped
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                        CROSS APPLY (
                            SELECT SUM(D2.LineQty) - SUM(ISNULL(D2.ASNQty, 0)) - SUM(ISNULL(D2.CancelQty, 0)) RemainingQty
                            FROM OrderDetail D2 WITH (NOLOCK)
                            WHERE D2.OrderId = O.Id
                        ) OD
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('AMA1005')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPSG' ELSE 'FedEx' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx Ground' ELSE 'FedEx Ground' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID,Max(D.order_line_id) AS order_line_id,Max(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD' --AND O.Id = 234033
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('AMA1000')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPSG' ELSE 'FedEx' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx Ground' ELSE 'FedEx Ground' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID,Max(D.order_line_id) AS order_line_id,Max(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD' --AND O.Id = 234033
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('MOR4778')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPSG' ELSE 'FedEx' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx Ground' ELSE 'FedEx Ground' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID,Max(D.order_line_id) AS order_line_id,Max(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD' --AND O.Id = 234033
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('AMA1006')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPSG' ELSE 'FedEx' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedEx Ground' ELSE 'FedEx Ground' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID,Max(D.order_line_id) AS order_line_id,Max(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD' --AND O.Id = 234033
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('WKE1000')
                BEGIN
                    -- Task 00006: Shopify. LevelOfService = Shopify tracking company (exact spelling Shopify knows),
                    -- ShippingMethod = the ERP text as it is, order_line_id = the Shopify line item gid
                    -- Carriers from the client (2026-10-26): FedEx, UPS + LTL R+L Carriers, Estes, XPO Logistics, Pilot Freight, Purolator
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod LIKE 'FEDEX%' OR D.ShippingMethod LIKE 'FED EX%' OR D.ShippingMethod LIKE 'FDX%' THEN 'FedEx'
                                 WHEN D.ShippingMethod LIKE 'UPS%' THEN 'UPS'
                                 WHEN D.ShippingMethod LIKE 'USPS%' THEN 'USPS'
                                 WHEN D.ShippingMethod LIKE 'DHL%' THEN 'DHL Express'
                                 WHEN D.ShippingMethod LIKE 'Canada Post%' THEN 'Canada Post'
                                 WHEN D.ShippingMethod LIKE 'Purolator%' THEN 'Purolator'
                                 WHEN D.ShippingMethod LIKE 'Canpar%' THEN 'Canpar'
                                 WHEN D.ShippingMethod LIKE 'R+L%' OR D.ShippingMethod LIKE 'R&L%' OR D.ShippingMethod LIKE 'R and L%' OR D.ShippingMethod LIKE 'RL Carrier%' THEN 'R+L Carriers'
                                 WHEN D.ShippingMethod LIKE 'Estes%' THEN 'Estes'
                                 WHEN D.ShippingMethod LIKE 'XPO%' THEN 'XPO Logistics'
                                 WHEN D.ShippingMethod LIKE 'Pilot%' THEN 'Pilot Freight'
                                 ELSE 'FedEx' END) LevelOfService,
                        MAX(D.ShippingMethod) ShippingMethod,
                        O.ExternalId AS SellerOrderId, MAX(D.ItemID) ItemID, MAX(D.order_line_id) AS order_line_id, MAX(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND (O.Status = @l_OrderStatus OR @l_OrderId <> 0) AND ISNULL(D.TrackingNo, '') <> ''
                        AND (ISNULL(D.[Status], '') = 'ASNRVD' OR (@l_OrderId <> 0 AND ISNULL(D.[Status], '') = 'ASNSNT'))
                        AND (@l_OrderId = 0 OR O.Id = @l_OrderId)
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_CustomerID IN ('MIC1300MP')
                BEGIN
                        SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' OR D.ShippingMethod = 'FEDEX GROUND' THEN 'FEDEX' WHEN D.ShippingMethod LIKE 'UPS %' THEN 'UPS' ELSE 'FEDEX' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedExGround' ELSE 'FedExGround' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId,MAX(D.ItemID) ItemID,Max(D.order_line_id) AS order_line_id,Max(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE
                BEGIN
                    --SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate + 'T' + CONVERT(VARCHAR,GETDATE(), 114) + 'Z' ShippedDate, SUM(D.LineQty) LineQty,
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, 
                        CASE WHEN CONVERT(VARCHAR,D.ShippedDate,101)=REPLACE(CONVERT(VARCHAR,O.OrderDate, 102), '.', '-') THEN LEFT(D.ShippedDate,10) + 'T' + SUBSTRING(CONVERT(VARCHAR,DATEADD(HH,1, O.OrderDate), 114),0,9) + '.000Z' ELSE LEFT(D.ShippedDate,10) + 'T00:00:00.000Z' END ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FH' 
                                 WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'G2' 
                                 WHEN D.ShippingMethod = 'UPS SurePost USPS Delivery' THEN 'SP' 
                                 WHEN D.ShippingMethod = 'Fedex Smartpost' THEN 'FP' 
                                 WHEN D.ShippingMethod = 'UPS Ground Service' THEN 'G2' 
                                 ELSE 'FH' END) LevelOfService,
                        MAX(CASE WHEN D.ShippingMethod = 'FEDEX HOME DELIVERY' THEN 'FedExGroundHomeDelivery' 
                                 WHEN D.ShippingMethod = 'FEDEX GROUND' THEN 'FedExGround' 
                                 WHEN D.ShippingMethod = 'UPS SurePost USPS Delivery' THEN 'UPSSurePost' 
                                 WHEN D.ShippingMethod = 'Fedex Smartpost' THEN 'FedExSmartPost'
                                 WHEN D.ShippingMethod = 'UPS Ground Service' THEN 'UPSGround'
                                 ELSE 'FedExGround' END ) ShippingMethod,
                        O.ExternalId AS  SellerOrderId
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                    WHERE C.ERPCustomerID = @l_CustomerID AND O.Status = @l_OrderStatus AND ISNULL(D.TrackingNo, '') <> ''
                        AND ISNULL(D.[Status], '') = 'ASNRVD'
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, O.OrderDate
                END
            END
            ELSE
            BEGIN
                /* ===== ASN mode by marketplace ===== */
                SELECT @l_Market = C.MarketplaceCode, @l_Shape = M.AsnShape
                FROM Customers C WITH (NOLOCK)
                    LEFT JOIN Marketplaces M WITH (NOLOCK) ON M.Code = C.MarketplaceCode
                WHERE C.ERPCustomerID = @l_CustomerID;

                SET @l_Market = ISNULL(NULLIF(@l_Market, ''), 'TARGETPLUS');
                SET @l_Shape  = ISNULL(NULLIF(@l_Shape, ''), 'TARGETPLUS');

                IF @l_Shape = 'WALMART'
                BEGIN
                    -- the method code sent to Walmart is the order's own (Orders.ShipToAddress2)
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CC.LevelOfService) LevelOfService,
                        MAX(O.ShipToAddress2) ShippingMethod,
                        O.ExternalId AS  SellerOrderId
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                        OUTER APPLY dbo.fn_ResolveCarrierCode(@l_Market, @l_CustomerID, D.ShippingMethod) CC
                    WHERE C.ERPCustomerID = @l_CustomerID AND (O.Status = @l_OrderStatus OR @l_OrderId <> 0) AND ISNULL(D.TrackingNo, '') <> ''
                        AND (ISNULL(D.[Status], '') = 'ASNRVD' OR (@l_OrderId <> 0 AND ISNULL(D.[Status], '') = 'ASNSNT'))
                        AND (@l_OrderId = 0 OR O.Id = @l_OrderId)
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_Shape = 'MIRAKL_BASIC'
                BEGIN
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CC.LevelOfService) LevelOfService,
                        MAX(CC.ShippingMethod) ShippingMethod,
                        O.ExternalId AS  SellerOrderId, MAX(D.ItemID) ItemID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                        OUTER APPLY dbo.fn_ResolveCarrierCode(@l_Market, @l_CustomerID, D.ShippingMethod) CC
                    WHERE C.ERPCustomerID = @l_CustomerID AND (O.Status = @l_OrderStatus OR @l_OrderId <> 0) AND ISNULL(D.TrackingNo, '') <> ''
                        AND (ISNULL(D.[Status], '') = 'ASNRVD' OR (@l_OrderId <> 0 AND ISNULL(D.[Status], '') = 'ASNSNT'))
                        AND (@l_OrderId = 0 OR O.Id = @l_OrderId)
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_Shape = 'KNOT'
                BEGIN
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CC.LevelOfService) LevelOfService,
                        MAX(CC.ShippingMethod) ShippingMethod,
                        O.ExternalId AS SellerOrderId, MAX(D.ItemID) ItemID,
                        -- Shipped = true when total ordered qty = total ASN qty (no remaining qty to ship)
                        CAST(CASE WHEN MAX(OD.RemainingQty) = 0 THEN 1 ELSE 0 END AS BIT) AS Shipped
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                        OUTER APPLY dbo.fn_ResolveCarrierCode(@l_Market, @l_CustomerID, D.ShippingMethod) CC
                        CROSS APPLY (
                            SELECT SUM(D2.LineQty) - SUM(ISNULL(D2.ASNQty, 0)) - SUM(ISNULL(D2.CancelQty, 0)) RemainingQty
                            FROM OrderDetail D2 WITH (NOLOCK)
                            WHERE D2.OrderId = O.Id
                        ) OD
                    WHERE C.ERPCustomerID = @l_CustomerID AND (O.Status = @l_OrderStatus OR @l_OrderId <> 0) AND ISNULL(D.TrackingNo, '') <> ''
                        AND (ISNULL(D.[Status], '') = 'ASNRVD' OR (@l_OrderId <> 0 AND ISNULL(D.[Status], '') = 'ASNSNT'))
                        AND (@l_OrderId = 0 OR O.Id = @l_OrderId)
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE IF @l_Shape IN ('AMAZON', 'MICHAELS', 'SHOPIFY')
                BEGIN
                    -- a mapping row without ShippingMethod (Shopify) sends the ERP text as it is
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CC.LevelOfService) LevelOfService,
                        MAX(ISNULL(CC.ShippingMethod, D.ShippingMethod)) ShippingMethod,
                        O.ExternalId AS  SellerOrderId, MAX(D.ItemID) ItemID, MAX(D.order_line_id) AS order_line_id, MAX(D.Id) AS OrderDetailID
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                        OUTER APPLY dbo.fn_ResolveCarrierCode(@l_Market, @l_CustomerID, D.ShippingMethod) CC
                    WHERE C.ERPCustomerID = @l_CustomerID AND (O.Status = @l_OrderStatus OR @l_OrderId <> 0) AND ISNULL(D.TrackingNo, '') <> ''
                        AND (ISNULL(D.[Status], '') = 'ASNRVD' OR (@l_OrderId <> 0 AND ISNULL(D.[Status], '') = 'ASNSNT'))
                        AND (@l_OrderId = 0 OR O.Id = @l_OrderId)
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate
                END
                ELSE
                BEGIN
                    -- TARGETPLUS, and every customer without a marketplace code
                    SELECT O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo,
                        CASE WHEN CONVERT(VARCHAR,D.ShippedDate,101)=REPLACE(CONVERT(VARCHAR,O.OrderDate, 102), '.', '-') THEN LEFT(D.ShippedDate,10) + 'T' + SUBSTRING(CONVERT(VARCHAR,DATEADD(HH,1, O.OrderDate), 114),0,9) + '.000Z' ELSE LEFT(D.ShippedDate,10) + 'T00:00:00.000Z' END ShippedDate, SUM(D.LineQty) LineQty,
                        MAX(CC.LevelOfService) LevelOfService,
                        MAX(CC.ShippingMethod) ShippingMethod,
                        O.ExternalId AS  SellerOrderId
                    FROM Orders O WITH (NOLOCK)
                        INNER JOIN Customers C WITH (NOLOCK) ON O.CustomerId = C.Id
                        INNER JOIN OrderDetail D WITH (NOLOCK) ON O.Id = D.OrderId
                        OUTER APPLY dbo.fn_ResolveCarrierCode(@l_Market, @l_CustomerID, D.ShippingMethod) CC
                    WHERE C.ERPCustomerID = @l_CustomerID AND (O.Status = @l_OrderStatus OR @l_OrderId <> 0) AND ISNULL(D.TrackingNo, '') <> ''
                        AND (ISNULL(D.[Status], '') = 'ASNRVD' OR (@l_OrderId <> 0 AND ISNULL(D.[Status], '') = 'ASNSNT'))
                        AND (@l_OrderId = 0 OR O.Id = @l_OrderId)
                    GROUP BY O.Id, O.OrderNumber, O.ExternalId, D.[LineNo], D.TrackingNo, D.ShippedDate, O.OrderDate
                END
            END
        END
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
END
GO

SET NOEXEC OFF;
GO

SELECT CASE WHEN OBJECT_DEFINITION(OBJECT_ID('dbo.SP_OrdersData')) LIKE '%fn_ResolveCarrierCode%'
            THEN 'SP_OrdersData is the MARKETPLACE version. Run OB_03_SP_OrdersData_ByMarketplace_Verify.sql'
            ELSE 'SP_OrdersData is still the customer-id version (dry run, or stopped).' END AS Result;
