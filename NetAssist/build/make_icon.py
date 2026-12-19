#!/usr/bin/env python3
"""从 build/AppIcon-source.jpg 生成 macOS 图标资产。

产物：
  Assets/icon-1024.png      1024x1024 主图（与 icns 1024 层一致，仓库跟踪，
                            同时作为 Avalonia 窗口图标）
  build/AppIcon.icns        打包脚本使用的多尺寸图标（仓库跟踪）

为什么需要标准网格遮罩：
  macOS 26+ 的图标服务会校验 app 图标的轮廓。自己用普通圆角矩形（圆形曲率）
  烘焙的 alpha 轮廓会被判定为「非标准图标」，系统在 NSWorkspace/启动台中给它
  垫一层通用浅灰托盘并缩小；而按苹果图标网格（1024 画布中 824 见方、边距 100、
  NSBezierPath 连续曲率圆角，与系统自带/主流第三方图标轮廓一致）烘焙的图标会被
  原样接受。烘焙圆角同时兼容不会自动遮罩的 macOS 11–15（LSMinimumSystemVersion
  为 11.0）。

做法：
  1. 严格蓝色阈值找到源图中蓝色卡片的包围盒；
  2. 边缘内缩 2px 避开 JPEG 白边，居中方裁；
  3. 用一段 Swift 调 AppKit 生成 1024 连续曲率网格遮罩；
  4. 每个 iconset 尺寸独立从方图缩放 RGB、从 1024 遮罩缩放 alpha，
     避免 RGBA 整体缩放产生的颜色渗边；
  5. iconutil 合成 icns。

依赖：Pillow（python3 -m pip install pillow）、Xcode/命令行工具提供的 swift
与 iconutil（仅 macOS）。
"""

import os
import shutil
import subprocess
import sys
import tempfile

from PIL import Image, ImageChops

BUILD_DIR = os.path.dirname(os.path.abspath(__file__))
PROJECT_DIR = os.path.dirname(BUILD_DIR)
SOURCE = os.path.join(BUILD_DIR, "AppIcon-source.jpg")
MASTER_PNG = os.path.join(PROJECT_DIR, "Assets", "icon-1024.png")
OUT_ICNS = os.path.join(BUILD_DIR, "AppIcon.icns")

# macOS 图标网格：1024 画布中图形占 824（边距 100），连续曲率圆角半径 185。
CANVAS = 1024
GRID_SIDE = 824
GRID_MARGIN = (CANVAS - GRID_SIDE) // 2
CORNER_RADIUS = 185

# 输出文件名 -> 像素边长，命名遵循 iconutil iconset 约定。
ICON_SIZES = {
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

# 从源图蓝色包围盒边缘内缩的源像素数：避开 JPEG 在蓝/白边界上的亮色渗色。
EDGE_INSET = 2

MASK_SWIFT = r"""
import AppKit
let path = CommandLine.arguments[1]
let size = 1024
let image = NSImage(size: NSSize(width: size, height: size))
image.lockFocus()
NSColor.black.setFill()
NSRect(x: 0, y: 0, width: size, height: size).fill()
let rect = NSRect(x: %(margin)d, y: %(margin)d, width: %(side)d, height: %(side)d)
NSColor.white.setFill()
NSBezierPath(roundedRect: rect, xRadius: %(radius)d, yRadius: %(radius)d).fill()
image.unlockFocus()
guard let tiff = image.tiffRepresentation,
      let rep = NSBitmapImageRep(data: tiff),
      let png = rep.representation(using: .png, properties: [:]) else {
    FileHandle.standardError.write("mask encode failed\n".data(using: .utf8)!)
    exit(1)
}
try png.write(to: URL(fileURLWithPath: path))
""" % {"margin": GRID_MARGIN, "side": GRID_SIDE, "radius": CORNER_RADIUS}


def blue_card_box(image: Image.Image):
    """严格蓝色掩码（蓝通道够高且明显强于红通道），返回卡片包围盒（含端点）。"""
    r, _g, b = image.convert("RGB").split()
    b_high = b.point(lambda v: 255 if v > 80 else 0)
    blue_strong = ImageChops.subtract(b, r).point(lambda v: 255 if v > 40 else 0)
    mask = ImageChops.multiply(b_high, blue_strong)
    bbox = mask.getbbox()
    if bbox is None:
        return None
    x0, y0, x1_exclusive, y1_exclusive = bbox
    return x0, y0, x1_exclusive - 1, y1_exclusive - 1


def square_card(image: Image.Image, box) -> Image.Image:
    """内缩避边后居中方裁，返回高分辨率正方形 RGB 卡片。"""
    x0, y0, x1, y1 = box
    crop = image.convert("RGB").crop(
        (x0 + EDGE_INSET, y0 + EDGE_INSET, x1 + 1 - EDGE_INSET, y1 + 1 - EDGE_INSET)
    )
    w, h = crop.size
    side = min(w, h)
    return crop.crop(
        ((w - side) // 2, (h - side) // 2, (w + side) // 2, (h + side) // 2)
    )


def build_rgb_master(card_square: Image.Image) -> Image.Image:
    """1024 不透明 RGB：824 正文居中，外围用放大的同一方图铺满。

    外围只用于遮罩抗锯齿像素的取色（卡片边缘的蓝色），避免透明黑底在缩小
    合成时产生黑边；正常不透明区域全部来自居中的 824 正文。
    """
    full = card_square.resize((CANVAS, CANVAS), Image.LANCZOS)
    content = card_square.resize((GRID_SIDE, GRID_SIDE), Image.LANCZOS)
    full.paste(content, (GRID_MARGIN, GRID_MARGIN))
    return full


def render_size(rgb_master: Image.Image, mask: Image.Image, size: int) -> Image.Image:
    """RGB 与遮罩分别缩放到 size 后合成；遮罩用 BOX 面积采样避免振铃杂边。"""
    rgb = rgb_master.resize((size, size), Image.LANCZOS).convert("RGBA")
    if size == CANVAS:
        alpha = mask
    else:
        alpha = mask.resize((size, size), Image.BOX)
    rgb.putalpha(alpha)
    return rgb


def make_mask() -> Image.Image:
    """调 AppKit 生成 1024 连续曲率圆角遮罩（黑底白形）。"""
    if shutil.which("swift") is None:
        print("错误：未找到 swift（需要 Xcode 或命令行工具）", file=sys.stderr)
        raise SystemExit(1)
    with tempfile.TemporaryDirectory(prefix="icon-mask-") as tmp:
        swift_path = os.path.join(tmp, "mask.swift")
        mask_path = os.path.join(tmp, "mask.png")
        with open(swift_path, "w", encoding="utf-8") as f:
            f.write(MASK_SWIFT)
        subprocess.run(["swift", swift_path, mask_path], check=True)
        return Image.open(mask_path).convert("L")


def main() -> int:
    if not os.path.exists(SOURCE):
        print(f"错误：找不到源图 {SOURCE}", file=sys.stderr)
        return 1
    if shutil.which("iconutil") is None:
        print("错误：未找到 macOS iconutil（需要在 macOS 上运行）", file=sys.stderr)
        return 1

    source = Image.open(SOURCE)
    box = blue_card_box(source)
    if box is None:
        print("错误：源图中未检测到蓝色卡片", file=sys.stderr)
        return 1
    print(f"蓝色卡片包围盒（含端点）：{box}")

    card_square = square_card(source, box)
    mask = make_mask()
    rgb_master = build_rgb_master(card_square)

    master = render_size(rgb_master, mask, CANVAS)
    os.makedirs(os.path.dirname(MASTER_PNG), exist_ok=True)
    master.save(MASTER_PNG)
    print(f"已写出主图 {MASTER_PNG}")

    with tempfile.TemporaryDirectory(prefix="AppIcon-", suffix=".iconset") as iconset:
        for name, size in ICON_SIZES.items():
            render_size(rgb_master, mask, size).save(os.path.join(iconset, name))
        subprocess.run(
            ["iconutil", "-c", "icns", iconset, "-o", OUT_ICNS],
            check=True,
        )
    print(f"已写出图标 {OUT_ICNS}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
