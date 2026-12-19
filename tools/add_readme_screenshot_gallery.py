
from pathlib import Path

root = Path(__file__).resolve().parents[1]
readme = root / "README.md"

images = [
    ("01_app_initial.png", "PowerSimBuilder main window"),
    ("02_python_editor.png", "PowerSimBuilder Python editor"),
    ("03_demo_canvas.png", "PowerSimBuilder demo canvas"),
]

# Validate screenshot files before editing README.
for filename, _ in images:
    path = root / "docs" / "screenshots" / "v1.14.0" / filename
    if not path.is_file():
        raise SystemExit(f"Screenshot not found: {path}")
    if path.read_bytes()[:8] != b"\x89PNG\r\n\x1a\n":
        raise SystemExit(f"Invalid PNG: {path}")

raw = readme.read_bytes()
bom = raw.startswith(b"\xef\xbb\xbf")
text = raw.decode("utf-8-sig")

if "<!-- SCREENSHOT GALLERY START -->" in text:
    raise SystemExit("Screenshot gallery already exists.")

anchor = "## Try it (5 minutes)"
if text.count(anchor) != 1:
    raise SystemExit("README insertion point not found exactly once.")

newline = "\r\n" if "\r\n" in text else "\n"
text = text.replace("\r\n", "\n").replace("\r", "\n")

gallery = """<!-- SCREENSHOT GALLERY START -->
## Screenshots

<p align="center">
  <img src="docs/screenshots/v1.14.0/01_app_initial.png"
       alt="PowerSimBuilder main window" width="32%" />
  <img src="docs/screenshots/v1.14.0/02_python_editor.png"
       alt="PowerSimBuilder Python code editor" width="32%" />
  <img src="docs/screenshots/v1.14.0/03_demo_canvas.png"
       alt="PowerSimBuilder demo canvas" width="32%" />
</p>

<p align="center">
  <sub>Main window · Python editor · Demo project canvas</sub>
</p>
<!-- SCREENSHOT GALLERY END -->

"""

text = text.replace(anchor, gallery + anchor, 1)

output = text.replace("\n", newline).encode("utf-8")
if bom:
    output = b"\xef\xbb\xbf" + output

readme.write_bytes(output)

print("[OK] Added 3-image gallery to README.md")
