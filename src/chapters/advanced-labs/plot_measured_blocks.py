"""Render the paired timing figure from an AdvancedLabs chapter 29 CSV."""
import csv
import math
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


def font(size, bold=False):
    names = ("arialbd.ttf", "DejaVuSans-Bold.ttf") if bold else ("arial.ttf", "DejaVuSans.ttf")
    for name in names:
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            continue
    return ImageFont.load_default(size=size)


def plot(data, output):
    with data.open(newline="", encoding="utf-8-sig") as source:
        rows = [(int(row["block"]), float(row["scalar_ms"]), float(row["vector_ms"]))
                for row in csv.DictReader(source)]
    limit = math.ceil(max(max(s, v) for _, s, v in rows) * 4) / 4
    current = Image.new("RGB", (1260, 810), "white")
    pen = ImageDraw.Draw(current)
    ink, muted, grid = "#182838", "#425268", "#dae3ed"
    scalar_color, vector_color = "#993c18", "#176089"
    pen.text((65, 46), "Scalar and SIMD time in paired child processes", font=font(34, True), fill=ink)
    pen.text((66, 95), "One connector joins measurements from the same process", font=font(22), fill=muted)
    left, right, top, bottom = 148, 1166, 196, 684
    pen.text((52, 161), "Block", font=font(18, True), fill=muted)
    for index in range(9):
        value = limit * index / 8
        x = left + round((right - left) * index / 8)
        pen.line((x, top - 12, x, bottom + 12), fill=grid, width=2)
        pen.text((x, bottom + 29), f"{value:.2f}", anchor="mt", font=font(18), fill=muted)
    for index, (block, scalar, vector) in enumerate(rows):
        y = top + round((bottom - top) * index / max(1, len(rows) - 1))
        pen.text((103, y), str(block), anchor="rm", font=font(18), fill=ink)
        a = left + round((right - left) * scalar / limit)
        b = left + round((right - left) * vector / limit)
        pen.line((a, y, b, y), fill="#8e9eaf", width=3)
        pen.ellipse((a - 9, y - 9, a + 9, y + 9), fill=scalar_color)
        pen.polygon([(b, y - 10), (b + 10, y), (b, y + 10), (b - 10, y)], fill=vector_color)
    pen.text(((left + right) // 2, 758), "Milliseconds per call", anchor="mm", font=font(22), fill=ink)
    pen.ellipse((829, 151, 847, 169), fill=scalar_color)
    pen.text((857, 148), "Scalar", font=font(20), fill=ink)
    pen.polygon([(973, 150), (983, 160), (973, 170), (963, 160)], fill=vector_color)
    pen.text((992, 148), "SIMD", font=font(20), fill=ink)
    current.save(output)


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("Use: python plot_measured_blocks.py measurements.csv figure.png")
    plot(Path(sys.argv[1]), Path(sys.argv[2]))
