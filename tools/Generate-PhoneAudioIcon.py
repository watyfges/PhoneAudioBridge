"""Generate the portable app icon set for PhoneAudio / 声桥.

Run with the bundled Python (Pillow is available):
    python tools/Generate-PhoneAudioIcon.py

The source-of-truth artwork is drawn here, so the icon can be regenerated
without a design tool. Outputs live in src/PhoneAudioBridge/Assets.
"""

from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter


ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "src" / "PhoneAudioBridge" / "Assets"
SCALE = 4
SIZE = 1024


def lerp(a: int, b: int, t: float) -> int:
    return round(a + (b - a) * t)


def gradient(size: int) -> Image.Image:
    """Cobalt to cyan diagonal gradient."""
    image = Image.new("RGB", (size, size))
    pixels = image.load()
    for y in range(size):
        for x in range(size):
            t = (x + y) / (2 * (size - 1))
            pixels[x, y] = (
                lerp(33, 0, t),
                lerp(83, 194, t),
                lerp(243, 216, t),
            )
    return image


def rounded_mask(size: int, radius: int) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    draw = ImageDraw.Draw(mask)
    draw.rounded_rectangle((0, 0, size - 1, size - 1), radius=radius, fill=255)
    return mask


def draw_artwork(size: int) -> Image.Image:
    s = size * SCALE
    radius = round(s * 0.225)

    # Artwork is designed on an oversized canvas so glows can bleed softly
    # inside the rounded tile.
    tile = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    base = gradient(s).convert("RGBA")
    mask = rounded_mask(s, radius)

    # A soft internal highlight in the upper-left adds depth without noise.
    glow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse(
        (-s * 0.35, -s * 0.45, s * 0.85, s * 0.55),
        fill=(255, 255, 255, 44),
    )
    glow = glow.filter(ImageFilter.GaussianBlur(round(s * 0.12)))
    base.alpha_composite(glow)
    base.putalpha(mask)

    # Waveform: five rounded bars, paused mid-pulse. White with a faint cyan
    # tint, vertically centred, generous spacing so it survives at 16 px.
    bars = [
        (0.287, 0.205),
        (0.390, 0.335),
        (0.493, 0.455),
        (0.596, 0.335),
        (0.699, 0.205),
    ]
    bar_w = s * 0.082
    center_y = s * 0.505
    wave = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    wd = ImageDraw.Draw(wave)
    for cx_ratio, h_ratio in bars:
        cx = s * (cx_ratio + bar_w / s / 2)
        h = s * h_ratio
        x0 = round(cx - bar_w / 2)
        x1 = round(cx + bar_w / 2)
        y0 = round(center_y - h / 2)
        y1 = round(center_y + h / 2)
        wd.rounded_rectangle((x0, y0, x1, y1), radius=round(bar_w / 2), fill=(255, 255, 255, 255))

    # Very slight drop shadow keeps the bars legible on the bright end of the
    # gradient.
    shadow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    shadow.paste((3, 18, 54, 110), (0, 0), wave.getchannel("A"))
    shadow = shadow.filter(ImageFilter.GaussianBlur(round(s * 0.018)))
    shadow_layer = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    shadow_layer.alpha_composite(shadow, (0, round(s * 0.012)))
    base.alpha_composite(shadow_layer)
    base.alpha_composite(wave)

    # Thin inner rim catches the light and makes the icon feel like an object.
    rim = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim)
    rd.rounded_rectangle(
        (round(s * 0.008), round(s * 0.008), round(s * 0.992), round(s * 0.992)),
        radius=round(radius - s * 0.008),
        outline=(255, 255, 255, 38),
        width=max(2, round(s * 0.004)),
    )
    base.alpha_composite(rim)
    base.putalpha(mask)

    return base.resize((size, size), Image.Resampling.LANCZOS)


def build_ico(images: list[Image.Image], path: Path) -> None:
    # Pillow writes multi-resolution ICOs when sizes are supplied explicitly.
    # The base image must be the largest one so every requested size is
    # downsampled (using the 16 px image as base silently produces a 16 px ICO).
    base = images[-1]
    base.save(
        path,
        format="ICO",
        sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)],
    )


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256, 512, 1024]
    images = {size: draw_artwork(size) for size in sizes}

    images[1024].save(OUT / "AppIcon.png", format="PNG", optimize=True)
    images[256].save(OUT / "AppIcon-256.png", format="PNG", optimize=True)
    images[64].save(OUT / "AppIcon-64.png", format="PNG", optimize=True)
    images[32].save(OUT / "AppIcon-32.png", format="PNG", optimize=True)
    build_ico([images[size] for size in [16, 20, 24, 32, 40, 48, 64, 128, 256]], OUT / "AppIcon.ico")

    # Small contact sheet for quick visual review in the repo.
    sheet = Image.new("RGBA", (940, 292), (245, 248, 255, 255))
    x = 18
    for size in [16, 24, 32, 48, 64, 128, 256]:
        icon = images[size]
        sheet.alpha_composite(icon, (x, 18 + (256 - size) // 2))
        x += max(size, 58) + 28
    sheet.save(OUT / "icon-preview.png", format="PNG")

    print(f"Wrote icons to {OUT}")


if __name__ == "__main__":
    main()
