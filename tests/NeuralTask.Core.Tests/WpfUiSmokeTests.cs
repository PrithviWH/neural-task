using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using NeuralTask.App;
using NeuralTask.App.Services;
using NeuralTask.App.ViewModels;
using NeuralTask.App.Views;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using NeuralTask.Theming;
using Xunit;

namespace NeuralTask.Core.Tests;

[Trait("Category", "UI")]
public class WpfUiSmokeTests
{
    private static void RunInSta(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = Application.Current ?? new Application();
                bool hasDark = app.Resources.MergedDictionaries.Any(d => d.Source != null && d.Source.OriginalString.Contains("DarkTheme.xaml"));
                if (!hasDark)
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/NeuralTask.Theming;component/Themes/DarkTheme.xaml", UriKind.Absolute)
                    });
                }

                bool hasIcons = app.Resources.MergedDictionaries.Any(d => d.Source != null && d.Source.OriginalString.Contains("VectorIcons.xaml"));
                if (!hasIcons)
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/NeuralTask.App;component/Resources/VectorIcons.xaml", UriKind.Absolute)
                    });
                }

                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (caught != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(caught).Throw();
        }
    }

    [Fact]
    public void Task1_ApplicationStartup_SmokeTest_BootstrapsContainerAndViewModels()
    {
        var services = new ServiceCollection();
        AppHost.ConfigureServices(services);
        var provider = services.BuildServiceProvider();

        var mainWindowVm = provider.GetRequiredService<MainWindowViewModel>();

        Assert.NotNull(mainWindowVm);
        Assert.NotNull(mainWindowVm.Dashboard);
        Assert.NotNull(mainWindowVm.ProcessList);
        Assert.NotNull(mainWindowVm.Startup);
        Assert.NotNull(mainWindowVm.Settings);
        Assert.NotNull(mainWindowVm.PluginManager);
    }

    [Fact]
    public void Task2_ThemeDictionaries_AllThemesLoadSuccessfully_WithoutXamlExceptions()
    {
        RunInSta(() =>
        {
            var darkTheme = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/NeuralTask.Theming;component/Themes/DarkTheme.xaml", UriKind.Absolute)
            };
            Assert.NotEmpty(darkTheme.Keys);

            var lightTheme = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/NeuralTask.Theming;component/Themes/LightTheme.xaml", UriKind.Absolute)
            };
            Assert.NotEmpty(lightTheme.Keys);

            var designTokens = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/NeuralTask.Theming;component/Themes/DesignTokens.xaml", UriKind.Absolute)
            };
            Assert.NotEmpty(designTokens.Keys);
        });
    }

    [Fact]
    public void Task3_ReferencedXamlResources_ResolveCleanly_WithoutMissingKeys()
    {
        var solutionDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var srcDir = Path.Combine(solutionDir, "src");
        if (!Directory.Exists(srcDir)) return;

        var darkPath = Path.Combine(srcDir, "NeuralTask.Theming", "Themes", "DarkTheme.xaml");
        var lightPath = Path.Combine(srcDir, "NeuralTask.Theming", "Themes", "LightTheme.xaml");
        var vectorIconsPath = Path.Combine(srcDir, "NeuralTask.App", "Resources", "VectorIcons.xaml");

        var keyRegex = new System.Text.RegularExpressions.Regex(@"x:Key=""([^""]+)""");
        var availableKeys = new System.Collections.Generic.HashSet<string>();

        if (File.Exists(darkPath))
            foreach (System.Text.RegularExpressions.Match m in keyRegex.Matches(File.ReadAllText(darkPath)))
                availableKeys.Add(m.Groups[1].Value);

        if (File.Exists(lightPath))
            foreach (System.Text.RegularExpressions.Match m in keyRegex.Matches(File.ReadAllText(lightPath)))
                availableKeys.Add(m.Groups[1].Value);

        if (File.Exists(vectorIconsPath))
            foreach (System.Text.RegularExpressions.Match m in keyRegex.Matches(File.ReadAllText(vectorIconsPath)))
                availableKeys.Add(m.Groups[1].Value);

        var dynRegex = new System.Text.RegularExpressions.Regex(@"DynamicResource\s+([A-Za-z0-9_]+)");
        var missingKeys = new System.Collections.Generic.List<string>();

        foreach (var file in Directory.GetFiles(srcDir, "*.xaml", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(file);
            var localKeys = new System.Collections.Generic.HashSet<string>(
                keyRegex.Matches(content).Select(m => m.Groups[1].Value));

            foreach (System.Text.RegularExpressions.Match match in dynRegex.Matches(content))
            {
                var key = match.Groups[1].Value;
                if (!availableKeys.Contains(key) && !localKeys.Contains(key))
                {
                    missingKeys.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.Empty(missingKeys);
    }

    [Fact]
    public void Task4_MainWindow_Initializes_OnStaThread_WithDataContextAndChildViews()
    {
        RunInSta(() =>
        {
            var services = new ServiceCollection();
            AppHost.ConfigureServices(services);
            var provider = services.BuildServiceProvider();

            var viewModel = provider.GetRequiredService<MainWindowViewModel>();
            var coordinator = provider.GetRequiredService<IAppShutdownCoordinator>();

            var window = new MainWindow(viewModel, coordinator);

            Assert.NotNull(window);
            Assert.Same(viewModel, window.DataContext);
            Assert.NotNull(window.ViewModel);
            Assert.NotNull(window.ViewModel.Dashboard);
            Assert.NotNull(window.ViewModel.ProcessList);
            Assert.NotNull(window.ViewModel.Startup);
            Assert.NotNull(window.ViewModel.Settings);

            window.Close();
        });
    }

    [Fact]
    public void Task5_Navigation_SwitchesTabs_BetweenDashboardProcessesAndSettings()
    {
        RunInSta(() =>
        {
            var services = new ServiceCollection();
            AppHost.ConfigureServices(services);
            var provider = services.BuildServiceProvider();

            var viewModel = provider.GetRequiredService<MainWindowViewModel>();
            var coordinator = provider.GetRequiredService<IAppShutdownCoordinator>();
            var window = new MainWindow(viewModel, coordinator);

            // Tab 0: Dashboard
            window.SelectTab(0);
            Assert.Equal(0, viewModel.SelectedTabIndex);

            // Tab 1: Processes
            window.SelectTab(1);
            Assert.Equal(1, viewModel.SelectedTabIndex);

            // Tab 2: Startup
            window.SelectTab(2);
            Assert.Equal(2, viewModel.SelectedTabIndex);

            // Tab 3: Settings
            window.SelectTab(3);
            Assert.Equal(3, viewModel.SelectedTabIndex);

            window.Close();
        });
    }

    [Fact]
    public void Task6_ThemeSwitching_TogglesBetweenLightAndDark_UpdatesCurrentTheme()
    {
        RunInSta(() =>
        {
            ThemeMode observedTheme = ThemeMode.Dark;
            ThemeManager.ThemeChanged += (s, theme) => observedTheme = theme;

            ThemeManager.ApplyTheme(ThemeMode.Light);
            Assert.Equal(ThemeMode.Light, ThemeManager.CurrentTheme);
            Assert.Equal(ThemeMode.Light, observedTheme);

            ThemeManager.ApplyTheme(ThemeMode.Dark);
            Assert.Equal(ThemeMode.Dark, ThemeManager.CurrentTheme);
            Assert.Equal(ThemeMode.Dark, observedTheme);
        });
    }

    [Fact]
    public void Task7_ConfirmKillDialog_InitializesSuccessfully_ForSingleAndTreeKills()
    {
        RunInSta(() =>
        {
            var rootSnapshot = new ProcessSnapshot(
                Pid: 5001,
                Name: "test_parent.exe",
                ParentPid: 0,
                CpuPercent: 5.5,
                RamBytes: 128 * 1024 * 1024,
                DiskBytesPerSec: 1024,
                NetworkBytesPerSec: 2048,
                StartTime: DateTime.UtcNow.AddMinutes(-10),
                ExecutablePath: @"C:\Test\test_parent.exe",
                IsAccessDenied: false);

            var childSnapshot = new ProcessSnapshot(
                Pid: 5002,
                Name: "test_child.exe",
                ParentPid: 5001,
                CpuPercent: 1.0,
                RamBytes: 64 * 1024 * 1024,
                DiskBytesPerSec: 0,
                NetworkBytesPerSec: 0,
                StartTime: DateTime.UtcNow.AddMinutes(-5),
                ExecutablePath: @"C:\Test\test_child.exe",
                IsAccessDenied: false);

            // 1. Single Process Confirmation Dialog
            var singleDialog = new ConfirmKillDialog(rootSnapshot);
            Assert.NotNull(singleDialog);
            Assert.False(singleDialog.IsConfirmed);
            singleDialog.Close();

            // 2. Kill Tree Confirmation Dialog
            var treeDialog = new KillTreeDialog(rootSnapshot, new[] { childSnapshot });
            Assert.NotNull(treeDialog);
            Assert.False(treeDialog.IsConfirmed);
            Assert.True(treeDialog.TerminateEntireTree);
            treeDialog.Close();
        });
    }

    [Fact]
    public async Task Task8_ApplicationShutdown_DoesNotLeaveBackgroundTasksRunning()
    {
        var services = new ServiceCollection();
        AppHost.ConfigureServices(services);
        var provider = services.BuildServiceProvider();

        var coordinator = provider.GetRequiredService<IAppShutdownCoordinator>();

        Assert.Equal(0, coordinator.ShutdownState);

        var success = await coordinator.ExecuteShutdownAsync(TimeSpan.FromSeconds(2));

        Assert.True(success);
        Assert.Equal(2, coordinator.ShutdownState);

        // Verify coordinator was disposed and background monitoring was stopped
        var processMonitorCoordinator = provider.GetRequiredService<ProcessMonitorCoordinator>();
        Assert.False(processMonitorCoordinator.IsRunning);
    }
}
