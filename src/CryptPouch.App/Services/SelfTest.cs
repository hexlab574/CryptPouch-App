using System.Text;
using System.Text.Json;
using CryptPouch.Core;
using Microsoft.Maui.Storage;

namespace CryptPouch.App.Services
{
    public sealed record CheckResult(string Name, bool Ok, string Detail);

    /// <summary>
    /// A short in-app ring buffer of recent failures. It keeps type, message,
    /// target site and the first stack frame - enough to identify which API threw
    /// on a device where we cannot attach a debugger. Nothing secret is kept:
    /// passwords and plaintext never enter this buffer.
    /// </summary>
    public static class Diagnostics
    {
        private const int Capacity = 10;
        private static readonly List<string> Entries = new();

        public static void Record(string context, Exception ex)
        {
            var line = string.Join(" | ",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                context,
                ex.GetType().Name,
                ex.Message.Replace('\n', ' '),
                "at " + (ex.TargetSite?.ToString() ?? "?"),
                FirstFrame(ex));
            Entries.Add(line);
            while (Entries.Count > Capacity)
                Entries.RemoveAt(0);
        }

        private static string FirstFrame(Exception ex)
        {
            var trace = ex.StackTrace?.Split('\n') ?? Array.Empty<string>();
            return trace.Length == 0 ? "" : trace[0].Trim();
        }

        public static string Dump()
        {
            if (Entries.Count == 0)
                return "(no recorded failures)";
            return string.Join("\n", Entries);
        }

        public static void Clear() => Entries.Clear();
    }

    /// <summary>
    /// Runs the primitives the app depends on, one step at a time, so a platform
    /// failure ("operation is not supported on this platform") reports which step
    /// broke instead of a single opaque message.
    /// </summary>
    public static class SelfTest
    {
        public static async Task<List<CheckResult>> RunAsync(IProgress<string>? progress = null)
        {
            var results = new List<CheckResult>();

            results.Add(Check(AppState.T("临时文件：写入 + fsync + 重命名", "Temp file: write + fsync + move"), () =>
            {
                var dir = Path.Combine(FileSystem.CacheDirectory, "CryptPouch");
                Directory.CreateDirectory(dir);
                var a = Path.Combine(dir, "selftest-" + Guid.NewGuid().ToString("N") + ".tmp");
                var b = Path.Combine(dir, "selftest-" + Guid.NewGuid().ToString("N") + ".bin");
                try
                {
                    bool forced;
                    using (var fs = new FileStream(a, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        fs.Write(new byte[] { 0x43, 0x50, 0x01, 0x02 });
                        forced = IoCompat.FlushToDisk(fs);
                    }
                    IoCompat.MoveOverwrite(a, b);
                    var length = new FileInfo(b).Length;
                    return $"{length} B · fsync " + (forced ? "ok" : "fallback (plain flush)");
                }
                finally
                {
                    TryDelete(a);
                    TryDelete(b);
                }
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("fsync 原语（不回退，仅探测）", "Raw fsync probe (no fallback)"), () =>
            {
                var path = Path.Combine(FileSystem.CacheDirectory, "CryptPouch",
                    "probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                try
                {
                    using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    fs.Write(new byte[] { 0x01 });
                    var raw = IoCompat.RawFlushSupported(fs);
                    return raw ? "supported" : "PlatformNotSupported - volumes fall back to plain flush";
                }
                finally
                {
                    TryDelete(path);
                }
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("SHA-256 增量哈希（1 MiB）", "SHA-256 incremental hash (1 MiB)"), () =>
            {
                using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
                    System.Security.Cryptography.HashAlgorithmName.SHA256);
                var buffer = new byte[1024 * 1024];
                hash.AppendData(buffer);
                var digest = hash.GetHashAndReset();
                return Convert.ToHexString(digest)[..16] + "…";
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("Argon2id 派生（8 MiB / 1 轮）", "Argon2id derive (8 MiB / 1 pass)"), () =>
            {
                var salt = new byte[16];
                var key = Kdf.Argon2id("selftest", salt, new KdfParams(1, 8 * 1024, 1));
                var text = Convert.ToHexString(key)[..16] + "…";
                Kdf.Zero(key);
                return text;
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("XChaCha20-Poly1305 文本往返（$XS1$）", "XChaCha20-Poly1305 text round-trip ($XS1$)"), () =>
            {
                var plain = "CryptPouch self-test";
                var cipher = TextCipher.Encrypt(plain, "selftest-pass", TextCipher.AlgXChaCha, false);
                var back = TextCipher.Decrypt(cipher, "selftest-pass").Plaintext;
                return back == plain ? "OK · " + cipher[..12] + "…" : "round-trip mismatch";
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("AES-256-GCM 文本往返（$CP4$）", "AES-256-GCM text round-trip ($CP4$)"), () =>
            {
                var plain = "CryptPouch self-test";
                var cipher = TextCipher.Encrypt(plain, "selftest-pass", TextCipher.AlgGcm, false);
                var back = TextCipher.Decrypt(cipher, "selftest-pass").Plaintext;
                return back == plain ? "OK · " + cipher[..12] + "…" : "round-trip mismatch";
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("目录枚举（沙盒）", "Directory enumeration (sandbox)"), () =>
            {
                var dir = Path.Combine(FileSystem.AppDataDirectory, "CryptPouch", "inbox");
                Directory.CreateDirectory(dir);
                var count = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
                return $"{count} file(s)";
            }));

            progress?.Report(results[^1].Name);

            results.Add(Check(AppState.T("JSON 序列化（manifest 结构）", "JSON serialization (manifest shape)"), () =>
            {
                var payload = new
                {
                    tool = "CryptPouch",
                    version = "2.14.0",
                    entries = new[] { new { name = "a.txt", size = 12L } },
                };
                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = false });
                _ = JsonDocument.Parse(json);
                return json.Length + " chars";
            }));

            progress?.Report(results[^1].Name);
            await Task.CompletedTask;
            return results;
        }

        private static CheckResult Check(string name, Func<string> body)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var detail = body();
                watch.Stop();
                return new CheckResult(name, true, $"{detail} · {watch.ElapsedMilliseconds} ms");
            }
            catch (Exception ex)
            {
                watch.Stop();
                Diagnostics.Record(name, ex);
                return new CheckResult(name, false,
                    $"{ex.GetType().Name}: {ex.Message} · at {ex.TargetSite} · {watch.ElapsedMilliseconds} ms");
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // best effort
            }
        }

        public static string DescribeResults(IEnumerable<CheckResult> results)
        {
            var builder = new StringBuilder();
            foreach (var result in results)
                builder.Append(result.Ok ? "OK   " : "FAIL ").Append(result.Name).Append(" · ").Append(result.Detail).Append('\n');
            return builder.ToString();
        }
    }
}
