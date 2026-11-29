using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptPouch.Core;

namespace CryptPouch.App.Services
{
    public sealed record TextOutcome(string Cipher, string Format, bool Legacy, string? Hint);
    public sealed record FileOutcome(string OutputPath, long PlainBytes, string Format, bool Legacy, string? Hint);
    public sealed record ProgressInfo(double Fraction, string Stage);

    public sealed record BatchEntry(string Name, string Encrypted, long PlainBytes, string Sha256);

    public sealed record BatchReport(string ManifestPath, int Count, long TotalBytes, IReadOnlyList<BatchEntry> Entries);

    /// <summary>
    /// The one layer the UI talks to. Everything here is the same code path the
    /// CLI uses, so a volume written on Windows opens on Android and vice versa.
    /// </summary>
    public static class CryptoService
    {
        public static string[] HashAlgorithms { get; } = { "sha256", "sha1", "md5", "sha512" };

        // ------------------------------------------------------------ text

        public static TextOutcome EncryptText(string plaintext, string password, string algorithm, bool secure)
        {
            var cipher = TextCipher.Encrypt(plaintext, password, algorithm, secure);
            var format = DetectPrefix(cipher);
            return new TextOutcome(cipher, format, false, null);
        }

        public static TextOutcome DecryptText(string cipher, string password, bool allowLegacy = true)
        {
            var result = TextCipher.Decrypt(cipher, password, allowLegacy && !StrictLegacyOff());
            return new TextOutcome(result.Plaintext, result.Format, result.Legacy, result.UpgradeHint);
        }

        /// <summary>The developer "strict decrypt" switch turns legacy fallbacks off app-wide.</summary>
        private static bool StrictLegacyOff() => Features.Enabled("strict");

        public static TextOutcome ReencryptText(string cipher, string oldPassword, string newPassword,
            string algorithm, bool secure)
        {
            var plain = TextCipher.Decrypt(cipher, oldPassword).Plaintext;
            return EncryptText(plain, newPassword, algorithm, secure);
        }

        /// <summary>Reads the magic without decrypting, for the "what is this?" badge.</summary>
        public static string DetectPrefix(string cipher)
        {
            try
            {
                var raw = Convert.FromBase64String(cipher.Trim());
                var magic = Encoding.ASCII.GetString(raw, 0, Math.Min(5, raw.Length));
                foreach (var known in Formats.All)
                    if (magic.StartsWith(known, StringComparison.Ordinal))
                        return known;
                return "(none)";
            }
            catch
            {
                return "(none)";
            }
        }

        // ------------------------------------------------------------ files

        public static async Task<FileOutcome> EncryptFileAsync(string inputPath, string outputPath, string password,
            string algorithm, bool secure, IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var p = progress is null ? null : new Action<double>(f => progress.Report(new ProgressInfo(f, "encrypt")));
            var result = await Task.Run(() =>
                FileCipher.Encrypt(inputPath, outputPath, password, algorithm, secure, p), ct);
            return new FileOutcome(result.OutputPath, result.PlainBytes, result.Format, result.Legacy, result.Hint);
        }

        public static async Task<FileOutcome> DecryptFileAsync(string inputPath, string outputPath, string password,
            bool allowLegacy, IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var p = progress is null ? null : new Action<double>(f => progress.Report(new ProgressInfo(f, "decrypt")));
            var legacy = allowLegacy && !StrictLegacyOff();
            var result = await Task.Run(() => FileCipher.Decrypt(inputPath, outputPath, password, allowLegacy, p), ct);
            return new FileOutcome(result.OutputPath, result.PlainBytes, result.Format, result.Legacy, result.Hint);
        }

        public static async Task<FileOutcome> ReencryptFileAsync(string inputPath, string outputPath,
            string oldPassword, string newPassword, string algorithm, bool secure,
            IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var plain = Path.Combine(Path.GetTempPath(), "cryptpouch-rot-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await DecryptFileAsync(inputPath, plain, oldPassword, true, null, ct);
                return await EncryptFileAsync(plain, outputPath, newPassword, algorithm, secure, progress, ct);
            }
            finally
            {
                TryDelete(plain);
            }
        }

        // ------------------------------------------------------------ hashing

        private static HashAlgorithmName ResolveHash(string algorithm) => algorithm.ToLowerInvariant() switch
        {
            "sha256" => HashAlgorithmName.SHA256,
            "sha1" => HashAlgorithmName.SHA1,
            "md5" => HashAlgorithmName.MD5,
            "sha512" => HashAlgorithmName.SHA512,
            _ => throw new CryptPouchException(Codes.BadInput, $"Unknown hash algorithm: {algorithm}"),
        };

        public static string HashText(string algorithm, string text)
        {
            var name = ResolveHash(algorithm);
            var bytes = Encoding.UTF8.GetBytes(text);
            using var hash = IncrementalHash.CreateHash(name);
            hash.AppendData(bytes);
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }

        public static async Task<string> HashFileAsync(string path, string algorithm,
            IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var name = ResolveHash(algorithm);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var incremental = IncrementalHash.CreateHash(name);
            var total = Math.Max(1L, stream.Length);
            var buffer = new byte[1024 * 1024];
            long done = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                incremental.AppendData(buffer, 0, read);
                done += read;
                progress?.Report(new ProgressInfo((double)done / total, "hash"));
            }
            return Convert.ToHexString(incremental.GetHashAndReset()).ToLowerInvariant();
        }

        // ------------------------------------------------------------ batch

        private static readonly string[] SkipSuffixes = { ".cp", ".tmp", ".manifest.json" };

        public static async Task<BatchReport> EncryptDirectoryAsync(string directory, string password,
            string algorithm, bool secure, string? pattern, bool removePlaintext,
            IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var files = CollectFiles(directory, pattern);
            if (files.Count == 0)
                throw new CryptPouchException(Codes.BadInput, "No matching files in that folder");

            var entries = new List<BatchEntry>();
            long total = files.Sum(f => new FileInfo(f).Length);
            long done = 0;

            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var file = files[i];
                var relative = Path.GetRelativePath(directory, file);
                var output = file + ".cp";
                var plainBytes = new FileInfo(file).Length;
                var sha = await HashFileAsync(file, "sha256", null, ct);

                await EncryptFileAsync(file, output, password, algorithm, secure,
                    progress is null ? null : new Progress<ProgressInfo>(_ =>
                        progress.Report(new ProgressInfo((double)done / Math.Max(1, total),
                            $"encrypt {i + 1}/{files.Count}"))), ct);

                done += plainBytes;
                entries.Add(new BatchEntry(relative, output, plainBytes, sha));
                // The plaintext is only removed after its volume was written successfully.
                if (removePlaintext)
                    TryDelete(file);
            }

            var manifestPath = Path.Combine(directory, ".cryptpouch-manifest.json");
            var manifest = new
            {
                tool = "CryptPouch",
                version = "2.18.3",
                algorithm,
                secure,
                created_utc = DateTime.UtcNow.ToString("o"),
                entries,
            };
            await File.WriteAllTextAsync(manifestPath,
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), ct);

            return new BatchReport(manifestPath, entries.Count, total, entries);
        }

        public static async Task<(int Count, int Mismatched)> DecryptDirectoryAsync(string manifestPath,
            string password, IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var doc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath, ct));
            var entries = doc.RootElement.GetProperty("entries");
            var root = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
            var mismatched = 0;
            var index = 0;
            var count = entries.GetArrayLength();

            foreach (var entry in entries.EnumerateArray())
            {
                index++;
                var enc = entry.GetProperty("encrypted").GetString()!;
                var name = entry.GetProperty("name").GetString()!;
                var expectedSha = entry.GetProperty("sha256").GetString()!;
                var output = Path.Combine(root, name);

                var dir = Path.GetDirectoryName(output);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                await DecryptFileAsync(enc, output, password, true,
                    progress is null ? null : new Progress<ProgressInfo>(_ =>
                        progress.Report(new ProgressInfo((double)index / Math.Max(1, count),
                            $"decrypt {index}/{count}"))), ct);

                var actual = await HashFileAsync(output, "sha256", null, ct);
                if (!string.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase))
                    mismatched++;
                TryDelete(enc);
            }

            TryDelete(manifestPath);
            return (count, mismatched);
        }

        // ------------------------------------------------------------ pack

        /// <summary>Zips a folder, encrypts the archive, and removes the temporary zip.</summary>
        public static async Task<FileOutcome> PackDirectoryAsync(string directory, string outputVolume,
            string password, string algorithm, bool secure, IProgress<ProgressInfo>? progress,
            CancellationToken ct = default)
        {
            var tempZip = Path.Combine(Path.GetTempPath(), "cryptpouch-pack-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await Task.Run(() =>
                {
                    using var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create);
                    foreach (var file in CollectFiles(directory, null))
                    {
                        ct.ThrowIfCancellationRequested();
                        var entryName = Path.GetRelativePath(directory, file).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                    }
                }, ct);

                return await EncryptFileAsync(tempZip, outputVolume, password, algorithm, secure, progress, ct);
            }
            finally
            {
                TryDelete(tempZip);
            }
        }

        /// <summary>
        /// Unpacks an encrypted archive. Every entry path is resolved and checked
        /// against the destination root before anything is written, so a crafted
        /// archive cannot escape into ../../ anywhere.
        /// </summary>
        public static async Task<int> UnpackAsync(string volumePath, string outputDirectory, string password,
            IProgress<ProgressInfo>? progress, CancellationToken ct = default)
        {
            var tempZip = Path.Combine(Path.GetTempPath(), "cryptpouch-unpack-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await DecryptFileAsync(volumePath, tempZip, password, true, progress, ct);

                var root = Path.GetFullPath(outputDirectory);
                Directory.CreateDirectory(root);
                var rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

                var written = 0;
                await Task.Run(() =>
                {
                    using var archive = ZipFile.OpenRead(tempZip);
                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (string.IsNullOrEmpty(entry.Name))
                            continue; // directory entry

                        var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
                        if (!target.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                            throw new CryptPouchException(Codes.BadInput,
                                $"Archive entry escapes the destination folder: {entry.FullName}");

                        var dir = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        entry.ExtractToFile(target, overwrite: true);
                        written++;
                    }
                }, ct);

                return written;
            }
            finally
            {
                TryDelete(tempZip);
            }
        }

        // ------------------------------------------------------------ helpers

        private static List<string> CollectFiles(string directory, string? pattern)
        {
            if (!Directory.Exists(directory))
                throw new CryptPouchException(Codes.BadInput, "That folder does not exist");

            var all = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".cp", StringComparison.OrdinalIgnoreCase)
                            && !f.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase)
                            && !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (string.IsNullOrWhiteSpace(pattern) || pattern == "*")
                return all;

            var regex = GlobToRegex(pattern.Trim());
            return all.Where(f => regex.IsMatch(Path.GetFileName(f))).ToList();
        }

        private static System.Text.RegularExpressions.Regex GlobToRegex(string glob)
        {
            var escaped = System.Text.RegularExpressions.Regex.Escape(glob)
                .Replace("\\*", ".*").Replace("\\?", ".");
            return new System.Text.RegularExpressions.Regex("^" + escaped + "$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        public static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // best effort: a leftover temp file is not a reason to fail the task
            }
        }
    }
}
