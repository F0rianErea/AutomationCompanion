#!/usr/bin/env python3
r"""Construit et interroge un graphe P&ID géométrique. Python 3.10+, sans dépendance.

La configuration repère les symboles et leurs ports sur les folios. Chaque
relation proposée doit être confirmée par un chemin vectoriel dans son corridor.
Pour une jonction dessinée, utiliser le même port logique dans les relations
concernées, même si leurs tracés arrivent sur des bords différents du symbole.
Les index path_index et item_index sont à base zéro dans le JSON vectoriel.

MCP expose => get, neighbors, path et connections

Générer le graphe 
py .\graph.py build .\PID240149_vecteurs.json --config .\PID240149_reperage_folio4.json -o .\PID240149_graphe_folio4.json

Trouver les voisins d'un tag
py .\graph.py neighbors .\PID240149_graphe_folio4.json FV01-01

Trouver le chemin
py .\graph.py path .\PID240149_graphe_folio4.json FH01-01 FH01-02 --network air_neuf

Toutes les connexions d'un tag 
py .\graph.py connections .\PID240149_graphe_folio4.json FV01-01
"""

import argparse
from collections import defaultdict, deque
import json
from math import dist, floor, isfinite
from pathlib import Path
import sys
from tempfile import NamedTemporaryFile


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path, payload):
    temporary = None
    try:
        with NamedTemporaryFile(
            mode="w", encoding="utf-8", dir=path.parent, delete=False
        ) as stream:
            temporary = Path(stream.name)
            json.dump(payload, stream, ensure_ascii=False, indent=2, allow_nan=False)
            stream.write("\n")
        temporary.replace(path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def normalized(text):
    return " ".join(text.split()).casefold()


def find_label(page, anchor):
    expected = normalized(anchor["text"])
    left, top, right, bottom = anchor["bbox"]
    matches = []
    for block in page["text_blocks"]:
        for line in block["lines"]:
            text = "".join(span["text"] for span in line["spans"]).strip()
            x0, y0, x1, y1 = line["bbox"]
            if normalized(text) == expected and (
                left <= (x0 + x1) / 2 <= right and top <= (y0 + y1) / 2 <= bottom
            ):
                matches.append({"text": text, "bbox": line["bbox"]})
    if len(matches) != 1:
        raise ValueError(f"repère {anchor['text']!r} dans la zone : {len(matches)} occurrence(s)")
    return matches[0]


def candidate_segments(page, route):
    left, top, right, bottom = route["bbox"]
    style = route["style"]
    for path_index, path in enumerate(page["paths"]):
        color, width = path.get("color"), path.get("width")
        if path["type"] not in {"s", "fs"} or color is None or width is None:
            continue
        if abs(width - style["width_pt"]) > 0.01 or dist(color, style["rgb"]) > 0.01:
            continue
        if "dashes" in style and path.get("dashes") != style["dashes"]:
            continue
        for item_index, item in enumerate(path["items"]):
            if item[0] != "l":
                continue
            a, b = item[1:]
            if not all(left <= x <= right and top <= y <= bottom for x, y in (a, b)):
                continue
            if dist(a, b) < 0.01:
                continue
            if route.get("axis_aligned", False) and min(
                abs(a[0] - b[0]), abs(a[1] - b[1])
            ) > 0.01:
                continue
            yield {"path_index": path_index, "item_index": item_index, "a": a, "b": b}


class EndpointIndex:
    """Rapproche uniquement les extrémités vectorielles dans la tolérance."""

    def __init__(self, tolerance):
        self.tolerance = tolerance
        self.cells = defaultdict(list)
        self.points = []

    def cell(self, point):
        return tuple(floor(value / self.tolerance) for value in point)

    def lookup(self, point):
        x, y = self.cell(point)
        nearby = [
            index
            for dx in (-1, 0, 1)
            for dy in (-1, 0, 1)
            for index in self.cells.get((x + dx, y + dy), ())
            if dist(self.points[index], point) <= self.tolerance
        ]
        if len(nearby) > 1:
            raise ValueError(f"plusieurs extrémités possibles autour de {point}")
        return nearby[0] if nearby else None

    def add(self, point):
        index = self.lookup(point)
        if index is None:
            index = len(self.points)
            self.points.append(point)
            self.cells[self.cell(point)].append(index)
        return index


def shortest_path(adjacency, starts, goals, excluded_edge=None):
    parents = {start: (None, None) for start in starts}
    queue = deque(starts)
    while queue:
        current = queue.popleft()
        if current in goals:
            steps = []
            while parents[current][0] is not None:
                previous, edge = parents[current]
                steps.append((previous, current, edge))
                current = previous
            return steps[::-1]
        for neighbor, edge in adjacency.get(current, ()):
            if edge != excluded_edge and neighbor not in parents:
                parents[neighbor] = (current, edge)
                queue.append(neighbor)
    return None


def trace_route(page, route, tolerance):
    coordinates = EndpointIndex(tolerance)
    adjacency = defaultdict(list)
    segments = []
    seen = set()
    for segment in candidate_segments(page, route):
        a, b = coordinates.add(segment["a"]), coordinates.add(segment["b"])
        pair = tuple(sorted((a, b)))
        if a == b or pair in seen:
            continue
        seen.add(pair)
        index = len(segments)
        segments.append(segment)
        adjacency[a].append((b, index))
        adjacency[b].append((a, index))

    start = coordinates.lookup(route["from_point"])
    end = coordinates.lookup(route["to_point"])
    if start is None or end is None or start == end:
        raise ValueError("points de départ et d'arrivée distincts introuvables")

    steps = shortest_path(adjacency, [start], {end})
    if steps is None:
        raise ValueError("continuité vectorielle introuvable")
    for _, _, index in steps:
        if shortest_path(adjacency, [start], {end}, excluded_edge=index) is not None:
            raise ValueError("plusieurs chemins possibles dans le corridor")
    return [segments[index] for _, _, index in steps]


def build_graph(vectors, recipe):
    if vectors["schema_version"] != 1 or recipe["schema_version"] != 1:
        raise ValueError("version du JSON d'entrée ou du fichier de repérage non prise en charge")
    pages = {page["page_number"]: page for page in vectors["pages"]}
    tolerance = recipe.get("snap_tolerance_pt", 0.12)
    if not isfinite(tolerance) or tolerance <= 0:
        raise ValueError("snap_tolerance_pt doit être un nombre strictement positif")

    nodes = {}
    edges = []
    issues = []
    declared_nodes = set()
    declared_routes = set()
    for node in recipe["nodes"]:
        node_id = node["id"]
        if node_id in declared_nodes:
            raise ValueError(f"nœud déclaré plusieurs fois : {node_id}")
        declared_nodes.add(node_id)
        try:
            if node["page"] not in pages:
                raise ValueError("folio absent du JSON vectoriel")
            page = pages[node["page"]]
            label = find_label(page, node["anchor"]) if "anchor" in node else None
            nodes[node_id] = {
                **{key: value for key, value in node.items() if key != "anchor"},
                "label_evidence": label,
            }
        except ValueError as error:
            issues.append({"node": node_id, "page": node["page"], "reason": str(error)})

    for route in recipe["routes"]:
        route_id = route["id"]
        if route_id in declared_routes:
            raise ValueError(f"relation déclarée plusieurs fois : {route_id}")
        declared_routes.add(route_id)
        try:
            source, target = route["from"], route["to"]
            if source[0] not in nodes or target[0] not in nodes:
                raise ValueError("nœud de départ ou d'arrivée non résolu")
            if any(port not in nodes[node]["ports"] for node, port in (source, target)):
                raise ValueError("port absent du nœud déclaré")
            page = route["page"]
            if nodes[source[0]]["page"] != page or nodes[target[0]]["page"] != page:
                raise ValueError("les deux extrémités du tracé doivent être sur son folio")
            segments = trace_route(pages[page], route, tolerance)
        except ValueError as error:
            issues.append({"route": route_id, "page": route["page"], "reason": str(error)})
            continue
        edges.append({
            "id": route_id,
            "type": "CONNECTED_TO",
            "from": source,
            "to": target,
            "network": route["network"],
            "flow_direction": "from_to" if route.get("flow_evidence") else "unknown",
            "evidence": {
                "page": page,
                "from_point": route["from_point"],
                "to_point": route["to_point"],
                "segments": segments,
                "flow": route.get("flow_evidence"),
            },
        })

    return {
        "schema_version": 1,
        "source_file": vectors["source_file"],
        "coordinate_system": vectors["coordinate_system"],
        "scope": recipe["scope"],
        "nodes": list(nodes.values()),
        "edges": edges,
        "unresolved": issues,
    }


def matches(graph, query):
    key = normalized(query)
    return [
        node for node in graph["nodes"]
        if key in {normalized(node["id"]), normalized(node.get("tag") or "")}
    ]


def resolve_node(graph, query):
    found = matches(graph, query)
    if len(found) != 1:
        ids = ", ".join(node["id"] for node in found)
        detail = f"repère ambigu, choisir un identifiant parmi {ids}" if found else "composant introuvable"
        raise ValueError(f"{query!r} : {detail}")
    return found[0]


def port_adjacency(edges):
    adjacency = defaultdict(list)
    for index, edge in enumerate(edges):
        a, b = tuple(edge["from"]), tuple(edge["to"])
        adjacency[a].append((b, index))
        adjacency[b].append((a, index))
    return adjacency


def trace_connections(start, adjacency, edges, nodes):
    """Explore one network through junctions up to the next terminal ports."""
    parents = {start: (None, None)}
    pending = deque([start])
    terminals = []
    reached_edges = set()

    while pending:
        current = pending.popleft()
        for endpoint, edge_index in adjacency[current]:
            reached_edges.add(edge_index)
            if endpoint in parents:
                continue
            parents[endpoint] = current, edge_index
            node_id, port = endpoint
            node = nodes[node_id]
            if node["kind"] == "junction" and node_id != start[0]:
                pending.append(endpoint)
                continue

            route = []
            step = endpoint
            while step != start:
                step, index = parents[step]
                route.append(edges[index]["id"])
            terminals.append({
                "node_id": node_id,
                "tag": node.get("tag"),
                "kind": node["kind"],
                "port": port,
                "via_edges": route[::-1],
            })

    return {
        "terminals": terminals,
        "edges": [edges[index] for index in sorted(reached_edges)],
    }


def component_connections(graph, source, edges, port_filter):
    if port_filter is not None and port_filter not in source["ports"]:
        available = ", ".join(source["ports"])
        raise ValueError(f"port inconnu : {port_filter!r}. Ports disponibles : {available}")

    nodes = {node["id"]: node for node in graph["nodes"]}
    edges_by_network = defaultdict(list)
    for edge in edges:
        edges_by_network[edge["network"]].append(edge)
    networks = [
        (name, network_edges, port_adjacency(network_edges))
        for name, network_edges in sorted(edges_by_network.items())
    ]

    ports = []
    for port in source["ports"] if port_filter is None else [port_filter]:
        start = (source["id"], port)
        branches = [
            {"network": name, **trace_connections(start, adjacency, network_edges, nodes)}
            for name, network_edges, adjacency in networks
            if start in adjacency
        ]
        ports.append({"port": port, "networks": branches})

    return {"node": source, "scope": graph["scope"], "ports": ports}


def query_graph(graph, args):
    if args.command == "get":
        return {"matches": matches(graph, args.tag)}
    source = resolve_node(graph, args.tag)
    edges = [
        edge for edge in graph["edges"] if args.network is None or edge["network"] == args.network
    ]
    if args.command == "connections":
        return component_connections(graph, source, edges, args.port)
    if args.command == "neighbors":
        incident = [edge for edge in edges if source["id"] in (edge["from"][0], edge["to"][0])]
        neighbors = {endpoint[0] for edge in incident for endpoint in (edge["from"], edge["to"])}
        return {
            "node": source,
            "neighbors": [
                node for node in graph["nodes"] if node["id"] in neighbors - {source["id"]}
            ],
            "edges": incident,
        }

    target = resolve_node(graph, args.target)
    if source["id"] == target["id"]:
        raise ValueError("choisir deux nœuds distincts")
    adjacency = port_adjacency(edges)
    starts = [(source["id"], port) for port in source["ports"]]
    goals = {(target["id"], port) for port in target["ports"]}
    steps = shortest_path(adjacency, starts, goals)
    return {
        "found": steps is not None,
        "from": source["id"],
        "to": target["id"],
        "edges": [edges[index] for _, _, index in steps] if steps else [],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("build", help="construire le graphe")
    build.add_argument("vectors", type=Path)
    build.add_argument("--config", required=True, type=Path)
    build.add_argument("-o", "--output", required=True, type=Path)
    for name, help_text in (
        ("get", "chercher un identifiant ou un repère exact"),
        ("neighbors", "afficher les raccordements directs"),
        ("connections", "lister les connexions par port, en suivant les jonctions"),
        ("path", "chercher un chemin de raccordement physique"),
    ):
        command = commands.add_parser(name, help=help_text)
        command.add_argument("graph", type=Path)
        command.add_argument("tag")
        if name == "path":
            command.add_argument("target")
        if name == "connections":
            command.add_argument("--port", help="nom exact du port")
        if name != "get":
            command.add_argument("--network", help="nom exact du réseau")
    args = parser.parse_args()

    try:
        if args.command == "build":
            if args.output.resolve() in {args.vectors.resolve(), args.config.resolve()}:
                raise ValueError("le fichier de sortie doit être distinct des entrées")
            graph = build_graph(read_json(args.vectors), read_json(args.config))
            write_json(args.output, graph)
            result = {
                "output": str(args.output),
                "nodes": len(graph["nodes"]),
                "edges": len(graph["edges"]),
                "unresolved": graph["unresolved"],
            }
        else:
            result = query_graph(read_json(args.graph), args)
        # La sortie standard reste un document JSON, prêt à lire depuis un MCP.
        print(json.dumps(result, ensure_ascii=True))
        return 0
    except (OSError, ValueError, KeyError, TypeError, IndexError) as error:
        print(f"Erreur : {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
