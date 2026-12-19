using System.Text;
using Android.Content;
using Android.OS;
using Android.Util;
using Android.Widget;

namespace MGRSGDF;

public enum EventLogLevel
{
    Info,
    Warn,
    Error
}

public sealed record EventLogEntry(
    DateTime Timestamp,
    string Category,
    EventLogLevel Level,
    string Message)
{
    public string FormatLine()
    {
        string levelTag = Level switch
        {
            EventLogLevel.Warn => "WARN",
            EventLogLevel.Error => "ERR ",
            _ => "INFO"
        };
        return $"[{Timestamp:HH:mm:ss}] {levelTag} [{Category}] {Message}";
    }
}

/// <summary>
/// Thread-safe in-memory real-time diagnostic log buffer with optional live toast notifications
/// for ADB engine, FPS overlay, thermal throttling, audio-reactive profiles, and launcher actions.
/// </summary>
public static class MgrsgdfEventLog
{
    private const int MaxEntries = 250;
    private static readonly object Sync = new();
    private static readonly LinkedList<EventLogEntry> Entries = new();
    private static readonly Handler MainHandler = new(Looper.MainLooper!);

    private static Context? _appContext;
    private static long _lastToastTicks;

    public static event EventHandler<EventLogEntry>? EntryAdded;
    public static event EventHandler? Cleared;

    public static void Initialize(Context context)
    {
        _appContext = context.ApplicationContext ?? context;
    }

    public static void Log(
        string category,
        string message,
        EventLogLevel level = EventLogLevel.Info,
        bool toastIfEnabled = false)
    {
        var entry = new EventLogEntry(DateTime.Now, category, level, message);

        lock (Sync)
        {
            Entries.AddLast(entry);
            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveFirst();
            }
        }

        string androidTag = $"MGRSGDF-{category}";
        switch (level)
        {
            case EventLogLevel.Error:
                Android.Util.Log.Error(androidTag, message);
                break;
            case EventLogLevel.Warn:
                Android.Util.Log.Warn(androidTag, message);
                break;
            default:
                Android.Util.Log.Info(androidTag, message);
                break;
        }

        EntryAdded?.Invoke(null, entry);

        if (toastIfEnabled && _appContext != null)
        {
            try
            {
                var settings = new AppSettings(_appContext);
                if (settings.ShowLiveStateToasts)
                {
                    long now = SystemClock.ElapsedRealtime();
                    long prev = Interlocked.Read(ref _lastToastTicks);
                    if (now - prev >= 1200)
                    {
                        Interlocked.Exchange(ref _lastToastTicks, now);
                        MainHandler.Post(() =>
                        {
                            try
                            {
                                Toast.MakeText(_appContext, $"[{category}] {message}", ToastLength.Short)?.Show();
                            }
                            catch (Exception)
                            {
                            }
                        });
                    }
                }
            }
            catch (Exception)
            {
            }
        }
    }

    public static IReadOnlyList<EventLogEntry> GetEntriesSnapshot()
    {
        lock (Sync)
        {
            return Entries.ToList();
        }
    }

    public static string ExportText()
    {
        var sb = new StringBuilder();
        foreach (EventLogEntry entry in GetEntriesSnapshot())
        {
            sb.AppendLine(entry.FormatLine());
        }
        return sb.ToString();
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Entries.Clear();
        }
        Cleared?.Invoke(null, EventArgs.Empty);
    }
}
