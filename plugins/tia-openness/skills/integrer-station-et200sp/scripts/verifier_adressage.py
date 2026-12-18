#!/usr/bin/env python3
import argparse
import ipaddress
import itertools
import json
import re
import sys
from pathlib import Path
from typing import NamedTuple


class Span(NamedTuple):
    name: str
    direction: str
    start: int
    end: int


DATA_WIDTHS = {
    "bool": 1, "byte": 8, "word": 16, "int": 16, "uint": 16,
    "dword": 32, "dint": 32, "udint": 32, "real": 32,
}
ADDRESS = re.compile(r"%?([IQ])(?:(\d{1,5})\.([0-7])|([BWD])(\d{1,5}))")
AREAS = {"I": "Input", "Q": "Output"}
DIRECTIONS = set(AREAS.values())
MAX_BIT = 65536 * 8


def overlaps(left, right):
    return left.direction == right.direction and left.start < right.end and right.start < left.end


def hardware_span(record, name):
    direction = record["direction"]
    start = record["startByte"]
    length = record["lengthBits"]
    if (direction not in DIRECTIONS or type(start) is not int or type(length) is not int
            or start < 0 or length <= 0 or start * 8 + length > MAX_BIT):
        raise ValueError(f"Plage matérielle invalide pour {name}.")
    return Span(name, direction, start * 8, start * 8 + length)


def tag_span(record):
    name = record["name"]
    logical_address = "".join(record["address"].upper().split())
    match = ADDRESS.fullmatch(logical_address)
    if not match:
        raise ValueError(f"Adresse de tag E/S invalide pour {name} ({record['address']}).")
    area, byte, bit, word, offset = match.groups()
    if bit is not None:
        start = int(byte) * 8 + int(bit)
        length = 1
    else:
        start = int(offset) * 8
        length = {"B": 8, "W": 16, "D": 32}[word]
    if DATA_WIDTHS.get(record["dataType"].casefold()) != length or start + length > MAX_BIT:
        raise ValueError(f"Type ou largeur d’adresse incompatible pour {name}.")
    return Span(name, AREAS[area], start, start + length)


def check(plan):
    occupied_ranges = []
    occupied_ip = {}
    devices = plan["existingDevices"]
    if not isinstance(devices, list) or not devices:
        raise ValueError("L’inventaire des appareils existants est vide ou invalide.")
    for device in devices:
        station = device["station"]
        for interface in station["interfaces"]:
            value = interface.get("address")
            if value:
                address = ipaddress.IPv4Address(value)
                occupied_ip.setdefault(address, []).append(f"{station['name']}/{interface['name']}")
        for module in device["modules"]:
            label = "/".join(module.get("path", [station["name"], module["name"]]))
            for record in module["addresses"]:
                if record["direction"] in DIRECTIONS and record["startByte"] >= 0 and record["lengthBits"] > 0:
                    occupied_ranges.append(hardware_span(record, label))

    issues = []
    planned_ip = {}
    for item in plan["plannedInterfaces"]:
        candidate = ipaddress.IPv4Interface(item["cidr"])
        where = item["name"]
        address = candidate.ip
        if address in (candidate.network.network_address, candidate.network.broadcast_address):
            issues.append({"kind": "ip_hote_invalide", "interface": where, "ip": str(address)})
        if item.get("subnetCidr") and candidate.network != ipaddress.IPv4Network(item["subnetCidr"]):
            issues.append({"kind": "sous_reseau_different", "interface": where, "ip": str(address)})
        if address in occupied_ip or address in planned_ip:
            issues.append({"kind": "ip_en_double", "interface": where, "ip": str(address),
                           "occupation": occupied_ip.get(address, []) + planned_ip.get(address, [])})
        planned_ip.setdefault(address, []).append(where)

    planned_ranges = [hardware_span(item, item["name"]) for item in plan["plannedRanges"]]
    overlaps_to_check = itertools.chain(
        itertools.product(planned_ranges, occupied_ranges), itertools.combinations(planned_ranges, 2),
    )
    for left, right in overlaps_to_check:
        if overlaps(left, right):
            issues.append({"kind": "plages_e_s_superposees", "planifiee": left._asdict(),
                           "conflit": right._asdict()})

    seen_names = set()
    tag_ranges = []
    for tag in plan.get("tags", []):
        span = tag_span(tag)
        name = span.name.strip().casefold()
        if not name or name in seen_names:
            issues.append({"kind": "nom_de_tag_vide_ou_en_double", "tag": span.name})
        seen_names.add(name)
        matching = [item for item in planned_ranges if item.name == tag["module"] and
                    item.direction == span.direction and item.start <= span.start and span.end <= item.end]
        if len(matching) != 1:
            issues.append({"kind": "tag_hors_plage_unique", "tag": span.name, "module": tag["module"]})
        tag_ranges.append(span)
    for left, right in itertools.combinations(tag_ranges, 2):
        if overlaps(left, right):
            issues.append({"kind": "tags_superposes", "tags": [left.name, right.name]})

    return {
        "ok": not issues, "interfaces_proposees": len(plan["plannedInterfaces"]),
        "plages_proposees": len(planned_ranges), "plages_existantes": len(occupied_ranges),
        "tags_proposes": len(tag_ranges), "conflits": issues,
    }


def main():
    parser = argparse.ArgumentParser(description="Contrôle un plan ET 200SP avant écriture dans TIA.")
    parser.add_argument("plan", type=Path)
    args = parser.parse_args()
    try:
        result = check(json.loads(args.plan.read_text(encoding="utf-8-sig")))
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        print(json.dumps({"ok": False, "erreur": str(error)}, ensure_ascii=False))
        return 2
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
