"""Build the GoldIsComing M2-v3B sprites, Windows icon and two-tone review sheet.

Run: python tools/process_assets.py
Dependencies: Python 3.10+, Pillow 10.1+ and NumPy.
Input: the 15 same-named model PNGs in raw_assets/. The raw files are read-only.
Reported bounding boxes use Pillow's (left, top, right, bottom) convention;
right and bottom are exclusive. A bottom of 248 leaves rows 248–255 transparent.
"""

from bisect import bisect_right
from collections import deque
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageEnhance, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[1]
RAW = ROOT / "raw_assets"
ASSETS = ROOT / "assets"
SPRITES = ASSETS / "sprites"
REVIEW = ROOT / "qa" / "m2_assets_review.png"
STYLE_PREVIEW = REVIEW.parent / "v3_style_preview"
INGOTS = tuple(f"ingot_{i:02d}" for i in range(1, 5))
INGOT_BASE_WIDTH = 97
INGOT_MAX_SPAN = 99
INGOT_BASELINE = 122
INGOT_AREA_TOLERANCE = 0.03
COINS = tuple(f"coin_{i:02d}" for i in range(1, 5))
POSES = ("idle", "wave", "panic")
LOCKED = ("cat_idle", "god_idle", "ingot_01")
GROUPS = {"cat": 215, "god": 220}
BASELINE = 248
HANG_POINT = 2
ICON_SIZES = (16, 24, 32, 48, 64, 128, 256)
RESAMPLE = Image.Resampling.LANCZOS


def clean_alpha(image):
    rgba = np.array(image, dtype=np.uint8)
    alpha = rgba[:, :, 3]
    alpha[alpha < 24] = 0
    alpha[alpha > 235] = 255
    rgba[alpha == 0] = 0
    return Image.fromarray(rgba)


def ink_box(image):
    box = image.getchannel("A").getbbox()
    if box is None:
        raise ValueError("No opaque subject after keying")
    return box


def exterior_key(hard_key):
    """Fill from a padded exterior so each edge of the source seeds the flood."""
    padded = np.pad(hard_key, 1, constant_values=True)
    # Flood entire horizontal spans instead of queueing individual pixels.
    runs = [np.flatnonzero(np.diff(row)).tolist()
            for row in np.pad(padded, ((0, 0), (1, 1)))]
    starts = [indices[::2] for indices in runs]
    ends = [indices[1::2] for indices in runs]
    reached = [set() for _ in runs]
    output = np.zeros_like(padded)
    queue = deque([(0, 0)])
    reached[0].add(0)
    while queue:
        y, i = queue.popleft()
        left, right = starts[y][i], ends[y][i]
        output[y, left:right] = True
        for neighbor in (y - 1, y + 1):
            if 0 <= neighbor < len(runs):
                j = bisect_right(ends[neighbor], left)
                while j < len(starts[neighbor]) and starts[neighbor][j] < right:
                    if j not in reached[neighbor]:
                        reached[neighbor].add(j)
                        queue.append((neighbor, j))
                    j += 1
    return output[1:-1, 1:-1]


def local_color(rgb, core, radius):
    """Compute edge-local foreground colors by normalized convolution."""
    weight = np.asarray(
        Image.fromarray(core.astype(np.uint8) * 255).filter(ImageFilter.BoxBlur(radius)),
        dtype=np.float32,
    )
    values = np.asarray(
        Image.fromarray(np.where(core[:, :, None], rgb, 0).astype(np.uint8)).filter(
            ImageFilter.BoxBlur(radius)
        ),
        dtype=np.float32,
    )
    return values * (255.0 / np.maximum(weight, 1.0))[:, :, None], weight


def key_subject(path):
    with Image.open(path) as source:
        image = source.convert("RGBA")
    if image.getchannel("A").getextrema()[0] == 0:
        return clean_alpha(image)

    rgb = np.asarray(image.convert("RGB"), dtype=np.float32)
    samples = np.concatenate((rgb[0], rgb[-1], rgb[:, 0], rgb[:, -1]))
    key = np.median(samples, axis=0)
    # Recognize a green or magenta screen from its opposite color channel.
    green_screen = key[1] > max(key[0], key[2])
    if green_screen:
        chroma = rgb[:, :, 1] - np.maximum(rgb[:, :, 0], rgb[:, :, 2])
        key_chroma = key[1] - max(key[0], key[2])
    else:
        chroma = np.minimum(rgb[:, :, 0], rgb[:, :, 2]) - rgb[:, :, 1]
        key_chroma = min(key[0], key[2]) - key[1]
    if key_chroma < 105:
        raise ValueError(f"{path.name}: expected a green or magenta chroma screen, saw {key}")

    solid_key = chroma >= 0.66 * key_chroma
    # Accept slightly softer exterior greens only if the flood reaches them.
    outer = exterior_key(chroma >= 0.60 * key_chroma)
    # Interior screen components are genuine apertures in coins and the lantern ring.
    holes = solid_key & ~outer
    background = outer | holes
    edge_band = np.asarray(
        Image.fromarray(background.astype(np.uint8) * 255).filter(ImageFilter.MaxFilter(9))
    ) > 0
    core = ~background & (chroma < 0.035 * key_chroma)
    near, weight = local_color(rgb, core, 5)
    farther, wide_weight = local_color(rgb, core, 12)
    near = np.where((weight >= 10)[:, :, None], near, farther).clip(0, 255)
    near_valid = (weight >= 10) | (wide_weight >= 7)
    if green_screen:
        near_chroma = near[:, :, 1] - np.maximum(near[:, :, 0], near[:, :, 2])
    else:
        near_chroma = np.minimum(near[:, :, 0], near[:, :, 2]) - near[:, :, 1]
    coverage = (key_chroma - chroma) / np.maximum(key_chroma - near_chroma, 1.0)
    alpha = np.ones(chroma.shape, dtype=np.float32)
    edge = edge_band & ~background & (chroma > 0.018 * key_chroma)
    estimated = np.where(near_valid, coverage, 1 - chroma / key_chroma)
    alpha[edge] = np.clip(estimated[edge], 0.0, 1.0)
    alpha[background] = 0.0

    rgb_out = rgb.copy()
    touched = edge & near_valid
    a = np.maximum(alpha[touched, None], 0.06)
    unmixed = (rgb[touched] - (1.0 - a) * key) / a
    # Use the nearby foreground to suppress chroma spill and color overshoot.
    local = near[touched]
    rgb_out[touched] = np.clip(unmixed, local - 42.0, local + 42.0)
    if green_screen:
        limit = np.maximum(rgb_out[:, :, 0], rgb_out[:, :, 2]) + 5.0
        rgb_out[:, :, 1] = np.where(edge, np.minimum(rgb_out[:, :, 1], limit), rgb_out[:, :, 1])
    else:
        limit = rgb_out[:, :, 1] + 5.0
        min_rb = np.minimum(rgb_out[:, :, 0], rgb_out[:, :, 2])
        spill = np.where(edge, np.maximum(0.0, min_rb - limit), 0.0)
        rgb_out[:, :, 0] -= spill
        rgb_out[:, :, 2] -= spill

    rgba = np.dstack((rgb_out, alpha * 255.0)).clip(0, 255).round().astype(np.uint8)
    return clean_alpha(Image.fromarray(rgba))


def normalize_ink(image):
    """Match the approved warm ink without recoloring the neutral black eyes."""
    rgba = np.array(image)
    red, green, blue, alpha = rgba.astype(np.float32).transpose(2, 0, 1)
    ink = (red > 47) & (red <= 108) & (green < 57) & (blue < 50)
    ink &= (red - green > 18) & (alpha > 0)
    variation = np.clip((red[ink] - 80) * 0.18, -5, 5)[:, None]
    rgba[ink, :3] = np.clip(np.array([58, 38, 30]) + variation, 0, 255).round()
    return Image.fromarray(rgba)


def caishen_proportion(image, face_top, face_bottom):
    """Match the approved hat, face and robe proportions using source landmarks."""
    x0, y0, x1, y1 = ink_box(image)
    width, height = x1 - x0, y1 - y0
    source_y = (y0, face_top, face_bottom, y1)
    hat = round(height * 0.123)
    face_height = round(height * 0.61)
    heights = (hat, face_height, height - hat - face_height)
    result = Image.new("RGBA", (width, height))
    y = 0
    for index, target in enumerate(heights):
        band = image.crop((x0, source_y[index], x1, source_y[index + 1]))
        result.paste(band.resize((width, target), RESAMPLE), (0, y))
        y += target
    return clean_alpha(result)


def uniform_trim(image, target, measure):
    """Resize uniformly to a measured ink span, compensating for trimmed fringe pixels."""
    original = image.crop(ink_box(image))
    w, h = original.size
    span = {"width": w, "height": h, "longest": max(w, h)}[measure]
    requested = target
    for _ in range(6):
        scale = requested / span
        resized = clean_alpha(original.resize(
            (max(1, round(w * scale)), max(1, round(h * scale))), RESAMPLE
        ))
        left, top, right, bottom = ink_box(resized)
        actual_w, actual_h = right - left, bottom - top
        actual = {"width": actual_w, "height": actual_h,
                  "longest": max(actual_w, actual_h)}[measure]
        if actual == target:
            return resized.crop((left, top, right, bottom))
        requested += target - actual
    raise ValueError(f"Could not match {measure} to {target} pixels")


def place(image, size, left, top):
    w, h = image.size
    if left < 0 or top < 0 or left + w > size or top + h > size:
        raise ValueError(f"Subject would clip a {size}px sprite: {left}, {top}, {w}, {h}")
    sprite = Image.new("RGBA", (size, size))
    sprite.alpha_composite(image, (left, top))
    return sprite


def centered(image, size, top=None):
    w, h = image.size
    return place(image, size, (size - w) // 2, (size - h) // 2 if top is None else top)


def projected_area(image):
    """Approximate the number of solid pixels covered by a translucent silhouette."""
    return float(np.asarray(image.getchannel("A")).sum()) / 255.0


def fit_ingots(extracted):
    """Preserve the approved front size and match projected area on later views."""
    front_name = INGOTS[0]
    front = uniform_trim(extracted[front_name], INGOT_BASE_WIDTH, "width")
    goal = projected_area(front)
    sprites = {front_name: centered(front, 128, INGOT_BASELINE - front.height)}
    for name in INGOTS[1:]:
        source = extracted[name]
        capped = uniform_trim(source, INGOT_MAX_SPAN, "longest")
        estimate = min(INGOT_MAX_SPAN, round(INGOT_MAX_SPAN * (goal / projected_area(capped)) ** 0.5))
        candidates = (
            uniform_trim(source, span, "longest")
            for span in range(estimate - 2, min(INGOT_MAX_SPAN, estimate + 2) + 1)
        )
        fitted = min(candidates, key=lambda image: abs(projected_area(image) - goal))
        sprites[name] = centered(fitted, 128, INGOT_BASELINE - fitted.height)
    areas = {name: projected_area(image) for name, image in sprites.items()}
    if max(areas.values()) / min(areas.values()) - 1 > INGOT_AREA_TOLERANCE:
        raise ValueError(f"Ingot silhouette areas differ by over 3%: {areas}")
    return sprites

def body_center(cutout):
    """Use the planted lower body, away from the animated arms, to register x."""
    alpha = np.asarray(cutout.getchannel("A"))
    h = cutout.height
    centers = []
    for row in alpha[round(0.86 * h):round(0.97 * h)]:
        feet = np.flatnonzero(row > 180)
        if feet.size:
            centers.append((feet[0] + feet[-1] + 1) / 2.0)
    if not centers:
        raise ValueError("Could not detect a planted lower body")
    return float(np.median(centers))


def align_group(poses, height):
    """Keep the approved idle framing and place every stance using its lower-body anchor."""
    cutouts = {name: uniform_trim(image, height, "height") for name, image in poses.items()}
    idle_name = next(iter(cutouts))
    idle = cutouts[idle_name]
    idle_left = (256 - idle.width) // 2
    planted_center = idle_left + body_center(idle)
    offsets = {name: round(planted_center - body_center(cutout))
               for name, cutout in cutouts.items()}
    union_left = min(offsets.values())
    union_right = max(offsets[name] + cutout.width for name, cutout in cutouts.items())
    if union_left < 0 or union_right > 256:
        raise ValueError(f"Registered pose union would clip its 256px canvas: {union_left}, {union_right}")
    return {name: place(cutout, 256, offsets[name], BASELINE - height)
            for name, cutout in cutouts.items()}


def make_icon(cat):
    """Center-crop the selected cat_idle sprite silhouette and enhance for small icons."""
    crop = cat.crop(ink_box(cat))
    rgb = ImageEnhance.Contrast(crop.convert("RGB")).enhance(1.04)
    rgb = ImageEnhance.Sharpness(rgb).enhance(1.24)
    rgb.putalpha(crop.getchannel("A"))
    icon = centered(uniform_trim(rgb, 240, "longest"), 256)
    path = ASSETS / "app.ico"
    icon.save(path, format="ICO", sizes=[(n, n) for n in ICON_SIZES])
    with Image.open(path) as decoded:
        expected = {(n, n) for n in ICON_SIZES}
        if decoded.ico.sizes() != expected:
            raise ValueError(f"ICO frames: {decoded.ico.sizes()}, expected {expected}")
        for size in expected:
            frame = decoded.ico.getimage(size).convert("RGBA")
            if frame.size != size or frame.getchannel("A").getextrema()[0] != 0:
                raise ValueError(f"Bad ICO frame: {size}")
        return decoded.ico.getimage((128, 128)).convert("RGBA")


def font(name, size):
    try:
        return ImageFont.truetype(name, size)
    except OSError:
        return ImageFont.load_default(size=size)


def make_review(sprites, icon):
    groups = [
        ("YUANBAO", INGOTS, 128),
        ("CASH COINS", COINS, 96),
        ("LUCKY CAT y=248  /  PALACE LANTERN y=2", ("cat_idle", "cat_wave", "cat_panic", "lantern"), 256),
        ("CAISHEN y=248  /  WINDOWS ICON", ("god_idle", "god_wave", "god_panic", "app.ico"), 256),
    ]
    columns, cell, inset, gap = 4, 270, 25, 12
    panel_w = columns * cell + inset * 2
    panel_h = 114 + sum(height + 94 for _, _, height in groups) + 18
    sheet = Image.new("RGBA", (2 * panel_w + gap, panel_h), "#62738B")
    palettes = [
        ("#12213A", "#F6F8FC", "#C7D4E9", "#526684", "DARK DESKTOP"),
        ("#F3F5F8", "#162744", "#3B4E67", "#BAC7D8", "LIGHT DESKTOP"),
    ]
    title = font("segoeuib.ttf", 32)
    label = font("segoeuib.ttf", 18)
    subtitle = font("segoeui.ttf", 18)
    mono = font("consola.ttf", 16)

    for index, (background, foreground, secondary, rule, label_text) in enumerate(palettes):
        panel = Image.new("RGBA", (panel_w, panel_h), background)
        draw = ImageDraw.Draw(panel)
        draw.text((inset, 26), "GoldIsComing  /  M2-v3B Asset Review", font=title, fill=foreground)
        draw.text((inset, 69), f"{label_text}  {background}    Native PNG size  |  Alpha bbox L,T,R,B exclusive",
                  font=subtitle, fill=secondary)
        y = 110
        for heading, names, row_height in groups:
            draw.line((inset, y, panel_w - inset, y), fill=rule, width=1)
            draw.text((inset, y + 7), heading, font=label, fill=secondary)
            image_y = y + 32
            for column, name in enumerate(names):
                image = icon if name == "app.ico" else sprites[name]
                x = inset + cell * column + cell // 2
                asset_y = image_y + (row_height - image.height) // 2
                panel.alpha_composite(image, (x - image.width // 2, asset_y))
                caption = name if name == "app.ico" else f"{name}.png"
                draw.text((x, y + row_height + 42), caption, font=label, fill=foreground, anchor="mt")
                box = ",".join(str(v) for v in ink_box(image))
                details = f"{image.width}x{image.height}  ({box})"
                draw.text((x, y + row_height + 65), details, font=mono, fill=secondary, anchor="mt")
            y += row_height + 94
        sheet.alpha_composite(panel, (index * (panel_w + gap), 0))
    REVIEW.parent.mkdir(parents=True, exist_ok=True)
    sheet.convert("RGB").save(REVIEW, optimize=True)


def verify_sprite(path):
    with Image.open(path) as image:
        if image.mode != "RGBA" or image.getchannel("A").getextrema() != (0, 255):
            raise ValueError(f"{path.name}: invalid RGBA or alpha range")
        box = ink_box(image)
        channels = np.asarray(image)
        alpha = channels[:, :, 3]
        if np.any(channels[alpha == 0]) or np.any((alpha > 0) & (alpha < 24)) or np.any(
            (alpha > 235) & (alpha < 255)
        ):
            raise ValueError(f"{path.name}: unclean alpha or transparent RGB")
        print(f"{path.name:15} {image.width:3}x{image.height:<3}  Alpha bbox {box}")
        return box


def build_sprites(raw=RAW):
    expected = (*INGOTS, *COINS, *(f"{group}_{pose}" for group in GROUPS for pose in POSES), "lantern")
    missing = [f"{name}.png" for name in expected if not (raw / f"{name}.png").is_file()]
    if missing:
        raise FileNotFoundError(f"Missing model source PNGs in {raw}: {', '.join(missing)}")
    extracted = {name: normalize_ink(key_subject(raw / f"{name}.png")) for name in expected}
    # Lower central hatband and visible chin in the source renders.
    god_landmarks = {"god_idle": (248, 850), "god_wave": (248, 850), "god_panic": (248, 850)}
    for name, (face_top, face_bottom) in god_landmarks.items():
        extracted[name] = caishen_proportion(extracted[name], face_top, face_bottom)

    sprites = fit_ingots(extracted)
    for name in COINS:
        sprites[name] = centered(uniform_trim(extracted[name], 75, "longest"), 96)
    for group, target in GROUPS.items():
        sprites.update(align_group({f"{group}_{pose}": extracted[f"{group}_{pose}"]
                                    for pose in POSES}, target))
    sprites["lantern"] = centered(uniform_trim(extracted["lantern"], 52, "height"), 64, HANG_POINT)
    return sprites


def verify_style_lock(sprites):
    for name in LOCKED:
        with Image.open(STYLE_PREVIEW / f"{name}.png") as approved:
            if (sprites[name].size, sprites[name].tobytes()) != (approved.size, approved.tobytes()):
                raise ValueError(f"{name} diverged from the approved M2-v3A sprite")


def main():
    sprites = build_sprites()
    verify_style_lock(sprites)
    SPRITES.mkdir(parents=True, exist_ok=True)
    bounds = {}
    for name, sprite in sprites.items():
        destination = SPRITES / f"{name}.png"
        sprite.save(destination, optimize=True)
        bounds[name] = verify_sprite(destination)
    for group in GROUPS:
        group_bounds = [bounds[f"{group}_{pose}"] for pose in POSES]
        if any(box[3] != BASELINE for box in group_bounds) or len({
            box[3] - box[1] for box in group_bounds
        }) != 1:
            raise ValueError(f"{group}: inconsistent sole alignment {group_bounds}")
    if any(bounds[name][3] != INGOT_BASELINE for name in INGOTS):
        raise ValueError("An ingot did not align to its base")
    if bounds["lantern"][1] != HANG_POINT:
        raise ValueError("Lantern hang point did not survive processing")
    print("Ingot covered areas (px^2): " + ", ".join(
        f"{name}={projected_area(sprites[name]):.1f}" for name in INGOTS
    ))
    icon = make_icon(sprites["cat_idle"])
    make_review(sprites, icon)
    print(f"app.ico sizes: {', '.join(map(str, ICON_SIZES))}")
    print(REVIEW)


if __name__ == "__main__":
    main()
