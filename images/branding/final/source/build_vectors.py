"""Promote the selected color draft and build matching single-color versions."""
from pathlib import Path
from tempfile import gettempdir
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
DRAFTS = ROOT.parent
STAGING = Path(gettempdir()) / "Banjian-branding-final"
STAGING.mkdir(exist_ok=True)
NS = "{http://www.w3.org/2000/svg}"

# Keep the bicolor version's outer corners and paper cut. An open gutter
# separates the two silhouettes, and the writing mark becomes a true hole.
MONO_BOARD = (
    "M24 14 H94 Q106 14 106 26 V34 H51 Q31 34 31 54 V96 H24 "
    "Q12 96 12 84 V26 Q12 14 24 14 Z"
)
RULE_HOLE = "M52 64 H105 V76 H52 Z"


def svg(w, h, units, title, content):
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {units} 128">\n'
        f"<title>{title}</title>\n{content}\n</svg>\n"
    )


def path(name, fill, geometry):
    return f'<path id="{name}" fill="{fill}" fill-rule="evenodd" d="{geometry}"/>'


def import_draft(key):
    root = ElementTree.parse(DRAFTS / f"banjian-{key}.svg").getroot()
    return [
        (element.attrib["id"], element.attrib["fill"], element.attrib["d"])
        for element in root.findall(f"{NS}path")
    ]


standard = import_draft("note")
small = import_draft("note-small")
note_outline = next(geometry for name, _, geometry in standard if name == "note-Note")


def monochrome(fill):
    return [
        ("Board", fill, MONO_BOARD),
        ("Note", fill, note_outline + " " + RULE_HOLE),
    ]


variants = [
    ("", "Standard", standard),
    ("-small", "Small", small),
    ("-mono", "Dark mono", monochrome("#171918")),
    ("-mono-light", "Light mono", monochrome("#F5EFE4")),
]
groups = []
for index, (suffix, title, layers) in enumerate(variants):
    shapes = "\n".join(path(*layer) for layer in layers)
    (ROOT / f"banjian-logo{suffix}.svg").write_text(
        svg(1024, 1024, 128, f"Banjian - {title}", shapes), encoding="utf-8"
    )
    groups.append(f'<g id="version-{index}" transform="translate({index * 144} 0)">\n{shapes}\n</g>')

(STAGING / "final-sheet.svg").write_text(
    svg(2240, 512, 560, "Banjian - One note", "\n".join(groups)), encoding="utf-8"
)
