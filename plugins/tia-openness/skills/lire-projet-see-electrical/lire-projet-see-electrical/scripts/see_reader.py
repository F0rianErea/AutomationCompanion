#!/usr/bin/env python3
"""Read stable SEE Electrical Expert SQLite exports; JSON to stdout only."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import sqlite3
import sys


def clean(value):
    if isinstance(value, str) and len(value) >= 2 and value[0] == value[-1] == '"':
        return value[1:-1]
    return value


def key(value):
    return str(clean(value) or '').strip().removeprefix('+-').casefold()


def digest(path):
    with path.open('rb') as f:
        h = hashlib.sha256()
        for chunk in iter(lambda: f.read(1024 * 1024), b''):
            h.update(chunk)
        return h.hexdigest()


def snapshot(path, use_hash):
    for suffix in ('-wal', '-shm', '-journal'):
        sidecar = Path(str(path) + suffix)
        if sidecar.exists():
            raise ValueError(f'Sidecar SQLite present ({sidecar.name}); export stable ferme requis')
    st = path.stat()
    return {'size': st.st_size, 'mtime_ns': st.st_mtime_ns,
            'sha256': digest(path) if use_hash else None}


def open_readonly(path):
    with path.open('rb') as f:
        if f.read(16) != b'SQLite format 3\x00':
            raise ValueError('Signature SQLite absente; format SEE non pris en charge')
    conn = sqlite3.connect(path.as_uri() + '?mode=ro&immutable=1', uri=True)
    conn.row_factory = sqlite3.Row
    conn.execute('PRAGMA query_only=ON')
    if conn.execute('PRAGMA query_only').fetchone()[0] != 1:
        conn.close()
        raise ValueError('Impossible de confirmer le mode lecture seule')
    conn.set_authorizer(lambda action, *_: sqlite3.SQLITE_OK if action in {
        sqlite3.SQLITE_SELECT, sqlite3.SQLITE_READ, sqlite3.SQLITE_FUNCTION,
        sqlite3.SQLITE_RECURSIVE} else sqlite3.SQLITE_DENY)
    return conn


def rows(conn, sql, args=()):
    return [{k: clean(r[k]) for k in r.keys()} for r in conn.execute(sql, args)]


def tables(conn):
    return [r['name'] for r in rows(conn, "SELECT name FROM sqlite_master WHERE type='table' AND name LIKE 'SEE_%' ORDER BY name")]


def info(conn):
    names = tables(conn)
    if not {'SEE_PROJECTS', 'SEE_SHEET', 'SEE_SYMBOL'}.issubset(names):
        raise ValueError('Base SQLite sans tables SEE attendues')
    return {'projects': rows(conn, 'SELECT ID_PROJECT,PROJECT_NAME,VERSION FROM SEE_PROJECTS'),
            'table_counts': {t: conn.execute('SELECT count(*) FROM "'+t.replace('"','""')+'"').fetchone()[0] for t in names}}


SYM = '''SELECT s.ID_PROJECT,s.ID_SYMBOL,s.ID_TAG,t.TAG,t.LABEL,s.ID_SHEET,sh.NUMBER AS FOLIO,
 s.SYMBOL_NAME,s.FAMILY_NAME,s.POS_X1,s.POS_Y1,s.SIZE_X,s.SIZE_Y,s.ANGLE,s.ID_OFF_PAGE_REFERENCE
 FROM SEE_SYMBOL s LEFT JOIN SEE_TAG t ON t.ID_PROJECT=s.ID_PROJECT AND t.ID_TAG=s.ID_TAG
 LEFT JOIN SEE_SHEET sh ON sh.ID_PROJECT=s.ID_PROJECT AND sh.ID_SHEET=s.ID_SHEET'''

POINT = '''SELECT p.ID_PROJECT,p.ID_ELECTRICAL_POINT,p.ID_SYMBOL,p.ID_POINT_XY,p.ID_EQUIPOTENTIAL,
 p.NAME,p.VALUE,p.TYPE,p.ID_SHEET,xy.POS_X,xy.POS_Y,t.TAG
 FROM SEE_ELECTRICAL_POINT p LEFT JOIN SEE_POINT_XY xy ON xy.ID_PROJECT=p.ID_PROJECT AND xy.ID_POINT_XY=p.ID_POINT_XY
 LEFT JOIN SEE_SYMBOL s ON s.ID_PROJECT=p.ID_PROJECT AND s.ID_SYMBOL=p.ID_SYMBOL
 LEFT JOIN SEE_TAG t ON t.ID_PROJECT=s.ID_PROJECT AND t.ID_TAG=s.ID_TAG'''

WIRE = '''SELECT w.ID_PROJECT,w.ID_WIRE,w.TAG AS WIRE_TAG,w.ID_SYMBOL,w.ID_EQUIPOTENTIAL,w.GAUGE,w.COLOR_CODE,
 x.ID_WIRE_EXTREMITY,x.WIRE_SIDE,x.ID_ELECTRICAL_POINT,x.ID_TERMINAL,x.SIDE,x.CONTACT_NUMBER,
 p.ID_SYMBOL AS END_SYMBOL,p.NAME AS POINT_NAME,p.VALUE AS PIN,p.ID_POINT_XY,
 t.TAG AS COMPONENT,sh.NUMBER AS FOLIO, tr.NUMBER AS TERMINAL_NUMBER,tr.ID_TERMINAL_STRIP,stt.TAG AS STRIP_TAG,
 nt.TAG AS NET_TAG
 FROM SEE_WIRE w LEFT JOIN SEE_WIRE_EXTREMITY x ON x.ID_PROJECT=w.ID_PROJECT AND x.ID_WIRE=w.ID_WIRE
 LEFT JOIN SEE_ELECTRICAL_POINT p ON p.ID_PROJECT=x.ID_PROJECT AND p.ID_ELECTRICAL_POINT=x.ID_ELECTRICAL_POINT
 LEFT JOIN SEE_SYMBOL s ON s.ID_PROJECT=p.ID_PROJECT AND s.ID_SYMBOL=p.ID_SYMBOL
 LEFT JOIN SEE_TAG t ON t.ID_PROJECT=s.ID_PROJECT AND t.ID_TAG=s.ID_TAG
 LEFT JOIN SEE_SHEET sh ON sh.ID_PROJECT=s.ID_PROJECT AND sh.ID_SHEET=s.ID_SHEET
 LEFT JOIN SEE_TERMINAL tr ON tr.ID_PROJECT=x.ID_PROJECT AND tr.ID_TERMINAL=x.ID_TERMINAL
 LEFT JOIN SEE_TERMINAL_STRIP st ON st.ID_PROJECT=tr.ID_PROJECT AND st.ID_TERMINAL_STRIP=tr.ID_TERMINAL_STRIP
 LEFT JOIN SEE_SYMBOL sts ON sts.ID_PROJECT=st.ID_PROJECT AND sts.ID_SYMBOL=st.ID_SYMBOL
 LEFT JOIN SEE_TAG stt ON stt.ID_PROJECT=sts.ID_PROJECT AND stt.ID_TAG=sts.ID_TAG
 LEFT JOIN SEE_EQUIPOTENTIAL net ON net.ID_PROJECT=w.ID_PROJECT AND net.ID_EQUIPOTENTIAL=w.ID_EQUIPOTENTIAL
 LEFT JOIN SEE_TAG nt ON nt.ID_PROJECT=net.ID_PROJECT AND nt.ID_TAG=net.ID_TAG'''

ATTR = '''SELECT r.ID_PROJECT,r.ID_REFERENCE,r.ID_OBJECT AS ID_SYMBOL,r.NAME,r.ID_SHEET,
 v.ID_TEXT_VALUE,v.ID_LANGUAGE,v.VALUE,v.POS_X,v.POS_Y FROM SEE_REFERENCE r
 JOIN SEE_TEXT_VALUE v ON v.ID_PROJECT=r.ID_PROJECT AND v.ID_OBJECT=r.ID_REFERENCE AND v.OBJECT_TYPE=21
 WHERE r.OBJECT_TYPE=16'''

BOM = '''SELECT e.ID_PROJECT,e.ID_EQUIPMENT,e.ID_SYMBOL,e.CODE,e.CLASS,e.QUANTITY,e.LABEL,
 t.TAG AS COMPONENT,sh.NUMBER AS FOLIO FROM SEE_EQUIPMENT e
 LEFT JOIN SEE_SYMBOL s ON s.ID_PROJECT=e.ID_PROJECT AND s.ID_SYMBOL=e.ID_SYMBOL
 LEFT JOIN SEE_TAG t ON t.ID_PROJECT=s.ID_PROJECT AND t.ID_TAG=s.ID_TAG
 LEFT JOIN SEE_SHEET sh ON sh.ID_PROJECT=s.ID_PROJECT AND sh.ID_SHEET=s.ID_SHEET'''

TERMINAL = '''SELECT tr.ID_PROJECT,tr.ID_TERMINAL,tr.NUMBER,tr.ID_TERMINAL_STRIP,tr.ID_SYMBOL,tr.ID_MULTILEVEL,
 tt.TAG AS TERMINAL_TAG,stt.TAG AS STRIP_TAG,sh.NUMBER AS FOLIO
 FROM SEE_TERMINAL tr LEFT JOIN SEE_TERMINAL_STRIP st ON st.ID_PROJECT=tr.ID_PROJECT AND st.ID_TERMINAL_STRIP=tr.ID_TERMINAL_STRIP
 LEFT JOIN SEE_SYMBOL stsym ON stsym.ID_PROJECT=st.ID_PROJECT AND stsym.ID_SYMBOL=st.ID_SYMBOL
 LEFT JOIN SEE_TAG stt ON stt.ID_PROJECT=stsym.ID_PROJECT AND stt.ID_TAG=stsym.ID_TAG
 LEFT JOIN SEE_SYMBOL ts ON ts.ID_PROJECT=tr.ID_PROJECT AND ts.ID_SYMBOL=tr.ID_SYMBOL
 LEFT JOIN SEE_TAG tt ON tt.ID_PROJECT=ts.ID_PROJECT AND tt.ID_TAG=ts.ID_TAG
 LEFT JOIN SEE_SHEET sh ON sh.ID_PROJECT=ts.ID_PROJECT AND sh.ID_SHEET=ts.ID_SHEET'''

NET = '''SELECT e.ID_PROJECT,e.ID_EQUIPOTENTIAL,e.ID_TAG,e.ID_SHEET,e.SIGNAL_TYPE,e.GAUGE,t.TAG
 FROM SEE_EQUIPOTENTIAL e LEFT JOIN SEE_TAG t ON t.ID_PROJECT=e.ID_PROJECT AND t.ID_TAG=e.ID_TAG'''

SEG = '''SELECT s.ID_PROJECT,s.ID_SEGMENT,s.ID_SHEET,s.ID_POINT_XY_1,s.ID_POINT_XY_2,s.ID_EQUIPOTENTIAL,
 p.POS_X AS X1,p.POS_Y AS Y1,q.POS_X AS X2,q.POS_Y AS Y2 FROM SEE_SEGMENT s
 LEFT JOIN SEE_POINT_XY p ON p.ID_PROJECT=s.ID_PROJECT AND p.ID_POINT_XY=s.ID_POINT_XY_1
 LEFT JOIN SEE_POINT_XY q ON q.ID_PROJECT=s.ID_PROJECT AND q.ID_POINT_XY=s.ID_POINT_XY_2'''


def object_id(row, field):
    return (row['ID_PROJECT'], row[field])


def sheets(conn):
    result = rows(conn, 'SELECT ID_PROJECT,ID_SHEET,NUMBER,TYPE,ORDER_NUMBER,IDENTIFIER FROM SEE_SHEET ORDER BY ID_PROJECT,ORDER_NUMBER')
    title_rows = rows(conn, '''SELECT r.ID_PROJECT,r.ID_SHEET,v.ID_LANGUAGE,v.VALUE FROM SEE_REFERENCE r
       JOIN SEE_TEXT_VALUE v ON v.ID_PROJECT=r.ID_PROJECT AND v.ID_OBJECT=r.ID_REFERENCE AND v.OBJECT_TYPE=21
       WHERE trim(r.NAME,'"')='$FOLTITRE' AND r.ID_OBJECT=r.ID_SHEET''')
    titles = collections.defaultdict(list)
    for t in title_rows:
        if t['VALUE']:
            titles[object_id(t, 'ID_SHEET')].append({'language': t['ID_LANGUAGE'], 'value': t['VALUE']})
    for row in result:
        row['titles'] = titles[object_id(row, 'ID_SHEET')]
    return result


def select_symbols(conn, tag):
    if not key(tag):
        raise ValueError('Repere vide interdit')
    return [r for r in rows(conn, SYM) if key(r['TAG']) == key(tag) or key(r['LABEL']) == key(tag)]


def component(conn, tag):
    syms = select_symbols(conn, tag)
    ids = {object_id(r, 'ID_SYMBOL') for r in syms}
    return {'tag': tag, 'symbols': syms,
            'electrical_points': [r for r in rows(conn, POINT) if object_id(r, 'ID_SYMBOL') in ids],
            'attributes': [r for r in rows(conn, ATTR) if object_id(r, 'ID_SYMBOL') in ids],
            'equipment': [r for r in rows(conn, BOM) if object_id(r, 'ID_SYMBOL') in ids]}


def wire_groups(wires):
    groups = collections.defaultdict(list)
    for r in wires:
        groups[object_id(r, 'ID_WIRE')].append(r)
    return groups


def connections(conn, tag):
    syms = select_symbols(conn, tag)
    ids = {object_id(r, 'ID_SYMBOL') for r in syms}
    groups = wire_groups(rows(conn, WIRE))
    return {'tag': tag, 'matched_symbols': syms,
            'wires': [{'project_id': k[0], 'wire_id': k[1], 'endpoint_count': sum(r['ID_WIRE_EXTREMITY'] is not None for r in rs),
                       'endpoints': rs} for k, rs in groups.items() if any(object_id(r,'END_SYMBOL') in ids for r in rs)],
            'source': 'SEE_WIRE + SEE_WIRE_EXTREMITY'}


def sheet(conn, number):
    folios = [r for r in sheets(conn) if str(r['NUMBER']).strip() == number.strip()]
    ids = {object_id(r,'ID_SHEET') for r in folios}
    return {'folios': folios,
            'symbols': [r for r in rows(conn, SYM) if object_id(r,'ID_SHEET') in ids],
            'segments': [r for r in rows(conn, SEG) if object_id(r,'ID_SHEET') in ids],
            'electrical_points': [r for r in rows(conn, POINT) if object_id(r,'ID_SHEET') in ids]}


def terminal_strip(conn, tag):
    if not key(tag):
        raise ValueError('Repere vide interdit')
    terminals = [r for r in rows(conn, TERMINAL) if key(r['STRIP_TAG']) == key(tag)]
    ids = {object_id(r,'ID_TERMINAL') for r in terminals}
    groups = wire_groups(rows(conn, WIRE))
    return {'strip': tag, 'terminals': terminals,
            'wires': [{'project_id': k[0], 'wire_id': k[1], 'endpoints': rs} for k, rs in groups.items() if any(object_id(r,'ID_TERMINAL') in ids for r in rs)],
            'warning': 'Association a une borne: la conduction interne reste a verifier.'}


def plc_io(conn):
    syms = {object_id(r,'ID_SYMBOL'): r for r in rows(conn, SYM)}
    grouped = collections.defaultdict(list)
    for r in rows(conn, ATTR):
        if r['NAME'] in {'ADDRESS','CHANNEL','NOTE','COMMENT1','COMMENT2','STATION','RACK'}:
            grouped[object_id(r,'ID_SYMBOL')].append(r)
    result = []
    for k, attrs in grouped.items():
        if not any(r['NAME'] in {'ADDRESS','CHANNEL'} for r in attrs):
            continue
        result.append({'symbol':syms.get(k), 'attributes':attrs})
    return {'channels':result, 'warning':'Valeurs stockees dans SEE; pas des adresses physiques validees.'}


def trace(conn, tag, depth, terminal_candidates):
    if not 0 <= depth <= 50:
        raise ValueError('max-depth doit etre compris entre 0 et 50')
    ids = {object_id(r,'ID_SYMBOL') for r in select_symbols(conn, tag)}
    raw = rows(conn, WIRE)
    groups = wire_groups(raw)
    # Bipartite graph points <-> physical wire records. No invented conduction across symbols.
    edges = collections.defaultdict(list)
    point_info = collections.defaultdict(list)
    def link(a,b,kind,evidence):
        edges[a].append((b,kind,evidence)); edges[b].append((a,kind,evidence))
    starts = set()
    for k, rs in groups.items():
        for r in rs:
            if r['ID_ELECTRICAL_POINT'] is None:
                continue
            point = ('point',k[0],r['ID_ELECTRICAL_POINT'])
            wire = ('wire',k[0],k[1])
            point_info[point].append(r)
            link(point,wire,'wire_endpoint',r['ID_WIRE_EXTREMITY'])
            if object_id(r,'END_SYMBOL') in ids:
                starts.add(point)
            if terminal_candidates and r['ID_TERMINAL'] is not None:
                link(point,('terminal',k[0],r['ID_TERMINAL']),'terminal_candidate',r['ID_WIRE_EXTREMITY'])
    queue = collections.deque((p,0,False) for p in sorted(starts))
    visited = {(p,False) for p in starts}
    result=[]
    while queue:
        node,d,hyp=queue.popleft()
        if d>=depth:continue
        for other,kind,evidence in edges[node]:
            candidate = hyp or kind=='terminal_candidate'
            state=(other,candidate)
            if state in visited:continue
            visited.add(state);queue.append((other,d+1,candidate))
            result.append({'from':node,'to':other,'relation':kind,'source_endpoint_id':evidence,'depth':d+1,
                           'contains_unverified_terminal_association':candidate,
                           'endpoint_details':point_info.get(other,[])})
    return {'tag':tag,'starts':sorted(starts),'steps':result,
            'depth_unit':'one edge in the bipartite point/wire graph',
            'warning':'No propagation through component internals; terminal_candidate is not proven conduction.'}


def graph(conn):
    # Relational graph, normalized collections with explicit typed IDs and evidence.
    # No extra electrical edges derived from a tag, a net or a geometric coincidence.
    return {'semantics':'Explicit relational graph. No inferred conduction.',
      'projects':rows(conn,'SELECT ID_PROJECT,PROJECT_NAME,VERSION FROM SEE_PROJECTS'),
      'sheets':sheets(conn),'tags':rows(conn,'SELECT ID_PROJECT,ID_TAG,TAG,LABEL,TYPE FROM SEE_TAG'),
      'symbols':rows(conn,SYM),'points':rows(conn,POINT),
      'xy':rows(conn,'SELECT ID_PROJECT,ID_POINT_XY,ID_SHEET,POS_X,POS_Y FROM SEE_POINT_XY'),
      'segments':rows(conn,SEG),'equipotentials':rows(conn,NET),
      'wire_endpoints':rows(conn,WIRE),'terminals':rows(conn,TERMINAL),
      'terminal_strips':rows(conn,'SELECT ID_PROJECT,ID_TERMINAL_STRIP,ID_SYMBOL FROM SEE_TERMINAL_STRIP'),
      'off_page_references':rows(conn,'SELECT ID_PROJECT,ID_OFF_PAGE_REFERENCE,TAG,TYPE FROM SEE_OFF_PAGE_REFERENCE'),
      'shunts':rows(conn,'SELECT ID_PROJECT,ID_SHUNT,NAME FROM SEE_SHUNT'),
      'shunt_links':rows(conn,'SELECT ID_PROJECT,ID_SHUNT_LINK,ID_SHUNT,OBJECT_TYPE,ID_OBJECT FROM SEE_SHUNT_LINK'),
      'master_slave_links':rows(conn,'SELECT ID_PROJECT,ID_SLAVE_COMPONENT,ID_SYMBOL_MASTER,ID_SYMBOL_SLAVE,FUNCTION_TYPE,USED FROM SEE_SLAVE_COMPONENT'),
      'equipment':rows(conn,BOM),'symbol_attributes':rows(conn,ATTR),
      'provenance':{'wire_endpoints':'SEE_WIRE + SEE_WIRE_EXTREMITY','points':'SEE_ELECTRICAL_POINT',
       'segments':'SEE_SEGMENT','equipotentials':'SEE_EQUIPOTENTIAL','symbols':'SEE_SYMBOL',
       'terminal_links':'SEE_TERMINAL','off_page_references':'SEE_OFF_PAGE_REFERENCE','shunt_links':'SEE_SHUNT_LINK',
       'master_slave_links':'SEE_SLAVE_COMPONENT'}}


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('project',type=Path)
    parser.add_argument('--sha256',action='store_true',help='verify source hash before/after')
    sub=parser.add_subparsers(dest='command',required=True)
    for name in ('info','sheets','plc-io','bom','graph'):sub.add_parser(name)
    sub.add_parser('sheet').add_argument('--number',required=True)
    for name in ('component','connections','terminal-strip','trace'):
        sp=sub.add_parser(name);sp.add_argument('--tag',required=True)
        if name=='trace':
            sp.add_argument('--max-depth',type=int,default=4)
            sp.add_argument('--include-terminal-candidates',action='store_true')
    args=parser.parse_args()
    conn=None
    try:
        path=args.project.expanduser().resolve(strict=True)
        if not path.is_file():raise ValueError('Un fichier export est requis')
        if path.suffix.casefold()!='.seexpprj':raise ValueError('Extension .seexpprj requise')
        before=snapshot(path,args.sha256)
        conn=open_readonly(path)
        if not {'SEE_PROJECTS','SEE_SHEET','SEE_SYMBOL'}.issubset(tables(conn)):
            raise ValueError('Base SQLite sans schema SEE attendu')
        cmd=args.command
        if cmd=='info': data=info(conn)
        elif cmd=='sheets': data=sheets(conn)
        elif cmd=='sheet': data=sheet(conn,args.number)
        elif cmd=='component': data=component(conn,args.tag)
        elif cmd=='connections': data=connections(conn,args.tag)
        elif cmd=='terminal-strip': data=terminal_strip(conn,args.tag)
        elif cmd=='plc-io': data=plc_io(conn)
        elif cmd=='bom': data=rows(conn,BOM)
        elif cmd=='trace': data=trace(conn,args.tag,args.max_depth,args.include_terminal_candidates)
        else:data=graph(conn)
        conn.close();conn=None
        after=snapshot(path,args.sha256)
        if before!=after:raise ValueError('Source modifiee pendant la lecture; resultat rejete')
        print(json.dumps({'source':str(path),'command':cmd,'read_only':True,'source_unchanged':True,
                          'sha256':after['sha256'],'data':data},ensure_ascii=True,indent=2))
    except (OSError,ValueError,sqlite3.Error) as exc:
        print(json.dumps({'error':str(exc),'command':args.command},ensure_ascii=True),file=sys.stderr)
        return 2
    finally:
        if conn is not None:conn.close()
    return 0

if __name__=='__main__':
    sys.exit(main())
