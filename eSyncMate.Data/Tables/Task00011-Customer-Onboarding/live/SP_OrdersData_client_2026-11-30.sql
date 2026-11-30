/* Task 00011 [P0-02]  LIVE definition of dbo.SP_OrdersData at the client (ESYNCMATE), scripted by the user in SSMS on
   2026-11-30. Reference copy only: the starting point for the generic ASN mode (P1-02) and for the golden baseline.
   Do not run it on the dev database as it is - see README.md ("Client and dev differ"). */

ALTER PROCEDURE [dbo].[SP_OrdersData]
    @p_CustomerID       VARCHAR(50)  =  '',
    @p_DataType         VARCHAR(25) =  'API-JSON',
    @p_OrderStatus      VARCHAR(25) =  'New',
    @p_OrderDataStatus  VARCHAR(25) =  '@ORDERDATASTATUS@',
    @p_OrderId            INT =  0
AS
BEGIN
    DECLARE @l_CustomerID   VARCHAR(50),
            @l_DataType     VARCHAR(25),
            @l_OrderStatus  VARCHAR(25),
            @l_OrderDataStatus  VARCHAR(25) =  @p_OrderDataStatus,
            @l_OrderId        INT = @p_OrderId
    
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
