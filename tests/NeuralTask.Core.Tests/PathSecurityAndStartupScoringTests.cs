using System;
using System.IO;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Common;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class PathSecurityAndStartupScoringTests
{
    private readonly StartupScoreEngine _startupEngine = new() { BootWindowSeconds = 45 };

    #region Part A: Path Security & Boundary Checks

    [Theory]
    [InlineData(@"C:\WindowsMalware\evil.exe", @"C:\Windows", false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", @"C:\Windows", true)]
    [InlineData(@"C:\UsersBackup\John\malware.exe", @"C:\Users", false)]
    [InlineData(@"C:\Users\John\AppData\Local\test.exe", @"C:\Users", true)]
    [InlineData(@"C:\Program FilesMalware\evil.exe", @"C:\Program Files", false)]
    [InlineData(@"C:\Program Files\App\app.exe", @"C:\Program Files", true)]
    public void IsChildOf_StrictDirectoryBoundaries_PreventsPrefixSpoofing(string candidatePath, string parentDir, bool expectedResult)
    {
        bool actual = PathSecurityHelper.IsChildOf(candidatePath, parentDir);
        Assert.Equal(expectedResult, actual);
    }

    [Fact]
    public void IsChildOf_HandlesCaseInsensitivityAndTrailingSlashes()
    {
        Assert.True(PathSecurityHelper.IsChildOf(@"c:\windows\system32\calc.exe", @"C:\WINDOWS"));
        Assert.True(PathSecurityHelper.IsChildOf(@"C:\Windows\System32\calc.exe", @"C:\Windows\"));
        Assert.True(PathSecurityHelper.IsChildOf(@"C:\Windows\System32\", @"C:\Windows"));
    }

    [Fact]
    public void IsChildOf_ResolvesRelativePathTraversals()
    {
        // Traversal escaping C:\Windows into C:\WindowsMalware must be rejected
        string escapingPath = @"C:\Windows\..\WindowsMalware\evil.exe";
        Assert.False(PathSecurityHelper.IsChildOf(escapingPath, @"C:\Windows"));

        // Traversal staying within C:\Windows must be accepted
        string benignPath = @"C:\Windows\System32\..\explorer.exe";
        Assert.True(PathSecurityHelper.IsChildOf(benignPath, @"C:\Windows"));
    }

    [Fact]
    public void IsChildOf_HandlesQuotedAndMalformedPathsSafely()
    {
        Assert.True(PathSecurityHelper.IsChildOf("\"C:\\Windows\\System32\\cmd.exe\"", @"C:\Windows"));
        Assert.False(PathSecurityHelper.IsChildOf(null, @"C:\Windows"));
        Assert.False(PathSecurityHelper.IsChildOf(string.Empty, @"C:\Windows"));
        Assert.False(PathSecurityHelper.IsChildOf("invalid::path", @"C:\Windows"));
        Assert.False(PathSecurityHelper.IsChildOf(@"C:\Windows\cmd.exe", null));
        Assert.False(PathSecurityHelper.IsChildOf(@"C:\Windows\cmd.exe", ""));
    }

    [Fact]
    public void IsChildOf_UNCPaths_PreservesBoundaries()
    {
        Assert.True(PathSecurityHelper.IsChildOf(@"\\server\share\subdir\tool.exe", @"\\server\share"));
        Assert.False(PathSecurityHelper.IsChildOf(@"\\server\shareMalware\tool.exe", @"\\server\share"));
    }

    [Fact]
    public void IsSystemDirectory_ExcludesWindowsTempAndMalwareDirectories()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        // System32 binary is recognized
        Assert.True(PathSecurityHelper.IsSystemDirectory(Path.Combine(system32, "svchost.exe")));

        // Windows\Temp is explicitly excluded from system directories
        string winTemp = Path.Combine(winDir, "Temp", "dropper.exe");
        Assert.False(PathSecurityHelper.IsSystemDirectory(winTemp));

        // Similar-prefixed directory outside Windows is excluded
        Assert.False(PathSecurityHelper.IsSystemDirectory(@"C:\WindowsMalware\svchost.exe"));
    }

    [Fact]
    public void IsTempDirectory_EnforcesBoundaryChecking()
    {
        string tempPath = Path.GetTempPath();
        string tempFile = Path.Combine(tempPath, "installer.exe");
        Assert.True(PathSecurityHelper.IsTempDirectory(tempFile));

        // Ensure fake temp path like C:\Users\User\AppData\Local\TempFake is rejected
        string fakeTemp = tempPath.TrimEnd(Path.DirectorySeparatorChar) + "Malware" + Path.DirectorySeparatorChar + "file.exe";
        Assert.False(PathSecurityHelper.IsTempDirectory(fakeTemp));
    }

    [Fact]
    public void HeuristicFlagEngine_MimicMasquerade_DetectsSimilarPrefixMalware()
    {
        var engine = new HeuristicFlagEngine();

        // Process mimicking svchost.exe from C:\WindowsMalware
        var spoofedProcess = new ProcessSnapshot(
            Pid: 8888,
            Name: "svchost.exe",
            ParentPid: 1000,
            CpuPercent: 1.0,
            RamBytes: 10_000_000,
            DiskBytesPerSec: 0,
            NetworkBytesPerSec: 0,
            StartTime: DateTime.Now.AddMinutes(-5),
            ExecutablePath: @"C:\WindowsMalware\svchost.exe",
            IsAccessDenied: false
        );

        var result = engine.EvaluateSingle(spoofedProcess);

        // Must detect masquerading!
        Assert.Contains(result.Flags, f => f.RuleId == "MIMIC_MASQUERADE");
    }

    [Fact]
    public void ProcessSafetyPolicy_DoesNotProtectMalwareInSpoofedDirectories()
    {
        // svchost.exe in C:\WindowsMalware or C:\Windows\Temp must NOT be protected from termination
        var policy = ProcessSafetyPolicy.Instance;

        bool isCriticalSpoofed = policy.IsCriticalProcess(7777, "svchost.exe", @"C:\WindowsMalware\svchost.exe", out _);
        bool isCriticalTemp = policy.IsCriticalProcess(7778, "svchost.exe", @"C:\Windows\Temp\svchost.exe", out _);

        Assert.False(isCriticalSpoofed);
        Assert.False(isCriticalTemp);

        bool isSystemSpoofed = policy.IsSystemProcess(7777, "svchost.exe", @"C:\WindowsMalware\svchost.exe", isAccessDenied: false);
        bool isSystemTemp = policy.IsSystemProcess(7778, "svchost.exe", @"C:\Windows\Temp\svchost.exe", isAccessDenied: false);

        Assert.False(isSystemSpoofed);
        Assert.False(isSystemTemp);
    }

    #endregion

    #region Part B: Startup Impact Scoring Provenance & Honest Telemetry

    [Fact]
    public void CalculateScore_LiveProcess_SetsOriginEstimatedAndMediumConfidence()
    {
        var liveProcess = new ProcessSnapshot(
            Pid: 1234,
            Name: "slack.exe",
            ParentPid: 1000,
            CpuPercent: 12.0,
            RamBytes: 250_000_000,
            DiskBytesPerSec: 2_000_000,
            NetworkBytesPerSec: 0,
            StartTime: DateTime.Now.AddSeconds(-20),
            ExecutablePath: @"C:\Users\User\AppData\Local\Slack\slack.exe",
            IsAccessDenied: false
        );

        var breakdown = _startupEngine.CalculateScore(
            "Slack",
            @"C:\Users\User\AppData\Local\Slack\slack.exe",
            liveProcess,
            systemUptime: TimeSpan.FromSeconds(45)
        );

        Assert.NotNull(breakdown);
        Assert.Equal(StartupScoreOrigin.Estimated, breakdown.Origin);
        Assert.Equal(StartupScoreConfidence.Medium, breakdown.Confidence);
        Assert.Contains("Non-ETW", breakdown.Methodology);
        Assert.NotNull(breakdown.CpuTimeSeconds);
        Assert.NotNull(breakdown.IoBytes);
        Assert.NotNull(breakdown.ActiveDurationSeconds);
        Assert.NotNull(breakdown.BootDelaySeconds);
        Assert.NotNull(breakdown.ScoringFactors);
        Assert.NotEmpty(breakdown.ScoringFactors);
    }

    [Fact]
    public void CalculateScore_OfflineProcess_DoesNotFabricatePreciseMetrics()
    {
        // Offline application (no live correlated process)
        string dummyExe = Path.Combine(Path.GetTempPath(), $"offline_app_{Guid.NewGuid():N}.exe");
        try
        {
            // Create a small binary payload
            File.WriteAllBytes(dummyExe, new byte[1024 * 50]);

            var breakdown = _startupEngine.CalculateScore(
                "OfflineTool",
                dummyExe,
                liveProcess: null
            );

            Assert.NotNull(breakdown);
            Assert.Equal(StartupScoreOrigin.Estimated, breakdown.Origin);
            Assert.Equal(StartupScoreConfidence.Low, breakdown.Confidence);
            Assert.Equal("Static Executable Footprint Heuristic", breakdown.Methodology);

            // Crucial: offline score must never fabricate precise boot duration, CPU time, or I/O bytes
            Assert.Null(breakdown.CpuTimeSeconds);
            Assert.Null(breakdown.IoBytes);
            Assert.Null(breakdown.ActiveDurationSeconds);
            Assert.Null(breakdown.BootDelaySeconds);

            // Must contain plain-English explainable factors
            Assert.NotNull(breakdown.ScoringFactors);
            Assert.NotEmpty(breakdown.ScoringFactors);
            Assert.Contains(breakdown.ScoringFactors, f => f.Contains("offline", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (File.Exists(dummyExe))
            {
                File.Delete(dummyExe);
            }
        }
    }

    [Fact]
    public void CalculateScore_UnresolvableTarget_SetsUnavailableOriginAndZeroScore()
    {
        var breakdown = _startupEngine.CalculateScore(
            "GhostEntry",
            @"C:\NonExistent\Folder\ghost_program.exe",
            liveProcess: null
        );

        Assert.NotNull(breakdown);
        Assert.Equal(0, breakdown.TotalScore);
        Assert.Equal("Unavailable", breakdown.ImpactRating);
        Assert.Equal(StartupScoreOrigin.Unavailable, breakdown.Origin);
        Assert.Equal(StartupScoreConfidence.None, breakdown.Confidence);
        Assert.Null(breakdown.CpuTimeSeconds);
        Assert.Null(breakdown.IoBytes);
        Assert.Null(breakdown.ActiveDurationSeconds);
        Assert.Null(breakdown.BootDelaySeconds);
        Assert.Contains(breakdown.ScoringFactors!, f => f.Contains("not exist", StringComparison.OrdinalIgnoreCase) || f.Contains("could not be resolved", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void StartupEntryItemViewModel_OfflineUnmeasured_DisplaysEstimatedPlaceholders()
    {
        var breakdown = new StartupScoreBreakdown(
            TotalScore: 40,
            TimeScore: 20.0,
            ResourceScore: 20.0,
            CpuTimeSeconds: null,
            IoBytes: null,
            ActiveDurationSeconds: null,
            BootDelaySeconds: null,
            ImpactRating: "Moderate",
            Summary: "Estimated footprint based on static binary analysis.",
            Origin: StartupScoreOrigin.Estimated,
            Confidence: StartupScoreConfidence.Low,
            Methodology: "Static Executable Footprint Heuristic",
            ScoringFactors: new[] { "Offline binary size: 120.0 MB", "Electron / Chromium framework signature" }
        );

        var entry = new StartupEntry(
            id: "offline_app_1",
            name: "Slack",
            command: @"C:\Users\User\AppData\Local\slack\slack.exe",
            executablePath: @"C:\Users\User\AppData\Local\slack\slack.exe",
            location: @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            sourceType: StartupSourceType.RegistryRunCurrentUser,
            isEnabled: true,
            score: breakdown
        );

        var vm = new StartupEntryItemViewModel(entry, _startupEngine, (_, _) => { });

        Assert.Equal("ESTIMATED", vm.OriginDisplay);
        Assert.Equal("Low Confidence", vm.ConfidenceDisplay);
        Assert.Equal("Static Executable Footprint Heuristic", vm.Methodology);
        Assert.Equal("— (Estimated)", vm.CpuTimeDisplay);
        Assert.Equal("— (Estimated)", vm.IoDisplay);
        Assert.Equal("— (Estimated)", vm.ActiveDurationDisplay);
        Assert.Equal("Boot delay: —", vm.BootDelayDisplay);
        Assert.True(vm.HasScoringFactors);
        Assert.Equal(2, vm.ScoringFactors.Count);
        Assert.NotNull(vm.OriginBadgeBrush);
        Assert.NotNull(vm.OriginBadgeBackground);
    }

    [Fact]
    public void StartupEntryItemViewModel_LiveMeasured_DisplaysExactTelemetry()
    {
        var breakdown = new StartupScoreBreakdown(
            TotalScore: 75,
            TimeScore: 35.0,
            ResourceScore: 40.0,
            CpuTimeSeconds: 3.52,
            IoBytes: 15_728_640, // 15 MB
            ActiveDurationSeconds: 22.4,
            BootDelaySeconds: 4.8,
            ImpactRating: "High",
            Summary: "Active for 22.4s during logon window.",
            Origin: StartupScoreOrigin.Estimated,
            Confidence: StartupScoreConfidence.Medium,
            Methodology: "Live Process Telemetry Sampling (Non-ETW)",
            ScoringFactors: new[] { "Active live PID: 4567" }
        );

        var entry = new StartupEntry(
            id: "live_app_1",
            name: "HeavyApp",
            command: @"C:\Program Files\Heavy\heavy.exe",
            executablePath: @"C:\Program Files\Heavy\heavy.exe",
            location: @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run",
            sourceType: StartupSourceType.RegistryRunLocalMachine,
            isEnabled: true,
            score: breakdown
        );

        var vm = new StartupEntryItemViewModel(entry, _startupEngine, (_, _) => { });

        Assert.Equal("ESTIMATED", vm.OriginDisplay);
        Assert.Equal("Medium Confidence", vm.ConfidenceDisplay);
        Assert.Equal("3.52s", vm.CpuTimeDisplay);
        Assert.Equal("15.0 MB", vm.IoDisplay);
        Assert.Equal("22.4s active", vm.ActiveDurationDisplay);
        Assert.Equal("Boot delay: 4.8s", vm.BootDelayDisplay);
        Assert.True(vm.HasScoringFactors);
    }

    #endregion
}
