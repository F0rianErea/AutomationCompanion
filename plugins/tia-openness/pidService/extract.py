#!/usr/bin/env python3
"""Exporte les tracés et le texte d'un PDF avec PyMuPDF (1.26.6 ou plus récent).

Exemples :
    py extraire_vecteurs_pdf.py "plan.pdf" -o "plan_vecteurs.json"
    py extraire_vecteurs_pdf.py "plan.pdf" -o "page_3.json" --page 3 --pretty

Les tracés reprennent la structure de Page.get_drawings(extended=True).
Dans "items", le premier élément identifie l'opération :
    l  : segment, puis ses deux extrémités [x, y]
    c  : Bézier cubique, puis départ, deux points de contrôle et arrivée
    re : rectangle [x0, y0, x1, y1], puis son orientation
    qu : quadrilatère, dans l'ordre haut gauche, haut droite,
         bas gauche, bas droite (ordre PyMuPDF)

Les textes sont organisés en blocs, lignes et spans. Les images matricielles
sont exclues. La rotation de la page est fournie séparément. Pour superposer
les données à un rendu tourné, appliquer "rotation_matrix" aux coordonnées.

execution : py extraire_vecteurs_pdf.py "PID240149_F_DRAFT_4(6).pdf" -o "PID240149_vecteurs.json"
"""

import argparse
import json
import os
import sys
from pathlib import Path
from tempfile import NamedTemporaryFile

import pymupdf


def encode_geometry(value):
    """Convertit les objets géométriques PyMuPDF en listes JSON."""
    if isinstance(value, (pymupdf.Point, pymupdf.Rect, pymupdf.Quad)):
        return list(value)
    raise TypeError(f"Type non sérialisable : {type(value).__name__}")


def extract_page(page):
    text_flags = pymupdf.TEXTFLAGS_DICT & ~pymupdf.TEXT_PRESERVE_IMAGES
    blocks = page.get_text("dict", flags=text_flags)["blocks"]
    return {
        "page_number": page.number + 1,
        "width_pt": page.cropbox.width,
        "height_pt": page.cropbox.height,
        "rotation_deg": page.rotation,
        "rotation_matrix": list(page.rotation_matrix),
        "paths": page.get_drawings(extended=True),
        "text_blocks": [block for block in blocks if block["type"] == 0],
    }


def export_pdf(source, destination, page_number=None, pretty=False):
    """Écrit le JSON et renvoie le nombre de pages exportées."""
    if source.resolve() == destination.resolve() or (
        destination.exists() and source.samefile(destination)
    ):
        raise ValueError("Le PDF source et le fichier de sortie doivent être distincts.")

    with pymupdf.open(source) as document:
        if not document.is_pdf:
            raise ValueError("Le fichier source doit être un PDF.")
        if document.needs_pass:
            raise ValueError("Le PDF est protégé par un mot de passe.")
        if page_number is not None and not 1 <= page_number <= len(document):
            raise ValueError(f"Numéro de page hors limites (1 à {len(document)}).")

        pages = document if page_number is None else (document[page_number - 1],)
        payload = {
            "schema_version": 1,
            "source_file": source.name,
            "coordinate_system": {
                "unit": "pt",
                "origin": "top_left_of_unrotated_page",
                "x_direction": "right",
                "y_direction": "down",
            },
            "pages": [extract_page(page) for page in pages],
        }

    temporary_path = None
    try:
        with NamedTemporaryFile(
            mode="w", encoding="utf-8", dir=destination.parent, delete=False
        ) as stream:
            temporary_path = Path(stream.name)
            json.dump(
                payload,
                stream,
                ensure_ascii=False,
                allow_nan=False,
                default=encode_geometry,
                indent=2 if pretty else None,
                separators=None if pretty else (",", ":"),
            )
            stream.write("\n")
        os.replace(temporary_path, destination)
    finally:
        if temporary_path is not None:
            temporary_path.unlink(missing_ok=True)

    return len(payload["pages"])


def main():
    parser = argparse.ArgumentParser(
        description="Extrait la géométrie vectorielle et les textes d'un PDF en JSON."
    )
    parser.add_argument("pdf", type=Path, help="PDF source")
    parser.add_argument("-o", "--output", type=Path, help="Fichier JSON de sortie")
    parser.add_argument("--page", type=int, help="Page à extraire, numérotée à partir de 1")
    parser.add_argument("--pretty", action="store_true", help="Indente le JSON")
    args = parser.parse_args()

    destination = args.output or args.pdf.with_name(f"{args.pdf.stem}_vecteurs.json")
    try:
        count = export_pdf(args.pdf, destination, args.page, args.pretty)
    except (OSError, ValueError, pymupdf.FileDataError) as error:
        print(f"Erreur : {error}", file=sys.stderr)
        return 1

    print(f"{count} page(s) exportée(s) vers {destination}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
