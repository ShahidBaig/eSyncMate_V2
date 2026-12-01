"""
Task 00011: builds the client release folder  ClientRelease/  from the scripts of the task folder.

  - generates OB_00_PreFlight_Check.sql from the templates (every route type, connector type, map and stored
    procedure they use must exist at the client) - so the check never goes out of date
  - copies every release script into its step folder, unchanged
  - writes MANIFEST.md: source file -> release file -> SHA-256 (the test "ReleaseFolder" fails when a copy differs)

The task folder stays the ONLY place where scripts are edited. After any change: run this again.
Run:  python tools/build_release.py      (from the task folder)
"""
import glob, hashlib, io, json, os, re, shutil

HERE = os.path.dirname(os.path.abspath(__file__))
TASK = os.path.dirname(HERE)
REPO = os.path.abspath(os.path.join(TASK, '..', '..', '..'))
TEMPLATES = os.path.join(REPO, 'eSyncMate.Processor', 'Provisioning', 'Templates')
OUT = os.path.join(TASK, 'ClientRelease')

# ---------------------------------------------------------------- what goes where (order = run order)
STEPS = [
    ('Step00_PreFlight',               ['OB_00_PreFlight_Check.sql']),
    ('Step01_Marketplaces',            ['OB_01_Marketplaces.sql', 'OB_01_Marketplaces_Verify.sql', 'OB_01_Marketplaces_Revert.sql']),
    ('Step02_CarrierCodeMappings',     ['OB_02_CarrierCodeMappings.sql', 'OB_02_CarrierCodeMappings_Verify.sql', 'OB_02_CarrierCodeMappings_Revert.sql']),
    ('Step03_SP_OrdersData',           ['OB_03_SP_OrdersData_ByMarketplace.sql', 'OB_03_SP_OrdersData_ByMarketplace_Verify.sql', 'OB_03_SP_OrdersData_ByMarketplace_Revert.sql']),
    ('Step04_CustomerFeedTables',      ['OB_04_CustomerFeedTables.sql', 'OB_04_CustomerFeedTables_Verify.sql', 'OB_04_CustomerFeedTables_Revert.sql']),
    ('Step05_OrderFieldMappings',      ['OB_05_OrderFieldMappings.sql', 'OB_05_OrderFieldMappings_Verify.sql', 'OB_05_OrderFieldMappings_Revert.sql']),
    ('Step06_CustomerSettings_Prices', ['OB_06_CustomerSettings_PriceRule.sql', 'OB_06_CustomerSettings_PriceRule_Verify.sql', 'OB_06_CustomerSettings_PriceRule_Revert.sql']),
    ('Step07_AmazonWarehouseMap',      ['OB_07_AmazonWarehouseMap_Default.sql', 'OB_07_AmazonWarehouseMap_Default_Revert.sql']),
    ('Step08_Provisioning_Registry',   ['OB_08_Provisioning_Registry.sql', 'OB_08_Provisioning_Registry_Verify.sql', 'OB_08_Provisioning_Registry_Revert.sql']),
    ('Step09_Developer_Role',          ['OB_09_Developer_Role.sql', 'OB_09_Developer_Role_Verify.sql', 'OB_09_Developer_Role_Revert.sql', 'OB_09_Developer_Grant.sql']),
    ('Step10_Platform_Settings_Optional', ['OB_12_Onboarding_Platform_Settings.sql']),
    ('Step11_PostRelease_Check',       ['OB_99_PostRelease_Check.sql']),
    ('Tools_After_Release',            ['OB_08_Onboarded_Customer_Check.sql', 'OB_10_Adopt_Revert.sql', 'OB_11_Provisioned_Customer_Remove.sql']),
]
DOCS = [('Release_RunSheet.md', 'README.md'), ('Stage7_Adoption_Runbook.md', 'Stage7_Adoption_Runbook.md'),
        ('Runbook_Onboard_New_Customer.md', 'Runbook_Onboard_New_Customer.md')]

# ---------------------------------------------------------------- OB_00 from the templates
def template_refs():
    src = io.open(os.path.join(REPO, 'eSyncMate.Processor', 'Models', 'CommonUtils.cs'), encoding='utf-8-sig').read()
    block = src[src.index('public enum RouteTypesEnum'):]
    block = block[:block.index('}')]
    enum = {m.group(1): int(m.group(2)) for m in re.finditer(r'(\w+)\s*=\s*(\d+)', block)}
    route_types, connector_types, maps, procs = {}, set(), set(), set()
    for f in sorted(glob.glob(os.path.join(TEMPLATES, '*.json'))):
        t = json.load(io.open(f, encoding='utf-8'))
        for r in t.get('routes', []):
            route_types[enum[r['routeType']]] = r['routeType']
            if (r.get('map') or {}).get('name'): maps.add(r['map']['name'])
        for o in (t.get('routeOverrides') or {}).values():
            if isinstance(o, dict) and (o.get('map') or {}).get('name'): maps.add(o['map']['name'])
        for c in t.get('connectors', []):
            connector_types.add(c['connectorType'])
            for m in re.finditer(r'EXEC(?:UTE)?\s+(?:\[?dbo\]?\.)?\[?(\w+)', json.dumps(c['data']), re.I):
                procs.add(m.group(1))
    return route_types, sorted(connector_types), sorted(maps), sorted(procs)

def ob01_customers():
    t = io.open(os.path.join(TASK, 'OB_01_Marketplaces.sql'), encoding='utf-8-sig').read()
    block = t[t.index('INSERT INTO @Cust'):]
    block = block[:block.index(';')]
    return re.findall(r"\('([A-Z0-9]+)', *'[A-Z]+'\)", block)

def sql_values(rows):
    return ',\n       '.join(rows)

def write_preflight():
    route_types, connector_types, maps, procs = template_refs()
    customers = ob01_customers()
    base_tables = ['Customers', 'Routes', 'RouteTypes', 'Connectors', 'ConnectorTypes', 'Maps', 'Flows', 'FlowDetails', 'FlowHistory',
                   'PartnerGroups', 'ApplicationSettings', 'OrderFieldMappings', 'TargetPlusShipNodes', 'WalmartShipNodes', 'Users',
                   'RouteLog', 'RouteData', 'Notifications', 'Orders', 'InventoryBatchWise', 'InventoryBatchWiseFeedDetail', 'SCSInventoryFeed']
    q = lambda s: "'" + s.replace("'", "''") + "'"
    sql = f"""/* ==================================================================================================
   Task 00011  PRE-FLIGHT CHECK   (READS ONLY - changes nothing)      GENERATED by tools/build_release.py - do not edit

   Run FIRST, on the client database, before any release script. Every line must say OK (WARN = read it).
     1. SQL Server version / compatibility level (the scripts use STRING_AGG, OPENJSON, CREATE OR ALTER)
     2. the last full backup of this database (take one right before the release)
     3. the tables the release scripts and the application use
     4. every route type, connector type, map and stored procedure the onboarding templates use
     5. every customer with routes is one the release scripts know (else: tell the developer BEFORE the release)
   ================================================================================================== */

SET NOCOUNT ON;

DECLARE @Check TABLE (Seq INT IDENTITY, Area VARCHAR(30), [Check] NVARCHAR(300), Result VARCHAR(10), Detail NVARCHAR(400));

-- 1. version / compatibility
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Server', 'SQL Server 2017 or newer', CASE WHEN CAST(SERVERPROPERTY('ProductMajorVersion') AS INT) >= 14 THEN 'OK' ELSE 'MISSING' END,
       CAST(SERVERPROPERTY('ProductVersion') AS NVARCHAR(50))
UNION ALL
SELECT 'Server', 'database compatibility level 130 or higher', CASE WHEN compatibility_level >= 130 THEN 'OK' ELSE 'MISSING' END, CAST(compatibility_level AS NVARCHAR(10))
FROM sys.databases WHERE name = DB_NAME();

-- 2. backup
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Backup', 'full backup of ' + DB_NAME() + ' in the last 24 hours',
       CASE WHEN MAX(backup_finish_date) >= DATEADD(HOUR, -24, GETDATE()) THEN 'OK' ELSE 'WARN' END,
       ISNULL('last full backup: ' + CONVERT(VARCHAR(19), MAX(backup_finish_date), 120), 'no full backup found in msdb') + ' - take one right before the release'
FROM msdb.dbo.backupset WHERE database_name = DB_NAME() AND type = 'D';

-- 3. tables
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Table', T.Name, CASE WHEN OBJECT_ID('dbo.' + T.Name, 'U') IS NOT NULL THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES {sql_values('(' + q(t) + ')' for t in base_tables)}) T(Name);

-- 4a. route types (id -> name in RouteTypesEnum of the application)
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Route type', CONCAT(T.Id, ' ', T.EnumName), CASE WHEN R.Id IS NOT NULL THEN 'OK' ELSE 'MISSING' END, ISNULL(R.Name, '')
FROM (VALUES {sql_values(f'({i}, {q(n)})' for i, n in sorted(route_types.items()))}) T(Id, EnumName)
     LEFT JOIN dbo.RouteTypes R ON R.Id = T.Id;

-- 4b. connector types
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Connector type', T.Name, CASE WHEN EXISTS (SELECT 1 FROM dbo.ConnectorTypes C WHERE C.Name = T.Name) THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES {sql_values('(' + q(c) + ')' for c in connector_types)}) T(Name);

-- 4c. maps
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Map', T.Name, CASE WHEN EXISTS (SELECT 1 FROM dbo.Maps M WHERE M.Name = T.Name) THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES {sql_values('(' + q(m) + ')' for m in maps)}) T(Name);

-- 4d. stored procedures the template connectors run
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Procedure', T.Name, CASE WHEN OBJECT_ID('dbo.' + T.Name, 'P') IS NOT NULL THEN 'OK' ELSE 'MISSING' END, ''
FROM (VALUES {sql_values('(' + q(p) + ')' for p in procs)}) T(Name);

-- 5. customers with routes that the release scripts (OB_01) do not know
INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Customer', C.ERPCustomerID, 'WARN', 'has routes but is not in OB_01 - tell the developer before the release (it would get no marketplace code)'
FROM dbo.Customers C
WHERE EXISTS (SELECT 1 FROM dbo.Routes R WHERE R.CustomerName = C.ERPCustomerID AND ISNULL(R.Status, '') <> 'DELETED')
  AND C.ERPCustomerID NOT IN ('eSyncMate', 'SPARS Customer')
  AND C.ERPCustomerID NOT IN ({', '.join(q(c) for c in customers)});

INSERT INTO @Check (Area, [Check], Result, Detail)
SELECT 'Customer', 'every customer with routes is known to OB_01', 'OK', '{len(customers)} customers in OB_01'
WHERE NOT EXISTS (SELECT 1 FROM @Check WHERE Area = 'Customer');

SELECT Area, [Check], Result, Detail FROM @Check ORDER BY CASE Result WHEN 'MISSING' THEN 0 WHEN 'WARN' THEN 1 ELSE 2 END, Seq;

SELECT CASE WHEN EXISTS (SELECT 1 FROM @Check WHERE Result = 'MISSING') THEN 'STOP - something is missing, do not run the release'
            WHEN EXISTS (SELECT 1 FROM @Check WHERE Result = 'WARN') THEN 'READ THE WARN LINES before you go on'
            ELSE 'ALL OK - go on with Step01' END AS Verdict;
"""
    io.open(os.path.join(TASK, 'OB_00_PreFlight_Check.sql'), 'w', encoding='utf-8', newline='\r\n').write(sql)
    return len(route_types), len(connector_types), len(maps), len(procs), len(customers)

# ---------------------------------------------------------------- build
def sha(path):
    # line endings normalised (git may check files out with CRLF or LF): the checksum is about the content
    return hashlib.sha256(io.open(path, 'rb').read().replace(b'\r\n', b'\n')).hexdigest()

def main():
    counts = write_preflight()
    if os.path.isdir(OUT):
        shutil.rmtree(OUT)
    os.makedirs(OUT)
    lines = ['# ClientRelease - manifest', '', 'GENERATED by `tools/build_release.py`. Every file is an unchanged copy of the task-folder source.',
             'Do not edit files here: edit the source, run the build again.', '',
             '| Release file | Source (task folder) | SHA-256 (line endings as LF) |', '|---|---|---|']
    for step, files in STEPS:
        os.makedirs(os.path.join(OUT, step))
        for f in files:
            src = os.path.join(TASK, f)
            assert os.path.isfile(src), 'missing source ' + f
            dst = os.path.join(OUT, step, f)
            shutil.copyfile(src, dst)
            lines.append(f'| {step}/{f} | {f} | `{sha(dst)}` |')
    for src_name, dst_name in DOCS:
        src = os.path.join(TASK, src_name)
        dst = os.path.join(OUT, dst_name)
        shutil.copyfile(src, dst)
        lines.append(f'| {dst_name} | {src_name} | `{sha(dst)}` |')
    io.open(os.path.join(OUT, 'MANIFEST.md'), 'w', encoding='utf-8', newline='\r\n').write('\n'.join(lines) + '\n')
    print('pre-flight refs: %d route types, %d connector types, %d maps, %d procedures, %d customers' % counts)
    print('release folder:', OUT)
    for step, files in STEPS:
        print('  %-36s %d file(s)' % (step, len(files)))

if __name__ == '__main__':
    main()
