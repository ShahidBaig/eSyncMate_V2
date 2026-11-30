/* ==================================================================================================
   Task 00011 [P0-01]  Live configuration export   (READ ONLY - changes nothing)

   Shows how each customer is set up today: customer, partner groups, routes with schedules, connectors,
   flows, warehouse mapping, order field mappings and the per-customer tables. The marketplace templates
   and the "adopt" mapping are drafted from this, so it has to come from the LIVE database.

   No secret is selected:
     - connector keys, secrets, tokens, passwords and connection strings are never read
     - of the headers only the NAMES are shown
     - a parameter value is shown as *** when its name looks like a key, secret, token or password
     - a connector saved from Setup > Connectors is encrypted: it shows as ENCRYPTED and only its name and type
       are listed (its details are read later by the C# extractor, P3-02)

   HOW TO RUN
     Run as it is for all customers, or set @ErpCustomerID for one. In SSMS use "Results to Grid", then
     save each grid (right click > Save Results As) or copy with headers.
   Result grids: 1 Customers  2 Partner groups  3 Routes  4 Route types per customer  5 Connectors
                 6 Flows  7 Warehouse mapping  8 Order field mappings  9 Per-customer tables
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @ErpCustomerID VARCHAR(50) = '';      -- '' = all customers, or e.g. 'KNO8068'

DECLARE @Cust TABLE (Id INT PRIMARY KEY, ERPCustomerID NVARCHAR(250));

INSERT INTO @Cust (Id, ERPCustomerID)
SELECT C.Id, C.ERPCustomerID
FROM Customers C WITH (NOLOCK)
WHERE (@ErpCustomerID = '' OR C.ERPCustomerID = @ErpCustomerID)
  AND C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer');

/* ---- 1. Customers ---- */
SELECT '1 Customers' AS Section, C.Id, C.ERPCustomerID, C.Name, C.Marketplace, C.ISACustomerID,
       (SELECT COUNT(*) FROM Routes R WITH (NOLOCK) WHERE R.CustomerName = C.ERPCustomerID) AS Routes,
       (SELECT COUNT(*) FROM Routes R WITH (NOLOCK) WHERE R.CustomerName = C.ERPCustomerID AND R.Status = 'Active') AS ActiveRoutes,
       (SELECT COUNT(*) FROM Flows F WITH (NOLOCK) WHERE F.CustomerID = C.ERPCustomerID AND F.Status <> 'DELETED') AS Flows
FROM Customers C WITH (NOLOCK)
    INNER JOIN @Cust X ON X.Id = C.Id
ORDER BY C.ERPCustomerID;

/* ---- 2. Partner groups of these customers ---- */
SELECT '2 PartnerGroups' AS Section, G.Id, G.Description, S.ERPCustomerID AS SourceParty, D.ERPCustomerID AS DestinationParty
FROM PartnerGroups G WITH (NOLOCK)
    LEFT JOIN Customers S WITH (NOLOCK) ON S.Id = G.SourcePartyId
    LEFT JOIN Customers D WITH (NOLOCK) ON D.Id = G.DestinationPartyId
WHERE G.SourcePartyId IN (SELECT Id FROM @Cust) OR G.DestinationPartyId IN (SELECT Id FROM @Cust)
ORDER BY G.Id;

/* ---- 3. Routes ---- */
SELECT '3 Routes' AS Section, R.CustomerName AS ERPCustomerID, R.Id AS RouteId, R.Name, R.TypeId, T.Name AS RouteType, R.Status,
       SP.ERPCustomerID AS SourceParty, DP.ERPCustomerID AS DestinationParty,
       R.SourceConnectorId, SC.Name AS SourceConnector, R.DestinationConnectorId, DC.Name AS DestinationConnector,
       R.MapId, M.Name AS MapName, R.PartyGroupId, R.RouteGroup,
       R.FrequencyType, R.RepeatCount, R.ExecutionTime, R.WeekDays, R.OnDay, R.StartDate, R.EndDate,
       CASE WHEN ISNULL(R.JobID, '') <> '' THEN 'yes' ELSE 'no' END AS HasJobId
FROM Routes R WITH (NOLOCK)
    LEFT JOIN RouteTypes T WITH (NOLOCK) ON T.Id = R.TypeId
    LEFT JOIN Customers SP WITH (NOLOCK) ON SP.Id = R.SourcePartyId
    LEFT JOIN Customers DP WITH (NOLOCK) ON DP.Id = R.DestinationPartyId
    LEFT JOIN Connectors SC WITH (NOLOCK) ON SC.Id = R.SourceConnectorId
    LEFT JOIN Connectors DC WITH (NOLOCK) ON DC.Id = R.DestinationConnectorId
    LEFT JOIN Maps M WITH (NOLOCK) ON M.Id = R.MapId
WHERE R.CustomerName IN (SELECT ERPCustomerID FROM @Cust)
   OR (@ErpCustomerID = '' AND ISNULL(R.CustomerName, '') = '')
ORDER BY R.CustomerName, R.TypeId, R.Id;

/* ---- 4. Route types per customer (the "keep or retire" sheet starts from this) ---- */
SELECT '4 RouteTypes' AS Section, R.CustomerName AS ERPCustomerID, R.TypeId, T.Name AS RouteType,
       SUM(CASE WHEN R.Status = 'Active' THEN 1 ELSE 0 END) AS ActiveRoutes,
       SUM(CASE WHEN R.Status <> 'Active' THEN 1 ELSE 0 END) AS InActiveRoutes
FROM Routes R WITH (NOLOCK)
    LEFT JOIN RouteTypes T WITH (NOLOCK) ON T.Id = R.TypeId
WHERE R.CustomerName IN (SELECT ERPCustomerID FROM @Cust)
GROUP BY R.CustomerName, R.TypeId, T.Name
ORDER BY R.CustomerName, R.TypeId;

/* ---- 5. Connectors used by those routes ---- */
;WITH Used AS
(
    SELECT R.SourceConnectorId AS ConnectorId, R.CustomerName FROM Routes R WITH (NOLOCK) WHERE R.CustomerName IN (SELECT ERPCustomerID FROM @Cust)
    UNION
    SELECT R.DestinationConnectorId, R.CustomerName FROM Routes R WITH (NOLOCK) WHERE R.CustomerName IN (SELECT ERPCustomerID FROM @Cust)
),
Plain AS
(
    SELECT K.Id, CASE WHEN LEFT(K.Data, 4) = 'ENC:' THEN NULL WHEN ISJSON(K.Data) = 1 THEN K.Data ELSE NULL END AS J
    FROM Connectors K WITH (NOLOCK)
    WHERE K.Id IN (SELECT ConnectorId FROM Used)
)
SELECT '5 Connectors' AS Section, U.CustomerName AS ERPCustomerID, K.Id AS ConnectorId, K.Name, CT.Name AS ConnectorType,
       CASE WHEN LEFT(K.Data, 4) = 'ENC:' THEN 'ENCRYPTED' WHEN P.J IS NULL THEN 'NOT JSON' ELSE 'plain' END AS DataState,
       JSON_VALUE(P.J, '$.ConnectivityType') AS ConnectivityType,
       JSON_VALUE(P.J, '$.AuthType')         AS AuthType,
       JSON_VALUE(P.J, '$.BaseUrl')          AS BaseUrl,
       JSON_VALUE(P.J, '$.Url')              AS Url,
       JSON_VALUE(P.J, '$.Method')           AS Method,
       JSON_VALUE(P.J, '$.BodyFormat')       AS BodyFormat,
       JSON_VALUE(P.J, '$.CommandType')      AS CommandType,
       JSON_VALUE(P.J, '$.Command')          AS Command,
       JSON_VALUE(P.J, '$.CustomerID')       AS DataCustomerID,
       (SELECT STRING_AGG(CAST(JSON_VALUE(H.value, '$.Name') AS NVARCHAR(MAX)), ', ')
        FROM OPENJSON(P.J, '$.Headers') H) AS HeaderNames,
       (SELECT STRING_AGG(CAST(JSON_VALUE(Q.value, '$.Name') + '=' +
                   CASE WHEN JSON_VALUE(Q.value, '$.Name') LIKE '%key%' OR JSON_VALUE(Q.value, '$.Name') LIKE '%secret%'
                          OR JSON_VALUE(Q.value, '$.Name') LIKE '%token%' OR JSON_VALUE(Q.value, '$.Name') LIKE '%password%' OR JSON_VALUE(Q.value, '$.Name') LIKE '%pwd%'
                        THEN '***' ELSE ISNULL(JSON_VALUE(Q.value, '$.Value'), '') END AS NVARCHAR(MAX)), '; ')
        FROM OPENJSON(P.J, '$.Parmeters') Q) AS Parameters
FROM Used U
    INNER JOIN Connectors K WITH (NOLOCK) ON K.Id = U.ConnectorId
    LEFT JOIN ConnectorTypes CT WITH (NOLOCK) ON CT.Id = K.TypeId
    LEFT JOIN Plain P ON P.Id = K.Id
ORDER BY U.CustomerName, K.Name;

/* ---- 6. Flows and their routes ---- */
SELECT '6 Flows' AS Section, F.CustomerID AS ERPCustomerID, F.Id AS FlowId, F.Title, F.Status AS FlowStatus, F.SequenceNo,
       FD.Id AS FlowDetailId, FD.RouteId, R.Name AS RouteName, FD.Status AS DetailStatus, R.Status AS RouteStatus,
       FD.FrequencyType, FD.RepeatCount, FD.ExecutionTime, FD.WeekDays, FD.OnDay,
       CASE WHEN ISNULL(FD.FrequencyType, '') <> ISNULL(R.FrequencyType, '') OR ISNULL(FD.RepeatCount, 0) <> ISNULL(R.RepeatCount, 0)
              OR ISNULL(FD.ExecutionTime, '') <> ISNULL(R.ExecutionTime, '') OR ISNULL(FD.Status, '') <> ISNULL(R.Status, '')
            THEN 'DIFFERENT from route' ELSE 'same as route' END AS FlowVsRoute
FROM Flows F WITH (NOLOCK)
    LEFT JOIN FlowDetails FD WITH (NOLOCK) ON FD.FlowId = F.Id AND FD.Status <> 'DELETED'
    LEFT JOIN Routes R WITH (NOLOCK) ON R.Id = FD.RouteId
WHERE F.CustomerID IN (SELECT ERPCustomerID FROM @Cust) AND F.Status <> 'DELETED'
ORDER BY F.CustomerID, F.SequenceNo, F.Id, FD.Id;

/* ---- 7. Warehouse mapping (the tables differ per database, so each is read only if it exists) ---- */
IF OBJECT_ID('dbo.TargetPlusShipNodes') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT ''7 TargetPlusShipNodes'' AS Section, * FROM dbo.TargetPlusShipNodes WITH (NOLOCK)
                             WHERE @c = '''' OR CustomerID = @c ORDER BY CustomerID, WHSID', N'@c VARCHAR(50)', @c = @ErpCustomerID;

IF OBJECT_ID('dbo.WalmartShipNodes') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT ''7 WalmartShipNodes'' AS Section, * FROM dbo.WalmartShipNodes WITH (NOLOCK)
                             WHERE @c = '''' OR ISNULL(CustomerID, '''') IN (@c, '''') ORDER BY CustomerID, WHSID', N'@c VARCHAR(50)', @c = @ErpCustomerID;

IF OBJECT_ID('dbo.AmazonWarehouseMap') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT ''7 AmazonWarehouseMap'' AS Section, * FROM dbo.AmazonWarehouseMap WITH (NOLOCK)
                             WHERE @c = '''' OR CustomerID = @c', N'@c VARCHAR(50)', @c = @ErpCustomerID;

/* ---- 8. Order field mappings ---- */
IF OBJECT_ID('dbo.OrderFieldMappings') IS NOT NULL
    EXEC sys.sp_executesql N'SELECT ''8 OrderFieldMappings'' AS Section, CustomerID, FieldName, ReadPath, WritePath, ValueType, Priority, IsActive
                             FROM dbo.OrderFieldMappings WITH (NOLOCK) WHERE @c = '''' OR CustomerID = @c
                             ORDER BY CustomerID, FieldName, Priority', N'@c VARCHAR(50)', @c = @ErpCustomerID;

/* ---- 9. Per-customer tables, and whether the feed view includes them ---- */
DECLARE @ViewDef NVARCHAR(MAX) = OBJECT_DEFINITION(OBJECT_ID('dbo.VW_AllSCSInventoryFeedData'));

SELECT '9 CustomerTables' AS Section, X.ERPCustomerID,
       CASE WHEN OBJECT_ID('dbo.SCSInventoryFeedData_' + X.ERPCustomerID) IS NOT NULL THEN 'yes' ELSE 'NO' END AS FeedDataTable,
       CASE WHEN OBJECT_ID('dbo.SCSInventoryFeed_' + X.ERPCustomerID + '_Log') IS NOT NULL THEN 'yes' ELSE 'NO' END AS FeedLogTable,
       CASE WHEN @ViewDef IS NULL THEN 'view not readable'
            WHEN CHARINDEX('SCSInventoryFeedData_' + X.ERPCustomerID, @ViewDef) > 0 THEN 'yes' ELSE 'NO' END AS InFeedView,
       CASE WHEN CHARINDEX('''' + X.ERPCustomerID + '''', ISNULL(OBJECT_DEFINITION(OBJECT_ID('dbo.SP_OrdersData')), '')) > 0 THEN 'own branch' ELSE 'Target branch' END AS SP_OrdersData_ASN
FROM @Cust X
ORDER BY X.ERPCustomerID;
