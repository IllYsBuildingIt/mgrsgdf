package com.mgrsgdf.app.overlay;

import android.app.AlarmManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.content.res.Configuration;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.BatteryManager;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.provider.Settings;
import android.util.DisplayMetrics;
import android.util.TypedValue;
import android.view.Choreographer;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.WindowManager;
import android.widget.TextView;

import java.io.File;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

/**
 * Pure-Java lightweight foreground overlay service running in isolated ":overlay" process.
 * Avoids initializing Mono/.NET inside the overlay process (~10 MB RAM vs 120+ MB), preventing
 * Linux lmkd from killing overlays when launching heavy games such as Genshin Impact.
 */
public final class OverlayService extends Service implements Choreographer.FrameCallback {
    public static final String ACTION_SYNC = "com.mgrsgdf.app.overlay.ACTION_SYNC";
    public static final String ACTION_REFRESH_STYLE = "com.mgrsgdf.app.overlay.ACTION_REFRESH_STYLE";
    public static final String ACTION_STOP_ALL = "com.mgrsgdf.app.overlay.ACTION_STOP_ALL";
    public static final String ACTION_STATE_CHANGED = "com.mgrsgdf.app.OVERLAY_STATE_CHANGED";
    public static final String RUNTIME_STATE_FILE = "overlay_runtime.state";

    public static final String EXTRA_FPS_ENABLED = "fps_enabled";
    public static final String EXTRA_TEMP_ENABLED = "temp_enabled";
    public static final String EXTRA_FPS_CORNER = "fps_corner";
    public static final String EXTRA_TEMP_CORNER = "temp_corner";
    public static final String EXTRA_LOCK_TOUCH = "lock_touch";
    public static final String EXTRA_TEXT_SIZE_SP = "text_size_sp";
    public static final String EXTRA_OPACITY_PCT = "opacity_pct";
    public static final String EXTRA_THERMAL_ALERT_C = "thermal_alert_c";
    public static final String EXTRA_HAS_CUSTOM_FPS = "has_custom_fps";
    public static final String EXTRA_CUSTOM_FPS_X = "custom_fps_x";
    public static final String EXTRA_CUSTOM_FPS_Y = "custom_fps_y";
    public static final String EXTRA_HAS_CUSTOM_TEMP = "has_custom_temp";
    public static final String EXTRA_CUSTOM_TEMP_X = "custom_temp_x";
    public static final String EXTRA_CUSTOM_TEMP_Y = "custom_temp_y";

    private static final String PREFS_NAME = "mgrsgdf_overlay_java_prefs";
    private static final String CHANNEL_ID = "mgrsgdf_fps_overlay";
    private static final int NOTIFICATION_ID = 4101;
    private static final int RESTART_ALARM_REQ = 4102;
    private static final long FPS_WINDOW_NS = 500_000_000L;
    private static final long TEMP_POLL_MS = 2000L;

    private static final class PillSlot {
        TextView view;
        WindowManager.LayoutParams layoutParams;
    }

    private final PillSlot fpsSlot = new PillSlot();
    private final PillSlot tempSlot = new PillSlot();
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable tempPollRunnable = new Runnable() {
        @Override
        public void run() {
            if (!tempActive || tempSlot.view == null) {
                return;
            }
            updateTempReading();
            handler.postDelayed(this, TEMP_POLL_MS);
        }
    };

    private WindowManager windowManager;
    private PowerManager powerManager;
    private SharedPreferences prefs;

    private boolean fpsEnabled;
    private boolean tempEnabled;
    private int fpsCorner = 1; // TopRight
    private int tempCorner = 1; // TopRight
    private boolean lockTouch;
    private int textSizeSp = 13;
    private int opacityPct = 80;
    private int thermalAlertC = 42;
    private boolean hasCustomFps;
    private int customFpsX;
    private int customFpsY;
    private boolean hasCustomTemp;
    private int customTempX;
    private int customTempY;

    private boolean fpsActive;
    private boolean tempActive;
    private boolean explicitStopRequested;
    private long fpsWindowStartNs;
    private int fpsFrameCount;

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public void onCreate() {
        super.onCreate();
        windowManager = (WindowManager) getSystemService(Context.WINDOW_SERVICE);
        powerManager = (PowerManager) getSystemService(Context.POWER_SERVICE);
        prefs = getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE);
        loadFromLocalPrefs();
        createNotificationChannel();
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String action = intent != null ? intent.getAction() : ACTION_SYNC;

        if (ACTION_STOP_ALL.equals(action)) {
            explicitStopRequested = true;
            cancelRestartAlarm();
            fpsEnabled = false;
            tempEnabled = false;
            saveToLocalPrefs();
            stopAllAndShutdown();
            return START_NOT_STICKY;
        }

        if (!canDrawOverlaysSafe()) {
            stopAllAndShutdown();
            return START_NOT_STICKY;
        }

        if (intent != null && intent.hasExtra(EXTRA_FPS_ENABLED)) {
            applyExtrasAndSave(intent);
        } else {
            loadFromLocalPrefs();
        }

        if (!fpsEnabled && !tempEnabled) {
            explicitStopRequested = true;
            cancelRestartAlarm();
            stopAllAndShutdown();
            return START_NOT_STICKY;
        }

        explicitStopRequested = false;
        promoteToForeground();
        syncActiveSlots();
        persistAndBroadcastState();
        return START_STICKY;
    }

    @Override
    public void onConfigurationChanged(Configuration newConfig) {
        super.onConfigurationChanged(newConfig);
        handler.post(new Runnable() {
            @Override
            public void run() {
                refreshSlotLayout(fpsSlot, false);
                refreshSlotLayout(tempSlot, true);
            }
        });
    }

    @Override
    public void onTaskRemoved(Intent rootIntent) {
        super.onTaskRemoved(rootIntent);
        if (!explicitStopRequested && (fpsActive || tempActive) && canDrawOverlaysSafe()) {
            scheduleRestartAlarm();
        }
    }

    @Override
    public void onDestroy() {
        boolean shouldRevive = !explicitStopRequested && (fpsEnabled || tempEnabled) && canDrawOverlaysSafe();
        detachAllSlots();
        writeRuntimeStateFile(false, false);
        broadcastState(false, false);
        if (shouldRevive) {
            scheduleRestartAlarm();
        }
        super.onDestroy();
    }

    @Override
    public void doFrame(long frameTimeNanos) {
        if (!fpsActive || fpsSlot.view == null) {
            return;
        }
        if (fpsWindowStartNs == 0L) {
            fpsWindowStartNs = frameTimeNanos;
            fpsFrameCount = 0;
        }
        fpsFrameCount++;
        long elapsedNs = frameTimeNanos - fpsWindowStartNs;
        if (elapsedNs >= FPS_WINDOW_NS) {
            double fps = (fpsFrameCount * 1_000_000_000.0) / elapsedNs;
            int rounded = Math.max(1, (int) Math.round(fps));
            String nextText = rounded + " FPS";
            if (!fpsSlot.view.getText().toString().equals(nextText)) {
                fpsSlot.view.setText(nextText);
                repositionForAutoCorner(fpsSlot, false);
            }
            if (rounded >= 55) {
                fpsSlot.view.setTextColor(Color.rgb(134, 239, 172));
            } else if (rounded >= 40) {
                fpsSlot.view.setTextColor(Color.rgb(253, 224, 71));
            } else {
                fpsSlot.view.setTextColor(Color.rgb(248, 113, 113));
            }
            fpsFrameCount = 0;
            fpsWindowStartNs = frameTimeNanos;
        }
        try {
            Choreographer.getInstance().postFrameCallback(this);
        } catch (Throwable ignored) {
        }
    }

    private void syncActiveSlots() {
        if (fpsEnabled) {
            attachOrUpdateSlot(fpsSlot, false);
            if (!fpsActive) {
                fpsActive = true;
                fpsWindowStartNs = 0L;
                fpsFrameCount = 0;
                Choreographer.getInstance().postFrameCallback(this);
            }
        } else {
            detachSlot(fpsSlot, false);
        }

        if (tempEnabled) {
            attachOrUpdateSlot(tempSlot, true);
            if (!tempActive) {
                tempActive = true;
                updateTempReading();
                handler.removeCallbacks(tempPollRunnable);
                handler.postDelayed(tempPollRunnable, TEMP_POLL_MS);
            } else {
                updateTempReading();
            }
        } else {
            detachSlot(tempSlot, true);
        }
    }

    private void attachOrUpdateSlot(PillSlot slot, boolean isTemp) {
        if (windowManager == null) {
            return;
        }

        if (slot.view == null) {
            TextView tv = new TextView(this);
            tv.setText(isTemp ? "--.-°C" : "-- FPS");
            tv.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
            tv.setTextColor(isTemp ? Color.rgb(125, 211, 252) : Color.rgb(134, 239, 172));
            tv.setSingleLine(true);

            WindowManager.LayoutParams lp = createBaseLayoutParams();
            slot.view = tv;
            slot.layoutParams = lp;
            applyStyleAndFlags(slot, isTemp);
            PointPos pos = computeSlotPosition(slot, isTemp);
            lp.x = pos.x;
            lp.y = pos.y;
            tv.setOnTouchListener(new PillTouchListener(slot, isTemp));
            try {
                windowManager.addView(tv, lp);
                tv.post(new Runnable() {
                    @Override
                    public void run() {
                        refreshSlotLayout(slot, isTemp);
                    }
                });
            } catch (Throwable ignored) {
                slot.view = null;
                slot.layoutParams = null;
            }
        } else {
            refreshSlotLayout(slot, isTemp);
        }
    }

    private void refreshSlotLayout(PillSlot slot, boolean isTemp) {
        if (slot.view == null || slot.layoutParams == null || windowManager == null) {
            return;
        }
        applyStyleAndFlags(slot, isTemp);
        PointPos pos = computeSlotPosition(slot, isTemp);
        slot.layoutParams.x = pos.x;
        slot.layoutParams.y = pos.y;
        try {
            windowManager.updateViewLayout(slot.view, slot.layoutParams);
        } catch (Throwable ignored) {
        }
    }

    private void repositionForAutoCorner(final PillSlot slot, final boolean isTemp) {
        boolean isCustom = isTemp ? hasCustomTemp : hasCustomFps;
        if (isCustom || slot.view == null || slot.layoutParams == null || windowManager == null) {
            return;
        }
        slot.view.post(new Runnable() {
            @Override
            public void run() {
                if (slot.view == null || slot.layoutParams == null || windowManager == null) {
                    return;
                }
                PointPos pos = computeSlotPosition(slot, isTemp);
                if (slot.layoutParams.x != pos.x || slot.layoutParams.y != pos.y) {
                    slot.layoutParams.x = pos.x;
                    slot.layoutParams.y = pos.y;
                    try {
                        windowManager.updateViewLayout(slot.view, slot.layoutParams);
                    } catch (Throwable ignored) {
                    }
                }
            }
        });
    }

    private void applyStyleAndFlags(PillSlot slot, boolean isTemp) {
        TextView view = slot.view;
        WindowManager.LayoutParams lp = slot.layoutParams;
        if (view == null || lp == null) {
            return;
        }

        int sizeSp = Math.max(10, Math.min(24, textSizeSp));
        int pct = Math.max(20, Math.min(100, opacityPct));

        int padH = dp(12);
        int padV = dp(6);
        view.setPadding(padH, padV, padH, padV);
        view.setTextSize(TypedValue.COMPLEX_UNIT_SP, sizeSp);
        view.setAlpha(pct / 100f);

        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius(dp(999));
        bg.setColor(Color.argb(215, 16, 20, 28));
        bg.setStroke(dp(1), isTemp ? Color.argb(110, 56, 189, 248) : Color.argb(95, 148, 163, 184));
        view.setBackground(bg);

        lp.flags = WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN
                | (lockTouch ? WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE : 0);
        if (Build.VERSION.SDK_INT >= 28) {
            lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
        }
    }

    private WindowManager.LayoutParams createBaseLayoutParams() {
        int type = Build.VERSION.SDK_INT >= 26
                ? WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY
                : WindowManager.LayoutParams.TYPE_PHONE;
        WindowManager.LayoutParams lp = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.WRAP_CONTENT,
                WindowManager.LayoutParams.WRAP_CONTENT,
                type,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                        | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
                PixelFormat.TRANSLUCENT);
        lp.gravity = Gravity.TOP | Gravity.LEFT;
        return lp;
    }

    private static final class PointPos {
        final int x;
        final int y;
        PointPos(int x, int y) { this.x = x; this.y = y; }
    }

    private PointPos measurePillSize(PillSlot slot) {
        TextView view = slot.view;
        if (view == null) {
            return new PointPos(dp(68), dp(30));
        }
        int w = view.getWidth();
        int h = view.getHeight();
        if (w <= 0 || h <= 0) {
            int unspec = View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED);
            view.measure(unspec, unspec);
            w = Math.max(w, view.getMeasuredWidth());
            h = Math.max(h, view.getMeasuredHeight());
        }
        return new PointPos(Math.max(dp(44), w), Math.max(dp(24), h));
    }

    private PointPos computeSlotPosition(PillSlot slot, boolean isTemp) {
        Rect bounds = getDisplayBounds();
        int screenW = bounds.width();
        int screenH = bounds.height();

        boolean useCustom = isTemp ? hasCustomTemp : hasCustomFps;
        int rawX = isTemp ? customTempX : customFpsX;
        int rawY = isTemp ? customTempY : customFpsY;

        PointPos size = measurePillSize(slot);
        int pillW = size.x;
        int pillH = size.y;
        int maxX = Math.max(0, screenW - pillW);
        int maxY = Math.max(0, screenH - pillH);

        if (useCustom) {
            return new PointPos(
                    Math.max(0, Math.min(maxX, rawX)),
                    Math.max(0, Math.min(maxY, rawY)));
        }

        int marginX = dp(12);
        int topY = dp(40);
        int bottomY = Math.max(topY + pillH + dp(12), screenH - pillH - dp(52));
        int corner = isTemp ? tempCorner : fpsCorner;

        int x;
        if (corner == 1 || corner == 3) {
            x = Math.max(marginX, screenW - pillW - marginX);
        } else if (corner == 4 || corner == 5) {
            x = Math.max(marginX, (screenW - pillW) / 2);
        } else {
            x = marginX;
        }

        boolean isBottom = (corner == 2 || corner == 3 || corner == 5);
        int y = isBottom ? bottomY : topY;

        if (isTemp && fpsEnabled && tempCorner == fpsCorner && !hasCustomFps) {
            int stackOffset = pillH + dp(8);
            y = isBottom ? Math.max(topY, y - stackOffset) : Math.min(maxY, y + stackOffset);
        }

        return new PointPos(Math.max(0, Math.min(maxX, x)), Math.max(0, Math.min(maxY, y)));
    }

    private Rect getDisplayBounds() {
        if (windowManager != null) {
            if (Build.VERSION.SDK_INT >= 30) {
                try {
                    return windowManager.getCurrentWindowMetrics().getBounds();
                } catch (Throwable ignored) {
                }
            }
            try {
                DisplayMetrics metrics = new DisplayMetrics();
                windowManager.getDefaultDisplay().getRealMetrics(metrics);
                if (metrics.widthPixels > 0 && metrics.heightPixels > 0) {
                    return new Rect(0, 0, metrics.widthPixels, metrics.heightPixels);
                }
            } catch (Throwable ignored) {
            }
        }
        DisplayMetrics dm = getResources().getDisplayMetrics();
        return new Rect(0, 0, dm.widthPixels, dm.heightPixels);
    }

    private void updateTempReading() {
        if (tempSlot.view == null) {
            return;
        }
        Float tempC = readBatteryTempCelsius();
        boolean throttling = isThermalThrottling();

        if (tempC == null) {
            tempSlot.view.setText("--.-°C");
            tempSlot.view.setTextColor(Color.rgb(203, 213, 225));
            return;
        }

        float value = tempC;
        String nextText = String.format(Locale.US, "%.1f°C", value);
        if (!tempSlot.view.getText().toString().equals(nextText)) {
            tempSlot.view.setText(nextText);
            repositionForAutoCorner(tempSlot, true);
        }
        if (throttling || value >= thermalAlertC) {
            tempSlot.view.setTextColor(Color.rgb(248, 113, 113));
        } else if (value >= thermalAlertC - 3) {
            tempSlot.view.setTextColor(Color.rgb(253, 224, 71));
        } else {
            tempSlot.view.setTextColor(Color.rgb(125, 211, 252));
        }
    }

    private Float readBatteryTempCelsius() {
        try {
            Intent batteryIntent = registerReceiver(null, new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
            if (batteryIntent == null) {
                return null;
            }
            int rawTenths = batteryIntent.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, Integer.MIN_VALUE);
            if (rawTenths == Integer.MIN_VALUE || rawTenths <= 0 || rawTenths > 1200) {
                return null;
            }
            return rawTenths / 10f;
        } catch (Throwable ignored) {
            return null;
        }
    }

    private boolean isThermalThrottling() {
        if (Build.VERSION.SDK_INT < 29 || powerManager == null) {
            return false;
        }
        try {
            return powerManager.getCurrentThermalStatus() >= 2; // THERMAL_STATUS_MODERATE
        } catch (Throwable ignored) {
            return false;
        }
    }

    private void detachSlot(PillSlot slot, boolean isTemp) {
        if (isTemp) {
            tempActive = false;
            handler.removeCallbacks(tempPollRunnable);
        } else {
            fpsActive = false;
            try {
                Choreographer.getInstance().removeFrameCallback(this);
            } catch (Throwable ignored) {
            }
        }
        if (slot.view != null && windowManager != null) {
            try {
                windowManager.removeView(slot.view);
            } catch (Throwable ignored) {
            }
        }
        slot.view = null;
        slot.layoutParams = null;
    }

    private void detachAllSlots() {
        detachSlot(fpsSlot, false);
        detachSlot(tempSlot, true);
    }

    private void stopAllAndShutdown() {
        detachAllSlots();
        writeRuntimeStateFile(false, false);
        broadcastState(false, false);
        try {
            stopForeground(true);
        } catch (Throwable ignored) {
        }
        stopSelf();
    }

    private void promoteToForeground() {
        NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        String title = (fpsEnabled && tempEnabled)
                ? "MGRSGDF FPS & Temp Overlays Active"
                : (fpsEnabled ? "MGRSGDF FPS Overlay Active" : "MGRSGDF Temperature Overlay Active");

        Intent openIntent = new Intent();
        openIntent.setClassName(getPackageName(), "crc64441d8ca51b6ca564.MainActivity");
        openIntent.setFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_SINGLE_TOP);

        int piFlags = PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE;
        PendingIntent contentPi = PendingIntent.getActivity(this, 0, openIntent, piFlags);

        Intent stopIntent = new Intent(this, OverlayService.class);
        stopIntent.setAction(ACTION_STOP_ALL);
        PendingIntent stopPi = PendingIntent.getService(this, 1, stopIntent, piFlags);

        Notification.Builder builder = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);

        builder.setContentTitle(title)
                .setContentText("Lightweight Java overlay engine (:overlay)")
                .setSmallIcon(android.R.drawable.ic_menu_info_details)
                .setContentIntent(contentPi)
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .addAction(new Notification.Action.Builder(null, "Turn Off", stopPi).build());

        Notification noti = builder.build();
        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(NOTIFICATION_ID, noti, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE);
        } else {
            startForeground(NOTIFICATION_ID, noti);
        }
        if (nm != null) {
            nm.notify(NOTIFICATION_ID, noti);
        }
    }

    private void createNotificationChannel() {
        if (Build.VERSION.SDK_INT < 26) {
            return;
        }
        NotificationManager nm = (NotificationManager) getSystemService(Context.NOTIFICATION_SERVICE);
        if (nm != null && nm.getNotificationChannel(CHANNEL_ID) == null) {
            NotificationChannel ch = new NotificationChannel(
                    CHANNEL_ID,
                    "Live Telemetry Overlays",
                    NotificationManager.IMPORTANCE_LOW);
            ch.setDescription("Keeps the lightweight FPS & Temperature pills alive across games.");
            ch.setShowBadge(false);
            nm.createNotificationChannel(ch);
        }
    }

    private void scheduleRestartAlarm() {
        AlarmManager am = (AlarmManager) getSystemService(Context.ALARM_SERVICE);
        if (am == null) {
            return;
        }
        Intent restart = new Intent(getApplicationContext(), OverlayService.class);
        restart.setAction(ACTION_SYNC);
        PendingIntent pi = PendingIntent.getService(
                this,
                RESTART_ALARM_REQ,
                restart,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);

        long triggerAt = SystemClock.elapsedRealtime() + 900L;
        if (Build.VERSION.SDK_INT >= 23) {
            am.setAndAllowWhileIdle(AlarmManager.ELAPSED_REALTIME_WAKEUP, triggerAt, pi);
        } else {
            am.set(AlarmManager.ELAPSED_REALTIME_WAKEUP, triggerAt, pi);
        }
    }

    private void cancelRestartAlarm() {
        AlarmManager am = (AlarmManager) getSystemService(Context.ALARM_SERVICE);
        if (am == null) {
            return;
        }
        Intent restart = new Intent(getApplicationContext(), OverlayService.class);
        restart.setAction(ACTION_SYNC);
        PendingIntent pi = PendingIntent.getService(
                this,
                RESTART_ALARM_REQ,
                restart,
                PendingIntent.FLAG_NO_CREATE | PendingIntent.FLAG_IMMUTABLE);
        if (pi != null) {
            am.cancel(pi);
            pi.cancel();
        }
    }

    private boolean canDrawOverlaysSafe() {
        return Build.VERSION.SDK_INT < 23 || Settings.canDrawOverlays(this);
    }

    private void applyExtrasAndSave(Intent intent) {
        fpsEnabled = intent.getBooleanExtra(EXTRA_FPS_ENABLED, fpsEnabled);
        tempEnabled = intent.getBooleanExtra(EXTRA_TEMP_ENABLED, tempEnabled);
        fpsCorner = intent.getIntExtra(EXTRA_FPS_CORNER, fpsCorner);
        tempCorner = intent.getIntExtra(EXTRA_TEMP_CORNER, tempCorner);
        lockTouch = intent.getBooleanExtra(EXTRA_LOCK_TOUCH, lockTouch);
        textSizeSp = intent.getIntExtra(EXTRA_TEXT_SIZE_SP, textSizeSp);
        opacityPct = intent.getIntExtra(EXTRA_OPACITY_PCT, opacityPct);
        thermalAlertC = intent.getIntExtra(EXTRA_THERMAL_ALERT_C, thermalAlertC);
        hasCustomFps = intent.getBooleanExtra(EXTRA_HAS_CUSTOM_FPS, hasCustomFps);
        customFpsX = intent.getIntExtra(EXTRA_CUSTOM_FPS_X, customFpsX);
        customFpsY = intent.getIntExtra(EXTRA_CUSTOM_FPS_Y, customFpsY);
        hasCustomTemp = intent.getBooleanExtra(EXTRA_HAS_CUSTOM_TEMP, hasCustomTemp);
        customTempX = intent.getIntExtra(EXTRA_CUSTOM_TEMP_X, customTempX);
        customTempY = intent.getIntExtra(EXTRA_CUSTOM_TEMP_Y, customTempY);
        saveToLocalPrefs();
    }

    private void loadFromLocalPrefs() {
        if (prefs == null) {
            return;
        }
        fpsEnabled = prefs.getBoolean(EXTRA_FPS_ENABLED, false);
        tempEnabled = prefs.getBoolean(EXTRA_TEMP_ENABLED, false);
        fpsCorner = prefs.getInt(EXTRA_FPS_CORNER, 1);
        tempCorner = prefs.getInt(EXTRA_TEMP_CORNER, 1);
        lockTouch = prefs.getBoolean(EXTRA_LOCK_TOUCH, false);
        textSizeSp = prefs.getInt(EXTRA_TEXT_SIZE_SP, 13);
        opacityPct = prefs.getInt(EXTRA_OPACITY_PCT, 80);
        thermalAlertC = prefs.getInt(EXTRA_THERMAL_ALERT_C, 42);
        hasCustomFps = prefs.getBoolean(EXTRA_HAS_CUSTOM_FPS, false);
        customFpsX = prefs.getInt(EXTRA_CUSTOM_FPS_X, 0);
        customFpsY = prefs.getInt(EXTRA_CUSTOM_FPS_Y, 0);
        hasCustomTemp = prefs.getBoolean(EXTRA_HAS_CUSTOM_TEMP, false);
        customTempX = prefs.getInt(EXTRA_CUSTOM_TEMP_X, 0);
        customTempY = prefs.getInt(EXTRA_CUSTOM_TEMP_Y, 0);
    }

    private void saveToLocalPrefs() {
        if (prefs == null) {
            return;
        }
        prefs.edit()
                .putBoolean(EXTRA_FPS_ENABLED, fpsEnabled)
                .putBoolean(EXTRA_TEMP_ENABLED, tempEnabled)
                .putInt(EXTRA_FPS_CORNER, fpsCorner)
                .putInt(EXTRA_TEMP_CORNER, tempCorner)
                .putBoolean(EXTRA_LOCK_TOUCH, lockTouch)
                .putInt(EXTRA_TEXT_SIZE_SP, textSizeSp)
                .putInt(EXTRA_OPACITY_PCT, opacityPct)
                .putInt(EXTRA_THERMAL_ALERT_C, thermalAlertC)
                .putBoolean(EXTRA_HAS_CUSTOM_FPS, hasCustomFps)
                .putInt(EXTRA_CUSTOM_FPS_X, customFpsX)
                .putInt(EXTRA_CUSTOM_FPS_Y, customFpsY)
                .putBoolean(EXTRA_HAS_CUSTOM_TEMP, hasCustomTemp)
                .putInt(EXTRA_CUSTOM_TEMP_X, customTempX)
                .putInt(EXTRA_CUSTOM_TEMP_Y, customTempY)
                .apply();
    }

    private void persistAndBroadcastState() {
        writeRuntimeStateFile(fpsActive, tempActive);
        broadcastState(fpsActive, tempActive);
    }

    private void writeRuntimeStateFile(boolean fps, boolean temp) {
        try {
            File file = new File(getFilesDir(), RUNTIME_STATE_FILE);
            String payload = "fps=" + (fps ? "1" : "0") + "\ntemp=" + (temp ? "1" : "0") + "\n";
            try (FileOutputStream fos = new FileOutputStream(file, false)) {
                fos.write(payload.getBytes(StandardCharsets.UTF_8));
            }
        } catch (Throwable ignored) {
        }
    }

    private void broadcastState(boolean fps, boolean temp) {
        try {
            Intent b = new Intent(ACTION_STATE_CHANGED);
            b.setPackage(getPackageName());
            b.putExtra(EXTRA_FPS_ENABLED, fps);
            b.putExtra(EXTRA_TEMP_ENABLED, temp);
            b.putExtra(EXTRA_HAS_CUSTOM_FPS, hasCustomFps);
            b.putExtra(EXTRA_CUSTOM_FPS_X, customFpsX);
            b.putExtra(EXTRA_CUSTOM_FPS_Y, customFpsY);
            b.putExtra(EXTRA_HAS_CUSTOM_TEMP, hasCustomTemp);
            b.putExtra(EXTRA_CUSTOM_TEMP_X, customTempX);
            b.putExtra(EXTRA_CUSTOM_TEMP_Y, customTempY);
            sendBroadcast(b);
        } catch (Throwable ignored) {
        }
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private final class PillTouchListener implements View.OnTouchListener {
        private final PillSlot slot;
        private final boolean isTemp;
        private final int touchSlop;
        private float downRawX;
        private float downRawY;
        private int startX;
        private int startY;
        private boolean dragging;

        PillTouchListener(PillSlot slot, boolean isTemp) {
            this.slot = slot;
            this.isTemp = isTemp;
            this.touchSlop = ViewConfiguration.get(OverlayService.this).getScaledTouchSlop();
        }

        @Override
        public boolean onTouch(View v, MotionEvent event) {
            if (lockTouch || slot.layoutParams == null || windowManager == null) {
                return false;
            }
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    downRawX = event.getRawX();
                    downRawY = event.getRawY();
                    startX = slot.layoutParams.x;
                    startY = slot.layoutParams.y;
                    dragging = false;
                    return true;

                case MotionEvent.ACTION_MOVE: {
                    int dx = Math.round(event.getRawX() - downRawX);
                    int dy = Math.round(event.getRawY() - downRawY);
                    if (!dragging && (Math.abs(dx) > touchSlop || Math.abs(dy) > touchSlop)) {
                        dragging = true;
                    }
                    if (dragging) {
                        Rect bounds = getDisplayBounds();
                        int maxX = Math.max(0, bounds.width() - v.getWidth());
                        int maxY = Math.max(0, bounds.height() - v.getHeight());
                        slot.layoutParams.x = Math.max(0, Math.min(maxX, startX + dx));
                        slot.layoutParams.y = Math.max(0, Math.min(maxY, startY + dy));
                        try {
                            windowManager.updateViewLayout(v, slot.layoutParams);
                        } catch (Throwable ignored) {
                        }
                    }
                    return true;
                }

                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_CANCEL:
                    if (dragging) {
                        if (isTemp) {
                            hasCustomTemp = true;
                            customTempX = slot.layoutParams.x;
                            customTempY = slot.layoutParams.y;
                        } else {
                            hasCustomFps = true;
                            customFpsX = slot.layoutParams.x;
                            customFpsY = slot.layoutParams.y;
                        }
                        saveToLocalPrefs();
                        broadcastState(fpsActive, tempActive);
                    }
                    dragging = false;
                    return true;
            }
            return false;
        }
    }
}
