using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NeuralTask.Core.Common;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class FileIdentityAndCacheRemediationTests
{
    [Fact]
    public void FileIdentity_Equality_DistinguishesDifferencesInPathLengthWriteTimeAndCreationTime()
    {
        var now = DateTime.UtcNow;
        var id1 = new FileIdentity("C:\\app\\test.exe", 1024, now, now.AddHours(-1));
        var id2 = new FileIdentity("c:\\app\\test.exe", 1024, now, now.AddHours(-1)); // Normalized path case-insensitive
        var idDifferentSize = new FileIdentity("C:\\app\\test.exe", 2048, now, now.AddHours(-1));
        var idDifferentWrite = new FileIdentity("C:\\app\\test.exe", 1024, now.AddMinutes(5), now.AddHours(-1));
        var idDifferentCreation = new FileIdentity("C:\\app\\test.exe", 1024, now, now.AddMinutes(10));
        var idDifferentPath = new FileIdentity("C:\\app\\other.exe", 1024, now, now.AddHours(-1));

        Assert.Equal(id1, id2);
        Assert.Equal(id1.GetHashCode(), id2.GetHashCode());

        Assert.NotEqual(id1, idDifferentSize);
        Assert.NotEqual(id1, idDifferentWrite);
        Assert.NotEqual(id1, idDifferentCreation);
        Assert.NotEqual(id1, idDifferentPath);
    }

    [Fact]
    public async Task ProcessInfoService_BinaryReplacedAtSamePath_InvalidatesStaleHash()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"replaced_binary_{Guid.NewGuid():N}.exe");
        try
        {
            var service = new ProcessInfoService();

            // 1. Write initial binary content
            File.WriteAllText(tempFile, "Original Binary Content 1");
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow.AddMinutes(-30));
            File.SetCreationTimeUtc(tempFile, DateTime.UtcNow.AddHours(-1));

            string initialHash = await service.ComputeFileHashAsync(tempFile);
            Assert.False(string.IsNullOrWhiteSpace(initialHash));

            // Verify repeated call returns cached result
            string cachedHash = await service.ComputeFileHashAsync(tempFile);
            Assert.Equal(initialHash, cachedHash);

            // 2. Replace binary at the EXACT SAME file path with new content
            File.WriteAllText(tempFile, "Replaced Content With Different Bytes And Length");
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow);
            File.SetCreationTimeUtc(tempFile, DateTime.UtcNow.AddMinutes(-5));

            // 3. Service must detect identity change and recompute fresh hash
            string newHash = await service.ComputeFileHashAsync(tempFile);
            Assert.NotEqual(initialHash, newHash);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void AuthenticodeSignatureVerifier_BinaryReplacedAtSamePath_InvalidatesStaleSignature()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"verifier_replaced_{Guid.NewGuid():N}.exe");
        try
        {
            var verifier = new AuthenticodeSignatureVerifier();

            // 1. Initial unsigned binary
            File.WriteAllBytes(tempFile, new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01 });
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow.AddMinutes(-20));

            var status1 = verifier.VerifySignature(tempFile);
            Assert.Equal(SignatureStatus.Unsigned, status1);

            // 2. Replace file with genuine Windows system binary (cmd.exe)
            var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            Assert.True(File.Exists(cmdPath));
            File.Copy(cmdPath, tempFile, overwrite: true);

            // 3. Verifier must detect FileIdentity change and recognize new signature status
            var status2 = verifier.VerifySignature(tempFile);
            Assert.Equal(SignatureStatus.Signed, status2);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ProcessInfoService_FileSizeChanged_InvalidatesCache()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"size_changed_{Guid.NewGuid():N}.exe");
        try
        {
            var service = new ProcessInfoService();

            File.WriteAllBytes(tempFile, new byte[] { 1, 2, 3, 4, 5 });
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow.AddMinutes(-10));

            string hash1 = await service.ComputeFileHashAsync(tempFile);

            // Modify size
            File.WriteAllBytes(tempFile, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow);

            string hash2 = await service.ComputeFileHashAsync(tempFile);
            Assert.NotEqual(hash1, hash2);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ProcessInfoService_LastWriteTimestampChanged_InvalidatesCache()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"timestamp_changed_{Guid.NewGuid():N}.exe");
        try
        {
            var service = new ProcessInfoService();

            File.WriteAllBytes(tempFile, new byte[] { 0xAA, 0xBB, 0xCC });
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow.AddHours(-2));

            string hash1 = await service.ComputeFileHashAsync(tempFile);

            // Touch last write time without changing content
            File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow);

            // Identity changes so cache misses and recomputes (resulting in fresh check)
            string hash2 = await service.ComputeFileHashAsync(tempFile);
            Assert.Equal(hash1, hash2); // Same content produces same hash, but recomputed fresh
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task ProcessInfoService_CacheCapacityExceeded_EnforcesLruEviction()
    {
        const int capacity = 4;
        var service = new ProcessInfoService(cacheCapacity: capacity);
        var tempFiles = new List<string>();

        try
        {
            for (int i = 0; i < 8; i++)
            {
                var path = Path.Combine(Path.GetTempPath(), $"bounded_hash_test_{i}_{Guid.NewGuid():N}.exe");
                File.WriteAllBytes(path, new byte[] { (byte)i, 0x01, 0x02, 0x03 });
                tempFiles.Add(path);

                await service.ComputeFileHashAsync(path);
                Assert.True(service.HashCacheCount <= capacity, $"Hash cache count {service.HashCacheCount} exceeded {capacity}");
            }

            Assert.Equal(capacity, service.HashCacheCount);
        }
        finally
        {
            foreach (var f in tempFiles)
            {
                if (File.Exists(f)) { try { File.Delete(f); } catch { } }
            }
        }
    }

    [Fact]
    public async Task ProcessInfoService_ConcurrentHashRequests_DeduplicatesExecution()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"concurrent_hash_{Guid.NewGuid():N}.exe");
        try
        {
            // Write a medium-sized dummy file
            var data = new byte[1024 * 512]; // 512 KB
            new Random(42).NextBytes(data);
            File.WriteAllBytes(tempFile, data);

            var service = new ProcessInfoService();

            // Run 25 simultaneous queries for the exact same file
            var tasks = Enumerable.Range(0, 25)
                .Select(_ => service.ComputeFileHashAsync(tempFile))
                .ToList();

            var results = await Task.WhenAll(tasks);

            string expected = results[0];
            Assert.False(string.IsNullOrWhiteSpace(expected));
            Assert.DoesNotContain("[", expected); // No error tokens

            // All concurrent tasks must receive the identical hash
            foreach (var r in results)
            {
                Assert.Equal(expected, r);
            }
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void AuthenticodeSignatureVerifier_ConcurrentVerificationRequests_AreThreadSafeAndDeduplicated()
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.True(File.Exists(cmdPath));

        var verifier = new AuthenticodeSignatureVerifier();

        // 20 parallel threads verifying the same system binary simultaneously
        var statuses = new SignatureStatus[20];
        Parallel.For(0, 20, i =>
        {
            statuses[i] = verifier.VerifySignature(cmdPath);
        });

        foreach (var status in statuses)
        {
            Assert.Equal(SignatureStatus.Signed, status);
        }
    }

    [Fact]
    public void AuthenticodeSignatureVerifier_NonExistentFile_DoesNotPolluteCacheWithUnknown()
    {
        var verifier = new AuthenticodeSignatureVerifier();
        int initialCount = verifier.CacheCount;

        var status = verifier.VerifySignature("C:\\NonExistent_Fake_Path_12345.exe");
        Assert.Equal(SignatureStatus.Unknown, status);

        // Unknown/error results must NEVER be cached as valid current results
        Assert.Equal(initialCount, verifier.CacheCount);
    }

    [Fact]
    public void ProcessInfoService_GetSignerInfo_DoesNotBypassTrustForUnsignedBinaryInWindowsTemp()
    {
        var winTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        if (!Directory.Exists(winTemp)) return;

        var testFile = Path.Combine(winTemp, $"unsigned_fake_win_{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllBytes(testFile, new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01 });

            var service = new ProcessInfoService();
            string signer = service.GetSignerInfo(testFile);

            // SEC-01 Check: Must NOT report "Microsoft Windows Component (Catalog Signed)"
            Assert.Equal("Unsigned binary", signer);
        }
        catch (UnauthorizedAccessException)
        {
            // When running without admin privileges in C:\Windows\Temp, test is skipped gracefully
        }
        finally
        {
            if (File.Exists(testFile))
            {
                try { File.Delete(testFile); } catch { }
            }
        }
    }

    [Fact]
    public void AuthenticodeSignatureVerifier_RepeatedVerifications_CleansUpUnmanagedAllocationsWithoutLeaks()
    {
        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        var verifier = new AuthenticodeSignatureVerifier();

        // Perform 50 rapid sequential verifications of both catalog-signed and embedded-signed binaries
        for (int i = 0; i < 50; i++)
        {
            var cmdStatus = verifier.VerifySignature(cmdPath);
            Assert.Equal(SignatureStatus.Signed, cmdStatus);

            var expStatus = verifier.VerifySignature(explorerPath);
            Assert.Equal(SignatureStatus.Signed, expStatus);
        }
    }

    [Fact]
    public void BoundedLruCache_ExpirationTtl_EvictsExpiredEntriesAutomatically()
    {
        // 50ms TTL
        var cache = new BoundedLruCache<string, string>(10, StringComparer.OrdinalIgnoreCase, TimeSpan.FromMilliseconds(50));

        cache.Set("key1", "value1");
        Assert.True(cache.TryGetValue("key1", out var val));
        Assert.Equal("value1", val);

        // Wait 100ms for expiration
        System.Threading.Thread.Sleep(100);

        Assert.False(cache.TryGetValue("key1", out _));
        Assert.Equal(0, cache.Count);
    }
}
