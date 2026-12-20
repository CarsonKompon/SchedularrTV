"""Regenerate the desktop icons and monochrome SVG after editing mark.svg (pip install pillow resvg-py)."""
from io import BytesIO
from pathlib import Path
import re

from PIL import Image
from resvg_py import svg_to_bytes

folder = Path(__file__).resolve().parent
mark = (folder.parent / "src/SchedularrTV.Service/wwwroot/mark.svg").read_text(encoding="utf-8")
mono = re.sub(r'fill="#[0-9a-fA-F]{6}"', 'fill="currentColor"', mark)
(folder / "mark-mono.svg").write_text(mono, encoding="utf-8")
image = Image.open(BytesIO(svg_to_bytes(svg_string=mark, width=1024, height=1024)))
image.save(folder / "SchedularrTV.ico", sizes=[(s, s) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)])
image.save(folder / "SchedularrTV.icns")
