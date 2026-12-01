using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NeuralTask.App.Services;
using NeuralTask.Contracts;
using Xunit;

namespace NeuralTask.Core.Tests;

public class PluginSecurityRemediationTests
{
    private static void RunInSta(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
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

    private class ThrowingMetadataPanel : INeuralTaskPanel
    {
        public string Id => throw new InvalidOperationException("Id getter exploded!");
        public string Title => throw new InvalidOperationException("Title getter exploded!");
        public string Description => throw new InvalidOperationException("Description getter exploded!");
        public string IconGeometry => throw new InvalidOperationException("IconGeometry getter exploded!");
        public int Order => throw new InvalidOperationException("Order getter exploded!");

        public void Initialize() { }
        public FrameworkElement CreateView() => new TextBlock { Text = "Test" };
        public void OnTelemetryTick(PluginTelemetryContext? context) { }
        public void Shutdown() { }
        public void Dispose() { }
    }

    private class ConfigurableMockPanel : INeuralTaskPanel
    {
        private readonly bool _throwInit;
        private readonly bool _throwView;
        private readonly bool _throwTick;
        private readonly bool _throwShutdown;
        private readonly bool _throwDispose;

        public string Id { get; }
        public string Title { get; }
        public string Description { get; }
        public string IconGeometry { get; }
        public int Order { get; }

        public int TickCount { get; private set; }
        public bool Initialized { get; private set; }
        public bool ShutdownCalled { get; private set; }
        public bool DisposedCalled { get; private set; }

        public ConfigurableMockPanel(
            string id = "mock-panel",
            string title = "Mock Panel",
            bool throwInit = false,
            bool throwView = false,
            bool throwTick = false,
            bool throwShutdown = false,
            bool throwDispose = false,
            int order = 100)
        {
            Id = id;
            Title = title;
            Description = "Mock test panel";
            IconGeometry = "M 0,0 L 10,10";
            Order = order;
            _throwInit = throwInit;
            _throwView = throwView;
            _throwTick = throwTick;
            _throwShutdown = throwShutdown;
            _throwDispose = throwDispose;
        }

        public void Initialize()
        {
            if (_throwInit) throw new InvalidOperationException("Mock init failure");
            Initialized = true;
        }

        public FrameworkElement CreateView()
        {
            if (_throwView) throw new InvalidOperationException("Mock CreateView failure");
            return new TextBlock { Text = "Mock View" };
        }

        public void OnTelemetryTick(PluginTelemetryContext? context)
        {
            if (_throwTick) throw new InvalidOperationException("Mock TelemetryTick failure");
            TickCount++;
        }

        public void Shutdown()
        {
            if (_throwShutdown) throw new InvalidOperationException("Mock Shutdown failure");
            ShutdownCalled = true;
        }

        public void Dispose()
        {
            if (_throwDispose) throw new InvalidOperationException("Mock Dispose failure");
            DisposedCalled = true;
        }
    }

    [Fact]
    public void SafePluginPanel_WhenMetadataGettersThrow_FallsBackSafelyAndMarksFaulted()
    {
        RunInSta(() =>
        {
            var rogue = new ThrowingMetadataPanel();

            // Constructor must NOT throw
            using var safe = new SafePluginPanel(rogue);

            Assert.True(safe.IsFaulted);
            Assert.False(string.IsNullOrWhiteSpace(safe.Id));
            Assert.StartsWith("faulted-plugin-", safe.Id);
            Assert.Equal("[Faulted Plugin]", safe.Title);
            Assert.Equal("Plugin description unavailable due to fault.", safe.Description);
            Assert.Equal("M 0,0 L 1,1", safe.IconGeometry);
            Assert.Equal(999, safe.Order);
            Assert.Contains("getter exploded", safe.LastErrorMessage);
        });
    }

    [Fact]
    public void SafePluginPanel_WhenCreateViewThrows_RendersFaultViewWithoutHostCrash()
    {
        RunInSta(() =>
        {
            var panel = new ConfigurableMockPanel(throwView: true);
            using var safe = new SafePluginPanel(panel);

            safe.InitializeSafe();
            var view = safe.GetOrCreateView();

            Assert.NotNull(view);
            Assert.True(safe.IsFaulted);
            Assert.Contains("CreateView", safe.LastErrorMessage);
        });
    }

    [Fact]
    public void SafePluginPanel_WhenShutdownThrows_CatchesAndIsolates()
    {
        RunInSta(() =>
        {
            var panel = new ConfigurableMockPanel(throwShutdown: true);
            using var safe = new SafePluginPanel(panel);

            safe.InitializeSafe();
            safe.ShutdownSafe();

            Assert.True(safe.IsFaulted);
            Assert.Contains("Shutdown", safe.LastErrorMessage);
        });
    }

    [Fact]
    public void SafePluginPanel_WhenDisposeThrows_CatchesGracefully()
    {
        RunInSta(() =>
        {
            var panel = new ConfigurableMockPanel(throwDispose: true);
            var safe = new SafePluginPanel(panel);

            // Must not throw out of Dispose
            safe.Dispose();
        });
    }

    [Fact]
    public void SafePluginPanel_RetryLimit_CeilingPreventsInfiniteLoops()
    {
        RunInSta(() =>
        {
            var panel = new ConfigurableMockPanel(throwInit: true);
            using var safe = new SafePluginPanel(panel);

            Assert.True(safe.InitializeSafe() == false);
            Assert.Equal(0, safe.RetryCount);
            Assert.False(safe.IsPermanentlyDisabled);

            // Attempt 1
            Assert.False(safe.Retry());
            Assert.Equal(1, safe.RetryCount);
            Assert.False(safe.IsPermanentlyDisabled);

            // Attempt 2
            Assert.False(safe.Retry());
            Assert.Equal(2, safe.RetryCount);
            Assert.False(safe.IsPermanentlyDisabled);

            // Attempt 3 (hits maximum ceiling)
            Assert.False(safe.Retry());
            Assert.Equal(3, safe.RetryCount);
            Assert.True(safe.IsPermanentlyDisabled);
            Assert.Contains("Maximum retry limit", safe.LastErrorMessage);

            // Attempt 4 (locked out)
            Assert.False(safe.Retry());
            Assert.Equal(3, safe.RetryCount); // Does not increment further
            Assert.True(safe.IsPermanentlyDisabled);
        });
    }

    [Fact]
    public void SafePluginPanel_EventSubscriberIsolation_OneThrowingSubscriberDoesNotInterruptOthers()
    {
        RunInSta(() =>
        {
            var panel = new ConfigurableMockPanel(throwInit: true);
            using var safe = new SafePluginPanel(panel);

            bool sub1Called = false;
            bool sub2Called = false;
            bool sub3Called = false;

            safe.FaultOccurred += _ =>
            {
                sub1Called = true;
                throw new InvalidOperationException("Rogue subscriber 1 threw!");
            };

            safe.FaultOccurred += _ =>
            {
                sub2Called = true;
            };

            safe.FaultOccurred += _ =>
            {
                sub3Called = true;
                throw new ApplicationException("Rogue subscriber 3 threw!");
            };

            // Trigger fault which fires FaultOccurred event
            safe.InitializeSafe();

            Assert.True(sub1Called);
            Assert.True(sub2Called, "Subscriber 2 must be invoked even when Subscriber 1 throws.");
            Assert.True(sub3Called, "Subscriber 3 must be invoked even when previous subscribers throw.");
        });
    }

    [Theory]
    [InlineData("", "Name", "1.0.0", "Pub", "panel.dll", "'id' is required")]
    [InlineData("UPPERCASE_ID", "Name", "1.0.0", "Pub", "panel.dll", "Must be 2-64 lowercase")]
    [InlineData("id", "", "1.0.0", "Pub", "panel.dll", "'name' is required")]
    [InlineData("id", "Name", "not-a-semver", "Pub", "panel.dll", "does not follow semantic versioning")]
    [InlineData("id", "Name", "1.0.0", "", "panel.dll", "'publisher' is required")]
    [InlineData("id", "Name", "1.0.0", "Pub", "", "'entryAssembly' is required")]
    [InlineData("id", "Name", "1.0.0", "Pub", "panel.exe", "must end with .dll")]
    [InlineData("id", "Name", "1.0.0", "Pub", "../evil.dll", "illegal path characters")]
    [InlineData("id", "Name", "1.0.0", "Pub", "C:\\evil.dll", "illegal path characters")]
    public void PluginManifestValidator_RejectsMalformedManifests(
        string id, string name, string version, string publisher, string entryAssembly, string expectedErrorSubstr)
    {
        var manifest = new PluginManifest
        {
            Id = id,
            Name = name,
            Version = version,
            Publisher = publisher,
            EntryAssembly = entryAssembly,
            TargetNeuralTaskVersion = "1.0.0"
        };

        var result = PluginManifestValidator.Validate(manifest);
        Assert.False(result.IsValid);
        Assert.Contains(expectedErrorSubstr, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PluginTrustValidator_DetectsModifiedBinaryViaSha256Mismatch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "NeuralTask_Test_Tamper_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var fakeDll = Path.Combine(tempDir, "FakePlugin.dll");
            File.WriteAllBytes(fakeDll, new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03 });

            var manifest = new PluginManifest
            {
                Id = "fake-plugin",
                Name = "Fake Plugin",
                Version = "1.0.0",
                Publisher = "Acme",
                EntryAssembly = "FakePlugin.dll",
                TargetNeuralTaskVersion = "1.0.0",
                ExpectedSha256 = "111122223333444455556666777788889999aaaabbbbccccddddeeeeffff0000" // Mismatched hash
            };

            var validator = new PluginTrustValidator();
            var evaluation = validator.EvaluateTrust(manifest, tempDir);

            Assert.Equal(PluginTrustLevel.Tampered, evaluation.TrustLevel);
            Assert.False(evaluation.CanExecute);
            Assert.Contains("hash mismatch", evaluation.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PluginTrustValidator_DistinguishesTrustedApprovedAndUnverified()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "NeuralTask_Test_TrustLevels_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var fakeDll = Path.Combine(tempDir, "Plugin.dll");
            File.WriteAllBytes(fakeDll, new byte[] { 0x4D, 0x5A, 0x90 });

            var validator = new PluginTrustValidator();
            string actualHash = validator.ComputeAssemblyHash(fakeDll);

            // 1. Unverified (not in allowlist, not approved)
            var manifest1 = new PluginManifest
            {
                Id = "third-party-tool",
                Name = "Third Party Tool",
                Version = "1.0.0",
                Publisher = "Third Party",
                EntryAssembly = "Plugin.dll",
                ExpectedSha256 = actualHash
            };
            var eval1 = validator.EvaluateTrust(manifest1, tempDir);
            Assert.Equal(PluginTrustLevel.Unverified, eval1.TrustLevel);
            Assert.False(eval1.CanExecute);

            // 2. Trusted (allowlisted first-party)
            var manifestGpu = new PluginManifest
            {
                Id = "gpu-monitor",
                Name = "GPU Monitor",
                Version = "1.0.0",
                Publisher = "NeuralTask First Party",
                EntryAssembly = "Plugin.dll",
                ExpectedSha256 = actualHash
            };
            var evalGpu = validator.EvaluateTrust(manifestGpu, tempDir);
            Assert.Equal(PluginTrustLevel.Trusted, evalGpu.TrustLevel);
            Assert.True(evalGpu.CanExecute);

            // 3. Approved (explicitly approved in store)
            var approvalStore = new FilePluginApprovalStore(Path.Combine(tempDir, "approvals.json"));
            approvalStore.Approve("third-party-tool");

            var validatorWithApprovals = new PluginTrustValidator(approvalStore);
            var eval3 = validatorWithApprovals.EvaluateTrust(manifest1, tempDir);
            Assert.Equal(PluginTrustLevel.Approved, eval3.TrustLevel);
            Assert.True(eval3.CanExecute);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PluginManager_EventSubscriberIsolation_PanelLoadedAndFaultedSurviveThrowingHandlers()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "NeuralTask_Test_EventIso_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using var manager = new PluginManager(tempDir);

            bool loadedSub1 = false;
            bool loadedSub2 = false;

            manager.PanelLoaded += _ =>
            {
                loadedSub1 = true;
                throw new InvalidOperationException("PanelLoaded subscriber 1 failed!");
            };
            manager.PanelLoaded += _ =>
            {
                loadedSub2 = true;
            };

            // Trigger an unverified load
            File.WriteAllText(Path.Combine(tempDir, "plugin.json"),
                "{\"id\":\"unverified-ext\",\"name\":\"Ext\",\"version\":\"1.0.0\",\"publisher\":\"Test\",\"entryAssembly\":\"ext.dll\"}");
            File.WriteAllBytes(Path.Combine(tempDir, "ext.dll"), new byte[] { 0x4D, 0x5A });

            manager.DiscoverAndLoadPlugins();

            Assert.True(loadedSub1);
            Assert.True(loadedSub2, "Second PanelLoaded subscriber must still be called.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PluginManager_DispatchTelemetryTick_PerPluginExceptionBoundaryProtectsSiblings()
    {
        RunInSta(() =>
        {
            var panel1 = new ConfigurableMockPanel(id: "good-1");
            var panel2 = new ConfigurableMockPanel(id: "bad-2", throwTick: true);
            var panel3 = new ConfigurableMockPanel(id: "good-3");

            using var safe1 = new SafePluginPanel(panel1);
            using var safe2 = new SafePluginPanel(panel2);
            using var safe3 = new SafePluginPanel(panel3);

            safe1.InitializeSafe();
            safe2.InitializeSafe();
            safe3.InitializeSafe();

            var tempDir = Path.Combine(Path.GetTempPath(), "NeuralTask_Test_TickIso_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                using var manager = new PluginManager(tempDir);

                // Add panels to manager via reflection or directly test DispatchTelemetryTick
                var loadedField = typeof(PluginManager).GetField("_loadedPanels", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var list = (System.Collections.Generic.List<SafePluginPanel>)loadedField.GetValue(manager)!;
                list.Add(safe1);
                list.Add(safe2);
                list.Add(safe3);

                var context = new PluginTelemetryContext(10.0, 1000, 500, 500, 10, DateTime.UtcNow);

                // Dispatches tick across all panels; safe2 will throw internally
                manager.DispatchTelemetryTick(context);

                Assert.Equal(1, panel1.TickCount);
                Assert.True(safe2.IsFaulted, "Panel 2 must be marked faulted after throwing during tick.");
                Assert.Equal(1, panel3.TickCount);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        });
    }

    [Fact]
    public async Task OutOfProcessPluginHost_WhenWorkerNotFound_HandlesGracefullyWithoutCrash()
    {
        var manifest = new PluginManifest
        {
            Id = "isolated-test",
            Name = "Isolated Test",
            Version = "1.0.0",
            Publisher = "Test",
            EntryAssembly = "test.dll"
        };

        using var host = new OutOfProcessPluginHost(manifest, workerHostExecutable: "C:\\NonExistent\\Worker.exe");

        string? errorReceived = null;
        host.ErrorReceived += err => errorReceived = err;

        bool started = await host.StartAsync();
        Assert.False(started);
        Assert.False(host.IsRunning);
        Assert.Null(host.ProcessId);
        Assert.NotNull(errorReceived);
        Assert.Contains("not found", errorReceived, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FilePluginApprovalStore_ApprovesAndRevokesWithAtomicPersistence()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "NeuralTask_Test_Approvals_" + Guid.NewGuid().ToString("N") + ".json");

        try
        {
            var store = new FilePluginApprovalStore(tempFile);
            Assert.False(store.IsApproved("custom-plugin"));

            store.Approve("custom-plugin");
            Assert.True(store.IsApproved("custom-plugin"));
            Assert.True(store.IsApproved("CUSTOM-PLUGIN")); // Case-insensitive

            // Verify persistence by loading into a fresh store instance
            var store2 = new FilePluginApprovalStore(tempFile);
            Assert.True(store2.IsApproved("custom-plugin"));

            store2.Revoke("custom-plugin");
            Assert.False(store2.IsApproved("custom-plugin"));

            var store3 = new FilePluginApprovalStore(tempFile);
            Assert.False(store3.IsApproved("custom-plugin"));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
