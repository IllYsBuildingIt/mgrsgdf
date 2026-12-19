package com.mgrsgdf.app;

import android.app.Application;
import android.os.Build;
import android.util.Log;

import com.google.android.material.color.DynamicColors;

import java.io.BufferedReader;
import java.io.FileReader;

/**
 * Pure-Java Application entry point.
 * Allows secondary lightweight processes (such as :overlay) to stay pure ART/Java
 * without triggering heavy UI styling or .NET runtime initialization overhead.
 */
public final class MgrsgdfJavaApplication extends Application {
    private static final String TAG = "MGRSGDF-App";

    @Override
    public void onCreate() {
        super.onCreate();
        if (isOverlayProcess()) {
            return;
        }

        try {
            DynamicColors.applyToActivitiesIfAvailable(this);
        } catch (Throwable t) {
            Log.w(TAG, "DynamicColors unavailable on this ROM: " + t.getMessage());
        }
    }

    private boolean isOverlayProcess() {
        String name = getProcessNameSafe();
        return name != null && name.endsWith(":overlay");
    }

    private String getProcessNameSafe() {
        if (Build.VERSION.SDK_INT >= 28) {
            try {
                return Application.getProcessName();
            } catch (Throwable ignored) {
            }
        }
        try (BufferedReader reader = new BufferedReader(new FileReader("/proc/self/cmdline"))) {
            String raw = reader.readLine();
            if (raw != null) {
                int nul = raw.indexOf('\0');
                return (nul >= 0 ? raw.substring(0, nul) : raw).trim();
            }
        } catch (Throwable ignored) {
        }
        return getPackageName();
    }
}
