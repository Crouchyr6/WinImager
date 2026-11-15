using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace WinImager.Gui.Services;

public enum ThemePreference { System, Light, Dark }

public sealed record ThemeOption(ThemePreference Key, string Text);

/// <summary>Hell/Dunkel/System. Standard: Systemeinstellung (folgt Windows live). Hochkontrast nutzt die Systemfarben.
/// Die Auswahl steht in %APPDATA%\WinImagerIsoBuilder\ui.json (nur das Theme, sonst nichts).</summary>
public sealed class ThemeService
{
    const int ThemeDictionaryIndex = 0;
    static string SettingsPath => Path.Combine(AppPaths.UserDataDir, "ui.json");

    public IReadOnlyList<ThemeOption> Options { get; } = new[]
    {
        new ThemeOption(ThemePreference.System, "System"),
        new ThemeOption(ThemePreference.Light, "Hell"),
        new ThemeOption(ThemePreference.Dark, "Dunkel"),
    };

    public ThemePreference Preference { get; private set; } = ThemePreference.System;
    public bool IsDark { get; private set; }

    public void Initialize()
    {
        Preference = LoadPreference();
        Apply();
        SystemEvents.UserPreferenceChanged += (_, _) =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => { if (Preference == ThemePreference.System || SystemParameters.HighContrast) Apply(); }));
    }

    public void SetPreference(ThemePreference p)
    {
        Preference = p;
        Apply();
        try
        {
            Directory.CreateDirectory(AppPaths.UserDataDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { theme = p.ToString() }));
        }
        catch { /* Einstellung nicht speicherbar: unkritisch */ }
    }

    static ThemePreference LoadPreference()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                if (doc.RootElement.TryGetProperty("theme", out var t) && Enum.TryParse<ThemePreference>(t.GetString(), true, out var p)) return p;
            }
        }
        catch { }
        return ThemePreference.System;
    }

    static bool SystemUsesDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    void Apply()
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;
        string name;
        if (SystemParameters.HighContrast) { name = "HighContrast"; IsDark = false; }
        else
        {
            IsDark = Preference == ThemePreference.Dark || (Preference == ThemePreference.System && SystemUsesDark());
            name = IsDark ? "Dark" : "Light";
        }
        var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{name}.xaml", UriKind.Absolute) };
        var merged = app.Resources.MergedDictionaries;
        if (merged.Count > ThemeDictionaryIndex) merged[ThemeDictionaryIndex] = dict; else merged.Add(dict);
        foreach (Window w in app.Windows) TitleBar.Apply(w);
    }
}

/// <summary>Titelleiste passend zum Theme (Windows 10 20H1+/11); Fehler sind unkritisch.</summary>
public static class TitleBar
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(Window w)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var app = System.Windows.Application.Current;
            var bg = (app.TryFindResource("BrushWindow") as SolidColorBrush)?.Color ?? Colors.White;
            var fg = (app.TryFindResource("BrushText") as SolidColorBrush)?.Color ?? Colors.Black;
            int dark = ((bg.R * 299 + bg.G * 587 + bg.B * 114) / 1000) < 128 ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref dark, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref dark, 4);
            int cap = bg.R | (bg.G << 8) | (bg.B << 16);
            int txt = fg.R | (fg.G << 8) | (fg.B << 16);
            DwmSetWindowAttribute(hwnd, 35, ref cap, 4);   // DWMWA_CAPTION_COLOR (Windows 11)
            DwmSetWindowAttribute(hwnd, 36, ref txt, 4);   // DWMWA_TEXT_COLOR
        }
        catch { }
    }
}
