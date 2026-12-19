# My Game Runs So GodDamn Fast (MGRSGDF)

A standalone, ad-free, open-source Android game optimizer built with **.NET 10 for Android**, pure-Java privileged services, and **Material You / Material 3 Expressive** UI.

No external Shizuku app required — MGRSGDF includes its own self-contained **Wireless ADB pairing & UID 2000 daemon engine**, plus **PC USB ADB** support, **Root (`su`)** fallback, and optional Shizuku fallback.

---

## Features

- **Real OS-Level App Freezing (`pm disable-user`)**
  - Selectively disables background user apps (and optionally updated OEM bloatware) while protecting your target game(s), critical Google Play services, launchers, and input methods.
  - Backs up and automatically restores your Accessibility services on unfreeze.
- **Self-Contained Privileged Shell Engine (No Second App Needed)**
  - **Phone-Only Wireless ADB (Android 11+):** Built-in NSD (`_adb-tls-pairing._tcp` & `_adb-tls-connect._tcp`), RSA-2048 ADB key generation, TLS 1.3 Conscrypt pairing (notification quick-reply or manual/split-screen), and a detached pure-Java `ShellUserService` (`app_process`, UID `2000`) communicating over mutual HMAC-authenticated loopback TCP.
  - **PC USB ADB Mode (Zero Wi-Fi, Android 8–16):** Run `adb tcpip 5555` once from a PC (or use the bundled scripts in [`pc-tools/`](pc-tools/)) and start the engine offline.
  - **Fallbacks:** Automatic root (`su`) daemon launch on rooted devices and optional external Shizuku binder fallback.
- **Lightweight Pure-Java Overlays (`:overlay` process)**
  - **Floating FPS Pill** (`Choreographer.FrameCallback`) and **Floating Temperature Pill** (`BatteryManager` + `PowerManager` thermal status).
  - Runs in an isolated pure-Java ART process (`com.mgrsgdf.app:overlay`) with no `.NET` runtime overhead so Android's Low Memory Killer (`lmkd`) won't sacrifice overlays under heavy games.
  - Supports **Top Left / Top Center / Top Right / Bottom Left / Bottom Center / Bottom Right**, drag-to-reposition, touch lock pass-through, customizable size/opacity, landscape rotation clamping, and `0%` background CPU/RAM when toggled OFF.
- **Daily-Driver Gaming Home Launcher**
  - Minimal RAM temporary Home launcher with quick-launch strip, swipe-up **All Apps Drawer** (temporarily unfreezes an app mid-session and auto-freezes it back after you leave), and instant **Exit & Restore**.
- **Thermal Monitoring, Audio-Reactive Profiles & Quick Settings Tiles**
  - Live battery temperature & Android thermal headroom dashboard with throttling alerts.
  - Dynamic fixed-performance boost triggered during game/media audio playback + per-game tuning profiles (animation scales, screen-off timeout, FPS preset).
  - Three Quick Settings tiles: **MGRSGDF Boost**, **FPS Overlay**, and **Temp Overlay**.
- **5-Step Interactive Tutorial & GitHub Update Checker**
  - Guided Material 3 Expressive walkthrough for first-time users and manual **Check for Updates (GitHub)** in Settings.

---

## Install (Users)

1. Download **`My-Game-Runs-So-GodDamn-Fast.apk`** (Universal APK: `arm64-v8a`, `armeabi-v7a`, `x86`, `x86_64` — Android 8.0+) from [GitHub Releases](https://github.com/IllYsBuildingIt/mgrsgdf/releases).
2. Install the APK on your device.
3. Follow the built-in **Interactive Guide**:
   - **Android 11+ (No PC):** Enable *Developer Options → Wireless debugging*, tap **Pair ADB**, and enter the 6-digit code in the pairing notification.
   - **Android 8–16 via PC USB (No Wi-Fi):** Connect via USB Debugging and run [`pc-tools/mgrsgdf-pc-boost.bat`](pc-tools/mgrsgdf-pc-boost.bat) (Windows) or [`pc-tools/mgrsgdf-pc-boost.sh`](pc-tools/mgrsgdf-pc-boost.sh) (Linux/macOS), then tap **Start Engine**.

---

## Permissions Explained

| Permission | Why It's Used |
|---|---|
| `QUERY_ALL_PACKAGES` | Lists installed apps/games so you can choose what to freeze and exclude |
| `INTERNET` & `CHANGE_WIFI_MULTICAST_STATE` | Local NSD (`_adb-tls-*`) discovery, local loopback ADB (`127.0.0.1`), and manual GitHub release check |
| `SYSTEM_ALERT_WINDOW` | Draws the optional Floating FPS & Temperature overlay pills |
| `FOREGROUND_SERVICE` / `SPECIAL_USE` | Keeps active pairing notification and `:overlay` telemetry pills alive |
| `POST_NOTIFICATIONS` | Notification pairing code input and thermal throttling alerts |
| `RECEIVE_BOOT_COMPLETED` | Re-attaches enabled FPS/Temperature pills after reboot |
| `REQUEST_IGNORE_BATTERY_OPTIMIZATIONS` | Prevents OEM battery killers from stopping active overlays |

---

## Building from Source

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/) with the `android` workload installed
- Android SDK (API 36 platform & build-tools) + JDK 17+

### Build Commands
```bash
dotnet restore GameModeFreezer.csproj
dotnet build GameModeFreezer.csproj --no-restore -c Debug
dotnet build GameModeFreezer.csproj --no-restore -c Release
```

The signed Release APK is output to:
- `bin/Release/net10.0-android/My-Game-Runs-So-GodDamn-Fast.apk`

*(If `signing/signing.props` is absent, Release builds fall back cleanly to local debug signing. Personal `.keystore` and `signing/` files are excluded via `.gitignore`.)*

---

## Community & Support

- **Discord:** https://discord.gg/jnjh9JJSuX
- **Support / Tip (Myhappr):** https://myhappr.com/kelennaokerfygo
- **Releases & Issues:** https://github.com/IllYsBuildingIt/mgrsgdf/releases
