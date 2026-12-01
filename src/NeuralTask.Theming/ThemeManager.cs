using System;
using System.Linq;
using System.Windows;

namespace NeuralTask.Theming;

public enum ThemeMode
{
    Dark,
    Light
}

public static class ThemeManager
{
    private const string DarkThemeSource = "pack://application:,,,/NeuralTask.Theming;component/Themes/DarkTheme.xaml";
    private const string LightThemeSource = "pack://application:,,,/NeuralTask.Theming;component/Themes/LightTheme.xaml";

    private static bool _initialized = false;

    public static ThemeMode CurrentTheme { get; private set; } = ThemeMode.Dark;

    public static event EventHandler<ThemeMode>? ThemeChanged;

    public static void ApplyTheme(ThemeMode theme)
    {
        if (_initialized && CurrentTheme == theme) return;

        var app = Application.Current;
        if (app == null) return;

        // Marshal to the Application's Dispatcher if called from another thread (e.g., parallel tests or background init)
        if (app.Dispatcher != null && !app.Dispatcher.CheckAccess())
        {
            if (app.Dispatcher.HasShutdownStarted || app.Dispatcher.HasShutdownFinished)
            {
                CurrentTheme = theme;
                _initialized = true;
                return;
            }
            app.Dispatcher.Invoke(() => ApplyTheme(theme));
            return;
        }

        var targetUri = new Uri(theme == ThemeMode.Dark ? DarkThemeSource : LightThemeSource, UriKind.Absolute);

        // Find existing theme dictionary in root merged dictionaries
        var existingDict = app.Resources.MergedDictionaries
            .FirstOrDefault(d => d.Source != null &&
                (d.Source.OriginalString.Contains("DarkTheme.xaml") ||
                 d.Source.OriginalString.Contains("LightTheme.xaml") ||
                 d.Source.OriginalString.Contains("DesignTokens.xaml")));

        var newDict = new ResourceDictionary { Source = targetUri };

        try
        {
            if (existingDict != null)
            {
                var index = app.Resources.MergedDictionaries.IndexOf(existingDict);
                app.Resources.MergedDictionaries[index] = newDict;
            }
            else
            {
                app.Resources.MergedDictionaries.Add(newDict);
            }
        }
        catch (NullReferenceException)
        {
            // Guard against WPF ResourceDictionary.RemoveOwner race during headless test teardown
            app.Resources.MergedDictionaries.Add(newDict);
        }

        CurrentTheme = theme;
        _initialized = true;
        ThemeChanged?.Invoke(null, theme);
    }
}
