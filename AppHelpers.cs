using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using ColorStateList = Android.Content.Res.ColorStateList;
using Android.Graphics.Drawables;
using Android.Provider;
using Android.Text;
using Android.Views;
using Android.Widget;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.CheckBox;
using Google.Android.Material.Chip;
using Google.Android.Material.Color;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;
using MGRSGDF.Adb;
using ContextThemeWrapper = AndroidX.AppCompat.View.ContextThemeWrapper;
using DialogButtonType = Android.Content.DialogButtonType;

namespace MGRSGDF;

internal static class PackageManagerHelper
{
    public static IList<ApplicationInfo> GetInstalledApplicationsWithMetaData(PackageManager pm)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return pm.GetInstalledApplications(
                PackageManager.ApplicationInfoFlags.Of((long)PackageInfoFlags.MetaData));
        }

        return GetInstalledApplicationsLegacy(pm);
    }

    public static ApplicationInfo? GetApplicationInfo(PackageManager pm, string packageName)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                return pm.GetApplicationInfo(packageName, PackageManager.ApplicationInfoFlags.Of(0L));
            }

            return GetApplicationInfoLegacy(pm, packageName);
        }
        catch (PackageManager.NameNotFoundException)
        {
            return null;
        }
    }

    public static PackageInfo? GetPackageInfo(Context context, string packageName)
    {
        PackageManager? pm = context.PackageManager;
        if (pm == null)
            return null;

        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                return pm.GetPackageInfo(packageName, PackageManager.PackageInfoFlags.Of(0L));
            }

            return GetPackageInfoLegacy(pm, packageName);
        }
        catch (PackageManager.NameNotFoundException)
        {
            return null;
        }
    }

    public static string? ResolveDefaultHomePackage(Context context)
    {
        PackageManager? pm = context.PackageManager;
        if (pm == null)
            return null;

        var homeIntent = new Intent(Intent.ActionMain);
        homeIntent.AddCategory(Intent.CategoryHome);

        ResolveInfo? resolveInfo = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? pm.ResolveActivity(
                homeIntent,
                PackageManager.ResolveInfoFlags.Of((long)PackageInfoFlags.MatchDefaultOnly))
            : ResolveActivityLegacy(pm, homeIntent);

        return resolveInfo?.ActivityInfo?.PackageName;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static IList<ApplicationInfo> GetInstalledApplicationsLegacy(PackageManager pm)
    {
#pragma warning disable CS0618
        return pm.GetInstalledApplications(PackageInfoFlags.MetaData);
#pragma warning restore CS0618
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static ApplicationInfo? GetApplicationInfoLegacy(PackageManager pm, string packageName)
    {
#pragma warning disable CS0618
        return pm.GetApplicationInfo(packageName, 0);
#pragma warning restore CS0618
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static PackageInfo? GetPackageInfoLegacy(PackageManager pm, string packageName)
    {
#pragma warning disable CS0618
        return pm.GetPackageInfo(packageName, 0);
#pragma warning restore CS0618
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static ResolveInfo? ResolveActivityLegacy(PackageManager pm, Intent homeIntent)
    {
#pragma warning disable CS0618
        return pm.ResolveActivity(homeIntent, PackageInfoFlags.MatchDefaultOnly);
#pragma warning restore CS0618
    }
}

internal static class LauncherHelper
{
    public static bool IsGamingHomeDefault(Context context)
    {
        string? defaultHome = PackageManagerHelper.ResolveDefaultHomePackage(context);
        return !string.IsNullOrWhiteSpace(defaultHome) &&
               string.Equals(defaultHome, context.PackageName, StringComparison.Ordinal);
    }

    public static bool OpenHomeSettings(Context context)
    {
        if (TryStartSettingsAction(context, Settings.ActionHomeSettings))
            return true;

        return TryStartSettingsAction(context, Settings.ActionManageDefaultAppsSettings);
    }

    public static bool LaunchApp(Context context, string? packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return false;

        Intent? launchIntent = context.PackageManager?.GetLaunchIntentForPackage(packageName);
        if (launchIntent == null)
            return false;

        try
        {
            launchIntent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ResetTaskIfNeeded);
            context.StartActivity(launchIntent);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;
        }
    }

    public static bool LaunchAppAndTrimMemory(Context context, string? packageName)
    {
        AppIconCache.Clear();
        bool ok = LaunchApp(context, packageName);
        if (ok)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
        }
        return ok;
    }

    private static bool TryStartSettingsAction(Context context, string action)
    {
        try
        {
            var intent = new Intent(action);
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;
        }
    }
}

internal static class AppIconCache
{
    private const int MaxEntries = 200;
    private static readonly object Sync = new();
    private static readonly Dictionary<string, Drawable?> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> Order = new();

    public static void Clear()
    {
        lock (Sync)
        {
            Cache.Clear();
            Order.Clear();
        }
    }

    public static Drawable? GetIcon(Context context, string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return null;

        lock (Sync)
        {
            if (Cache.TryGetValue(packageName, out Drawable? cached))
                return cached;
        }

        Drawable? loaded = null;
        try
        {
            PackageManager? pm = context.PackageManager;
            if (pm != null)
            {
                ApplicationInfo? info = PackageManagerHelper.GetApplicationInfo(pm, packageName);
                loaded = info?.LoadIcon(pm);
            }
        }
        catch (Exception)
        {
        }

        lock (Sync)
        {
            if (!Cache.ContainsKey(packageName))
            {
                if (Order.Count >= MaxEntries && Order.TryDequeue(out string? oldest))
                {
                    Cache.Remove(oldest);
                }
                Order.Enqueue(packageName);
                Cache[packageName] = loaded;
            }
        }

        return loaded;
    }
}

internal static class UiHelper
{
    public static int Dp(Context context, int dp)
    {
        float density = context.Resources?.DisplayMetrics?.Density ?? 1f;
        return (int)MathF.Round(dp * density);
    }

    public static float DpF(Context context, float dp)
    {
        float density = context.Resources?.DisplayMetrics?.Density ?? 1f;
        return dp * density;
    }

    public static bool IsDarkMode(Context context)
    {
        var uiMode = context.Resources?.Configuration?.UiMode ?? Android.Content.Res.UiMode.NightUndefined;
        return (uiMode & Android.Content.Res.UiMode.NightMask) == Android.Content.Res.UiMode.NightYes;
    }

    public static Color ThemeColor(Context context, int attrResId, int fallbackColorResId)
    {
        int fallback = ContextCompat.GetColor(context, fallbackColorResId);
        int resolved = MaterialColors.GetColor(context, attrResId, fallback);
        return new Color(resolved);
    }

    public static Color BackgroundColor(Context context)
        => ThemeColor(context, Android.Resource.Attribute.ColorBackground, Resource.Color.mgrsgdf_bg);

    public static Color SurfaceColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSurface, Resource.Color.mgrsgdf_surface);

    public static Color SurfaceContainerLowColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSurfaceContainerLow, Resource.Color.mgrsgdf_surface_container_low);

    public static Color SurfaceContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSurfaceContainer, Resource.Color.mgrsgdf_surface_container);

    public static Color SurfaceContainerHighColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSurfaceContainerHigh, Resource.Color.mgrsgdf_surface_container_high);

    public static Color SurfaceVariantColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSurfaceVariant, Resource.Color.mgrsgdf_surface_variant);

    public static Color PrimaryColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorPrimary, Resource.Color.mgrsgdf_primary);

    public static Color OnPrimaryColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnPrimary, Resource.Color.mgrsgdf_on_primary);

    public static Color PrimaryContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorPrimaryContainer, Resource.Color.mgrsgdf_primary_container);

    public static Color OnPrimaryContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnPrimaryContainer, Resource.Color.mgrsgdf_on_primary_container);

    public static Color SecondaryColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSecondary, Resource.Color.mgrsgdf_secondary);

    public static Color OnSecondaryColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnSecondary, Resource.Color.mgrsgdf_on_secondary);

    public static Color SecondaryContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorSecondaryContainer, Resource.Color.mgrsgdf_secondary_container);

    public static Color OnSecondaryContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnSecondaryContainer, Resource.Color.mgrsgdf_on_secondary_container);

    public static Color TertiaryColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorTertiary, Resource.Color.mgrsgdf_tertiary);

    public static Color OnTertiaryColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnTertiary, Resource.Color.mgrsgdf_on_tertiary);

    public static Color TertiaryContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorTertiaryContainer, Resource.Color.mgrsgdf_tertiary_container);

    public static Color OnTertiaryContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnTertiaryContainer, Resource.Color.mgrsgdf_on_tertiary_container);

    public static Color OnSurfaceColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnSurface, Resource.Color.mgrsgdf_on_surface);

    public static Color OnSurfaceVariantColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnSurfaceVariant, Resource.Color.mgrsgdf_on_surface_variant);

    public static Color OutlineColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOutline, Resource.Color.mgrsgdf_outline);

    public static Color OutlineVariantColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOutlineVariant, Resource.Color.mgrsgdf_outline_variant);

    public static Color ErrorColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorError, Resource.Color.mgrsgdf_error);

    public static Color ErrorContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorErrorContainer, Resource.Color.mgrsgdf_error_container);

    public static Color OnErrorContainerColor(Context context)
        => ThemeColor(context, Resource.Attribute.colorOnErrorContainer, Resource.Color.mgrsgdf_on_error_container);

    public static GradientDrawable CreateRoundedBox(
        Context context,
        Color fillColor,
        Color? strokeColor = null,
        int radiusDp = 12,
        int strokeWidthDp = 1)
    {
        var drawable = new GradientDrawable();
        drawable.SetColor(fillColor);
        drawable.SetCornerRadius(DpF(context, radiusDp));
        if (strokeColor.HasValue)
        {
            drawable.SetStroke(Dp(context, strokeWidthDp), strokeColor.Value);
        }
        return drawable;
    }

    public static Drawable CreateScallopedDrawable(Color fillColor, int lobes = 12)
        => new ScallopedShapeDrawable(fillColor, lobes);

    public static MaterialCardView CreateCard(
        Context context,
        int paddingDp = 18,
        int cornerRadiusDp = 28,
        Color? backgroundColor = null,
        Color? strokeColor = null,
        bool outlined = false)
    {
        int pad = Dp(context, paddingDp);
        bool hasStroke = outlined || strokeColor.HasValue;
        var card = new MaterialCardView(context)
        {
            Radius = DpF(context, cornerRadiusDp),
            CardElevation = 0f,
            StrokeWidth = hasStroke ? Dp(context, 1) : 0,
            StrokeColor = (strokeColor ?? OutlineVariantColor(context)).ToArgb(),
            UseCompatPadding = false
        };
        card.SetCardBackgroundColor((backgroundColor ?? SurfaceContainerLowColor(context)).ToArgb());
        card.SetContentPadding(pad, pad, pad, pad);
        return card;
    }

    public static (LinearLayout Header, ImageView IconView, TextView TitleView, TextView SubtitleView) CreateCardIconHeader(
        Context context,
        int iconResId,
        Color badgeBgColor,
        Color iconTintColor,
        string title = "",
        string subtitle = "",
        bool scalloped = false)
    {
        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);

        int badgeSize = Dp(context, scalloped ? 46 : 42);
        int iconPad = Dp(context, scalloped ? 11 : 9);
        var iconView = new ImageView(context);
        iconView.SetImageResource(iconResId);
        iconView.SetColorFilter(iconTintColor);
        iconView.SetScaleType(ImageView.ScaleType.CenterInside);
        iconView.SetPadding(iconPad, iconPad, iconPad, iconPad);
        iconView.Background = scalloped
            ? CreateScallopedDrawable(badgeBgColor, lobes: 12)
            : CreateRoundedBox(context, badgeBgColor, radiusDp: 15);

        row.AddView(iconView, new LinearLayout.LayoutParams(badgeSize, badgeSize)
        {
            RightMargin = Dp(context, 14)
        });

        var col = new LinearLayout(context) { Orientation = Orientation.Vertical };
        var titleView = new TextView(context) { Text = title, TextSize = 16.5f };
        titleView.SetTextColor(OnSurfaceColor(context));
        titleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        col.AddView(titleView);

        var subtitleView = new TextView(context) { Text = subtitle, TextSize = 13f };
        subtitleView.SetTextColor(OnSurfaceVariantColor(context));
        subtitleView.SetPadding(0, Dp(context, 2), 0, 0);
        col.AddView(subtitleView);

        row.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        return (row, iconView, titleView, subtitleView);
    }

    public static MaterialButton CreateSquircleActionButton(
        Context context,
        int iconResId,
        Color? backgroundColor = null,
        Color? tintColor = null,
        string? contentDescription = null)
    {
        Color bg = backgroundColor ?? TertiaryContainerColor(context);
        Color fg = tintColor ?? OnTertiaryContainerColor(context);
        var button = new MaterialButton(context)
        {
            Text = string.Empty,
            CornerRadius = Dp(context, 16),
            BackgroundTintList = ColorStateList.ValueOf(bg),
            Elevation = 0f,
            ContentDescription = contentDescription ?? "Action"
        };
        button.SetIconResource(iconResId);
        button.IconTint = ColorStateList.ValueOf(fg);
        button.IconSize = Dp(context, 22);
        button.IconPadding = 0;
        button.IconGravity = MaterialButton.IconGravityTextStart;
        button.InsetTop = 0;
        button.InsetBottom = 0;
        int size = Dp(context, 46);
        button.SetMinimumWidth(size);
        button.SetMinimumHeight(size);
        button.SetPadding(0, 0, 0, 0);
        return button;
    }

    public static void OpenExternalUrl(Activity activity, string url, string label)
    {
        try
        {
            var intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(url));
            intent.AddFlags(ActivityFlags.NewTask);
            activity.StartActivity(intent);
        }
        catch (Exception)
        {
            if (activity.GetSystemService(Context.ClipboardService) is Android.Content.ClipboardManager cm)
            {
                cm.PrimaryClip = ClipData.NewPlainText(label, url);
            }
            ShowAlert(activity, label, $"Could not open browser directly. Link copied to clipboard:\n\n{url}");
        }
    }

    private sealed class ScallopedShapeDrawable : Drawable
    {
        private readonly Paint _paint;
        private readonly int _lobes;
        private readonly Android.Graphics.Path _path = new();

        public ScallopedShapeDrawable(Color fillColor, int lobes)
        {
            _paint = new Paint(PaintFlags.AntiAlias) { Color = fillColor };
            _paint.SetStyle(Paint.Style.Fill);
            _lobes = Math.Clamp(lobes, 6, 16);
        }

        public override int Opacity => (int)Format.Translucent;

        public override void SetAlpha(int alpha) => _paint.Alpha = alpha;

        public override void SetColorFilter(ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);

        protected override void OnBoundsChange(Rect bounds)
        {
            base.OnBoundsChange(bounds);
            RebuildPath(bounds);
        }

        public override void Draw(Canvas canvas)
        {
            if (_path.IsEmpty && Bounds.Width() > 0 && Bounds.Height() > 0)
            {
                RebuildPath(Bounds);
            }
            canvas.DrawPath(_path, _paint);
        }

        private void RebuildPath(Rect bounds)
        {
            _path.Reset();
            float cx = bounds.ExactCenterX();
            float cy = bounds.ExactCenterY();
            float maxR = MathF.Min(bounds.Width(), bounds.Height()) * 0.5f;
            if (maxR <= 1f)
                return;

            const int steps = 120;
            for (int i = 0; i <= steps; i++)
            {
                float theta = (i / (float)steps) * MathF.PI * 2f;
                float r = maxR * (0.91f + 0.09f * MathF.Cos(_lobes * theta));
                float x = cx + r * MathF.Cos(theta);
                float y = cy + r * MathF.Sin(theta);
                if (i == 0)
                    _path.MoveTo(x, y);
                else
                    _path.LineTo(x, y);
            }
            _path.Close();
        }
    }

    public static MaterialButton CreateFilledButton(
        Context context,
        string text,
        Color? backgroundColor = null,
        Color? textColor = null,
        int verticalPaddingDp = 11,
        int? iconResId = null)
    {
        Color bg = backgroundColor ?? PrimaryColor(context);
        Color fg = textColor ?? OnPrimaryColor(context);
        var button = new MaterialButton(context)
        {
            Text = text,
            TextSize = 14f,
            CornerRadius = Dp(context, 24),
            BackgroundTintList = ColorStateList.ValueOf(bg),
            Elevation = 0f
        };
        button.SetAllCaps(false);
        button.SetTextColor(fg);
        ApplyButtonIcon(context, button, iconResId, fg);
        int padH = Dp(context, 16);
        int padV = Dp(context, verticalPaddingDp);
        button.SetPadding(padH, padV, padH, padV);
        return button;
    }

    public static MaterialButton CreateTonalButton(
        Context context,
        string text,
        int verticalPaddingDp = 11,
        int? iconResId = null)
    {
        return CreateFilledButton(
            context,
            text,
            SecondaryContainerColor(context),
            OnSecondaryContainerColor(context),
            verticalPaddingDp,
            iconResId);
    }

    public static MaterialButton CreateOutlinedButton(
        Context context,
        string text,
        Color? borderColor = null,
        Color? textColor = null,
        int verticalPaddingDp = 11,
        int? iconResId = null)
    {
        Color fg = textColor ?? OnSurfaceColor(context);
        var button = new MaterialButton(context)
        {
            Text = text,
            TextSize = 13.5f,
            CornerRadius = Dp(context, 24),
            BackgroundTintList = ColorStateList.ValueOf(Color.Transparent),
            StrokeWidth = Dp(context, 1),
            StrokeColor = ColorStateList.ValueOf(borderColor ?? OutlineVariantColor(context)),
            Elevation = 0f
        };
        button.SetAllCaps(false);
        button.SetTextColor(fg);
        ApplyButtonIcon(context, button, iconResId, fg);
        int padH = Dp(context, 16);
        int padV = Dp(context, verticalPaddingDp);
        button.SetPadding(padH, padV, padH, padV);
        return button;
    }

    private static void ApplyButtonIcon(Context context, MaterialButton button, int? iconResId, Color tintColor)
    {
        if (!iconResId.HasValue)
            return;

        button.SetIconResource(iconResId.Value);
        button.IconTint = ColorStateList.ValueOf(tintColor);
        button.IconSize = Dp(context, 18);
        button.IconPadding = Dp(context, 8);
    }

    public static ScrollView CreateTopAnchoredScrollView(Context context)
    {
        var scroll = new ScrollView(context)
        {
            FillViewport = true,
            FocusableInTouchMode = true,
            DescendantFocusability = DescendantFocusability.BeforeDescendants
        };
        scroll.RequestFocus();
        return scroll;
    }

    public static Chip CreateFilterChip(Context context, string text, bool initialChecked, Action<bool> onChanged)
    {
        var themed = new ContextThemeWrapper(context, Resource.Style.Widget_Material3_Chip_Filter);
        var chip = new Chip(themed)
        {
            Text = text,
            Checkable = true,
            Checked = initialChecked
        };
        chip.SetEnsureMinTouchTargetSize(true);

        int[][] states =
        {
            new[] { Android.Resource.Attribute.StateChecked },
            Array.Empty<int>()
        };
        chip.ChipBackgroundColor = new ColorStateList(states, new[]
        {
            SecondaryContainerColor(context).ToArgb(),
            SurfaceContainerLowColor(context).ToArgb()
        });
        chip.SetTextColor(new ColorStateList(states, new[]
        {
            OnSecondaryContainerColor(context).ToArgb(),
            OnSurfaceVariantColor(context).ToArgb()
        }));
        chip.ChipStrokeColor = new ColorStateList(states, new[]
        {
            SecondaryContainerColor(context).ToArgb(),
            OutlineVariantColor(context).ToArgb()
        });
        chip.ChipStrokeWidth = DpF(context, 1);

        chip.CheckedChange += (_, args) => onChanged(args.IsChecked);
        return chip;
    }

    public static (MaterialCardView BarCard, EditText Input, ImageButton ClearButton) CreateSearchBar(
        Context context,
        string hint)
    {
        var bar = new MaterialCardView(context)
        {
            Radius = DpF(context, 28),
            CardElevation = 0f,
            StrokeWidth = 0,
            UseCompatPadding = false
        };
        bar.SetCardBackgroundColor(SurfaceContainerHighColor(context).ToArgb());

        var row = new LinearLayout(context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Dp(context, 16), Dp(context, 4), Dp(context, 8), Dp(context, 4));
        row.SetMinimumHeight(Dp(context, 52));

        var searchIcon = new ImageView(context);
        searchIcon.SetImageResource(Resource.Drawable.ic_search_24);
        searchIcon.SetColorFilter(OnSurfaceVariantColor(context));
        int iconSize = Dp(context, 20);
        row.AddView(searchIcon, new LinearLayout.LayoutParams(iconSize, iconSize)
        {
            RightMargin = Dp(context, 12)
        });

        var input = new EditText(context)
        {
            Hint = hint,
            TextSize = 15f,
            InputType = InputTypes.ClassText,
            ImeOptions = Android.Views.InputMethods.ImeAction.Search,
            Background = null
        };
        input.SetSingleLine(true);
        input.SetTextColor(OnSurfaceColor(context));
        input.SetHintTextColor(OnSurfaceVariantColor(context));
        input.SetPadding(0, Dp(context, 6), 0, Dp(context, 6));
        row.AddView(input, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

        var clearBtn = new ImageButton(context)
        {
            Background = null,
            Visibility = ViewStates.Gone,
            ContentDescription = "Clear search"
        };
        clearBtn.SetImageResource(Resource.Drawable.ic_close_24);
        clearBtn.SetColorFilter(OnSurfaceVariantColor(context));
        int btnSize = Dp(context, 36);
        int btnPad = Dp(context, 8);
        clearBtn.SetPadding(btnPad, btnPad, btnPad, btnPad);
        clearBtn.Click += (_, _) => input.Text = string.Empty;
        input.TextChanged += (_, _) =>
        {
            clearBtn.Visibility = string.IsNullOrEmpty(input.Text) ? ViewStates.Gone : ViewStates.Visible;
        };
        row.AddView(clearBtn, new LinearLayout.LayoutParams(btnSize, btnSize));

        bar.AddView(row);
        return (bar, input, clearBtn);
    }

    public static (LinearLayout Row, MaterialSwitch Switch, TextView TitleView, TextView? SubtitleView) CreateSwitchRow(
        Context context,
        string title,
        string? subtitle,
        bool initialChecked,
        Action<bool> onChanged)
    {
        var row = new LinearLayout(context)
        {
            Orientation = Orientation.Horizontal
        };
        row.SetGravity(GravityFlags.CenterVertical);
        int padV = Dp(context, 8);
        row.SetPadding(0, padV, 0, padV);

        var textCol = new LinearLayout(context)
        {
            Orientation = Orientation.Vertical
        };

        var titleView = new TextView(context)
        {
            Text = title,
            TextSize = 14.5f
        };
        titleView.SetTextColor(OnSurfaceColor(context));
        titleView.SetTypeface(titleView.Typeface, TypefaceStyle.Bold);
        textCol.AddView(titleView);

        TextView? subtitleView = null;
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            subtitleView = new TextView(context)
            {
                Text = subtitle,
                TextSize = 12.5f
            };
            subtitleView.SetTextColor(OnSurfaceVariantColor(context));
            textCol.AddView(subtitleView);
        }

        row.AddView(textCol, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = Dp(context, 12)
        });

        var toggle = new MaterialSwitch(context)
        {
            Checked = initialChecked
        };
        bool suppress = false;
        toggle.CheckedChange += (_, args) =>
        {
            if (!suppress)
                onChanged(args.IsChecked);
        };
        row.Click += (_, _) =>
        {
            suppress = true;
            bool next = !toggle.Checked;
            toggle.Checked = next;
            suppress = false;
            onChanged(next);
        };

        row.AddView(toggle, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent));

        return (row, toggle, titleView, subtitleView);
    }

    public static TextView CreateSectionHeader(Context context, string title)
    {
        var header = new TextView(context)
        {
            Text = title.ToUpperInvariant(),
            TextSize = 11.5f
        };
        header.SetTextColor(PrimaryColor(context));
        header.SetTypeface(header.Typeface, TypefaceStyle.Bold);
        header.SetPadding(Dp(context, 4), Dp(context, 10), Dp(context, 4), Dp(context, 6));
        return header;
    }

    public static View CreateDivider(Context context)
    {
        var divider = new View(context);
        Color outline = OutlineVariantColor(context);
        divider.SetBackgroundColor(Color.Argb(120, outline.R, outline.G, outline.B));
        divider.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            Math.Max(1, Dp(context, 1)));
        return divider;
    }

    public static (TextInputLayout Layout, TextInputEditText Input) CreateTextInput(
        Context context,
        string hint,
        string initialText = "",
        InputTypes inputType = InputTypes.ClassText)
    {
        var themedContext = new ContextThemeWrapper(context, Resource.Style.Widget_Material3_TextInputLayout_OutlinedBox);
        var layout = new TextInputLayout(themedContext)
        {
            Hint = hint,
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline
        };
        float radius = DpF(context, 14);
        layout.SetBoxCornerRadii(radius, radius, radius, radius);

        var editText = new TextInputEditText(themedContext)
        {
            Text = initialText,
            InputType = inputType,
            TextSize = 14.5f
        };
        editText.SetTextColor(OnSurfaceColor(context));
        editText.SetSingleLine(true);

        layout.AddView(editText, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        return (layout, editText);
    }

    public static void ApplyDarkSystemBars(Activity activity, Color barColor)
    {
        ApplySystemBars(activity, barColor);
    }

    public static void ApplySystemBars(Activity activity, Color? surfaceColor = null)
    {
        Window? window = activity.Window;
        if (window == null)
            return;

        Color barColor = surfaceColor ?? BackgroundColor(activity);
        if (OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            window.DecorView.SetBackgroundColor(barColor);
        }
        else
        {
            SetLegacySystemBarColors(window, barColor);
        }

        var controller = WindowCompat.GetInsetsController(window, window.DecorView);
        if (controller != null)
        {
            bool useLightBarIcons = !IsDarkMode(activity);
            controller.AppearanceLightStatusBars = useLightBarIcons;
            controller.AppearanceLightNavigationBars = useLightBarIcons;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1422:Validate platform compatibility")]
    private static void SetLegacySystemBarColors(Window window, Color barColor)
    {
#pragma warning disable CS0618
        window.SetStatusBarColor(barColor);
        window.SetNavigationBarColor(barColor);
#pragma warning restore CS0618
    }

    public static void ApplySystemBarInsetsPadding(View root, int basePaddingPx)
    {
        root.SetPadding(basePaddingPx, basePaddingPx, basePaddingPx, basePaddingPx);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            root.SetOnApplyWindowInsetsListener(new SystemBarInsetsPaddingListener(basePaddingPx));
        }
        else
        {
            root.SetFitsSystemWindows(true);
        }
    }

    public static void ShowAlert(Activity activity, string title, string message)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        new MaterialAlertDialogBuilder(activity)
            .SetTitle(title)
            ?.SetMessage(message)
            ?.SetPositiveButton("OK", (_, _) => { })
            ?.Show();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private sealed class SystemBarInsetsPaddingListener : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        private readonly int _basePaddingPx;

        public SystemBarInsetsPaddingListener(int basePaddingPx)
        {
            _basePaddingPx = basePaddingPx;
        }

        public WindowInsets OnApplyWindowInsets(View? v, WindowInsets? insets)
        {
            if (v != null && insets != null)
            {
                Insets sysBars = insets.GetInsets(WindowInsets.Type.SystemBars());
                v.SetPadding(
                    _basePaddingPx + sysBars.Left,
                    _basePaddingPx + sysBars.Top,
                    _basePaddingPx + sysBars.Right,
                    _basePaddingPx + sysBars.Bottom);
            }

            return insets ?? new WindowInsets.Builder().Build();
        }
    }
}

internal static class EngineUiHelper
{
    public const int NotificationPermissionRequestCode = 2002;

    public static bool IsDeveloperOptionsEnabled(Context context)
    {
        try
        {
            return Settings.Global.GetInt(
                context.ContentResolver,
                Settings.Global.DevelopmentSettingsEnabled,
                0) != 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static void StartWirelessPairingFlow(
        Activity activity,
        AdbShellRunner adbRunner,
        Action onManualCompleted)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        if (!IsDeveloperOptionsEnabled(activity))
        {
            new MaterialAlertDialogBuilder(activity)
                .SetTitle("Enable Developer Options First")
                ?.SetMessage(
                    "To use Wireless Debugging, enable Developer Options first:\n\n" +
                    "Open Android Settings -> About phone -> tap 'Build number' 7 times, then come back and tap Pair.")
                ?.SetNegativeButton("Cancel", (_, _) => { })
                ?.SetNeutralButton("Manual Mode", (_, _) => ShowPairWirelessDebuggingDialog(activity, adbRunner, onManualCompleted))
                ?.SetPositiveButton("Continue Anyway", (_, _) => ProceedWithNotificationCheck(activity, adbRunner, onManualCompleted))
                ?.Show();
            return;
        }

        ProceedWithNotificationCheck(activity, adbRunner, onManualCompleted);
    }

    public static void HandleNotificationPermissionResult(
        Activity activity,
        int requestCode,
        AdbShellRunner adbRunner,
        Action onManualCompleted)
    {
        if (requestCode != NotificationPermissionRequestCode)
            return;

        if (!OperatingSystem.IsAndroidVersionAtLeast(33) ||
            ContextCompat.CheckSelfPermission(activity, Android.Manifest.Permission.PostNotifications) == Permission.Granted)
        {
            BeginNotificationPairingAndOpenSettings(activity);
        }
        else
        {
            Toast.MakeText(
                activity,
                "Notification permission denied — opening Manual / Split-Screen pairing.",
                ToastLength.Short)?.Show();
            ShowPairWirelessDebuggingDialog(activity, adbRunner, onManualCompleted);
        }
    }

    public static void BeginNotificationPairingAndOpenSettings(Context context)
    {
        AdbPairingService.Start(context);
        Toast.MakeText(
            context,
            "Pairing notification active! Enable Wireless debugging -> 'Pair device with pairing code'.",
            ToastLength.Long)?.Show();

        if (!AdbShellRunner.OpenWirelessDebuggingSettings(context))
        {
            Toast.MakeText(context, "Open Developer Options -> Wireless debugging manually.", ToastLength.Short)?.Show();
        }
    }

    private static void ProceedWithNotificationCheck(
        Activity activity,
        AdbShellRunner adbRunner,
        Action onManualCompleted)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) ||
            ContextCompat.CheckSelfPermission(activity, Android.Manifest.Permission.PostNotifications) == Permission.Granted)
        {
            BeginNotificationPairingAndOpenSettings(activity);
            return;
        }

        new MaterialAlertDialogBuilder(activity)
            .SetTitle("Notification Permission Needed")
            ?.SetMessage(
                "Android closes the 6-digit pairing dialog if you switch away from Settings.\n\n" +
                "Allowing notifications lets MGRSGDF put a reply box in your notification shade so you can enter the 6-digit code directly without leaving Settings.")
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.SetNeutralButton("Manual / Split-Screen", (_, _) => ShowPairWirelessDebuggingDialog(activity, adbRunner, onManualCompleted))
            ?.SetPositiveButton("Allow & Pair", (_, _) =>
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                {
                    activity.RequestPermissions(
                        new[] { Android.Manifest.Permission.PostNotifications },
                        NotificationPermissionRequestCode);
                }
            })
            ?.Show();
    }

    private static void OpenWirelessDebuggingSplitScreen(Activity activity)
    {
        try
        {
            var intent = new Intent(Settings.ActionApplicationDevelopmentSettings);
            intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.LaunchAdjacent);
            activity.StartActivity(intent);
        }
        catch (Exception)
        {
            AdbShellRunner.OpenWirelessDebuggingSettings(activity);
        }
    }

    public static void ShowPrimaryTargetGameDialog(
        Activity activity,
        FreezeManager freezeManager,
        AppSettings settings,
        Action onUpdated)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        IReadOnlyList<LaunchableAppInfo> allCandidates = freezeManager.GetLaunchableTargetCandidates();
        if (allCandidates.Count == 0)
        {
            UiHelper.ShowAlert(activity, "No Launchable Apps", "No launchable applications were found on this device.");
            return;
        }

        var container = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical
        };
        int pad = UiHelper.Dp(activity, 16);
        container.SetPadding(pad, UiHelper.Dp(activity, 8), pad, 0);

        (TextInputLayout searchLayout, TextInputEditText searchInput) =
            UiHelper.CreateTextInput(activity, "Search games or apps...");
        container.AddView(searchLayout, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        var listView = new ListView(activity)
        {
            DividerHeight = 0,
            Divider = null
        };

        var filtered = new List<LaunchableAppInfo>(allCandidates);
        string? currentPrimary = settings.PrimaryTargetGame;
        var adapter = new CandidateListAdapter(activity, filtered, currentPrimary);
        listView.Adapter = adapter;

        container.AddView(listView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            UiHelper.Dp(activity, 340)));

        searchInput.TextChanged += (_, _) =>
        {
            string q = searchInput.Text?.Trim() ?? string.Empty;
            filtered.Clear();
            foreach (LaunchableAppInfo app in allCandidates)
            {
                if (string.IsNullOrEmpty(q) ||
                    app.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    app.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Add(app);
                }
            }
            adapter.NotifyDataSetChanged();
        };

        var builder = new MaterialAlertDialogBuilder(activity)
            .SetTitle("Select Primary Target Game")
            ?.SetView(container)
            ?.SetNegativeButton("Cancel", (_, _) => { });

        if (!string.IsNullOrWhiteSpace(currentPrimary))
        {
            builder?.SetNeutralButton("Clear Primary", (_, _) =>
            {
                settings.PrimaryTargetGame = null;
                onUpdated();
            });
        }

        AndroidX.AppCompat.App.AlertDialog? dialog = builder?.Show();
        if (dialog == null)
            return;

        listView.ItemClick += (_, args) =>
        {
            if (args.Position < 0 || args.Position >= filtered.Count)
                return;

            LaunchableAppInfo picked = filtered[args.Position];
            settings.PrimaryTargetGame = picked.PackageName;
            dialog.Dismiss();
            onUpdated();
        };
    }

    public static void ShowProtectedPackagesDialog(
        Activity activity,
        FreezeManager freezeManager,
        AppSettings settings,
        bool targetGamesMode,
        Action onSaved)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        IReadOnlyList<LaunchableAppInfo> candidates = freezeManager.GetLaunchableTargetCandidates();
        HashSet<string> workingSet = targetGamesMode
            ? settings.GetTargetGames()
            : settings.GetWhitelistedPackages();

        if (targetGamesMode && !string.IsNullOrWhiteSpace(settings.PrimaryTargetGame))
            workingSet.Add(settings.PrimaryTargetGame);

        var container = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical
        };
        int pad = UiHelper.Dp(activity, 16);
        container.SetPadding(pad, UiHelper.Dp(activity, 8), pad, 0);

        var helperText = new TextView(activity)
        {
            Text = targetGamesMode
                ? "All checked games/apps stay excluded from freezing when boosting."
                : "Checked apps are always protected from freezing regardless of profile selection.",
            TextSize = 12.5f
        };
        helperText.SetTextColor(UiHelper.OnSurfaceVariantColor(activity));
        helperText.SetPadding(0, 0, 0, UiHelper.Dp(activity, 8));
        container.AddView(helperText);

        (TextInputLayout searchLayout, TextInputEditText searchInput) =
            UiHelper.CreateTextInput(activity, "Filter apps...");
        container.AddView(searchLayout, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 8)
        });

        var listView = new ListView(activity)
        {
            DividerHeight = 0,
            Divider = null
        };

        var filtered = new List<LaunchableAppInfo>(candidates);
        var adapter = new MultiSelectCandidateAdapter(activity, filtered, workingSet);
        listView.Adapter = adapter;

        listView.ItemClick += (_, args) =>
        {
            if (args.Position < 0 || args.Position >= filtered.Count)
                return;

            string pkg = filtered[args.Position].PackageName;
            if (!workingSet.Add(pkg))
                workingSet.Remove(pkg);

            adapter.NotifyDataSetChanged();
        };

        searchInput.TextChanged += (_, _) =>
        {
            string q = searchInput.Text?.Trim() ?? string.Empty;
            filtered.Clear();
            foreach (LaunchableAppInfo app in candidates)
            {
                if (string.IsNullOrEmpty(q) ||
                    app.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    app.PackageName.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Add(app);
                }
            }
            adapter.NotifyDataSetChanged();
        };

        container.AddView(listView, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            UiHelper.Dp(activity, 320)));

        string title = targetGamesMode ? "Manage Target Games" : "Protected Whitelist";
        new MaterialAlertDialogBuilder(activity)
            .SetTitle(title)
            ?.SetView(container)
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.SetPositiveButton("Save", (_, _) =>
            {
                if (targetGamesMode)
                    settings.SetTargetGames(workingSet);
                else
                    settings.SetWhitelistedPackages(workingSet);
                onSaved();
            })
            ?.Show();
    }

    public static void ShowPairWirelessDebuggingDialog(
        Activity activity,
        AdbShellRunner adbRunner,
        Action onCompleted)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        var dialogCts = new CancellationTokenSource();
        CancellationTokenSource? discoveryCts = null;

        var root = new ScrollView(activity);
        var container = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical
        };
        int pad = UiHelper.Dp(activity, 18);
        container.SetPadding(pad, UiHelper.Dp(activity, 8), pad, UiHelper.Dp(activity, 4));
        root.AddView(container);

        var instructions = new TextView(activity)
        {
            Text = "1. Tap Open Wireless Debugging.\n" +
                   "2. Turn ON Wireless debugging and tap 'Pair device with pairing code'.\n" +
                   "3. Confirm the discovered port and enter the 6-digit pairing code.",
            TextSize = 13f
        };
        instructions.SetTextColor(UiHelper.OnSurfaceVariantColor(activity));
        container.AddView(instructions, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        var quickButtons = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal
        };

        MaterialButton openSettingsButton = UiHelper.CreateTonalButton(activity, "Split-Screen Dev Opts", 8);
        openSettingsButton.TextSize = 12f;
        openSettingsButton.Click += (_, _) => OpenWirelessDebuggingSplitScreen(activity);
        quickButtons.AddView(openSettingsButton, new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1f)
        {
            RightMargin = UiHelper.Dp(activity, 6)
        });

        MaterialButton rescanButton = UiHelper.CreateOutlinedButton(activity, "Scan mDNS", verticalPaddingDp: 8);
        rescanButton.TextSize = 12f;
        quickButtons.AddView(rescanButton, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent));

        container.AddView(quickButtons, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        var discoveryStatus = new TextView(activity)
        {
            Text = "Searching local network for _adb-tls-pairing._tcp...",
            TextSize = 12.5f
        };
        discoveryStatus.SetTextColor(UiHelper.PrimaryColor(activity));
        container.AddView(discoveryStatus, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        var hostPortRow = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal
        };

        (TextInputLayout hostLayout, TextInputEditText hostInput) =
            UiHelper.CreateTextInput(activity, "Host / IP", "127.0.0.1");
        hostPortRow.AddView(hostLayout, new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1.4f)
        {
            RightMargin = UiHelper.Dp(activity, 8)
        });

        (TextInputLayout portLayout, TextInputEditText portInput) =
            UiHelper.CreateTextInput(activity, "Pairing Port", string.Empty, InputTypes.ClassNumber);
        hostPortRow.AddView(portLayout, new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1f));

        container.AddView(hostPortRow, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        (TextInputLayout codeLayout, TextInputEditText codeInput) =
            UiHelper.CreateTextInput(activity, "6-Digit Pairing Code", string.Empty, InputTypes.ClassNumber);
        codeInput.SetFilters(new IInputFilter[] { new InputFilterLengthFilter(6) });
        container.AddView(codeLayout, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        var progressBar = new ProgressBar(activity)
        {
            Visibility = ViewStates.Gone,
            Indeterminate = true
        };
        container.AddView(progressBar, new LinearLayout.LayoutParams(
            UiHelper.Dp(activity, 28),
            UiHelper.Dp(activity, 28))
        {
            Gravity = GravityFlags.CenterHorizontal,
            BottomMargin = UiHelper.Dp(activity, 6)
        });

        AndroidX.AppCompat.App.AlertDialog? dialog = new MaterialAlertDialogBuilder(activity)
            .SetTitle("Manual / Split-Screen Pairing")
            ?.SetView(root)
            ?.SetNegativeButton("Cancel", (_, _) => { })
            ?.SetNeutralButton("Use Notification", (_, _) => StartWirelessPairingFlow(activity, adbRunner, onCompleted))
            ?.SetPositiveButton("Pair & Start", (_, _) => { })
            ?.Create();

        if (dialog == null)
        {
            dialogCts.Dispose();
            return;
        }

        async Task RunDiscoveryAsync()
        {
            discoveryCts?.Cancel();
            discoveryCts?.Dispose();
            discoveryCts = CancellationTokenSource.CreateLinkedTokenSource(dialogCts.Token);
            CancellationToken token = discoveryCts.Token;

            discoveryStatus.SetTextColor(UiHelper.PrimaryColor(activity));
            discoveryStatus.Text = "Scanning mDNS for _adb-tls-pairing._tcp...";
            try
            {
                AdbServiceEndpoint? found = await adbRunner.DiscoverPairingEndpointAsync(
                    TimeSpan.FromSeconds(12),
                    token);

                if (token.IsCancellationRequested || activity.IsFinishing || activity.IsDestroyed)
                    return;

                activity.RunOnUiThread(() =>
                {
                    if (found != null)
                    {
                        hostInput.Text = found.Host;
                        portInput.Text = found.Port.ToString();
                        discoveryStatus.SetTextColor(UiHelper.SecondaryColor(activity));
                        discoveryStatus.Text = $"Discovered pairing endpoint: {found.Host}:{found.Port}";
                    }
                    else
                    {
                        discoveryStatus.SetTextColor(UiHelper.OnSurfaceVariantColor(activity));
                        discoveryStatus.Text = "No pairing broadcast detected yet. Tap 'Pair device with pairing code' in Developer Options, then tap Scan mDNS.";
                    }
                });
            }
            catch (System.OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                activity.RunOnUiThread(() =>
                {
                    discoveryStatus.SetTextColor(UiHelper.ErrorColor(activity));
                    discoveryStatus.Text = $"mDNS scan error: {ex.Message}";
                });
            }
        }

        rescanButton.Click += (_, _) => _ = RunDiscoveryAsync();

        dialog.DismissEvent += (_, _) =>
        {
            dialogCts.Cancel();
            discoveryCts?.Dispose();
            dialogCts.Dispose();
        };

        dialog.Show();

        Button? positiveButton = dialog.GetButton((int)DialogButtonType.Positive);
        Button? negativeButton = dialog.GetButton((int)DialogButtonType.Negative);
        if (positiveButton != null)
        {
            positiveButton.Click += async (_, _) =>
            {
                string host = hostInput.Text?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(host))
                    host = "127.0.0.1";

                if (!int.TryParse(portInput.Text?.Trim(), out int port) || port <= 0 || port > 65535)
                {
                    portLayout.Error = "Valid port required";
                    return;
                }
                portLayout.Error = null;

                string code = codeInput.Text?.Trim() ?? string.Empty;
                if (code.Length != 6)
                {
                    codeLayout.Error = "Enter 6-digit code";
                    return;
                }
                codeLayout.Error = null;

                positiveButton.Enabled = false;
                if (negativeButton != null) negativeButton.Enabled = false;
                rescanButton.Enabled = false;
                progressBar.Visibility = ViewStates.Visible;
                discoveryStatus.SetTextColor(UiHelper.PrimaryColor(activity));
                discoveryStatus.Text = $"Pairing via SPAKE2/TLS 1.3 with {host}:{port}...";

                try
                {
                    await adbRunner.PairAsync(host, port, code, dialogCts.Token);

                    discoveryStatus.Text = "Paired! Starting ShellUserService daemon over Wireless ADB...";
                    ShellResult startResult = await adbRunner.StartEngineAsync(cancellationToken: dialogCts.Token);

                    dialog.Dismiss();
                    onCompleted();

                    if (startResult.IsSuccess)
                    {
                        UiHelper.ShowAlert(activity, "Built-In Engine Active", startResult.StandardOutput);
                    }
                    else
                    {
                        UiHelper.ShowAlert(
                            activity,
                            "Paired Successfully",
                            $"Wireless Debugging key trusted.\n\nStart Engine note: {startResult.GetDiagnosticSummary()}\n\nEnsure Wireless Debugging stays ON and tap Start Engine.");
                    }
                }
                catch (System.OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    progressBar.Visibility = ViewStates.Gone;
                    positiveButton.Enabled = true;
                    if (negativeButton != null) negativeButton.Enabled = true;
                    rescanButton.Enabled = true;
                    discoveryStatus.SetTextColor(UiHelper.ErrorColor(activity));
                    discoveryStatus.Text = $"Pairing failed: {ex.Message}";
                }
            };
        }

        _ = RunDiscoveryAsync();
    }

    public static void ShowPcUsbSetupDialog(
        Activity activity,
        AdbShellRunner adbRunner,
        Action onConnected)
    {
        if (activity.IsFinishing || activity.IsDestroyed)
            return;

        string pkg = activity.PackageName ?? "com.mgrsgdf.app";
        string pcCommand =
            $"adb tcpip 5555 && adb shell cmd deviceidle whitelist +{pkg} && adb shell am set-standby-bucket {pkg} active";

        var container = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        int pad = UiHelper.Dp(activity, 18);
        container.SetPadding(pad, UiHelper.Dp(activity, 10), pad, UiHelper.Dp(activity, 6));

        var intro = new TextView(activity)
        {
            Text =
                "Works on ANY Android phone (Android 8–16) with ZERO Wi-Fi required:\n\n" +
                "1. Connect phone to PC via USB cable (enable USB Debugging in Developer Options).\n" +
                "2. Run the command below on your PC (or run pc-tools/mgrsgdf-pc-boost.bat / .sh).\n" +
                "3. Tap 'Connect USB TCP (5555)' below and accept 'Allow USB debugging' on your phone.",
            TextSize = 13f
        };
        intro.SetTextColor(UiHelper.OnSurfaceColor(activity));
        intro.SetPadding(0, 0, 0, UiHelper.Dp(activity, 10));
        container.AddView(intro);

        MaterialCardView cmdCard = UiHelper.CreateCard(
            activity,
            paddingDp: 12,
            cornerRadiusDp: 16,
            backgroundColor: UiHelper.SurfaceContainerHighColor(activity));
        var cmdText = new TextView(activity)
        {
            Text = pcCommand,
            TextSize = 11.5f
        };
        cmdText.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        cmdText.SetTextColor(UiHelper.PrimaryColor(activity));
        cmdText.SetTextIsSelectable(true);
        cmdCard.AddView(cmdText);
        container.AddView(cmdCard, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 10)
        });

        MaterialButton copyBtn = UiHelper.CreateTonalButton(
            activity,
            "Copy PC Command",
            9,
            Resource.Drawable.ic_content_copy_24);
        copyBtn.Click += (_, _) =>
        {
            if (activity.GetSystemService(Context.ClipboardService) is Android.Content.ClipboardManager cm)
            {
                cm.PrimaryClip = ClipData.NewPlainText("MGRSGDF PC ADB Setup", pcCommand);
                Toast.MakeText(activity, "Copied PC ADB command.", ToastLength.Short)?.Show();
            }
        };
        container.AddView(copyBtn, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = UiHelper.Dp(activity, 8)
        });

        var statusLabel = new TextView(activity)
        {
            Text = "Tip: After connecting once, you can unplug USB and keep using ADB offline until reboot.",
            TextSize = 12f
        };
        statusLabel.SetTextColor(UiHelper.OnSurfaceVariantColor(activity));
        container.AddView(statusLabel);

        AndroidX.AppCompat.App.AlertDialog? dlg = new MaterialAlertDialogBuilder(activity)
            .SetTitle("PC USB ADB Setup (Zero Wi-Fi)")
            ?.SetView(container)
            ?.SetNegativeButton("Close", (_, _) => { })
            ?.SetPositiveButton("Connect USB TCP (5555)", (_, _) => { })
            ?.Show();

        Button? connectBtn = dlg?.GetButton((int)DialogButtonType.Positive);
        if (connectBtn != null)
        {
            connectBtn.Click += async (_, _) =>
            {
                connectBtn.Enabled = false;
                statusLabel.SetTextColor(UiHelper.PrimaryColor(activity));
                statusLabel.Text = "Connecting to adbd on 127.0.0.1:5555 (tap Allow if prompted)...";

                ShellResult res = await adbRunner.StartEngineAsync("127.0.0.1", 5555);
                if (activity.IsFinishing || activity.IsDestroyed)
                    return;

                if (res.IsSuccess)
                {
                    Toast.MakeText(activity, res.StandardOutput, ToastLength.Short)?.Show();
                    dlg?.Dismiss();
                    onConnected();
                }
                else
                {
                    connectBtn.Enabled = true;
                    statusLabel.SetTextColor(UiHelper.ErrorColor(activity));
                    statusLabel.Text = $"Not reachable yet: {res.GetDiagnosticSummary()}";
                }
            };
        }
    }

    private sealed class CandidateListAdapter : BaseAdapter<LaunchableAppInfo>
    {
        private readonly Context _context;
        private readonly IReadOnlyList<LaunchableAppInfo> _items;
        private readonly string? _selectedPackage;

        public CandidateListAdapter(Context context, IReadOnlyList<LaunchableAppInfo> items, string? selectedPackage)
        {
            _context = context;
            _items = items;
            _selectedPackage = selectedPackage;
        }

        public override LaunchableAppInfo this[int position] => _items[position];
        public override int Count => _items.Count;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            LaunchableAppInfo item = _items[position];
            bool isSelected = string.Equals(item.PackageName, _selectedPackage, StringComparison.Ordinal);

            LinearLayout row;
            ImageView iconView;
            TextView badge;
            TextView title;
            TextView pkg;

            if (convertView is LinearLayout existing && existing.Tag is CandidateHolder holder)
            {
                row = existing;
                iconView = holder.Icon;
                badge = holder.Badge;
                title = holder.Title;
                pkg = holder.Pkg;
            }
            else
            {
                row = new LinearLayout(_context)
                {
                    Orientation = Orientation.Horizontal
                };
                row.SetGravity(GravityFlags.CenterVertical);
                int padH = UiHelper.Dp(_context, 6);
                int padV = UiHelper.Dp(_context, 10);
                row.SetPadding(padH, padV, padH, padV);

                int iconSize = UiHelper.Dp(_context, 36);
                iconView = new ImageView(_context);
                iconView.SetScaleType(ImageView.ScaleType.FitCenter);
                row.AddView(iconView, new LinearLayout.LayoutParams(iconSize, iconSize)
                {
                    RightMargin = UiHelper.Dp(_context, 12)
                });

                var col = new LinearLayout(_context)
                {
                    Orientation = Orientation.Vertical
                };

                title = new TextView(_context)
                {
                    TextSize = 14.5f
                };
                title.SetTypeface(title.Typeface, TypefaceStyle.Bold);
                col.AddView(title);

                pkg = new TextView(_context)
                {
                    TextSize = 11.5f
                };
                col.AddView(pkg);

                row.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                {
                    RightMargin = UiHelper.Dp(_context, 8)
                });

                badge = new TextView(_context)
                {
                    TextSize = 10.5f
                };
                badge.SetTypeface(badge.Typeface, TypefaceStyle.Bold);
                int bPadH = UiHelper.Dp(_context, 8);
                int bPadV = UiHelper.Dp(_context, 3);
                badge.SetPadding(bPadH, bPadV, bPadH, bPadV);
                row.AddView(badge);

                row.Tag = new CandidateHolder(iconView, badge, title, pkg);
            }

            Drawable? icon = AppIconCache.GetIcon(_context, item.PackageName);
            if (icon != null)
                iconView.SetImageDrawable(icon);
            else
                iconView.SetImageResource(item.IsGame ? Resource.Drawable.ic_sports_esports_24 : Resource.Drawable.ic_apps_24);

            badge.Text = item.IsGame ? "GAME" : "APP";
            if (item.IsGame)
            {
                badge.SetTextColor(UiHelper.OnSecondaryContainerColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SecondaryContainerColor(_context), radiusDp: 10);
            }
            else
            {
                badge.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                badge.Background = UiHelper.CreateRoundedBox(_context, UiHelper.SurfaceContainerHighColor(_context), radiusDp: 10);
            }

            title.Text = isSelected ? $"{item.DisplayName}  ✓" : item.DisplayName;
            title.SetTextColor(isSelected ? UiHelper.PrimaryColor(_context) : UiHelper.OnSurfaceColor(_context));
            pkg.Text = item.PackageName;
            pkg.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
            return row;
        }

        private sealed class CandidateHolder : Java.Lang.Object
        {
            public CandidateHolder(ImageView icon, TextView badge, TextView title, TextView pkg)
            {
                Icon = icon;
                Badge = badge;
                Title = title;
                Pkg = pkg;
            }

            public ImageView Icon { get; }
            public TextView Badge { get; }
            public TextView Title { get; }
            public TextView Pkg { get; }
        }
    }

    private sealed class MultiSelectCandidateAdapter : BaseAdapter<LaunchableAppInfo>
    {
        private readonly Context _context;
        private readonly IReadOnlyList<LaunchableAppInfo> _items;
        private readonly HashSet<string> _selected;

        public MultiSelectCandidateAdapter(
            Context context,
            IReadOnlyList<LaunchableAppInfo> items,
            HashSet<string> selected)
        {
            _context = context;
            _items = items;
            _selected = selected;
        }

        public override LaunchableAppInfo this[int position] => _items[position];
        public override int Count => _items.Count;
        public override long GetItemId(int position) => position;

        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            LaunchableAppInfo item = _items[position];
            bool checkedState = _selected.Contains(item.PackageName);

            LinearLayout row;
            MaterialCheckBox checkBox;
            ImageView iconView;
            TextView title;
            TextView subtitle;

            if (convertView is LinearLayout existing && existing.Tag is MultiHolder holder)
            {
                row = existing;
                checkBox = holder.CheckBox;
                iconView = holder.Icon;
                title = holder.Title;
                subtitle = holder.Subtitle;
            }
            else
            {
                row = new LinearLayout(_context)
                {
                    Orientation = Orientation.Horizontal
                };
                row.SetGravity(GravityFlags.CenterVertical);
                int padV = UiHelper.Dp(_context, 8);
                row.SetPadding(UiHelper.Dp(_context, 4), padV, UiHelper.Dp(_context, 4), padV);

                int iconSize = UiHelper.Dp(_context, 34);
                iconView = new ImageView(_context);
                iconView.SetScaleType(ImageView.ScaleType.FitCenter);
                row.AddView(iconView, new LinearLayout.LayoutParams(iconSize, iconSize)
                {
                    RightMargin = UiHelper.Dp(_context, 10)
                });

                var col = new LinearLayout(_context)
                {
                    Orientation = Orientation.Vertical
                };

                title = new TextView(_context) { TextSize = 14f };
                title.SetTextColor(UiHelper.OnSurfaceColor(_context));
                title.SetTypeface(title.Typeface, TypefaceStyle.Bold);
                col.AddView(title);

                subtitle = new TextView(_context) { TextSize = 11.5f };
                subtitle.SetTextColor(UiHelper.OnSurfaceVariantColor(_context));
                col.AddView(subtitle);

                row.AddView(col, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));

                checkBox = new MaterialCheckBox(_context)
                {
                    Focusable = false,
                    FocusableInTouchMode = false,
                    Clickable = false
                };
                row.AddView(checkBox, new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WrapContent,
                    ViewGroup.LayoutParams.WrapContent));

                row.Tag = new MultiHolder(checkBox, iconView, title, subtitle);
            }

            Drawable? icon = AppIconCache.GetIcon(_context, item.PackageName);
            if (icon != null)
                iconView.SetImageDrawable(icon);
            else
                iconView.SetImageResource(item.IsGame ? Resource.Drawable.ic_sports_esports_24 : Resource.Drawable.ic_apps_24);

            checkBox.Checked = checkedState;
            title.Text = item.IsGame ? $"{item.DisplayName}  •  Game" : item.DisplayName;
            subtitle.Text = item.PackageName;
            return row;
        }

        private sealed class MultiHolder : Java.Lang.Object
        {
            public MultiHolder(MaterialCheckBox checkBox, ImageView icon, TextView title, TextView subtitle)
            {
                CheckBox = checkBox;
                Icon = icon;
                Title = title;
                Subtitle = subtitle;
            }

            public MaterialCheckBox CheckBox { get; }
            public ImageView Icon { get; }
            public TextView Title { get; }
            public TextView Subtitle { get; }
        }
    }
}
