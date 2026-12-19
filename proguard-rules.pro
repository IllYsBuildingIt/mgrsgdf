-keep class com.mgrsgdf.app.MgrsgdfJavaApplication { *; }
-keep class com.mgrsgdf.app.overlay.** { *; }
-keep class com.mgrsgdf.app.ShellUserService {
    public <init>(...);
    public static void main(java.lang.String[]);
    public *;
}
-keep class com.mgrsgdf.app.adb.** { *; }
-keep class org.conscrypt.** { *; }
