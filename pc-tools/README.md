# MGRSGDF PC USB ADB Helper (No Wi-Fi Needed)

Works on Android 8.0 through Android 16 without Wi-Fi or Wireless Debugging.

## Quick Steps
1. Enable **Developer Options -> USB debugging** on your phone.
2. Plug your phone into your PC with a USB cable (accept "Allow USB debugging?" on the phone).
3. Run:
   - **Windows:** double-click `mgrsgdf-pc-boost.bat`
   - **Linux / macOS:** `chmod +x mgrsgdf-pc-boost.sh && ./mgrsgdf-pc-boost.sh`
   - **Or run directly in any terminal with `adb`:**
     `adb tcpip 5555 && adb shell cmd deviceidle whitelist +com.mgrsgdf.app && adb shell am set-standby-bucket com.mgrsgdf.app active`
4. Open **My Game Runs So GodDamn Fast** on your phone and tap **Start Engine** (or **PC USB Setup -> Connect USB TCP (5555)**).

Once activated, `ShellUserService` runs detached on local loopback, so you can unplug USB and play anywhere until your next device reboot.
