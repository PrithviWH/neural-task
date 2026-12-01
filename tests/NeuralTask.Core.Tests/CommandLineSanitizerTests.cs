using System;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class CommandLineSanitizerTests
{
    // 1. Quoted passwords
    [Fact]
    public void QuotedPasswords_WithSpacesAndEquals_MaskedSuccessfully()
    {
        // Double-quoted password with spaces using equals
        var cmd1 = @"service.exe --password=""P@ss w0rd With Sp@ces!"" --verbose";
        var result1 = CommandLineSanitizer.Sanitize(cmd1);
        Assert.Equal(@"service.exe --password=******** --verbose", result1);

        // Double-quoted password with spaces using whitespace separator
        var cmd2 = @"service.exe --password ""P@ss w0rd With Sp@ces!"" --port 8080";
        var result2 = CommandLineSanitizer.Sanitize(cmd2);
        Assert.Equal(@"service.exe --password ******** --port 8080", result2);

        // Single-quoted password
        var cmd3 = @"app.exe -passwd 'SingleQuotedPass 123' --run";
        var result3 = CommandLineSanitizer.Sanitize(cmd3);
        Assert.Equal(@"app.exe -passwd ******** --run", result3);

        // Windows-style colon slash flag
        var cmd4 = @"tool.exe /pwd:""SecretPassword""";
        var result4 = CommandLineSanitizer.Sanitize(cmd4);
        Assert.Equal(@"tool.exe /pwd:********", result4);
    }

    // 2. API tokens
    [Fact]
    public void ApiTokens_VariousFlagFormats_MaskedSuccessfully()
    {
        // --token
        var cmd1 = "runner.exe --token ghp_1234567890abcdefghijklmnopqrstuvwxyz";
        Assert.Equal("runner.exe --token ********", CommandLineSanitizer.Sanitize(cmd1));

        // --access_token
        var cmd2 = "auth-agent.exe --access_token=eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.e30.t-IDc";
        Assert.Equal("auth-agent.exe --access_token=********", CommandLineSanitizer.Sanitize(cmd2));

        // --api-key and --api_key
        var cmd3 = "client.exe --api-key sk_live_abcdef123456 --api_key=sk_test_789";
        Assert.Equal("client.exe --api-key ******** --api_key=********", CommandLineSanitizer.Sanitize(cmd3));

        // --client_secret
        var cmd4 = "oauth.exe --client_secret \"super-secret-client-token\"";
        Assert.Equal("oauth.exe --client_secret ********", CommandLineSanitizer.Sanitize(cmd4));

        // Authorization header token
        var cmd5 = "curl -H \"Authorization: Bearer my_secret_bearer_token\" https://api.internal";
        Assert.Equal("curl -H \"Authorization: Bearer ********\" https://api.internal", CommandLineSanitizer.Sanitize(cmd5));
    }

    // 3. Connection strings
    [Fact]
    public void ConnectionStrings_DatabaseAndUriCredentials_MaskedSuccessfully()
    {
        // ADO.NET / SQL connection string embedded in argument
        var cmd1 = @"service.exe --connection-string ""Server=tcp:sql.db.windows.net,1433;Database=prod;User ID=admin;Password=SuperSecretPassword123!;Encrypt=True;""";
        var result1 = CommandLineSanitizer.Sanitize(cmd1);
        Assert.Equal(@"service.exe --connection-string ********", result1);

        // Raw SQL connection string argument with Password=...;
        var cmd2 = @"datasync.exe ""Data Source=sql.prod;Initial Catalog=app;User Id=sa;Password=SecretP@ssword;""";
        var result2 = CommandLineSanitizer.Sanitize(cmd2);
        Assert.Contains("Password=********;", result2);
        Assert.DoesNotContain("SecretP@ssword", result2);

        // Raw connection string with PWD=...;
        var cmd3 = @"datasync.exe ""Server=localhost;Database=dev;Uid=root;PWD=MySqlPassword123;""";
        var result3 = CommandLineSanitizer.Sanitize(cmd3);
        Assert.Contains("PWD=********;", result3);
        Assert.DoesNotContain("MySqlPassword123", result3);

        // URI credentials (PostgreSQL / MongoDB / Redis / HTTPS)
        var cmd4 = "node.exe app.js mongodb://admin:clusterP@ssw0rd!@cluster0.mongodb.net:27017/prod";
        var result4 = CommandLineSanitizer.Sanitize(cmd4);
        Assert.Equal("node.exe app.js mongodb://admin:********@cluster0.mongodb.net:27017/prod", result4);

        var cmd5 = "worker.exe postgresql://dbuser:mypassword@10.0.0.5:5432/main";
        var result5 = CommandLineSanitizer.Sanitize(cmd5);
        Assert.Equal("worker.exe postgresql://dbuser:********@10.0.0.5:5432/main", result5);

        // curl userinfo
        var cmd6 = "curl -u myuser:mysecret https://api.example.com";
        var result6 = CommandLineSanitizer.Sanitize(cmd6);
        Assert.Equal("curl -u myuser:******** https://api.example.com", result6);
    }

    // 4. Environment variable assignments
    [Fact]
    public void EnvironmentVariableAssignments_MaskedSuccessfully()
    {
        var cmd1 = "cmd.exe /c PASSWORD=SecretEnvPassword python main.py";
        var result1 = CommandLineSanitizer.Sanitize(cmd1);
        Assert.Equal("cmd.exe /c PASSWORD=******** python main.py", result1);

        var cmd2 = "env API_KEY=\"sk_live_env_key\" CLIENT_SECRET='xyz123' node server.js";
        var result2 = CommandLineSanitizer.Sanitize(cmd2);
        Assert.Equal("env API_KEY=******** CLIENT_SECRET=******** node server.js", result2);

        var cmd3 = "ACCESS_TOKEN=token123 AUTH_TOKEN=token456 ./deploy.sh";
        var result3 = CommandLineSanitizer.Sanitize(cmd3);
        Assert.Equal("ACCESS_TOKEN=******** AUTH_TOKEN=******** ./deploy.sh", result3);
    }

    // 5. Arguments containing spaces
    [Fact]
    public void ArgumentsContainingSpaces_PreservesNonSensitive_MasksSensitive()
    {
        // Non-sensitive argument with spaces is preserved
        var cmd1 = @"app.exe --input ""C:\Program Files\Common Files\data.csv"" --output ""D:\My Documents\report.xlsx""";
        var result1 = CommandLineSanitizer.Sanitize(cmd1);
        Assert.Equal(cmd1, result1);

        // Sensitive argument with spaces is masked
        var cmd2 = @"app.exe --password ""this is my complex password with spaces"" --user ""John Doe""";
        var result2 = CommandLineSanitizer.Sanitize(cmd2);
        Assert.Equal(@"app.exe --password ******** --user ""John Doe""", result2);
    }

    // 6. Mixed-case secret keys
    [Fact]
    public void MixedCaseSecretKeys_CaseInsensitivelyMasked()
    {
        var cmd1 = "app.exe --PassWord=MixedCaseSecret";
        Assert.Equal("app.exe --PassWord=********", CommandLineSanitizer.Sanitize(cmd1));

        var cmd2 = "app.exe --API_KEY \"MyApiToken\"";
        Assert.Equal("app.exe --API_KEY ********", CommandLineSanitizer.Sanitize(cmd2));

        var cmd3 = "app.exe pAsSwOrD=SecretEnvVal";
        Assert.Equal("app.exe pAsSwOrD=********", CommandLineSanitizer.Sanitize(cmd3));

        var cmd4 = "app.exe /SECRET:TopSecret";
        Assert.Equal("app.exe /SECRET:********", CommandLineSanitizer.Sanitize(cmd4));
    }

    // 7. Normal command-line arguments
    [Fact]
    public void NormalCommandLineArguments_CompletelyPreserved()
    {
        var cmd1 = @"notepad.exe ""C:\Users\Admin\Desktop\notes.txt""";
        Assert.Equal(cmd1, CommandLineSanitizer.Sanitize(cmd1));

        var cmd2 = "git.exe commit -m \"fix: update password reset workflow logic\"";
        Assert.Equal(cmd2, CommandLineSanitizer.Sanitize(cmd2));

        var cmd3 = "dotnet.exe test tests/NeuralTask.Core.Tests/NeuralTask.Core.Tests.csproj --configuration Release --verbosity normal";
        Assert.Equal(cmd3, CommandLineSanitizer.Sanitize(cmd3));

        var cmd4 = "docker.exe run -d -p 8080:80 --name webserver nginx:alpine";
        Assert.Equal(cmd4, CommandLineSanitizer.Sanitize(cmd4));
    }

    // 8. Empty command lines
    [Fact]
    public void EmptyCommandLines_HandledSafely()
    {
        Assert.Equal("", CommandLineSanitizer.Sanitize(""));
        Assert.Equal("   ", CommandLineSanitizer.Sanitize("   "));
        Assert.Equal("—", CommandLineSanitizer.Sanitize(null));
        Assert.Equal("[Custom Fallback]", CommandLineSanitizer.Sanitize(null, "[Custom Fallback]"));
    }

    // 9. ProcessReport formatting and construction
    [Fact]
    public void ProcessReport_FormatReport_AndConstructor_AlwaysSanitizesCommandLine()
    {
        var rawCommandLine = @"daemon.exe --password ""SensitivePassword123"" --port 8080";

        var report = new ProcessReport(
            Pid: 1234,
            Name: "daemon.exe",
            ParentPid: 1000,
            ExecutablePath: @"C:\Tools\daemon.exe",
            CommandLine: rawCommandLine,
            Sha256Hash: "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855",
            SignerInfo: "Verified Publisher",
            CpuPercent: 5.5,
            RamBytes: 100_000_000,
            IoBytesPerSec: 50_000,
            StartTime: DateTimeOffset.UtcNow,
            FormattedText: ProcessReport.FormatReport(
                1234, "daemon.exe", 1000, @"C:\Tools\daemon.exe", rawCommandLine,
                "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", "Verified Publisher",
                5.5, 100_000_000, 50_000, DateTimeOffset.UtcNow)
        );

        // Report.CommandLine property must be sanitized
        Assert.Equal(@"daemon.exe --password ******** --port 8080", report.CommandLine);
        Assert.DoesNotContain("SensitivePassword123", report.CommandLine);

        // Report.FormattedText must be sanitized (this is what gets copied to clipboard)
        Assert.Contains("Command Line : daemon.exe --password ******** --port 8080", report.FormattedText);
        Assert.DoesNotContain("SensitivePassword123", report.FormattedText);
    }

    // 10. ProcessInspectorViewModel and CommandLineSanitizer consistency
    [Fact]
    public void ProcessInspectorViewModel_UsesCentralizedCommandLineSanitizer()
    {
        var raw = "app.exe --api_key=sk_live_99999 --token secret_token";
        var inspectorSanitized = ProcessInspectorViewModel.SanitizeCommandLine(raw);
        var directSanitized = CommandLineSanitizer.Sanitize(raw);

        Assert.Equal(directSanitized, inspectorSanitized);
        Assert.Equal("app.exe --api_key=******** --token ********", inspectorSanitized);
    }
}
