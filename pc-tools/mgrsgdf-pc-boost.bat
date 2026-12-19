@echo off
REM MGRSGDF PC Setup Helper (Windows) - Enables offline ADB TCP (port 5555)
REM and anchors background survival permissions for com.mgrsgdf.app without Wi-Fi.
setlocal
set PKG=com.mgrsgdf.app
set APK_PATH=%~dp0My-Game-Runs-So-GodDamn-Fast.apk

echo Waiting for Android device over USB ADB...
adb wait-for-device
adb devices -l

if exist "%APK_PATH%" (
    adb shell pm path %PKG% >nul 2>&1 || adb install -r "%APK_PATH%"
)

echo Granting background priority anchors for %PKG%...
adb shell cmd deviceidle whitelist +%PKG% >nul 2>&1
adb shell appops set %PKG% RUN_ANY_IN_BACKGROUND allow >nul 2>&1
adb shell appops set %PKG% SYSTEM_ALERT_WINDOW allow >nul 2>&1
adb shell am set-standby-bucket %PKG% active >nul 2>&1

echo Enabling local ADB TCP mode on port 5555 (works without Wi-Fi until reboot)...
adb tcpip 5555

echo.
echo Done! You can unplug USB now, open MGRSGDF on your phone, and tap Start Engine.
pause
