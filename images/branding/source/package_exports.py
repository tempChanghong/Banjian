"""Package Illustrator exports and build the side-by-side review sheet."""
import json
from pathlib import Path
from tempfile import gettempdir
from xml.etree import ElementTree

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
STAGING = Path(gettempdir()) / "Banjian-branding-drafts"
PNG = ROOT / "png"
SMALL = [16, 20, 24, 32, 48, 64]
LARGE = [128, 256, 512, 1024]
ICO_SIZES = [*SMALL, 128, 256]
PALETTE = {"Charcoal": "#171918", "Amber": "#F2B56B", "Warm white": "#F5EFE4"}
RGB = {tuple(bytes.fromhex(color[1:])) for color in PALETTE.values()}


def export_png(concept, variant, size):
    rendered_size = size * 4 if size in SMALL else size
    with Image.open(STAGING / f"{variant}-{size}.png") as rendered:
        assert rendered.size == (rendered_size, rendered_size), rendered.filename
        image = rendered.convert("RGBA")
    if size in SMALL:
        # Box averages subpixel coverage without a sharpening halo at the silhouette.
        image = image.resize((size, size), Image.Resampling.BOX)
    alpha = image.getchannel("A")
    assert alpha.getextrema() == (0, 255)
    assert all(alpha.getpixel(p) == 0 for p in [(0, 0), (size-1, 0), (0, size-1), (size-1, size-1)])
    solid_colors = {pixel[:3] for pixel in image.get_flattened_data() if pixel[3] == 255}
    assert solid_colors >= RGB
    basename = f"banjian-{variant if size == 256 and variant.endswith('-small') else concept}-{size}.png"
    image.save(PNG / concept / basename)
    return image


report = {"palette": PALETTE, "svg": {}, "ico": {}}
for concept in ("board", "note"):
    (PNG / concept).mkdir(parents=True, exist_ok=True)
    frames = {size: export_png(concept, f"{concept}-small", size) for size in SMALL}
    frames.update({size: export_png(concept, concept, size) for size in LARGE})
    export_png(concept, f"{concept}-small", 256)
    ico_path = ROOT / f"banjian-{concept}.ico"
    # Pillow selects exact-size input images from append_images.
    frames[256].save(
        ico_path, sizes=[(size, size) for size in ICO_SIZES],
        append_images=[frames[size] for size in ICO_SIZES if size != 256]
    )
    with Image.open(ico_path) as ico:
        assert ico.ico.sizes() == {(size, size) for size in ICO_SIZES}
        for size in ICO_SIZES:
            rgba = ico.ico.getimage((size, size)).convert("RGBA")
            assert rgba.tobytes() == frames[size].tobytes(), (concept, size)
            if concept == "board" and size in SMALL:
                def sample(x, y):
                    return rgba.getpixel((x * size // 128, y * size // 128))

                # The two panels and charcoal divider should survive every small frame.
                assert sample(40, 80) == (245, 239, 228, 255)
                assert sample(90, 80) == (245, 239, 228, 255)
                assert sample(68, 80) == (23, 25, 24, 255)
    report["ico"][concept] = {"sizes": ICO_SIZES, "exact_rgba_match": True}

for file in sorted(ROOT.glob("banjian-*.svg")):
    svg = ElementTree.parse(file).getroot()
    paths = list(svg.findall("{*}path"))
    allowed = {"svg", "title", "path"}
    assert all(element.tag.split("}")[-1] in allowed for element in svg.iter())
    assert {path.attrib["fill"] for path in paths} == set(PALETTE.values())
    report["svg"][file.name] = {"paths": len(paths), "raster_objects": 0}

(ROOT / "source" / "validation.json").write_text(
    json.dumps(report, indent=2) + "\n", encoding="utf-8"
)

sheet = Image.new("RGB", (1380, 1000), "#F0ECE5")
draw = ImageDraw.Draw(sheet)
regular = "C:/Windows/Fonts/msyh.ttc"
bold = "C:/Windows/Fonts/msyhbd.ttc"


def label(x, y, text, size, color="#171918", strong=False):
    draw.text((x, y), text, font=ImageFont.truetype(bold if strong else regular, size), fill=color)


def panel(box, color, radius=16):
    draw.rounded_rectangle(box, radius=radius, fill=color)


def paste(concept, size, x, y):
    with Image.open(PNG / concept / f"banjian-{concept}-{size}.png") as icon:
        sheet.paste(icon, (x, y), icon)


label(46, 28, "班笺 Banjian", 40, strong=True)
label(48, 89, "桌面图标 · 两个矢量草案", 19, "#655D50")

for x, concept, name, descriptor in [
    (46, "board", "一板多科", "首选 · 通知横带与宽窄两栏"),
    (704, "note", "板中一笺", "备选 · 从板面打开一张短笺"),
]:
    label(x, 146, name, 28, strong=True)
    label(x, 193, descriptor, 16, "#655D50")
    for j, (bg, fg, caption) in enumerate([
        ("#FFFFFF", "#171918", "浅色背景"), ("#201D17", "#F5EFE4", "班笺深色板面")
    ]):
        x0 = x + j * 320
        panel((x0, 230, x0 + 310, 564), bg)
        label(x0 + 20, 247, caption, 15, fg)
        paste(concept, 256, x0 + 27, 284)

label(46, 594, "小尺寸对照", 25, strong=True)
label(217, 603, "图标按原始像素合成，请以 100% 查看", 15, "#655D50")
for y, bg, fg in [(644, "#FFFFFF", "#171918"), (773, "#201D17", "#F5EFE4")]:
    panel((46, y, 1334, y + 114), bg)
    for i, (concept, title) in enumerate([("board", "一板多科"), ("note", "板中一笺")]):
        x = 62 + i * 656
        label(x, y + 12, title, 15, fg)
        for j, size in enumerate(SMALL):
            left = x + 52 + j * 87
            paste(concept, size, left + (64 - size) // 2, y + 27 + (64 - size) // 2)
            label(left + 24, y + 92, str(size), 12, fg)

for i, (name, color) in enumerate(zip(["炭黑", "琥珀", "暖白"], PALETTE.values())):
    x = 46 + i * 427
    draw.rounded_rectangle((x, 924, x + 41, 965), radius=8, fill=color, outline="#BDB4A5")
    label(x + 54, 924, color, 17, strong=True)
    label(x + 172, 927, name, 15, "#655D50")

sheet.save(ROOT / "banjian-icon-drafts-preview.png")
