#!/bin/bash
# NetAssist 首次打开修复脚本
# 作用：清除 macOS 下载隔离标记（quarantine），让未公证的应用可以正常启动。

APP="/Applications/NetAssist.app"

if [ ! -d "$APP" ]; then
  APP="$(cd "$(dirname "$0")" && pwd)/NetAssist.app"
fi

if [ ! -d "$APP" ]; then
  echo "未找到 NetAssist.app"
  echo "请先把 NetAssist.app 拖拽到「应用程序」文件夹，再运行本脚本。"
  echo
  read -r -p "按回车键关闭..."
  exit 1
fi

echo "正在修复：$APP"
xattr -dr com.apple.quarantine "$APP" 2>/dev/null
codesign --force --sign - "$APP" >/dev/null 2>&1

echo "完成。正在尝试启动 NetAssist ..."
open "$APP"
echo
echo "如果系统仍然提示被阻止，请打开「系统设置 → 隐私与安全性」，"
echo "在页面下方点击「仍要打开」。"
echo
read -r -p "按回车键关闭..."
