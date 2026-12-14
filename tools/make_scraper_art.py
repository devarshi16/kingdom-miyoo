#!/usr/bin/env python3
"""Generate OnionOS Ports scraper box art (256x360 PNG) from owner-extracted Kingdom assets.

Produces Roms/PORTS/Imgs/Kingdom New Lands.png using only textures extracted from
the owner's copy of Kingdom: New Lands (logo_with_scroll and crown_splashscreen).
No copyrighted artwork is stored in this script or in public releases.
"""
import argparse
import math
import os
import struct
from pathlib import Path


WIDTH = 256
HEIGHT = 360


def _load_from_extracted(extracted_dir: Path):
    from PIL import Image
    logo = None
    crown = None
    candidates = [
        extracted_dir / "textures/resources.assets/21_logo_with_scroll.png",
        extracted_dir / "textures/sharedassets0.assets/80_logo.png",
    ]
    for c in candidates:
        if c.is_file():
            logo = Image.open(c).convert("RGBA")
            break
    if logo is None:
        for pat in ("textures/**/*logo_with_scroll*.png", "textures/**/*_logo.png"):
            matches = sorted(extracted_dir.glob(pat))
            if matches:
                logo = Image.open(matches[0]).convert("RGBA")
                break
    crown_path = extracted_dir / "textures/sharedassets0.assets/43_crown_splashscreen.png"
    if crown_path.is_file():
        crown = Image.open(crown_path).convert("RGBA")
    else:
        matches = sorted(extracted_dir.glob("textures/**/*crown_splashscreen*.png"))
        if matches:
            crown = Image.open(matches[0]).convert("RGBA")
    return logo, crown


def _read_pack_entry(pack_path: Path, entry_name: str):
    with pack_path.open("rb") as f:
        header = f.read(12)
        if len(header) < 12 or header[:4] != b"KNLP":
            return None
        _ver, count = struct.unpack("<II", header[4:12])
        for _ in range(count):
            nlen = struct.unpack("<H", f.read(2))[0]
            name = f.read(nlen).decode("utf-8", "replace")
            off, length = struct.unpack("<QI", f.read(12))
            if name == entry_name:
                f.seek(off)
                return f.read(length)
    return None


def _decode_knlt_raw(blob: bytes):
    from PIL import Image
    if not blob or len(blob) < 8:
        return None
    if blob[:4] == b"KNLR":
        w, h = struct.unpack("<II", blob[4:12])
        px = blob[12:12 + w * h * 4]
        return Image.frombytes("RGBA", (w, h), px)
    w, h = struct.unpack("<II", blob[:8])
    if w > 0 and h > 0 and len(blob) >= 8 + w * h * 4:
        return Image.frombytes("RGBA", (w, h), blob[8:8 + w * h * 4])
    return None


def _load_from_pack(pack_path: Path):
    logo_blob = _read_pack_entry(pack_path, "textures/resources.assets/21")
    if logo_blob is None:
        logo_blob = _read_pack_entry(pack_path, "textures/sharedassets0.assets/80")
    crown_blob = _read_pack_entry(pack_path, "textures/sharedassets0.assets/43")
    return _decode_knlt_raw(logo_blob), _decode_knlt_raw(crown_blob)


def _lerp_color(c0, c1, t):
    return tuple(int(c0[i] + (c1[i] - c0[i]) * t + 0.5) for i in range(3))


def compose_box_art(logo, crown=None):
    """Compose a 256x360 OnionOS Ports cover using the game's logo and crown."""
    from PIL import Image, ImageDraw, ImageFilter
    img = Image.new("RGBA", (WIDTH, HEIGHT), (12, 16, 36, 255))
    px = img.load()

    waterline = 252
    sky_stops = [
        (0.00, (10, 14, 34)),
        (0.38, (22, 32, 68)),
        (0.72, (48, 46, 84)),
        (0.92, (98, 66, 86)),
        (1.00, (132, 86, 82)),
    ]
    for y in range(waterline):
        t = y / float(waterline - 1)
        col = sky_stops[-1][1]
        for i in range(len(sky_stops) - 1):
            t0, c0 = sky_stops[i]
            t1, c1 = sky_stops[i + 1]
            if t0 <= t <= t1:
                col = _lerp_color(c0, c1, (t - t0) / max(1e-6, t1 - t0))
                break
        for x in range(WIDTH):
            px[x, y] = (col[0], col[1], col[2], 255)

    # Pixel-art twilight stars (2x2 crisp blocks)
    stars = [
        (28, 22, 210), (54, 44, 170), (76, 18, 240), (112, 26, 160),
        (158, 20, 220), (192, 34, 180), (222, 24, 230), (236, 56, 160),
        (36, 72, 150), (206, 78, 175), (88, 62, 145), (168, 54, 155),
        (18, 48, 165), (240, 88, 130), (62, 92, 120), (190, 96, 135),
    ]
    draw = ImageDraw.Draw(img)
    for sx, sy, alpha in stars:
        draw.rectangle([sx, sy, sx + 1, sy + 1], fill=(240, 232, 205, alpha))

    # Warm moon glow behind crown area
    glow = Image.new("RGBA", (WIDTH, HEIGHT), (0, 0, 0, 0))
    gpx = glow.load()
    cx, cy = WIDTH // 2, 74
    for y in range(18, 132):
        for x in range(60, WIDTH - 60):
            d = math.hypot(x - cx, y - cy)
            if d < 54:
                a = int(((1.0 - d / 54.0) ** 2) * 82)
                gpx[x, y] = (245, 200, 110, a)
    img = Image.alpha_composite(img, glow)
    draw = ImageDraw.Draw(img)

    # Pine forest & castle silhouette along waterline
    tree_specs = [
        (8, 38, 14), (24, 48, 16), (42, 34, 13), (58, 52, 18),
        (78, 30, 12), (96, 26, 11), (160, 28, 11), (178, 34, 13),
        (196, 50, 17), (214, 38, 14), (230, 46, 16), (246, 36, 14),
    ]
    sil_col = (14, 18, 34, 255)
    for tx, th, tw in tree_specs:
        # 3-tier pixel pine tree
        for tier in range(3):
            y_top = waterline - th + tier * (th // 4)
            y_bot = waterline - (2 - tier) * (th // 5)
            w_tier = max(4, int(tw * (0.55 + 0.25 * tier)))
            draw.polygon([(tx, y_top), (tx - w_tier, y_bot), (tx + w_tier, y_bot)], fill=sil_col)
    # Central keep silhouette between the trees
    keep_x0, keep_x1 = 104, 152
    draw.rectangle([keep_x0, waterline - 28, keep_x1, waterline], fill=sil_col)
    for bx in range(keep_x0, keep_x1, 8):
        draw.rectangle([bx, waterline - 34, bx + 4, waterline - 28], fill=sil_col)
    # Warm torch windows in keep
    for wx in (114, 126, 138):
        draw.rectangle([wx, waterline - 20, wx + 3, waterline - 14], fill=(242, 186, 84, 230))
    # Solid ground bank strip
    draw.rectangle([0, waterline - 6, WIDTH, waterline], fill=(10, 14, 28, 255))

    # Mirrored, rippled Kingdom-style water below waterline
    px = img.load()
    water_h = HEIGHT - waterline
    for dy in range(water_h):
        y = waterline + dy
        sy = max(0, waterline - 1 - int(dy / 0.85))
        depth = dy / float(max(1, water_h - 1))
        ripple = int(round(math.sin(dy * 0.65) * (1.2 + 2.5 * depth)))
        tint = (14, 24, 48)
        blend_k = 0.42 + 0.44 * depth
        for x in range(WIDTH):
            sx = min(WIDTH - 1, max(0, x + ripple))
            sr, sg, sb, _ = px[sx, sy]
            r = int(sr + (tint[0] - sr) * blend_k)
            g = int(sg + (tint[1] - sg) * blend_k)
            b = int(sb + (tint[2] - sb) * blend_k)
            # Subtle horizontal water highlight streaks
            if dy % 6 == 2 and (88 <= x <= 168):
                r = min(255, r + 14)
                g = min(255, g + 12)
                b = min(255, b + 8)
            px[x, y] = (r, g, b, 255)

    # Crown emblem (frame 7 of the 16-frame 512x32 strip = gleaming gold crown)
    if crown is not None:
        cw, ch = crown.size
        frame_w = ch if cw >= ch * 2 else cw
        frame_idx = min(7, max(0, cw // frame_w - 1))
        crown_frame = crown.crop((frame_idx * frame_w, 0, (frame_idx + 1) * frame_w, ch))
        bbox = crown_frame.getbbox()
        if bbox:
            crown_frame = crown_frame.crop(bbox)
        scale = 2
        crown_scaled = crown_frame.resize(
            (crown_frame.width * scale, crown_frame.height * scale),
            Image.Resampling.NEAREST if hasattr(Image, "Resampling") else Image.NEAREST,
        )
        cx0 = (WIDTH - crown_scaled.width) // 2
        cy0 = 56
        # Drop shadow for crisp readability
        shadow = Image.new("RGBA", crown_scaled.size, (8, 10, 22, 0))
        shadow.putalpha(crown_scaled.split()[3].point(lambda a: int(a * 0.55)))
        img.alpha_composite(shadow, (cx0 + 2, cy0 + 3))
        img.alpha_composite(crown_scaled, (cx0, cy0))

    # Kingdom: New Lands logo with scroll
    if logo is not None:
        bbox = logo.getbbox()
        if bbox:
            logo = logo.crop(bbox)
        target_w = WIDTH - 26
        scale_f = min(target_w / float(logo.width), 120.0 / float(logo.height))
        nw = max(1, int(round(logo.width * scale_f)))
        nh = max(1, int(round(logo.height * scale_f)))
        resample = Image.Resampling.LANCZOS if hasattr(Image, "Resampling") else Image.LANCZOS
        logo_scaled = logo.resize((nw, nh), resample)
        lx0 = (WIDTH - nw) // 2
        ly0 = 126
        # Soft dark drop shadow
        shadow_layer = Image.new("RGBA", (WIDTH, HEIGHT), (0, 0, 0, 0))
        logo_alpha = logo_scaled.split()[3].point(lambda a: int(a * 0.72))
        dark = Image.new("RGBA", logo_scaled.size, (6, 8, 18, 255))
        dark.putalpha(logo_alpha)
        shadow_layer.paste(dark, (lx0, ly0 + 4))
        shadow_layer = shadow_layer.filter(ImageFilter.GaussianBlur(radius=2.5))
        img = Image.alpha_composite(img, shadow_layer)
        img.alpha_composite(logo_scaled, (lx0, ly0))

    # Crisp royal gold border frame
    draw = ImageDraw.Draw(img)
    draw.rectangle([0, 0, WIDTH - 1, HEIGHT - 1], outline=(10, 12, 24, 255), width=2)
    draw.rectangle([4, 4, WIDTH - 5, HEIGHT - 5], outline=(196, 154, 72, 220), width=1)
    draw.rectangle([6, 6, WIDTH - 7, HEIGHT - 7], outline=(98, 74, 38, 160), width=1)
    # Corner rivets
    for rx, ry in ((5, 5), (WIDTH - 7, 5), (5, HEIGHT - 7), (WIDTH - 7, HEIGHT - 7)):
        draw.rectangle([rx, ry, rx + 1, ry + 1], fill=(242, 206, 114, 255))

    return img


def generate_scraper_art(out_path: Path, extracted_dir: Path = None, pack_path: Path = None) -> bool:
    logo, crown = None, None
    if extracted_dir is not None and extracted_dir.is_dir():
        logo, crown = _load_from_extracted(extracted_dir)
    if logo is None and pack_path is not None and pack_path.is_file():
        p_logo, p_crown = _load_from_pack(pack_path)
        logo = logo or p_logo
        crown = crown or p_crown
    if logo is None:
        return False
    art = compose_box_art(logo, crown)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp = out_path.with_suffix(".png.tmp")
    art.save(tmp, format="PNG", optimize=True)
    os.replace(tmp, out_path)
    return True


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--extracted", type=Path, help="Extracted game data directory")
    ap.add_argument("--pack", type=Path, help="Prepared kingdom.knlpack file")
    ap.add_argument("--out", type=Path, required=True, help="Output PNG path (e.g. Roms/PORTS/Imgs/Kingdom New Lands.png)")
    args = ap.parse_args()
    ok = generate_scraper_art(args.out, args.extracted, args.pack)
    if not ok:
        raise SystemExit("Could not locate logo_with_scroll texture in extracted data or pack.")
    print(f"Generated scraper art: {args.out} ({WIDTH}x{HEIGHT})")


if __name__ == "__main__":
    main()
