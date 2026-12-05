"""Generate the two Banjian concepts and the Illustrator import sheet."""
from pathlib import Path
from tempfile import gettempdir

ROOT = Path(__file__).resolve().parents[1]
STAGING = Path(gettempdir()) / "Banjian-branding-drafts"
STAGING.mkdir(exist_ok=True)

CHARCOAL = "#171918"
AMBER = "#F2B56B"
PAPER = "#F5EFE4"

# A: one frame with a full-width notice and asymmetric subject columns.
BOARD = "M22 17 H106 Q120 17 120 31 V97 Q120 111 106 111 H22 Q8 111 8 97 V31 Q8 17 22 17 Z"
NOTICE = "M23 28 H105 Q109 28 109 32 V39 L98 47 H23 Q19 47 19 43 V32 Q19 28 23 28 Z"
WIDE_SUBJECT = (
    "M23 55 H68 V100 H23 Q19 100 19 96 V59 Q19 55 23 55 Z"
    " M31 65 H52 Q54 65 54 67 V70 Q54 72 52 72 H31 Q29 72 29 70 V67 Q29 65 31 65 Z"
)
NARROW_SUBJECT = "M76 55 H105 Q109 55 109 59 V96 Q109 100 105 100 H76 Z"

# The 128-unit viewport makes 8 units exactly one pixel at 16 px.
BOARD_SMALL = "M20 16 H108 Q120 16 120 28 V100 Q120 112 108 112 H20 Q8 112 8 100 V28 Q8 16 20 16 Z"
NOTICE_SMALL = "M20 28 H104 Q108 28 108 32 V40 L100 48 H20 Z"
WIDE_SMALL = "M20 56 H64 V100 H24 Q20 100 20 96 Z"
NARROW_SMALL = "M76 56 H108 V96 Q108 100 104 100 H76 Z"

# B: a foreground note shifts right and down from its classroom board.
BACK_BOARD = "M24 14 H94 Q106 14 106 26 V84 Q106 96 94 96 H24 Q12 96 12 84 V26 Q12 14 24 14 Z"
BOARD_MARGIN = "M27 27 H88 V35 H30 V75 H22 V32 Q22 27 27 27 Z"
NOTE = "M51 42 H106 Q118 42 118 54 V94 L95 117 H51 Q39 117 39 105 V54 Q39 42 51 42 Z"
FOLD = "M95 117 V100 Q95 94 101 94 H118 Z"
RULES = (
    "M53 61 H102 V70 H53 Z"
    " M53 79 H85 V88 H53 Z"
)
BOARD_MARGIN_SMALL = "M22 25 H88 V35 H30 V75 H20 V29 Q20 25 22 25 Z"
RULE_SMALL = "M52 64 H105 V76 H52 Z"

VARIANTS = [
    ("board", "One board - standard", [
        ("Board", CHARCOAL, BOARD), ("Notice", AMBER, NOTICE),
        ("Wide subject", PAPER, WIDE_SUBJECT), ("Narrow subject", PAPER, NARROW_SUBJECT),
    ]),
    ("board-small", "One board - small", [
        ("Board", CHARCOAL, BOARD_SMALL), ("Notice", AMBER, NOTICE_SMALL),
        ("Wide subject", PAPER, WIDE_SMALL), ("Narrow subject", PAPER, NARROW_SMALL),
    ]),
    ("note", "One note - standard", [
        ("Board", CHARCOAL, BACK_BOARD), ("Board margin", PAPER, BOARD_MARGIN),
        ("Note", AMBER, NOTE), ("Fold", PAPER, FOLD), ("Rules", CHARCOAL, RULES),
    ]),
    ("note-small", "One note - small", [
        ("Board", CHARCOAL, BACK_BOARD), ("Board margin", PAPER, BOARD_MARGIN_SMALL),
        ("Note", AMBER, NOTE), ("Fold", PAPER, FOLD), ("Rule", CHARCOAL, RULE_SMALL),
    ]),
]


def paths(index, layers):
    return "\n".join(
        f'<path id="{index}-{label.replace(" ", "-")}" fill="{fill}" fill-rule="evenodd" d="{shape}"/>'
        for label, fill, shape in layers
    )


def svg(w, h, units, title, content):
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {units} 128">\n'
        f"<title>{title}</title>\n{content}\n</svg>\n"
    )


groups = []
for index, (key, name, layers) in enumerate(VARIANTS):
    design = paths(key, layers)
    (ROOT / f"banjian-{key}.svg").write_text(
        svg(1024, 1024, 128, f"Banjian - {name}", design), encoding="utf-8"
    )
    groups.append(f'<g id="{key}" transform="translate({index * 144} 0)">\n{design}\n</g>')

(STAGING / "master-sheet.svg").write_text(
    svg(2240, 512, 560, "Banjian - two icon concepts", "\n".join(groups)), encoding="utf-8"
)
