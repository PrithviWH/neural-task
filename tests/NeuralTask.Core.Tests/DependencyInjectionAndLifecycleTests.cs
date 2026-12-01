using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NeuralTask.App;
using NeuralTask.App.Services;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class DependencyInjectionAndLifecycleTests
{
    private static IServiceProvider CreateTestServiceProvider()
    {
        var services = new ServiceCollection();
        AppHost.ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AppHost_RegistersAllMandatoryServices()
    {
        var provider = CreateTestServiceProvider();

        Assert.NotNull(provider.GetService<IGpuMetricsService>());
        Assert.NotNull(provider.GetService<IStorageInfoService>());
        Assert.NotNull(provider.GetService<INetworkInfoService>());
        Assert.NotNull(provider.GetService<IAppShutdownCoordinator>());
        Assert.NotNull(provider.GetService<IHistoryStore>());
        Assert.NotNull(provider.GetService<IExportService>());
        Assert.NotNull(provider.GetService<ICommandLineSanitizer>());
        Assert.NotNull(provider.GetService<ISettingsService>());
        Assert.NotNull(provider.GetService<IPluginManager>());
        Assert.NotNull(provider.GetService<ProcessMonitorCoordinator>());
        Assert.NotNull(provider.GetService<DashboardViewModel>());
        Assert.NotNull(provider.GetService<MainWindowViewModel>());
    }

    [Fact]
    public void DashboardViewModel_ResolvesFromDi_WithExplicitDependencies()
    {
        var provider = CreateTestServiceProvider();
        var vm = provider.GetRequiredService<DashboardViewModel>();

        Assert.NotNull(vm);
        Assert.False(vm.HasHistoricalSamples);
        Assert.Equal("Overview", vm.SelectedMetric);
    }

    [Fact]
    public void DashboardViewModel_ThrowsArgumentNullException_WhenAnyRequiredDependencyIsNull()
    {
        var historyStore = new HistoryStore();
        var exportService = new ExportService();
        var gpuService = GpuMetricsService.Instance;
        var storageService = StorageInfoService.Instance;
        var networkService = NetworkInfoService.Instance;

        // 1. Missing history store
        var ex1 = Assert.Throws<ArgumentNullException>(() =>
            new DashboardViewModel(null!, exportService, gpuService, storageService, networkService));
        Assert.Equal("historyStore", ex1.ParamName);

        // 2. Missing export service
        var ex2 = Assert.Throws<ArgumentNullException>(() =>
            new DashboardViewModel(historyStore, null!, gpuService, storageService, networkService));
        Assert.Equal("exportService", ex2.ParamName);

        // 3. Missing GPU metrics service
        var ex3 = Assert.Throws<ArgumentNullException>(() =>
            new DashboardViewModel(historyStore, exportService, null!, storageService, networkService));
        Assert.Equal("gpuService", ex3.ParamName);

        // 4. Missing Storage info service
        var ex4 = Assert.Throws<ArgumentNullException>(() =>
            new DashboardViewModel(historyStore, exportService, gpuService, null!, networkService));
        Assert.Equal("storageService", ex4.ParamName);

        // 5. Missing Network info service
        var ex5 = Assert.Throws<ArgumentNullException>(() =>
            new DashboardViewModel(historyStore, exportService, gpuService, storageService, null!));
        Assert.Equal("networkService", ex5.ParamName);
    }

    [Fact]
    public async Task AppShutdownCoordinator_SetCloseAction_IsInvokedOnShutdown()
    {
        var settingsService = new JsonSettingsService();
        var historyStore = new HistoryStore();
        bool closeCalled = false;

        var coordinator = new AppShutdownCoordinator(
            settingsService,
            historyStore,
            stopMonitoringAction: ct => Task.CompletedTask,
            disposeAction: () => ValueTask.CompletedTask);

        coordinator.SetCloseAction(() => closeCalled = true);

        Assert.Equal(0, coordinator.ShutdownState);

        var result = await coordinator.ExecuteShutdownAsync();

        Assert.True(result);
        Assert.Equal(2, coordinator.ShutdownState);
        Assert.True(closeCalled);
    }

    [Fact]
    public void AppShutdownCoordinator_SetCloseAction_ThrowsWhenActionIsNull()
    {
        var coordinator = new AppShutdownCoordinator(
            new JsonSettingsService(),
            new HistoryStore(),
            stopMonitoringAction: null,
            disposeAction: null);

        Assert.Throws<ArgumentNullException>(() => coordinator.SetCloseAction(null!));
    }

    [Fact]
    public async Task AppShutdownCoordinator_ExecuteShutdownAsync_AwaitsHistoryAndSavesSettings()
    {
        var settingsService = new JsonSettingsService();
        var historyStore = new HistoryStore();
        bool monitoringStopped = false;
        bool disposed = false;

        var coordinator = new AppShutdownCoordinator(
            settingsService,
            historyStore,
            stopMonitoringAction: ct =>
            {
                monitoringStopped = true;
                return Task.CompletedTask;
            },
            disposeAction: () =>
            {
                disposed = true;
                return ValueTask.CompletedTask;
            });

        var result = await coordinator.ExecuteShutdownAsync(TimeSpan.FromSeconds(2));

        Assert.True(result);
        Assert.True(monitoringStopped);
        Assert.True(disposed);
        Assert.Equal(2, coordinator.ShutdownState);
    }
}
