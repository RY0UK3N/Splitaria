using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace Splitaria.App;

internal static class ThemeManager
{
    public static bool IsDark { get; private set; }
    private static AppSettings? _settings;

    public static void StartFollowingSystem(AppSettings settings)
    {
        _settings = settings;
        SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
    }

    public static void StopFollowingSystem() => SystemEvents.UserPreferenceChanged -= SystemThemeChanged;

    public static void Apply(AppTheme preference)
    {
        IsDark = preference == AppTheme.Dark || preference == AppTheme.System && IsWindowsDark();
        Set("WindowBackgroundBrush", IsDark ? "#1F1F23" : "#FFFFFF");
        Set("SurfaceBrush", IsDark ? "#36363D" : "#FFFFFF");
        Set("TextBrush", IsDark ? "#F2F2F4" : "#202026");
        Set("MutedTextBrush", IsDark ? "#B8B8C2" : "#5D5D68");
        Set("ControlBackgroundBrush", IsDark ? "#2B2B30" : "#F3F3F7");
        Set("SoftBorderBrush", IsDark ? "#4A4A54" : "#E5E5EB");
        Set("HoverBrush", IsDark ? "#44444D" : "#E8E8EF");
        Set("PressedBrush", IsDark ? "#4F4F59" : "#DFDFE8");
        Set("InfoBackgroundBrush", IsDark ? "#302F48" : "#F0EFFB");
        Set("InfoTextBrush", IsDark ? "#B9B5FF" : "#5751A0");
        Set("ProgressTrackBrush", IsDark ? "#44444D" : "#E3E3EA");
        Set("DisabledButtonBrush", IsDark ? "#414148" : "#DEDDE9");
        Set("DisabledTextBrush", IsDark ? "#9A9AA5" : "#777582");
        Set("SuccessTextBrush", IsDark ? "#9DDBAD" : "#367A4C");
        Set("WarningTextBrush", IsDark ? "#F1C27D" : "#8F5319");
        Set("AttentionBrush", IsDark ? "#F1B45C" : "#C97A16");
        Set("LinkBrush", IsDark ? "#B9B5FF" : "#4F4BC4");
        Set("SuccessBackgroundBrush", IsDark ? "#263D2D" : "#E3F3E8");
        Set("VeilBrush", IsDark ? "#73000000" : "#33202026");
        Set("ErrorTextBrush", IsDark ? "#FFAAA3" : "#A14343");
        Set("ScrollThumbBrush", IsDark ? "#565660" : "#B8B8C3");
        Set("ScrollThumbHoverBrush", IsDark ? "#73737F" : "#8D8D9A");
        Set("ScrollThumbPressedBrush", IsDark ? "#8A85F5" : "#6F69EC");
    }

    private static void Set(string key, string color)
    {
        var converted = (Color)ColorConverter.ConvertFromString(color);
        if (Application.Current.Resources[key] is SolidColorBrush brush && !brush.IsFrozen)
            brush.Color = converted;
        else
            Application.Current.Resources[key] = new SolidColorBrush(converted);
    }

    private static bool IsWindowsDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int value && value == 0;
        }
        catch { return false; }
    }

    private static void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_settings?.Theme != AppTheme.System || Application.Current is null) return;
        Application.Current.Dispatcher.BeginInvoke(() => Apply(AppTheme.System));
    }
}
