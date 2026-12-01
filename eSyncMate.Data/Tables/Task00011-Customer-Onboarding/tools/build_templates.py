"""
Task 00011 [P3-04..11]: builds the eight marketplace templates.

Sources (all on the developer's machine, nothing secret is read or written here):
  drafts/x-<ERP>.draft.json     dev draft of the reference customer (TemplateExtractor; secrets already fields)
  live-config/3_Routes.tsv       client routes (status, schedule, connectors)   - the truth for WHICH routes and WHEN
  live-config/5_Connectors.tsv   client connectors (structure only, no secrets) - for routes that only exist at the client
  live-config/6_Flows.tsv        client flows                                    - the truth for the flows
  ../../../eSyncMate.Processor/Provisioning/Templates/erp-common.json            - the shared SPARS block

Output: eSyncMate.Processor/Provisioning/Templates/<key>.json + a report (printed).
Run:    python tools/build_templates.py   (from the task folder; regenerate the drafts first with the "extract" command)
"""
import copy, csv, io, json, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
TASK = os.path.dirname(HERE)
REPO = os.path.abspath(os.path.join(TASK, '..', '..', '..'))
OUT = os.path.join(REPO, 'eSyncMate.Processor', 'Provisioning', 'Templates')

# ---------------------------------------------------------------- inputs
def tsv(name):
    rows = list(csv.reader(io.open(os.path.join(TASK, 'live-config', name), encoding='utf-8-sig'), delimiter='\t'))
    return [dict(zip(rows[0], r)) for r in rows[1:] if len(r) == len(rows[0])]

def val(v):
    return None if v in ('', 'NULL', None) else v

CLIENT_ROUTES = tsv('3_Routes.tsv')
CLIENT_CONNECTORS = {r['ConnectorId']: r for r in tsv('5_Connectors.tsv')}
CLIENT_FLOWS = tsv('6_Flows.tsv')

src = io.open(os.path.join(REPO, 'eSyncMate.Processor', 'Models', 'CommonUtils.cs'), encoding='utf-8-sig').read()
enum_block = src[src.index('public enum RouteTypesEnum'):]
enum_block = enum_block[:enum_block.index('}')]
TYPE_NAME = {int(m.group(2)): m.group(1) for m in re.finditer(r'(\w+)\s*=\s*(\d+)', enum_block)}

BLOCK = json.load(io.open(os.path.join(OUT, 'erp-common.json'), encoding='utf-8'))
BLOCK_ROUTES = {r['routeType']: r for r in BLOCK['routes']}          # route type -> block route

# ---------------------------------------------------------------- the eight templates
SPEC = {
    'amazon':   dict(ref='AMA1006',   name='Amazon',              probe='amazonLwa', special_warehouses=['DEFAULT']),
    'walmart':  dict(ref='WAL4001MP', name='Walmart',             probe='walmartToken'),
    'target':   dict(ref='TAR6266P',  name='Target Plus',         probe='targetSeller'),
    'lowes':    dict(ref='LOW2221MP', name="Lowe's (Mirakl)",     probe='miraklAccount'),
    'macys':    dict(ref='MAC0149M',  name="Macy's (Mirakl)",     probe='miraklAccount'),
    'knot':     dict(ref='KNO8068',   name='The Knot (Mirakl)',   probe='miraklAccount'),
    'michaels': dict(ref='MIC1300MP', name='Michaels (Mirakl)',   probe='miraklAccount'),
    'shopify':  dict(ref='WKE1000',   name='Shopify',             probe='shopifyShop'),
}

# routes that exist only at the client (not on dev): built from the client connector rows
#   connector "like": a draft connector whose data is cloned (keeps its secret fields), then the client's Url / Method / Command win
CLIENT_ONLY = {
    ('WAL4001MP', 78): dict(id='walmartGetCancelledOrders', source=dict(like_route='WalmartGetOrders', side='source'),
                            destination=dict(like_route='WalmartGetOrders', side='destination')),
    ('WAL4001MP', 79): dict(id='walmartSendCancellationsToErp', source=dict(db=True), destination=dict(spars=True)),
    ('WKE1000', 81):   dict(id='shopifyProductSync', source=dict(like_route='ShopifyInventoryUpload', side='source'),
                            destination=dict(like_route='ShopifyInventoryUpload', side='destination')),
}

report = []

def note(key, text):
    report.append(f'[{key}] {text}')

def generalise(text, erp, label):
    text = text or ''
    for v, p in sorted([(erp, '{{erpCustomerId}}'), (label, '{{marketplaceLabel}}')], key=lambda x: -len(x[0])):
        if v:
            text = re.sub(r'(?<![A-Za-z0-9])' + re.escape(v) + r'(?![A-Za-z0-9])', p, text)
    return text

OLD_MARKET_WORDS = re.compile(r"^\s*(the knot|knot|lowe'?s|micheals?|michaels|target ?plus|target|sei|macy'?s|walmart( ca| usa)?|amazon|shopify)\b[\s\-:]*", re.I)

def unique_name(name):
    """A connector name must differ per customer: no placeholder -> drop an old marketplace word at the start, put the label in front."""
    if '{{' in name:
        return name
    return '{{marketplaceLabel}} - ' + (OLD_MARKET_WORDS.sub('', name).strip() or name.strip())

def route_name(name):
    """Route names are "<label> - <action>": a first part that is not the label (e.g. "LOWES") becomes the label."""
    if '{{' in name:
        return name
    return '{{marketplaceLabel}} - ' + (name.split(' - ', 1)[1].strip() if ' - ' in name else name.strip())

def schedule_of(row):
    s = {'frequency': row['FrequencyType']}
    if val(row['RepeatCount']) and row['RepeatCount'] != '0':
        s['repeat'] = int(row['RepeatCount'])
    for k, c in (('executionTime', 'ExecutionTime'), ('weekDays', 'WeekDays'), ('onDay', 'OnDay')):
        if val(row[c]):
            s[k] = row[c]
    return s

def placeholders(obj):
    return set(re.findall(r'\{\{\s*([^{}]+?)\s*\}\}', json.dumps(obj)))

def build(key, spec):
    erp = spec['ref']
    draft = json.load(io.open(os.path.join(TASK, 'drafts', f'x-{erp}.draft.json'), encoding='utf-8'))
    client = [r for r in CLIENT_ROUTES if r['ERPCustomerID'] == erp]
    by_type = {int(r['TypeId']): r for r in client}
    label = max(set(r['Name'].split(' - ')[0] for r in client), key=lambda l: sum(r['Name'].startswith(l + ' - ') for r in client))

    connectors = {c['id']: c for c in draft['connectors']}
    remap = {}                       # draft connector id -> block connector id
    route_by_type = {}               # route type id -> template route id
    own_routes = []
    overrides = {}

    for r in draft['routes']:
        type_id = next((i for i, n in TYPE_NAME.items() if n == r['routeType']), None)
        row = by_type.get(type_id)

        if r['routeType'] in BLOCK_ROUTES:
            b = BLOCK_ROUTES[r['routeType']]
            remap[r['source']['connector']] = b['source']['connector']
            remap[r['destination']['connector']] = b['destination']['connector']
            route_by_type[type_id] = b['id']
            o = {}
            if r.get('map'):
                o['map'] = {'mode': 'reuse', 'name': r['map']['name']}
            if row:
                cs = schedule_of(row)
                if b['id'] != 'fullInventory' and cs != b['schedule']:
                    o['schedule'] = cs
                if b.get('optional') and row['Status'].upper() == 'ACTIVE':
                    o['optional'] = False
                if not b.get('optional') and row['Status'].upper() != 'ACTIVE':
                    o['optional'] = True
            else:
                o['optional'] = True
                note(key, f'{b["id"]} ({r["routeType"]}) is on dev but not at the client - optional')
            if o:
                overrides[b['id']] = o
            continue

        if row is None:
            note(key, f'route {r["id"]} ({r["routeType"]}) exists on dev only - left out')
            continue

        r = copy.deepcopy(r)
        r['schedule'] = schedule_of(row)
        r['optional'] = row['Status'].upper() != 'ACTIVE'
        r['name'] = route_name(generalise(row['Name'], erp, label))
        route_by_type[type_id] = r['id']
        own_routes.append(r)

    # routes only at the client
    for (cust, type_id), extra in CLIENT_ONLY.items():
        if cust != erp or type_id in route_by_type or type_id not in by_type:
            continue
        row = by_type[type_id]
        r = {'id': extra['id'], 'name': route_name(generalise(row['Name'], erp, label)), 'routeType': TYPE_NAME[type_id],
             'partnerGroup': 'customer-SPARS' if 'SPARS' in (row['SourceParty'] + row['DestinationParty']).upper() else 'customer-eSyncMate',
             'group': row['RouteGroup'], 'schedule': schedule_of(row), 'optional': row['Status'].upper() != 'ACTIVE'}
        for side, col, party_col in (('source', 'SourceConnectorId', 'SourceParty'), ('destination', 'DestinationConnectorId', 'DestinationParty')):
            how = extra[side]
            crow = CLIENT_CONNECTORS.get(row[col], {})
            cid = extra['id'] + side.capitalize()
            if how.get('like_route'):
                like = next(x for x in own_routes + draft['routes'] if x['routeType'] == how['like_route'])
                base = connectors[like[how['side']]['connector']]
                party = like[how['side']]['party']
                if val(crow.get('Url')) is None and val(crow.get('Command')) is None and base['data'].get('Url') == (val(crow.get('Url')) or base['data'].get('Url')):
                    pass
                if all(val(crow.get(k)) in (None, base['data'].get(k)) for k in ('Url', 'Method', 'Command')) or crow.get('DataState') == 'ENCRYPTED':
                    r[side] = {'party': party, 'connector': remap.get(base['id'], base['id'])}      # same connector as the like route
                    continue
                c = copy.deepcopy(base)
                c['id'] = cid
                c['name'] = unique_name(generalise(crow['Name'], erp, label))
                for k in ('Url', 'Method', 'Command'):
                    if val(crow.get(k)) is not None:
                        c['data'][k] = generalise(crow[k], erp, label)
                connectors[cid] = c
                r[side] = {'party': party, 'connector': cid}
            elif how.get('db'):
                connectors[cid] = {'id': cid, 'name': unique_name(generalise(crow['Name'], erp, label)), 'connectorType': 'eSyncMate', 'copyFrom': 'platform.db',
                                   'data': {'ConnectivityType': 'SqlServer', 'CommandType': 'SP', 'Command': generalise(crow['Command'], erp, label),
                                            'CustomerID': '{{erpCustomerId}}', 'KeyFieldName': '', 'DataFieldName': '', 'JsonDataCollectionName': ''}}
                r[side] = {'party': 'eSyncMate', 'connector': cid}
            elif how.get('spars'):
                connectors[cid] = {'id': cid, 'name': unique_name(generalise(crow['Name'], erp, label)), 'connectorType': 'SPARS', 'copyFrom': 'platform.spars',
                                   'data': {'ConnectivityType': 'Rest', 'Url': crow['Url'], 'Method': crow['Method'], 'BodyFormat': 'Json',
                                            'CustomerID': '{{erpCustomerId}}', 'KeyFieldName': '', 'DataFieldName': '', 'JsonDataCollectionName': ''}}
                r[side] = {'party': 'SPARS', 'connector': cid}
        r['module'] = 'cancellations' if 'Cancel' in r['routeType'] else ('products' if 'Product' in r['routeType'] else 'orders')
        route_by_type[type_id] = r['id']
        own_routes.append(r)
        note(key, f'{r["id"]} ({r["routeType"]}) is only at the client - built from the client connector rows')

    for type_id, row in by_type.items():
        if type_id not in route_by_type:
            note(key, f'client route type {type_id} {TYPE_NAME.get(type_id, "?")} ({row["Status"]}) "{row["Name"]}" is NOT in the template (no dev connector to copy)')

    # flows from the client
    flows = []
    rows = [f for f in CLIENT_FLOWS if f['ERPCustomerID'] == erp and f['FlowStatus'].upper() != 'DELETED' and f['DetailStatus'].upper() != 'DELETED']
    client_type = {r['RouteId']: int(r['TypeId']) for r in client}
    for flow_id in sorted({f['FlowId'] for f in rows}, key=lambda i: (int(next(f['SequenceNo'] for f in rows if f['FlowId'] == i) or 0), int(i))):   # fixed order
        detail = [f for f in rows if f['FlowId'] == flow_id]
        title = generalise(detail[0]['Title'], erp, label)
        ids = []
        for d in detail:
            t = client_type.get(d['RouteId'])
            if t in route_by_type and route_by_type[t] not in ids:
                ids.append(route_by_type[t])
            elif t not in route_by_type:
                note(key, f'flow "{title}": route {d["RouteName"]} is not in the template')
        fid = re.sub(r'[^A-Za-z0-9]+', ' ', re.sub(r'\{\{[^}]+\}\}', ' ', title)).strip().split()
        fid = (fid[0].lower() + ''.join(w.capitalize() for w in fid[1:])) if fid else f'flow{flow_id}'
        if ids:
            flows.append({'id': fid, 'title': title, 'description': '', 'routes': ids})

    in_flow = {i for f in flows for i in f['routes']}
    excluded = []
    for r in list(own_routes):
        if r['id'] not in in_flow:
            if r['optional']:
                own_routes.remove(r)
                note(key, f'left out: {r["id"]} ({r["routeType"]}) is In-Active at {erp} and in no client flow')
            else:
                note(key, f'CHECK: {r["id"]} ({r["routeType"]}) is Active at {erp} but in no client flow')
    for b in BLOCK['routes']:
        if b['id'] not in in_flow:
            excluded.append(b['id'])
            overrides.pop(b['id'], None)
            note(key, f'excluded block route {b["id"]}: not in a client flow of {erp}')

    # connectors: remap to the block, keep only the used ones
    for r in own_routes:
        for side in ('source', 'destination'):
            r[side]['connector'] = remap.get(r[side]['connector'], r[side]['connector'])
    used = {r[s]['connector'] for r in own_routes for s in ('source', 'destination')}
    block_ids = {c['id'] for c in BLOCK['connectors']}
    own_connectors = []
    for cid in sorted(used - block_ids, key=lambda x: ([c['id'] for c in draft['connectors']].index(x) if x in [c['id'] for c in draft['connectors']] else 999, x)):   # fixed order
        c = copy.deepcopy(connectors[cid])
        c['name'] = unique_name(generalise(c['name'], erp, label))
        own_connectors.append(c)

    # fields: only those still used
    template = {
        'key': key, 'version': '1.0.0', 'marketplaceCode': draft['marketplaceCode'], 'displayName': spec['name'],
        'description': f'Task 00011 [P3]: built from {erp} - routes, schedules, Active/In-Active and flows from the client export of 2026-11-30, '
                       f'connector structure from the dev draft; SPARS side from erp-common. In-Active routes at {erp} are optional.',
        'include': ['erp-common'],
        'fields': [], 'warehouses': draft.get('warehouses'), 'customerSettings': draft.get('customerSettings', {}),
        'connectors': own_connectors, 'routes': own_routes, 'flows': flows,
        'routeOverrides': overrides, 'excludeRoutes': excluded, 'probes': [],
    }
    used_placeholders = placeholders({k: template[k] for k in ('connectors', 'routes', 'flows', 'customerSettings')})
    template['fields'] = [f for f in draft['fields'] if f['key'] in used_placeholders]

    # probe: the customer-side connector of the Get Orders route
    get_orders = next((r for r in own_routes if 'GetOrder' in r['routeType'] and r['source']['party'] == 'customer'), None)
    if get_orders:
        template['probes'] = [{'connector': get_orders['source']['connector'], 'kind': spec['probe']}]
    else:
        note(key, 'no Get Orders route from the customer - no probe')

    if template['warehouses'] and spec.get('special_warehouses'):
        template['warehouses']['specialIds'] = spec['special_warehouses']
    if not template['warehouses']:
        del template['warehouses']
    with io.open(os.path.join(OUT, key + '.json'), 'w', encoding='utf-8', newline='\n') as f:
        json.dump(template, f, indent=2, ensure_ascii=False)
        f.write('\n')
    print(f'{key:9} {erp:10} {len(own_connectors):2} connectors, {len(own_routes):2} own routes + block, {len(flows)} flows, {len(template["fields"])} fields, overrides: {sorted(overrides)}')

for k, s in SPEC.items():
    build(k, s)
print()
print('\n'.join(report))
