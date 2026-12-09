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

echo "==> 0/6 环境检查（SDK: $("$DOTNET" --version | cut -d' ' -f1)，版本: ${VERSION}）"

echo "==> 1/6 发布 (osx-arm64, self-contained, 保留原生库)"
rm -rf "$PUBLISH_DIR"
"$DOTNET" publish "$PROJECT" \
  -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=false

echo "==> 2/6 组装 .app（Info.plist 版本由 csproj 单一来源注入）"
rm -rf "$BUNDLE"
mkdir -p "$BUNDLE/Contents/MacOS" "$BUNDLE/Contents/Resources"
cp -R "$PUBLISH_DIR/." "$BUNDLE/Contents/MacOS/"
sed "s/__VERSION__/$VERSION/g" "$ROOT/build/Info.plist" > "$BUNDLE/Contents/Info.plist"
cp "$ROOT/build/AppIcon.icns" "$BUNDLE/Contents/Resources/AppIcon.icns"
chmod +x "$BUNDLE/Contents/MacOS/$APP_NAME"

echo "==> 3/6 校验关键原生库是否齐全"
for lib in libSystem.IO.Ports.Native.dylib libAvaloniaNative.dylib libSkiaSharp.dylib libHarfBuzzSharp.dylib; do
  if [ ! -f "$BUNDLE/Contents/MacOS/$lib" ]; then
    echo "错误：缺少原生库 $lib" >&2
    exit 1
  fi
done
echo "    原生库齐全"

echo "==> 4/6 Ad-hoc 签名（--deep 单次签名，先归一权限）"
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

echo "==> 5/6 打包 DMG"
rm -rf "$ROOT/build/dmg_stage" "$DMG"
mkdir -p "$ROOT/build/dmg_stage"
cp -R "$BUNDLE" "$ROOT/build/dmg_stage/"
ln -s /Applications "$ROOT/build/dmg_stage/Applications"
cp "$ROOT/build/dmg-assets/安装说明.txt" "$ROOT/build/dmg_stage/"
cp "$ROOT/build/dmg-assets/首次打开修复.command" "$ROOT/build/dmg_stage/"
chmod +x "$ROOT/build/dmg_stage/首次打开修复.command"
hdiutil create -volname "$APP_NAME" -srcfolder "$ROOT/build/dmg_stage" -ov -format UDZO "$DMG" >/dev/null
rm -rf "$ROOT/build/dmg_stage"

echo "==> 6/6 校验安装包完整性"
hdiutil verify "$DMG" >/dev/null
echo "    产物: $DMG"
ls -lh "$DMG" | awk '{print "    大小: "$5}'
echo "完成"
