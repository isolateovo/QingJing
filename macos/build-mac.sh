#!/bin/bash
# 轻净控制台 · macOS 版构建脚本（需要在装有 Xcode 命令行工具的 macOS 13+ 上运行）
set -euo pipefail
cd "$(dirname "$0")"

if ! command -v swift >/dev/null 2>&1; then
  echo "未找到 swift。请先安装 Xcode 命令行工具：xcode-select --install"
  exit 1
fi

echo "==> 运行单元测试（安全规则 / 确认流程 / 不误删）"
swift test

echo "==> 编译 Release 版本"
swift build -c release

APP="dist/QingJing.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp ".build/release/QingJing" "$APP/Contents/MacOS/QingJing"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>轻净控制台</string>
  <key>CFBundleDisplayName</key><string>轻净控制台</string>
  <key>CFBundleIdentifier</key><string>local.qingjing.console</string>
  <key>CFBundleExecutable</key><string>QingJing</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
</dict>
</plist>
PLIST

# 仅做本机 ad-hoc 签名，便于直接运行；未做公证
codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || true

echo "==> 完成：$APP"
echo "    双击打开，或执行：open \"$APP\""