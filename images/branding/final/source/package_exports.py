"""Package the selected Illustrator artwork and check its exported pixels."""
import json
from pathlib import Path
from tempfile import gettempdir
from xml.etree import ElementTree

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
DRAFT_PNG = ROOT.parent / "png" / "note"
STAGING = Path(gettempdir()) / "Banjian-branding-final"
PNG = ROOT / "png"
PNG.mkdir(exist_ok=True)
SMALL = (16, 20, 24, 32, 48, 64)
ICO_SIZES = (*SMALL, 128, 256)
CHARCOAL = "#171918"
AMBER = "#F2B56B"
PAPER = "#F5EFE4"
LIGHT_BG = "#FFFFFF"
DARK_BG = "#201D17"


def png_name(variant, size):
    uses_primary_name = variant == "standard" or variant == "small" and size in SMALL
    suffix = "" if uses_primary_name else f"-{variant}"
    return f"banjian{suffix}-{size}.png"


frames = {}
color_checks = []
for variant, sizes in (
    ("standard", (96, 128, 256, 512, 1024)),
    ("small", (*SMALL, 256)),
    ("mono", (*SMALL, 256)),
    ("mono-light", (*SMALL, 256)),
):
    for size in sizes:
        with Image.open(STAGING / f"{variant}-{size}.png") as rendered:
            image = rendered.convert("RGBA")
        render_size = 4 * size if size in SMALL else size
        assert image.size == (render_size, render_size)
        if size in SMALL:
            image = image.resize((size, size), Image.Resampling.BOX)
        alpha = image.getchannel("A")
        assert alpha.getextrema() == (0, 255)
        assert all(alpha.getpixel(p) == 0 for p in [(0, 0), (size-1, 0), (0, size-1), (size-1, size-1)])
        if variant in ("mono", "mono-light"):
            solid = {p[:3] for p in image.get_flattened_data() if p[3] == 255}
            color = CHARCOAL if variant == "mono" else PAPER
            assert solid == {tuple(bytes.fromhex(color[1:]))}
            if size >= 24:
                assert alpha.getpixel((size*75//128, size*70//128)) == 0, (variant, size)
        elif size != 96:
            draft = f"banjian-note{'-small' if variant == 'small' and size == 256 else ''}-{size}.png"
            with Image.open(DRAFT_PNG / draft) as reference:
                changed = sum(
                    current != previous
                    for current, previous in zip(image.get_flattened_data(), reference.convert("RGBA").get_flattened_data())
                )
                # Illustrator may round a few antialiased edge pixels differently
                # after the identical paths move to a new artboard origin.
                assert changed <= 4, (variant, size, changed)
            color_checks.append({"variant": variant, "size": size, "different_edge_pixels": changed})
        if size in ICO_SIZES and (variant == "standard" or variant == "small" and size in SMALL):
            frames[size] = image
        image.save(PNG / png_name(variant, size))

ico_path = ROOT / "banjian.ico"
frames[256].save(
    ico_path, sizes=[(size, size) for size in ICO_SIZES],
    append_images=[frames[size] for size in ICO_SIZES if size != 256],
)
with Image.open(ico_path) as icon:
    assert icon.ico.sizes() == {(size, size) for size in ICO_SIZES}
    for size in ICO_SIZES:
        frame = icon.ico.getimage((size, size)).convert("RGBA")
        assert frame.tobytes() == frames[size].tobytes(), size

svg_checks = {}
for file in ROOT.glob("banjian-logo*.svg"):
    root = ElementTree.parse(file).getroot()
    assert all(element.tag.rsplit("}", 1)[-1] in {"svg", "title", "path"} for element in root.iter())
    paths = root.findall("{*}path")
    svg_checks[file.name] = {"paths": len(paths), "embedded_images": 0}
    if file.stem in {"banjian-logo", "banjian-logo-small"}:
        draft_name = file.name.replace("banjian-logo", "banjian-note")
        draft = ElementTree.parse(ROOT.parent / draft_name).getroot()
        assert [p.attrib for p in paths] == [p.attrib for p in draft.findall("{*}path")]
        svg_checks[file.name]["matches_selected_draft_paths_and_fills"] = True

(ROOT / "source" / "validation.json").write_text(
    json.dumps({
        "svg": svg_checks,
        "color_png_comparison_to_selected_draft": color_checks,
        "ico_sizes": ICO_SIZES,
        "ico_exact_rgba_match": True,
    }, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
)

preview = Image.new("RGB", (1320, 940), "#F0ECE5")
draw = ImageDraw.Draw(preview)
fonts = ("C:/Windows/Fonts/msyh.ttc", "C:/Windows/Fonts/msyhbd.ttc")


def label(x, y, text, size, color=CHARCOAL, bold=False):
    draw.text((x, y), text, font=ImageFont.truetype(fonts[bold], size), fill=color)


def panel(box, color):
    draw.rounded_rectangle(box, radius=16, fill=color)


def paste(variant, size, x, y):
    with Image.open(PNG / png_name(variant, size)) as icon:
        preview.paste(icon, (x, y), icon)


label(44, 27, "班笺 Banjian", 40, bold=True)
label(46, 87, "板中一笺 · 图标定稿", 19, "#655D50")
for j, (variant, title, bg, fg) in enumerate([
    ("standard", "标准版 · 白底", LIGHT_BG, CHARCOAL),
    ("standard", "标准版 · 班笺板面底色", DARK_BG, PAPER),
    ("mono-light", "暖白单色 · 深底", DARK_BG, PAPER),
]):
    x = 44 + j * 416
    panel((x, 137, x + 400, 499), bg)
    label(x+20, 158, title, 16, fg)
    paste(variant, 256, x+72, 205)

label(44, 528, "小尺寸对照", 25, bold=True)
label(221, 537, "图标按原始像素合成，请在图片查看器中以 100% 查看", 15, "#655D50")
for y, bg, fg, mono in [(579, LIGHT_BG, CHARCOAL, "mono"), (715, DARK_BG, PAPER, "mono-light")]:
    panel((44, y, 1276, y+121), bg)
    for start, variant, title in [(64, "small", "彩色简化版"), (692, mono, "单色版")]:
        label(start, y+12, title, 15, fg)
        for i, size in enumerate(SMALL):
            x = start + 52 + 87*i
            paste(variant, size, x+(64-size)//2, y+26+(64-size)//2)
            label(x+25, y+94, str(size), 12, fg)
for i, (name, color) in enumerate([("炭黑", CHARCOAL), ("琥珀", AMBER), ("暖白", PAPER)]):
    x = 44 + i*416
    draw.rounded_rectangle((x, 867, x+40, 907), radius=8, fill=color, outline="#BDB4A5")
    label(x+54, 868, color, 17, bold=True)
    label(x+162, 871, name, 15, "#655D50")
preview.save(ROOT / "banjian-preview.png")
