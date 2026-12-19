#!/usr/bin/env bash
# MGRSGDF PC Setup Helper (Linux / macOS) - Enables offline ADB TCP (port 5555)
# and anchors background survival permissions for com.mgrsgdf.app without Wi-Fi.
set -euo pipefail

PKG="com.mgrsgdf.app"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APK_PATH="${1:-$SCRIPT_DIR/My-Game-Runs-So-GodDamn-Fast.apk}"

echo "Waiting for Android device over USB ADB..."
adb wait-for-device
adb devices -l

if [ -f "$APK_PATH" ] && ! adb shell pm path "$PKG" >/dev/null 2>&1; then
  echo "Installing $APK_PATH..."
  adb install -r "$APK_PATH"
fi

echo "Granting overlay & background priority anchors for $PKG..."
adb shell cmd deviceidle whitelist +"$PKG" >/dev/null 2>&1 || true
adb shell appops set "$PKG" RUN_ANY_IN_BACKGROUND allow >/dev/null 2>&1 || true
adb shell appops set "$PKG" SYSTEM_ALERT_WINDOW allow >/dev/null 2>&1 || true
adb shell am set-standby-bucket "$PKG" active >/dev/null 2>&1 || true

echo "Enabling local ADB TCP mode on port 5555 (works without Wi-Fi until reboot)..."
adb tcpip 5555

echo ""
echo "Done! Unplug USB anytime if you want, open 'My Game Runs So GodDamn Fast', and tap 'Start Engine'."
