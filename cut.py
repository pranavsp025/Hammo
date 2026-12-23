"""Cuts the sheets (four 1024px cells each) into square frames with the feet on the bottom edge."""
import os

from PIL import Image, ImageChops, ImageDraw, ImageFilter

SIDE, OUT = 940, 354            # crop in sheet pixels, saved size
CENTRE = 525                    # middle of the body inside a cell
SHEETS = {                      # frames: (sheet, where the feet are in each cell)
    "idle": ("idle.png", (914,) * 4),
    "walk": ("walking.png", (848,) * 4),
    "eat": ("eating.png", (889,) * 4),
    "sleep": ("sleeping.png", (820, 812, 808, 822)),
    "music": ("music.png", (899, 903, 904, 895)),
    "gym": ("gym.png", (872, 886, 874, 874)),
    "play": ("playing.png", (916, 918, 918, 952)),
    "surprise": ("surprise.png", (946,) * 4),
    "cry": ("cry.png", (932, 931, 931, 931)),
    "angry": ("angry.png", (901, 908, 901, 911)),
    "confused": ("confused.png", (904, 904, 904, 942)),
    "jump": ("jump.png", (919, 875, 793, 918)),
    "climb": ("climb.png", (943,) * 4),
}
EDGED = ("sleep", "music", "play", "angry", "confused", "jump")     # dark Zs, puffs and lines around him get a light edge


def edged(cell):
    """A light edge around everything that isn't joined to him, or it can't be seen on a dark wallpaper."""
    alpha = cell.getchannel("A")
    body = alpha.resize((256, 256), Image.BOX).point(lambda a: 255 if a > 20 else 0)
    ImageDraw.floodfill(body, (128, 160), 128)
    body = body.point(lambda a: 255 if a == 128 else 0).filter(ImageFilter.MaxFilter(7)).resize(cell.size)
    loose = ImageChops.subtract(alpha, body)
    light = Image.new("RGBA", cell.size, (255, 248, 235, 0))
    light.putalpha(loose.filter(ImageFilter.MaxFilter(15)).filter(ImageFilter.GaussianBlur(1.5)))
    return Image.alpha_composite(light, cell)

for name, (sheet, feet) in SHEETS.items():
    if not os.path.exists(sheet):       # its frames stay as they are
        continue
    img = Image.open(sheet).convert("RGBA")
    for i in range(4):
        cell = img.crop((i * 1024, 0, (i + 1) * 1024, 1024))
        if i == 3:              # the generator's star next to the last frame is not part of him
            cell.paste((0, 0, 0, 0), (850, 845, 1024, 1024))
        if name == "sleep":     # the soft shadow would hang in the air on top of a window
            low = cell.crop((0, 640, 1024, 1024))
            low.putalpha(low.getchannel("A").point(lambda a: a if a > 150 else 0))
            cell.paste(low, (0, 640))
        if name == "surprise" and i == 2:       # the same goes for the shadow under his jump
            cell.paste((0, 0, 0, 0), (0, 880, 1024, 1024))
        if name in EDGED:
            cell = edged(cell)
        x, y = CENTRE - SIDE // 2, feet[i] + 6 - SIDE
        cell.crop((x, y, x + SIDE, y + SIDE)).resize((OUT, OUT), Image.LANCZOS).save(f"extension/frames/{name}_{i + 1}.png", optimize=True)
