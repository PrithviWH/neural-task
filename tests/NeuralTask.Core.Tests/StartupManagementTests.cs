using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.Win32;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class StartupManagementTests
{
    private class TestableStartupEngine : StartupScoreEngine
    {
        private readonly bool _isAdmin;

        public TestableStartupEngine(bool isAdmin)
        {
            _isAdmin = isAdmin;
        }

        public override bool IsAdministrator => _isAdmin;
    }

    // 1. Current-user startup folder
    [Fact]
    public void CurrentUserStartupFolder_Enumerate_StoresFilePathInLocation_AndFolderInContainingDirectory()
    {
        var engine = new StartupScoreEngine();
        var tempFolder = Path.Combine(Path.GetTempPath(), $"startup_user_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        var shortcutPath = Path.Combine(tempFolder, "UserApp.lnk");

        try
        {
            File.WriteAllText(shortcutPath, "mock shortcut");

            var destination = new Dictionary<string, StartupEntry>();
            var enumMethod = typeof(StartupScoreEngine).GetMethod(
                "EnumerateStartupFolder",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(enumMethod);

            enumMethod.Invoke(engine, new object[] { tempFolder, StartupSourceType.StartupFolderCurrentUser, destination });

            Assert.Single(destination);
            var entry = destination[$"{StartupSourceType.StartupFolderCurrentUser}_UserApp.lnk"];

            // Verify: Location is the actual file path on disk (File.Exists succeeds)
            Assert.Equal(shortcutPath, entry.Location);
            Assert.True(File.Exists(entry.Location));

            // Verify: ContainingDirectory is the folder path (Directory.Exists succeeds)
            Assert.Equal(tempFolder, entry.ContainingDirectory);
            Assert.True(Directory.Exists(entry.ContainingDirectory));

            Assert.Equal(shortcutPath, entry.FilePath);
            Assert.Equal(StartupSourceType.StartupFolderCurrentUser, entry.SourceType);
            Assert.True(entry.IsEnabled);
        }
        finally
        {
            if (Directory.Exists(tempFolder))
            {
                Directory.Delete(tempFolder, true);
            }
        }
    }

    [Fact]
    public void CurrentUserStartupFolder_EnableDisable_RoundTrip_WorksAndPreservesDirectory()
    {
        var engine = new StartupScoreEngine();
        var tempFolder = Path.Combine(Path.GetTempPath(), $"startup_roundtrip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        var originalFile = Path.Combine(tempFolder, "MyTool.exe");

        try
        {
            File.WriteAllText(originalFile, "binary payload");

            var entry = new StartupEntry(
                id: "test_roundtrip",
                name: "MyTool",
                command: originalFile,
                executablePath: originalFile,
                location: originalFile,
                sourceType: StartupSourceType.StartupFolderCurrentUser,
                isEnabled: true,
                filePath: originalFile,
                containingDirectory: tempFolder);

            // 1. Disable
            var disableResult = engine.ModifyEntryStatus(entry, false);
            Assert.True(disableResult.Success);
            Assert.Equal(StartupOperationStatus.Success, disableResult.Status);
            Assert.False(entry.IsEnabled);

            var expectedDisabledFile = originalFile + ".disabled";
            Assert.Equal(expectedDisabledFile, entry.Location);
            Assert.Equal(expectedDisabledFile, entry.FilePath);
            Assert.True(File.Exists(expectedDisabledFile));
            Assert.False(File.Exists(originalFile));
            Assert.True(Directory.Exists(tempFolder));

            // 2. Already in desired state returns Unchanged
            var redundantDisableResult = engine.ModifyEntryStatus(entry, false);
            Assert.False(redundantDisableResult.Success);
            Assert.Equal(StartupOperationStatus.AlreadyInDesiredState, redundantDisableResult.Status);

            // 3. Re-enable
            var enableResult = engine.ModifyEntryStatus(entry, true);
            Assert.True(enableResult.Success);
            Assert.Equal(StartupOperationStatus.Success, enableResult.Status);
            Assert.True(entry.IsEnabled);
            Assert.Equal(originalFile, entry.Location);
            Assert.Equal(originalFile, entry.FilePath);
            Assert.True(File.Exists(originalFile));
            Assert.False(File.Exists(expectedDisabledFile));
            Assert.True(Directory.Exists(tempFolder));
        }
        finally
        {
            if (Directory.Exists(tempFolder))
            {
                Directory.Delete(tempFolder, true);
            }
        }
    }

    // 2. All-users startup folder
    [Fact]
    public void AllUsersStartupFolder_RequiresAdmin_DeniedWhenNonAdmin()
    {
        var engine = new TestableStartupEngine(isAdmin: false);
        var tempFolder = Path.Combine(Path.GetTempPath(), $"startup_common_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        var commonFile = Path.Combine(tempFolder, "CommonApp.lnk");

        try
        {
            File.WriteAllText(commonFile, "mock shortcut");

            var entry = new StartupEntry(
                id: "test_common",
                name: "CommonApp",
                command: commonFile,
                executablePath: null,
                location: commonFile,
                sourceType: StartupSourceType.StartupFolderLocalMachine,
                isEnabled: true,
                filePath: commonFile,
                containingDirectory: tempFolder);

            var result = engine.ModifyEntryStatus(entry, false);
            Assert.False(result.Success);
            Assert.Equal(StartupOperationStatus.AccessDenied, result.Status);
            Assert.Contains("Administrator privileges are required", result.Message);
            Assert.True(entry.IsEnabled); // State unchanged
            Assert.True(File.Exists(commonFile)); // File untouched
        }
        finally
        {
            if (Directory.Exists(tempFolder))
            {
                Directory.Delete(tempFolder, true);
            }
        }
    }

    [Fact]
    public void AllUsersStartupFolder_ModifiesSuccessfullyWhenAdmin()
    {
        var engine = new TestableStartupEngine(isAdmin: true);
        var tempFolder = Path.Combine(Path.GetTempPath(), $"startup_common_admin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        var commonFile = Path.Combine(tempFolder, "CommonApp.lnk");

        try
        {
            File.WriteAllText(commonFile, "mock shortcut");

            var entry = new StartupEntry(
                id: "test_common_admin",
                name: "CommonApp",
                command: commonFile,
                executablePath: null,
                location: commonFile,
                sourceType: StartupSourceType.StartupFolderLocalMachine,
                isEnabled: true,
                filePath: commonFile,
                containingDirectory: tempFolder);

            var result = engine.ModifyEntryStatus(entry, false);
            Assert.True(result.Success);
            Assert.Equal(StartupOperationStatus.Success, result.Status);
            Assert.False(entry.IsEnabled);
            Assert.True(File.Exists(commonFile + ".disabled"));
        }
        finally
        {
            if (Directory.Exists(tempFolder))
            {
                Directory.Delete(tempFolder, true);
            }
        }
    }

    // 3. Registry HKCU
    [Fact]
    public void RegistryHKCU_EnableDisable_RoundTrip_UpdatesBinaryPayload()
    {
        var engine = new StartupScoreEngine();
        string testValName = $"NeuralTask_Test_{Guid.NewGuid():N}";
        const string approvedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        try
        {
            var entry = new StartupEntry(
                id: $"RegistryRunCurrentUser_{testValName}",
                name: testValName,
                command: @"C:\TestApp\test.exe",
                executablePath: @"C:\TestApp\test.exe",
                location: @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
                sourceType: StartupSourceType.RegistryRunCurrentUser,
                isEnabled: true);

            // 1. Disable HKCU entry
            var disableResult = engine.ModifyEntryStatus(entry, false);
            Assert.True(disableResult.Success);
            Assert.Equal(StartupOperationStatus.Success, disableResult.Status);
            Assert.False(entry.IsEnabled);

            // Verify registry value
            using (var key = Registry.CurrentUser.OpenSubKey(approvedPath, false))
            {
                Assert.NotNull(key);
                var data = key.GetValue(testValName) as byte[];
                Assert.NotNull(data);
                Assert.Equal(0x03, data[0]); // 0x03 = Disabled
            }

            // 2. Re-enable HKCU entry
            var enableResult = engine.ModifyEntryStatus(entry, true);
            Assert.True(enableResult.Success);
            Assert.Equal(StartupOperationStatus.Success, enableResult.Status);
            Assert.True(entry.IsEnabled);

            using (var key = Registry.CurrentUser.OpenSubKey(approvedPath, false))
            {
                Assert.NotNull(key);
                var data = key.GetValue(testValName) as byte[];
                Assert.NotNull(data);
                Assert.Equal(0x02, data[0]); // 0x02 = Enabled
            }
        }
        finally
        {
            using var key = Registry.CurrentUser.OpenSubKey(approvedPath, true);
            key?.DeleteValue(testValName, false);
        }
    }

    // 4. Registry HKLM
    [Fact]
    public void RegistryHKLM_RequiresAdmin_DeniedWhenNonAdmin()
    {
        var engine = new TestableStartupEngine(isAdmin: false);
        var entry = new StartupEntry(
            id: "test_hklm",
            name: "HklmApp",
            command: @"C:\App\app.exe",
            executablePath: @"C:\App\app.exe",
            location: @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run",
            sourceType: StartupSourceType.RegistryRunLocalMachine,
            isEnabled: true);

        var result = engine.ModifyEntryStatus(entry, false);
        Assert.False(result.Success);
        Assert.Equal(StartupOperationStatus.AccessDenied, result.Status);
        Assert.Contains("Administrator privileges are required", result.Message);
        Assert.True(entry.IsEnabled); // State unchanged
    }

    // 5. Scheduled task classification
    [Theory]
    [InlineData("TaskScheduler", @"C:\App\task.exe", StartupSourceType.ScheduledTask)]
    [InlineData(@"\Microsoft\Windows\Tasks\Maintenance", @"C:\App\task.exe", StartupSourceType.ScheduledTask)]
    [InlineData("Task: GoogleUpdateTaskUser", @"C:\Google\update.exe", StartupSourceType.ScheduledTask)]
    [InlineData("HKLM\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", @"C:\App\hklm.exe", StartupSourceType.RegistryRunLocalMachine)]
    [InlineData("HKLM\\Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Run", @"C:\App\wow64.exe", StartupSourceType.RegistryRunLocalMachine)]
    [InlineData("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", @"C:\App\hkcu.exe", StartupSourceType.RegistryRunCurrentUser)]
    [InlineData("Startup", @"C:\App\tool.lnk", StartupSourceType.StartupFolderCurrentUser)]
    [InlineData("Common Startup", @"C:\App\tool.lnk", StartupSourceType.StartupFolderLocalMachine)]
    [InlineData("CustomUnknownSource", @"C:\App\unsupported.exe", StartupSourceType.OtherUnsupported)]
    public void ClassifyStartupSource_AccuratelyClassifiesMechanisms(string location, string command, StartupSourceType expectedSource)
    {
        var classified = StartupScoreEngine.ClassifyStartupSource(location, command, out bool is32Bit);
        Assert.Equal(expectedSource, classified);

        if (location.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
        {
            Assert.True(is32Bit);
        }
        else
        {
            Assert.False(is32Bit);
        }
    }

    [Fact]
    public void ClassifyStartupSource_NeverInfersRegistryFromMissingHKLM()
    {
        // When WMI location does not contain HKLM, it should NEVER default to RegistryRunCurrentUser
        var classified = StartupScoreEngine.ClassifyStartupSource("CustomServiceOrTool", "tool.exe", out _);
        Assert.NotEqual(StartupSourceType.RegistryRunCurrentUser, classified);
        Assert.Equal(StartupSourceType.OtherUnsupported, classified);
    }

    // 6. Unsupported startup source
    [Fact]
    public void UnsupportedStartupSource_ScheduledTask_ReturnsUnsupportedOperation_AndDoesNotTouchRegistry()
    {
        var engine = new StartupScoreEngine();
        var taskEntry = new StartupEntry(
            id: "scheduled_task_1",
            name: "NightlyBackup",
            command: @"C:\Backup\backup.exe",
            executablePath: @"C:\Backup\backup.exe",
            location: @"\Tasks\NightlyBackup",
            sourceType: StartupSourceType.ScheduledTask,
            isEnabled: true);

        var result = engine.ModifyEntryStatus(taskEntry, false);
        Assert.False(result.Success);
        Assert.Equal(StartupOperationStatus.UnsupportedOperation, result.Status);
        Assert.Contains("Enable/disable operations are not supported for 'ScheduledTask'", result.Message);
        Assert.True(taskEntry.IsEnabled); // State unchanged
    }

    [Fact]
    public void UnsupportedStartupSource_OtherUnsupported_ReturnsUnsupportedOperation()
    {
        var engine = new StartupScoreEngine();
        var unsupportedEntry = new StartupEntry(
            id: "other_1",
            name: "ThirdPartyManager",
            command: @"C:\Vendor\daemon.exe",
            executablePath: @"C:\Vendor\daemon.exe",
            location: "ThirdPartyStartupMgr",
            sourceType: StartupSourceType.OtherUnsupported,
            isEnabled: true);

        var result = engine.ModifyEntryStatus(unsupportedEntry, false);
        Assert.False(result.Success);
        Assert.Equal(StartupOperationStatus.UnsupportedOperation, result.Status);
        Assert.Contains("not supported for 'OtherUnsupported'", result.Message);
        Assert.True(unsupportedEntry.IsEnabled); // State unchanged
    }

    // 7. Missing startup file
    [Fact]
    public void MissingStartupFile_ReturnsFileNotFound_AndDoesNotReportSuccess()
    {
        var engine = new StartupScoreEngine();
        string nonExistentPath = Path.Combine(Path.GetTempPath(), $"non_existent_{Guid.NewGuid():N}.exe");

        var entry = new StartupEntry(
            id: "missing_file_test",
            name: "GhostApp",
            command: nonExistentPath,
            executablePath: nonExistentPath,
            location: nonExistentPath,
            sourceType: StartupSourceType.StartupFolderCurrentUser,
            isEnabled: true,
            filePath: nonExistentPath);

        var result = engine.ModifyEntryStatus(entry, false);
        Assert.False(result.Success);
        Assert.Equal(StartupOperationStatus.FileNotFound, result.Status);
        Assert.Contains("does not exist on disk", result.Message);
        Assert.True(entry.IsEnabled); // State unchanged
    }

    // 8. Command-line parsing with spaces (SEC-08)
    [Fact]
    public void ParseCommand_QuotedAndUnquotedPaths_ParsedCorrectly()
    {
        // Case A: Quoted path with arguments
        StartupScoreEngine.ParseCommand("\"C:\\Program Files\\App\\app.exe\" --silent /run", out var targetA, out var argsA);
        Assert.Equal(@"C:\Program Files\App\app.exe", targetA);
        Assert.Equal("--silent /run", argsA);

        // Case B: Quoted path without arguments
        StartupScoreEngine.ParseCommand("\"C:\\Program Files\\App\\app.exe\"", out var targetB, out var argsB);
        Assert.Equal(@"C:\Program Files\App\app.exe", targetB);
        Assert.Equal(string.Empty, argsB);

        // Case C: Unquoted path with spaces and arguments
        StartupScoreEngine.ParseCommand(@"C:\Program Files (x86)\App\tool.exe -background", out var targetC, out var argsC);
        Assert.Equal(@"C:\Program Files (x86)\App\tool.exe", targetC);
        Assert.Equal("-background", argsC);

        // Case D: Plain unquoted path without arguments
        StartupScoreEngine.ParseCommand(@"C:\Utils\helper.bat", out var targetD, out var argsD);
        Assert.Equal(@"C:\Utils\helper.bat", targetD);
        Assert.Equal(string.Empty, argsD);
    }
}
