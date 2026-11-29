using System.Security.Cryptography;
using System.Text;

namespace CryptPouch.Core
{
    public sealed record FileResult(string OutputPath, long PlainBytes, string Format, bool Legacy, string? Hint);

    public sealed record FileDetection(bool IsVolume, string? Format, bool Legacy, double Confidence, string Reason);

    /// <summary>
    /// Streaming file volumes. Layout matches the Python implementation exactly:
    ///   $CP4$ / $CP3$: prefix | salt(16) | nonce(12) | ciphertext | tag(16)
    ///   $XS1$        : prefix | kdf(6) | salt(16) | nonce(24) | ciphertext | tag(16)
    /// Text formats put the tag before the ciphertext; these put it after.
    /// </summary>
    public static class FileCipher
    {
        /// <summary>
        /// Reads only the magic header. Used by the file picker to switch the
        /// visible mode before the user types a password; it never decrypts.
        /// </summary>
        public static FileDetection Detect(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[5];
            var got = stream.Read(head, 0, head.Length);
            var magic = Encoding.ASCII.GetString(head, 0, got);

            if (magic == Formats.XChaCha)
                return new(true, magic, false, 0.99, "CryptPouch $XS1$ volume header");
            if (magic == Formats.AesV4)
                return new(true, magic, false, 0.99, "CryptPouch $CP4$ volume header");
            if (magic == Formats.AesV3)
                return new(true, magic, true, 0.95, "CryptPouch $CP3$ legacy volume header");

            return new(false, null, false, 0, "No CryptPouch volume header");
        }

        public static FileResult Encrypt(string inputPath, string outputPath, string password,
            string cipher = TextCipher.AlgGcm, bool secure = false, Action<double>? progress = null)
        {
            Guard.Pwd(password);
            EnsureDistinct(inputPath, outputPath);

            var size = new FileInfo(inputPath).Length;
            return cipher switch
            {
                TextCipher.AlgXChaCha => EncryptXChaCha(inputPath, outputPath, password, secure, size, progress),
                TextCipher.AlgGcm => EncryptGcm(inputPath, outputPath, password, size, progress),
                _ => throw new CryptPouchException(Codes.BadInput, $"File volumes support aes-gcm and xchacha20, not {cipher}"),
            };
        }

        private static FileResult EncryptGcm(string inputPath, string outputPath, string password,
            long size, Action<double>? progress)
        {
            var salt = TextCipher.RandomBytes(Sizes.Argon2Salt);
            var nonce = TextCipher.RandomBytes(Sizes.Nonce);
            var header = TextCipher.Concat(Encoding.ASCII.GetBytes(Formats.AesV4), salt, nonce);

            var key = Kdf.Argon2id(password, salt, KdfParams.Default);
            var gcm = new AesGcmStream(key, nonce, header, encrypt: true);
            WriteAtomically(outputPath, tmp =>
            {
                using var src = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var dst = tmp;
                dst.Write(header);
                var buffer = new byte[Sizes.Chunk];
                long read = 0;
                while (true)
                {
                    var n = src.Read(buffer, 0, buffer.Length);
                    if (n <= 0)
                        break;
                    var ct = gcm.Transform(buffer.AsSpan(0, n).ToArray());
                    dst.Write(ct);
                    read += n;
                    Report(progress, read, size);
                }
                var (tail, tag) = gcm.FinishEncrypt();
                if (tail.Length > 0)
                    dst.Write(tail);
                dst.Write(tag);
            });

            Kdf.Zero(key);
            return new FileResult(outputPath, size, Formats.AesV4, false, null);
        }

        private static FileResult EncryptXChaCha(string inputPath, string outputPath, string password,
            bool secure, long size, Action<double>? progress)
        {
            if (size > Sizes.XChaChaMaxFileSize)
                throw new CryptPouchException(Codes.BadInput,
                    "XChaCha20 volumes are capped at 200 GiB (the cipher's own message limit is 256 GiB)");

            var parameters = KdfParams.Resolve(secure);
            var salt = TextCipher.RandomBytes(Sizes.Argon2Salt);
            var nonce = TextCipher.RandomBytes(Sizes.XChaChaNonce);
            var header = TextCipher.Concat(Encoding.ASCII.GetBytes(Formats.XChaCha),
                parameters.EncodeHeader(), salt, nonce);

            var key = Kdf.Argon2id(password, salt, parameters);
            var aead = new ChaCha20Poly1305Aead(key, nonce, header, encrypt: true);
            WriteAtomically(outputPath, tmp =>
            {
                using var src = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var dst = tmp;
                dst.Write(header);
                var buffer = new byte[Sizes.Chunk];
                long read = 0;
                while (true)
                {
                    var n = src.Read(buffer, 0, buffer.Length);
                    if (n <= 0)
                        break;
                    var input = buffer.AsSpan(0, n).ToArray();
                    var ct = new byte[input.Length];
                    aead.Transform(input, ct);
                    dst.Write(ct);
                    read += n;
                    Report(progress, read, size);
                }
                dst.Write(aead.Finish());
            });

            Kdf.Zero(key);
            return new FileResult(outputPath, size, Formats.XChaCha, false,
                secure ? "High-security profile: Argon2id 256 MiB, 4 passes, 4 lanes" : null);
        }

        public static FileResult Decrypt(string inputPath, string outputPath, string password,
            bool allowLegacy = true, Action<double>? progress = null)
        {
            Guard.Pwd(password);
            EnsureDistinct(inputPath, outputPath);

            var size = new FileInfo(inputPath).Length;
            using var probe = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[5];
            var got = probe.Read(head, 0, 5);
            if (got < 5)
                throw new CorruptedVolumeException("File is too short to be a CryptPouch volume");

            var magic = Encoding.ASCII.GetString(head);
            if (magic == Formats.XChaCha)
                return DecryptXChaCha(inputPath, outputPath, password, size, progress);
            if (magic is Formats.AesV4 or Formats.AesV3)
                return DecryptGcm(inputPath, outputPath, password, size, magic == Formats.AesV4, allowLegacy, progress);

            throw new CryptPouchException(Codes.FormatNotSupported,
                "This file is not a CryptPouch volume ($CP4$, $CP3$ or $XS1$ header expected)");
        }

        private static FileResult DecryptGcm(string inputPath, string outputPath, string password,
            long size, bool authenticated, bool allowLegacy, Action<double>? progress)
        {
            if (!authenticated && !allowLegacy)
                throw new CryptPouchException(Codes.FormatNotSupported, "Legacy decryption is disabled");

            var prefixLen = 5;
            var headLen = Sizes.Argon2Salt + Sizes.Nonce;
            var minimum = prefixLen + headLen + Sizes.Tag;
            if (size < minimum)
                throw new CorruptedVolumeException("Volume is shorter than its header");

            using var src = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            src.Seek(prefixLen, SeekOrigin.Begin);
            var salt = ReadExact(src, Sizes.Argon2Salt);
            var nonce = ReadExact(src, Sizes.Nonce);
            var header = TextCipher.Concat(Encoding.ASCII.GetBytes(authenticated ? Formats.AesV4 : Formats.AesV3), salt, nonce);

            var key = Kdf.Argon2id(password, salt, KdfParams.Default);
            var gcm = new AesGcmStream(key, nonce, authenticated ? header : Array.Empty<byte>(), encrypt: false);
            var dataLen = size - prefixLen - headLen - Sizes.Tag;

            long plainBytes = 0;
            try
            {
                WriteAtomically(outputPath, tmp =>
                {
                    var dst = tmp;
                    long remaining = dataLen;
                    var buffer = new byte[Sizes.Chunk];
                    while (remaining > 0)
                    {
                        var take = (int)Math.Min(buffer.Length, remaining);
                        var chunk = ReadExact(src, take);
                        remaining -= take;
                        if (remaining == 0)
                        {
                            var tag = ReadExact(src, Sizes.Tag);
                            chunk = TextCipher.Concat(chunk, tag);
                        }
                        var plain = gcm.Transform(chunk);
                        dst.Write(plain);
                        plainBytes += plain.Length;
                        Report(progress, dataLen - remaining, dataLen);
                    }
                    var tail = gcm.Finish();
                    if (tail.Length > 0)
                    {
                        dst.Write(tail);
                        plainBytes += tail.Length;
                    }
                });
            }
            catch (CryptPouchException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new WrongPasswordException("Wrong password, or the file was modified");
            }
            finally
            {
                Kdf.Zero(key);
            }

            return new FileResult(outputPath, plainBytes, authenticated ? Formats.AesV4 : Formats.AesV3,
                !authenticated, authenticated ? null : "This volume uses the legacy $CP3$ header (not authenticated).");
        }

        private static FileResult DecryptXChaCha(string inputPath, string outputPath, string password,
            long size, Action<double>? progress)
        {
            var prefixLen = 5;
            var fixedLen = Sizes.KdfHeader + Sizes.Argon2Salt + Sizes.XChaChaNonce;
            if (size < prefixLen + fixedLen + Sizes.Tag)
                throw new CorruptedVolumeException("XChaCha20 volume is shorter than its header");

            using var src = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            src.Seek(prefixLen, SeekOrigin.Begin);
            var fixedBytes = ReadExact(src, fixedLen);
            var parameters = KdfParams.DecodeHeader(fixedBytes.AsSpan(0, Sizes.KdfHeader));
            var salt = fixedBytes.AsSpan(Sizes.KdfHeader, Sizes.Argon2Salt).ToArray();
            var nonce = fixedBytes.AsSpan(Sizes.KdfHeader + Sizes.Argon2Salt, Sizes.XChaChaNonce).ToArray();
            var header = TextCipher.Concat(Encoding.ASCII.GetBytes(Formats.XChaCha), fixedBytes);

            var key = Kdf.Argon2id(password, salt, parameters);
            var aead = new ChaCha20Poly1305Aead(key, nonce, header, encrypt: false);
            var dataLen = size - prefixLen - fixedLen - Sizes.Tag;

            long plainBytes = 0;
            try
            {
                WriteAtomically(outputPath, tmp =>
                {
                    var dst = tmp;
                    long remaining = dataLen;
                    var buffer = new byte[Sizes.Chunk];
                    while (remaining > 0)
                    {
                        var take = (int)Math.Min(buffer.Length, remaining);
                        var chunk = ReadExact(src, take);
                        remaining -= take;
                        var plain = new byte[chunk.Length];
                        aead.Transform(chunk, plain);
                        dst.Write(plain);
                        plainBytes += plain.Length;
                        Report(progress, dataLen - remaining, dataLen);
                    }
                    var tag = ReadExact(src, Sizes.Tag);
                    var computed = aead.Finish();
                    if (!ChaCha20Poly1305Aead.TagMatches(computed, tag))
                        throw new WrongPasswordException("Wrong password, or the file was modified");
                });
            }
            catch (CryptPouchException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new WrongPasswordException("Wrong password, or the file was modified");
            }
            finally
            {
                Kdf.Zero(key);
            }

            return new FileResult(outputPath, plainBytes, Formats.XChaCha, false, null);
        }

        // ---------------------------------------------------------------- I/O

        private static void WriteAtomically(string outputPath, Action<FileStream> write)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? ".";
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.cryptpouch.tmp");
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(fs);
                    IoCompat.FlushToDisk(fs);
                }
                IoCompat.MoveOverwrite(tmp, outputPath);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch
                {
                    // best effort
                }
                throw;
            }
        }

        private static byte[] ReadExact(FileStream stream, int count)
        {
            var buffer = new byte[count];
            var read = 0;
            while (read < count)
            {
                var n = stream.Read(buffer, read, count - read);
                if (n <= 0)
                    throw new CorruptedVolumeException("The volume ended in the middle of a field");
                read += n;
            }
            return buffer;
        }

        private static void Report(Action<double>? progress, long done, long total)
        {
            if (progress is null || total <= 0)
                return;
            progress(Math.Min(100.0, done * 100.0 / total));
        }

        private static void EnsureDistinct(string inputPath, string outputPath)
        {
            if (!File.Exists(inputPath))
                throw new CryptPouchException(Codes.BadInput, $"Input file does not exist: {inputPath}");
            if (Directory.Exists(outputPath))
                throw new CryptPouchException(Codes.BadInput,
                    $"Output path is a folder, not a file: {outputPath}");
            var a = Path.GetFullPath(inputPath);
            var b = Path.GetFullPath(outputPath);
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
                throw new CryptPouchException(Codes.BadInput, "Input and output must be different files");
        }
    }
}
