using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NeuralTask.App.Services;

namespace NeuralTask.App;

public partial class App : Application
{
    private static readonly object CrashLogLock = new();

    public static Task HistoryLoadTask { get; private set; } = Task.CompletedTask;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            AppendCrashLog("AppDomain.UnhandledException", args.ExceptionObject as Exception, args.ExceptionObject?.ToString());
        };
        DispatcherUnhandledException += (s, args) =>
        {
            AppendCrashLog("DispatcherUnhandledException", args.Exception, args.Exception?.ToString());

            // Never suppress fatal runtime exceptions; only handle recoverable UI/binding glitches
            if (!IsFatalException(args.Exception))
            {
                args.Handled = true;
            }
        };

        ShutdownMode = ShutdownMode.OnMainWindowClose;

        // Synchronize WPF-UI base ThemesDictionary whenever NeuralTask ThemeManager switches themes (SEC-12)
        NeuralTask.Theming.ThemeManager.ThemeChanged += (_, theme) =>
        {
            try
            {
                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                    theme == NeuralTask.Theming.ThemeMode.Light
                        ? Wpf.Ui.Appearance.ApplicationTheme.Light
                        : Wpf.Ui.Appearance.ApplicationTheme.Dark,
                    Wpf.Ui.Controls.WindowBackdropType.None,
                    updateAccent: false);
            }
            catch
            {
            }
        };

        // 1. Initialize DI Container
        AppHost.InitializeServices();

        var settingsService = AppHost.Services.GetRequiredService<ISettingsService>();
        var historyStore = AppHost.Services.GetRequiredService<NeuralTask.Core.Services.IHistoryStore>();
        if (settingsService.CurrentSettings.IsHistoryPersistenceEnabled)
        {
            HistoryLoadTask = Task.Run(async () =>
            {
                try
                {
                    await historyStore.LoadPersistedAsync();
                }
                catch
                {
                }
            });
        }

        var mainWindow = AppHost.Services.GetRequiredService<MainWindow>();
        this.MainWindow = mainWindow;
        mainWindow.Show();
        mainWindow.Activate();

        // 2. Automated Screenshot Capture Mode (if requested via CLI)
        var screenshotIndex = Array.IndexOf(e.Args, "--screenshot");
        if (screenshotIndex >= 0 && screenshotIndex + 1 < e.Args.Length)
        {
            var outputDir = e.Args[screenshotIndex + 1];
            _ = RunScreenshotCaptureAsync(mainWindow, outputDir);
        }
    }

    private async Task RunScreenshotCaptureAsync(MainWindow mainWindow, string outputDir)
    {
        // Wait for window initialization and initial monitoring ticks
        await Task.Delay(800);

        try
        {
            await mainWindow.CaptureScreenshotsAsync(outputDir);
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(outputDir, "screenshot_error.txt"), ex.ToString());
        }

        await mainWindow.ExecuteAsyncShutdownAsync();
    }

    public static string GetCrashLogPath(string? localAppDataOverride = null)
    {
        var appData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var dir = Path.Combine(appData, "NeuralTask", "Logs");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "crash.log");
    }

    public static bool IsFatalException(Exception? ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is OutOfMemoryException or
                StackOverflowException or
                AccessViolationException or
                AppDomainUnloadedException or
                BadImageFormatException or
                InvalidProgramException or
                System.Threading.ThreadAbortException)
            {
                return true;
            }
        }
        return false;
    }

    public static void AppendCrashLog(string source, Exception? ex, string? rawDetails = null, string? customLogPath = null)
    {
        try
        {
            var crashPath = customLogPath ?? GetCrashLogPath();
            var dir = Path.GetDirectoryName(crashPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var entry = string.Concat(
                "================================================================================\n",
                $"[{DateTimeOffset.UtcNow:O}] {source} | OS: {Environment.OSVersion}\n",
                ex?.ToString() ?? rawDetails ?? "Unknown exception",
                "\n\n");

            lock (CrashLogLock)
            {
                File.AppendAllText(crashPath, entry);
            }
        }
        catch
        {
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            var shutdownCoordinator = AppHost.Services.GetService<IAppShutdownCoordinator>();
            if (shutdownCoordinator != null && shutdownCoordinator.ShutdownState != 2)
            {
                // Synchronously await shutdown execution with a bounded timeout to ensure persistence flushes
                var shutdownTask = shutdownCoordinator.ExecuteShutdownAsync(TimeSpan.FromSeconds(2));
                shutdownTask.Wait(TimeSpan.FromSeconds(3));
            }
        }
        catch
        {
        }

        try
        {
            AppHost.DisposeServices();
        }
        catch
        {
        }

        base.OnExit(e);
    }
}
