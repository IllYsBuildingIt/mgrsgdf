using System.Text.Json;
using Android.App;
using Android.Content;
using Google.Android.Material.Dialog;
using Java.Net;

namespace MGRSGDF;

public sealed record AppUpdateCheckResult(
    bool Succeeded,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string DownloadUrl,
    string ReleasePageUrl,
    string ReleaseNotes,
    string ErrorMessage);

/// <summary>
/// Checks GitHub Releases API (https://api.github.com/repos/IllYsBuildingIt/mgrsgdf/releases/latest)
/// on explicit user request only (no background network calls or telemetry).
/// </summary>
public static class AppUpdateChecker
{
    public const string RepoSlug = "IllYsBuildingIt/mgrsgdf";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoSlug}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoSlug}/releases";

    public static Task<AppUpdateCheckResult> CheckLatestAsync(Context context, CancellationToken cancellationToken = default)
    {
        string currentVersion = PackageManagerHelper.GetPackageInfo(
            context,
            context.PackageName ?? "com.mgrsgdf.app")?.VersionName ?? "1.0.0";

        return Task.Run(() => FetchLatestBlocking(currentVersion, cancellationToken), cancellationToken);
    }

    public static void ShowUpdateDialog(Activity activity, AppUpdateCheckResult result)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        if (!result.Succeeded)
        {
            new MaterialAlertDialogBuilder(activity)
                .SetTitle("Update Check")
                ?.SetMessage(result.ErrorMessage)
                ?.SetNeutralButton("Open GitHub Releases", (_, _) =>
                    UiHelper.OpenExternalUrl(activity, ReleasesPageUrl, "GitHub Releases"))
                ?.SetPositiveButton("OK", (_, _) => { })
                ?.Show();
            return;
        }

        if (!result.UpdateAvailable)
        {
            UiHelper.ShowAlert(
                activity,
                "You're Up to Date",
                $"Installed version: v{result.CurrentVersion}\nLatest GitHub release: v{result.LatestVersion}");
            return;
        }

        string notes = string.IsNullOrWhiteSpace(result.ReleaseNotes)
            ? "A new signed release is available on GitHub."
            : result.ReleaseNotes.Trim();
        if (notes.Length > 500)
            notes = $"{notes[..497]}...";

        new MaterialAlertDialogBuilder(activity)
            .SetTitle($"Update Available: v{result.LatestVersion}")
            ?.SetMessage($"Installed: v{result.CurrentVersion}\nLatest: v{result.LatestVersion}\n\n{notes}")
            ?.SetNegativeButton("Later", (_, _) => { })
            ?.SetNeutralButton("Release Page", (_, _) =>
                UiHelper.OpenExternalUrl(activity, result.ReleasePageUrl, "GitHub Releases"))
            ?.SetPositiveButton("Download APK", (_, _) =>
                UiHelper.OpenExternalUrl(activity, result.DownloadUrl, "Download Update"))
            ?.Show();
    }

    private static AppUpdateCheckResult FetchLatestBlocking(string currentVersion, CancellationToken cancellationToken)
    {
        HttpURLConnection? conn = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = new URL(LatestReleaseApiUrl);
            conn = (HttpURLConnection?)url.OpenConnection()
                ?? throw new InvalidOperationException("Could not open HTTPS connection.");

            conn.RequestMethod = "GET";
            conn.ConnectTimeout = 10000;
            conn.ReadTimeout = 10000;
            conn.SetRequestProperty("Accept", "application/vnd.github+json");
            conn.SetRequestProperty("User-Agent", "MGRSGDF-Android/1.0");

            int code = (int)conn.ResponseCode;
            if (code == 404)
            {
                return new AppUpdateCheckResult(
                    false,
                    false,
                    currentVersion,
                    currentVersion,
                    ReleasesPageUrl,
                    ReleasesPageUrl,
                    string.Empty,
                    $"No releases published yet at github.com/{RepoSlug}/releases.");
            }

            if (code < 200 || code >= 300)
            {
                return new AppUpdateCheckResult(
                    false,
                    false,
                    currentVersion,
                    currentVersion,
                    ReleasesPageUrl,
                    ReleasesPageUrl,
                    string.Empty,
                    $"GitHub returned HTTP {code}. Check again shortly.");
            }

            using Stream? stream = conn.InputStream;
            if (stream == null)
                throw new InvalidOperationException("Empty response from GitHub.");

            using var reader = new System.IO.StreamReader(stream);
            string json = reader.ReadToEnd();
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            string rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl)
                ? (tagEl.GetString() ?? string.Empty)
                : string.Empty;
            string latestVersion = NormalizeVersionString(rawTag);
            if (string.IsNullOrWhiteSpace(latestVersion))
                latestVersion = currentVersion;

            string releasePageUrl = root.TryGetProperty("html_url", out JsonElement htmlEl)
                ? (htmlEl.GetString() ?? ReleasesPageUrl)
                : ReleasesPageUrl;

            string body = root.TryGetProperty("body", out JsonElement bodyEl)
                ? (bodyEl.GetString() ?? string.Empty)
                : string.Empty;

            string apkUrl = releasePageUrl;
            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out JsonElement nameEl)
                        ? (nameEl.GetString() ?? string.Empty)
                        : string.Empty;
                    string dl = asset.TryGetProperty("browser_download_url", out JsonElement dlEl)
                        ? (dlEl.GetString() ?? string.Empty)
                        : string.Empty;

                    if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(dl))
                    {
                        apkUrl = dl;
                        break;
                    }
                }
            }

            bool isNewer = IsNewerVersion(latestVersion, NormalizeVersionString(currentVersion));
            return new AppUpdateCheckResult(
                true,
                isNewer,
                NormalizeVersionString(currentVersion),
                latestVersion,
                apkUrl,
                releasePageUrl,
                body,
                string.Empty);
        }
        catch (Exception ex)
        {
            return new AppUpdateCheckResult(
                false,
                false,
                currentVersion,
                currentVersion,
                ReleasesPageUrl,
                ReleasesPageUrl,
                string.Empty,
                $"Could not check GitHub for updates: {ex.Message}");
        }
        finally
        {
            try { conn?.Disconnect(); } catch { }
        }
    }

    private static string NormalizeVersionString(string raw)
    {
        string trimmed = raw.Trim().TrimStart('v', 'V');
        int dash = trimmed.IndexOf('-');
        if (dash > 0)
            trimmed = trimmed[..dash];
        return trimmed;
    }

    private static bool IsNewerVersion(string candidate, string current)
    {
        if (Version.TryParse(candidate, out Version? vNew) &&
            Version.TryParse(current, out Version? vCurr))
        {
            return vNew > vCurr;
        }
        return !string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase);
    }
}
