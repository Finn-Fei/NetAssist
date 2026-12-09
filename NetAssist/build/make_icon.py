import os
from PIL import Image, ImageFilter

src = "/Users/wangfei/.trae-cn/work/6a7ab57b70257a367705fba0/NetAssist/Assets/AppIcon.jpg"
out_dir = "/Users/wangfei/.trae-cn/work/6a7ab57b70257a367705fba0/NetAssist/Assets"
iconset = os.path.join(out_dir, "AppIcon.iconset")
os.makedirs(iconset, exist_ok=True)

img = Image.open(src).convert("RGB")

# 1) 把接近白色的背景变成透明
pixels = img.load()
w, h = img.size
alpha = Image.new("L", (w, h), 0)
ap = alpha.load()
for y in range(h):
    for x in range(w):
        r, g, b = pixels[x, y]
        if r > 242 and g > 242 and b > 242:
            ap[x, y] = 0
        else:
            ap[x, y] = 255

rgba = img.convert("RGBA")
rgba.putalpha(alpha)
rgba = rgba.filter(ImageFilter.SMOOTH)

# 2) 裁剪到内容边界
bbox = rgba.split()[3].getbbox()
rgba = rgba.crop(bbox)

# 3) 缩放到 1024x1024 的方形画布（保持比例，铺满）
rgba = rgba.resize((1024, 1024), Image.LANCZOS)
master = os.path.join(out_dir, "icon-1024.png")
rgba.save(master)
print("master:", master, rgba.size, "bbox:", bbox)

sizes = {
    "icon_16x16.png": 16,
    "icon_16x16@2x.png": 32,
    "icon_32x32.png": 32,
    "icon_32x32@2x.png": 64,
    "icon_128x128.png": 128,
    "icon_128x128@2x.png": 256,
    "icon_256x256.png": 256,
    "icon_256x256@2x.png": 512,
    "icon_512x512.png": 512,
    "icon_512x512@2x.png": 1024,
}
for name, size in sizes.items():
    rgba.resize((size, size), Image.LANCZOS).save(os.path.join(iconset, name))

print("iconset ready:", iconset)
