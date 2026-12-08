"""Renders the SVG logos in src/VlanManager.App/Assets into app.ico and the Windows PNG assets.

Needs Microsoft Edge and Pillow (pip install pillow). Run it after changing an SVG: python tools/build-icons.py
"""
import io, pathlib, struct, subprocess, tempfile
from PIL import Image

ASSETS = pathlib.Path(__file__).resolve().parent.parent / "src/VlanManager.App/Assets"
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
SCALES = (100, 125, 150, 200, 400)
ICO_SIZES = (16, 24, 32, 48, 64, 128, 256)


def render(svg, sizes):
    """Draws the SVG once per size, so every size gets its own anti-aliasing instead of being scaled down."""
    uri = (ASSETS / svg).as_uri()
    tops, top = {}, 0
    for size in sizes:
        tops[size] = top
        top += size
    html = "<style>*{margin:0}img{position:absolute;left:0}</style>" + "".join(
        f'<img src="{uri}" width="{s}" height="{s}" style="top:{y}px">' for s, y in tops.items())
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
        page, shot = pathlib.Path(folder, "page.html"), pathlib.Path(folder, "shot.png")
        page.write_text(html, encoding="utf-8")
        subprocess.run([EDGE, "--headless", "--disable-gpu", "--hide-scrollbars", "--allow-file-access-from-files", "--force-device-scale-factor=1",
                        "--default-background-color=00000000", f"--user-data-dir={folder}/edge", f"--window-size={max(max(sizes), 600)},{top + 200}",
                        f"--screenshot={shot}", page.as_uri()], check=True, capture_output=True, timeout=120)
        sheet = Image.open(shot).convert("RGBA")
    return {s: sheet.crop((0, y, s, y + s)) for s, y in tops.items()}


def px(size, scale):
    return int(size * scale / 100 + 0.5)


tiles = [("Square44x44Logo", 44, 44, 44), ("StoreLogo", 50, 50, 50), ("Square150x150Logo", 150, 150, 100), ("Wide310x150Logo", 310, 150, 100)]
targets = (16, 24, 32, 48, 256)
wanted = {px(mark, scale) for *_, mark in tiles for scale in SCALES} | set(ICO_SIZES) | set(targets)
small = sorted(s for s in wanted if s <= 40)
logos = render("logo-small.svg", small) | render("logo.svg", sorted(wanted - set(small)))

for name, width, height, mark in tiles:
    for scale in SCALES:
        canvas = Image.new("RGBA", (px(width, scale), px(height, scale)))
        logo = logos[px(mark, scale)]
        canvas.paste(logo, ((canvas.width - logo.width) // 2, (canvas.height - logo.height) // 2))
        canvas.save(ASSETS / f"{name}.scale-{scale}.png", optimize=True)
for size in targets:
    logos[size].save(ASSETS / f"Square44x44Logo.targetsize-{size}_altform-unplated.png", optimize=True)
for size, badge in render("badge.svg", [px(24, s) for s in SCALES]).items():
    badge.save(ASSETS / f"BadgeLogo.scale-{size * 100 // 24}.png", optimize=True)

# Written by hand because Pillow would scale one image down for every size.
frames = []
for size in ICO_SIZES:
    data = io.BytesIO()
    logos[size].save(data, "PNG", optimize=True)
    frames.append((size, data.getvalue()))
offset = 6 + 16 * len(frames)
header, body = struct.pack("<3H", 0, 1, len(frames)), b""
for size, data in frames:
    header += struct.pack("<4B2H2I", size % 256, size % 256, 0, 0, 1, 32, len(data), offset + len(body))
    body += data
(ASSETS / "app.ico").write_bytes(header + body)
