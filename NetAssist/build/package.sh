#!/bin/bash
# 一键构建 macOS ARM64 应用包与 DMG（可重复执行）
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_NAME="NetAssist"
PROJECT="$ROOT/NetAssist.csproj"
TFM="net8.0"

# 版本单一来源：csproj 的 <Version>。改版本只改 csproj 一处。
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT" | head -1)"
if [ -z "$VERSION" ]; then
  echo "错误：无法从 $PROJECT 提取 <Version>" >&2
  exit 1
fi

# SDK 探测：优先用户目录安装的 .NET 8（不动系统 SDK），回退系统 dotnet
DOTNET="dotnet"
if [ -x "$HOME/.dotnet/dotnet" ]; then
  DOTNET="$HOME/.dotnet/dotnet"
fi
export PATH="$(dirname "$DOTNET"):$PATH"

BUNDLE="$ROOT/build/$APP_NAME.app"
PUBLISH_DIR="$ROOT/bin/Release/$TFM/osx-arm64/publish"
DMG="$ROOT/build/${APP_NAME}-${VERSION}-arm64.dmg"

echo "==> 0/7 环境检查（SDK: $("$DOTNET" --version | cut -d' ' -f1)，版本: ${VERSION}）"

echo "==> 1/7 发布 (osx-arm64, self-contained, 保留原生库)"
rm -rf "$PUBLISH_DIR"
"$DOTNET" publish "$PROJECT" \
  -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=false

echo "==> 2/7 组装 .app（Info.plist 版本由 csproj 单一来源注入）"
rm -rf "$BUNDLE"
mkdir -p "$BUNDLE/Contents/MacOS" "$BUNDLE/Contents/Resources"
cp -R "$PUBLISH_DIR/." "$BUNDLE/Contents/MacOS/"
sed "s/__VERSION__/$VERSION/g" "$ROOT/build/Info.plist" > "$BUNDLE/Contents/Info.plist"
cp "$ROOT/build/AppIcon.icns" "$BUNDLE/Contents/Resources/AppIcon.icns"
chmod +x "$BUNDLE/Contents/MacOS/$APP_NAME"

echo "==> 3/7 校验关键原生库是否齐全"
for lib in libSystem.IO.Ports.Native.dylib libAvaloniaNative.dylib libSkiaSharp.dylib libHarfBuzzSharp.dylib; do
  if [ ! -f "$BUNDLE/Contents/MacOS/$lib" ]; then
    echo "错误：缺少原生库 $lib" >&2
    exit 1
  fi
done
echo "    原生库齐全"

echo "==> 4/7 Ad-hoc 签名（--deep 单次签名，先归一权限）"
# .NET publish 产物偶有个别托管 dll 带可执行位（如 System.Net.WebSockets.Client.dll），
# codesign 会把"带执行位的非 Mach-O 文件"当成代码对象要求签名，导致 bundle 校验失败。
# 统一归一权限：普通文件 644，主可执行与 Mach-O 原生库 755。
find "$BUNDLE/Contents/MacOS" -type f -exec chmod 644 {} +
find "$BUNDLE/Contents/MacOS" -maxdepth 1 -type f \( -name "*.dylib" -o -name "*.so" \) -exec chmod 755 {} +
chmod 755 "$BUNDLE/Contents/MacOS/$APP_NAME"

# 注意：不要先对单个文件（尤其主可执行）预签名——那会让 codesign 提前登记 bundle 签名
# 一致性状态，--deep 重签后 verify 仍失败（实测出现 "code object is not signed at all"）。
# 单次 --deep 签名在当前 macOS 上是 Ad-hoc 分发下唯一稳定通过的路径。
codesign --force --deep --sign - --timestamp=none "$BUNDLE"
codesign --verify --verbose=2 "$BUNDLE"

echo "==> 5/7 组装 DMG 暂存目录"
STAGE="$ROOT/build/dmg_stage"
RW_DMG="$ROOT/build/.${APP_NAME}-rw.dmg"
rm -rf "$STAGE" "$RW_DMG" "$DMG"
mkdir -p "$STAGE"
cp -R "$BUNDLE" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
cp "$ROOT/build/dmg-assets/安装说明.txt" "$STAGE/"
cp "$ROOT/build/dmg-assets/首次打开修复.command" "$STAGE/"
chmod +x "$STAGE/首次打开修复.command"

echo "==> 6/7 写入卷宗图标并压缩为 UDZO"
# 可分发的卷宗图标：根目录放 .VolumeIcon.icns，并给卷宗根加 Finder 自定义图标位。
# 先做 UDRW 可写镜像，挂载后在卷宗根设置，再转换为只读压缩镜像（直接对 srcfolder
# 所在目录 SetFile 不会作用到 hdiutil 新建的卷宗根）。
hdiutil create -volname "$APP_NAME" -fs HFS+ -srcfolder "$STAGE" -ov -format UDRW "$RW_DMG" >/dev/null
hdiutil detach "/Volumes/$APP_NAME" >/dev/null 2>&1 || true
ATTACH_LINE="$(hdiutil attach "$RW_DMG" -readwrite -noverify -noautoopen | grep -F "/Volumes/$APP_NAME" | tail -1)"
MOUNT_POINT="${ATTACH_LINE##*$'\t'}"
if [ -z "$MOUNT_POINT" ] || [ ! -d "$MOUNT_POINT" ]; then
  echo "错误：无法挂载可写 DMG 以设置卷宗图标" >&2
  exit 1
fi
cp "$ROOT/build/AppIcon.icns" "$MOUNT_POINT/.VolumeIcon.icns"
SetFile -c icnC "$MOUNT_POINT/.VolumeIcon.icns"
SetFile -a C "$MOUNT_POINT"
hdiutil detach "$MOUNT_POINT" >/dev/null
hdiutil convert "$RW_DMG" -format UDZO -imagekey zlib-level=9 -o "$DMG" >/dev/null
rm -f "$RW_DMG"
rm -rf "$STAGE"

echo "==> 7/7 校验安装包并设置本机文件图标"
hdiutil verify "$DMG" >/dev/null
# DMG「文件本身」的自定义图标只能写在本机文件的扩展属性/资源叉中，不随镜像分发；
# 下载者看到的安装包文件仍为系统磁盘映像图标，挂载后的卷宗图标才是随包分发的品牌图标。
SWIFT_TMP="$(mktemp /tmp/set_dmg_icon.XXXXXX.swift)"
cat > "$SWIFT_TMP" <<'SWIFT'
import AppKit
let a = CommandLine.arguments
guard a.count == 3, let image = NSImage(contentsOfFile: a[2]) else {
    print("    提示：无法读取图标，跳过本机 DMG 文件图标")
    exit(0)
}
print(NSWorkspace.shared.setIcon(image, forFile: a[1], options: [])
    ? "    本机 DMG 文件图标已设置（不随文件分发）"
    : "    提示：DMG 文件图标设置失败，不影响卷宗图标")
SWIFT
swift "$SWIFT_TMP" "$DMG" "$ROOT/build/AppIcon.icns" 2>/dev/null || echo "    提示：swift 不可用，跳过本机 DMG 文件图标"
rm -f "$SWIFT_TMP"
echo "    产物: $DMG"
ls -lh "$DMG" | awk '{print "    大小: "$5}'
echo "完成"
