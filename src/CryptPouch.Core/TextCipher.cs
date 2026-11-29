using System.Security.Cryptography;
using System.Text;

namespace CryptPouch.Core
{
    /// <summary>
    /// Text ciphertext: Base64 of a self-describing pack. Tag/prefix layout follows
    /// the Python implementation exactly (tag sits BEFORE the ciphertext in text
    /// formats, and AFTER it in the streaming file formats).
    /// </summary>
    public static class TextCipher
    {
        public const string AlgGcm = "gcm";
        public const string AlgCbc = "cbc";
        public const string AlgChaCha = "chacha20";
        public const string AlgXChaCha = "xchacha20";

        public static readonly string[] Algorithms = { AlgXChaCha, AlgGcm, AlgCbc, AlgChaCha };

        private sealed record Probe(int Iterations, HashAlgorithmName Hash, int DkLen);

        private static readonly Probe[] LegacyProbes =
        {
            new(KdfLimits.Pbkdf2Iterations, HashAlgorithmName.SHA256, 32),
            new(KdfLimits.LegacyIterations, HashAlgorithmName.SHA256, 32),
            new(100_000, HashAlgorithmName.SHA1, 32),
            new(10_000, HashAlgorithmName.SHA256, 32),
            new(100_000, HashAlgorithmName.MD5, 32),
            new(1_000, HashAlgorithmName.SHA256, 32),
            new(10_000, HashAlgorithmName.SHA1, 32),
            new(1_000, HashAlgorithmName.SHA1, 32),
            new(100_000, HashAlgorithmName.SHA256, 16),
        };

        // ---------------------------------------------------------------- encrypt

        public static string Encrypt(string plaintext, string password, string algorithm = AlgGcm, bool secure = false)
        {
            Guard.Pwd(password);
            if (plaintext is null)
                throw new CryptPouchException(Codes.BadInput, "Plaintext must not be null");

            return algorithm switch
            {
                AlgGcm => EncryptGcm(plaintext, password),
                AlgCbc => EncryptCbc(plaintext, password),
                AlgChaCha => EncryptChaCha(plaintext, password),
                AlgXChaCha => EncryptXChaCha(plaintext, password, secure),
                _ => throw new CryptPouchException(Codes.BadInput, $"Unknown cipher mode: {algorithm}"),
            };
        }

        private static string EncryptGcm(string plaintext, string password)
        {
            var salt = RandomBytes(Sizes.Argon2Salt);
            var nonce = RandomBytes(Sizes.Nonce);
            var header = Concat(Encoding.ASCII.GetBytes(Formats.AesV4), salt, nonce);

            var key = Kdf.Argon2id(password, salt, KdfParams.Default);
            try
            {
                var gcm = new AesGcmStream(key, nonce, header, encrypt: true);
                var head = gcm.Transform(Encoding.UTF8.GetBytes(plaintext));
                var (tail, tag) = gcm.FinishEncrypt();
                var ct = Concat(head, tail);
                return Convert.ToBase64String(Concat(header, tag, ct));
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        private static string EncryptCbc(string plaintext, string password)
        {
            var salt = RandomBytes(Sizes.Salt);
            var iv = RandomBytes(Sizes.Iv);
            var header = Concat(Encoding.ASCII.GetBytes(Formats.AesCbcV3), salt, iv);

            var (encKey, macKey) = Kdf.CbcKeyPair(password, salt, KdfLimits.Pbkdf2Iterations);
            try
            {
                var ct = AesCbcSeal(encKey, iv, Encoding.UTF8.GetBytes(plaintext));
                var mac = Kdf.HmacSha256(macKey, Concat(header, ct));
                return Convert.ToBase64String(Concat(header, mac, ct));
            }
            finally
            {
                Kdf.Zero(encKey);
                Kdf.Zero(macKey);
            }
        }

        private static string EncryptChaCha(string plaintext, string password)
        {
            var salt = RandomBytes(Sizes.Argon2Salt);
            var nonce = RandomBytes(Sizes.Nonce);
            var header = Concat(Encoding.ASCII.GetBytes(Formats.ChaChaV2), salt, nonce);

            var key = Kdf.Argon2id(password, salt, KdfParams.Default);
            try
            {
                var aead = new ChaCha20Poly1305Aead(key, nonce, header, encrypt: true);
                var plain = Encoding.UTF8.GetBytes(plaintext);
                var ct = new byte[plain.Length];
                aead.Transform(plain, ct);
                var tag = aead.Finish();
                return Convert.ToBase64String(Concat(header, tag, ct));
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        private static string EncryptXChaCha(string plaintext, string password, bool secure)
        {
            var parameters = KdfParams.Resolve(secure);
            var salt = RandomBytes(Sizes.Argon2Salt);
            var nonce = RandomBytes(Sizes.XChaChaNonce);
            var header = Concat(Encoding.ASCII.GetBytes(Formats.XChaCha), parameters.EncodeHeader(), salt, nonce);

            var key = Kdf.Argon2id(password, salt, parameters);
            try
            {
                var aead = new ChaCha20Poly1305Aead(key, nonce, header, encrypt: true);
                var plain = Encoding.UTF8.GetBytes(plaintext);
                var ct = new byte[plain.Length];
                aead.Transform(plain, ct);
                var tag = aead.Finish();
                return Convert.ToBase64String(Concat(header, tag, ct));
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        // ---------------------------------------------------------------- decrypt

        public sealed record DecryptResult(string Plaintext, string Format, bool Legacy, string? UpgradeHint);

        /// <summary>
        /// Header-only detection for the UI. It never decrypts and never asks for
        /// a password; a false positive would only switch the visible mode.
        /// Prefixless legacy ciphertext is deliberately not auto-detected: any
        /// Base64-looking text can be a prefixless pack, so guessing would be
        /// worse than leaving the choice to the user.
        /// </summary>
        public sealed record CipherDetection(bool IsCipher, string? Format, bool Legacy, double Confidence, string Reason);

        private sealed record DetectSpec(string Prefix, bool Legacy, int MinBytes);

        private static readonly DetectSpec[] DetectSpecs =
        {
            new(Formats.XChaCha, false, 67),
            new(Formats.AesV4, false, 49),
            new(Formats.AesV3, true, 49),
            new(Formats.AesCbcV3, false, 85),
            new(Formats.AesCbcV2, true, 85),
            new(Formats.ChaChaV2, false, 49),
            new(Formats.ChaChaV1, true, 49),
            new(Formats.AesGcmV2, true, 49),
        };

        /// <summary>Minimum decoded pack length for a self-describing format.</summary>
        public static int MinBytes(string? format) =>
            DetectSpecs.FirstOrDefault(spec => spec.Prefix == format)?.MinBytes ?? 0;

        private static readonly CipherDetection NotCipher =
            new(false, null, false, 0, "No CryptPouch ciphertext header");

        public static CipherDetection Detect(string? ciphertext)
        {
            if (string.IsNullOrWhiteSpace(ciphertext))
                return NotCipher;

            // A pasted pack may sit inside a code fence, matching quote or
            // bracket pair; peeling those structural wrappers is pure cleanup
            // before matching the header. Then normalize transport noise:
            // line breaks, zero-width characters, fullwidth variants and
            // URL-safe symbols even though the self-describing prefix is intact.
            var stripped = TransportNormalizer.StripOuterDelimiters(ciphertext);
            var compact = TransportNormalizer.Compact(stripped);
            if (compact.Length < 24 || compact.Length > 8_000_000)
                return NotCipher;

            foreach (var spec in DetectSpecs)
            {
                var encodedPrefix = Convert.ToBase64String(Encoding.ASCII.GetBytes(spec.Prefix)).TrimEnd('=');
                if (!compact.StartsWith(encodedPrefix, StringComparison.Ordinal))
                    continue;

                try
                {
                    var pack = DecodePack(compact);
                    if (pack.Length < spec.MinBytes || !StartsWith(pack, spec.Prefix))
                        continue;

                    return new CipherDetection(
                        true,
                        spec.Prefix,
                        spec.Legacy,
                        spec.Legacy ? 0.95 : 0.99,
                        $"CryptPouch {spec.Prefix} header");
                }
                catch (CryptPouchException)
                {
                    // Not valid Base64 after all. Keep looking, then report none.
                }
            }

            return NotCipher;
        }

        public static DecryptResult Decrypt(string ciphertext, string password, bool allowLegacy = true)
        {
            Guard.Pwd(password);
            var pack = DecodePack(ciphertext);

            if (pack.Length < 4)
                throw new CorruptedVolumeException("Ciphertext is too short to carry a payload");

            if (StartsWith(pack, Formats.XChaCha))
                return DecryptXChaCha(pack, password);
            if (StartsWith(pack, Formats.AesV4))
                return DecryptAesGcm(pack, password, Formats.AesV4, authenticatedHeader: true);
            if (StartsWith(pack, Formats.AesV3))
                return DecryptAesGcm(pack, password, Formats.AesV3, authenticatedHeader: false, legacy: true, allowLegacy);
            if (StartsWith(pack, Formats.AesCbcV3))
                return DecryptCbcV3(pack, password);
            if (StartsWith(pack, Formats.AesCbcV2))
                return DecryptCbcV2(pack, password, allowLegacy);
            if (StartsWith(pack, Formats.ChaChaV2))
                return DecryptChaCha(pack, password, Formats.ChaChaV2, authenticated: true);
            if (StartsWith(pack, Formats.ChaChaV1))
                return DecryptChaCha(pack, password, Formats.ChaChaV1, authenticated: false, allowLegacy: allowLegacy);
            if (StartsWith(pack, Formats.AesGcmV2))
                return DecryptAesGcmV2(pack, password, allowLegacy);

            return DecryptPrefixless(pack, password, allowLegacy);
        }

        private static DecryptResult DecryptXChaCha(byte[] pack, string password)
        {
            var prefixLen = Formats.XChaCha.Length;
            var fixedLen = Sizes.KdfHeader + Sizes.Argon2Salt + Sizes.XChaChaNonce;
            if (pack.Length < prefixLen + fixedLen + Sizes.Tag)
                throw new CorruptedVolumeException("XChaCha20 volume is truncated");

            var parameters = KdfParams.DecodeHeader(pack.AsSpan(prefixLen, Sizes.KdfHeader));
            var salt = pack.AsSpan(prefixLen + Sizes.KdfHeader, Sizes.Argon2Salt).ToArray();
            var nonce = pack.AsSpan(prefixLen + Sizes.KdfHeader + Sizes.Argon2Salt, Sizes.XChaChaNonce).ToArray();
            var header = pack.AsSpan(0, prefixLen + fixedLen).ToArray();
            var tag = pack.AsSpan(prefixLen + fixedLen, Sizes.Tag).ToArray();
            var ct = pack.AsSpan(prefixLen + fixedLen + Sizes.Tag).ToArray();

            var key = Kdf.Argon2id(password, salt, parameters);
            try
            {
                var aead = new ChaCha20Poly1305Aead(key, nonce, header, encrypt: false);
                var plain = new byte[ct.Length];
                aead.Transform(ct, plain);
                var computed = aead.Finish();
                if (!ChaCha20Poly1305Aead.TagMatches(computed, tag))
                    throw new WrongPasswordException("Wrong password, or the volume was modified");

                return new DecryptResult(Utf8(plain), Formats.XChaCha, false, null);
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        private static DecryptResult DecryptAesGcm(byte[] pack, string password, string prefix,
            bool authenticatedHeader, bool legacy = false, bool allowLegacy = true)
        {
            if (legacy && !allowLegacy)
                throw new CryptPouchException(Codes.FormatNotSupported, "Legacy decryption is disabled");

            var prefixLen = prefix.Length;
            var headLen = Sizes.Argon2Salt + Sizes.Nonce;
            if (pack.Length < prefixLen + headLen + Sizes.Tag)
                throw new CorruptedVolumeException("AES-GCM volume is truncated");

            var salt = pack.AsSpan(prefixLen, Sizes.Argon2Salt).ToArray();
            var nonce = pack.AsSpan(prefixLen + Sizes.Argon2Salt, Sizes.Nonce).ToArray();
            var tag = pack.AsSpan(prefixLen + headLen, Sizes.Tag).ToArray();
            var ct = pack.AsSpan(prefixLen + headLen + Sizes.Tag).ToArray();
            var header = pack.AsSpan(0, prefixLen + headLen).ToArray();

            var key = Kdf.Argon2id(password, salt, KdfParams.Default);
            try
            {
                var gcm = new AesGcmStream(key, nonce, authenticatedHeader ? header : Array.Empty<byte>(), encrypt: false);
                var plain = Concat(gcm.Transform(Concat(ct, tag)), gcm.Finish());
                return new DecryptResult(Utf8(plain), prefix, legacy,
                    legacy ? "This volume uses an old format with an unauthenticated header; re-encrypt it to $CP4$." : null);
            }
            catch (CryptPouchException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new WrongPasswordException("Wrong password, or the volume was modified");
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        private static DecryptResult DecryptCbcV3(byte[] pack, string password)
        {
            var prefixLen = Formats.AesCbcV3.Length;
            var headLen = Sizes.Salt + Sizes.Iv;
            if (pack.Length < prefixLen + headLen + Sizes.Hmac + 16)
                throw new CorruptedVolumeException("AES-CBC volume is truncated");

            var salt = pack.AsSpan(prefixLen, Sizes.Salt).ToArray();
            var iv = pack.AsSpan(prefixLen + Sizes.Salt, Sizes.Iv).ToArray();
            var mac = pack.AsSpan(prefixLen + headLen, Sizes.Hmac).ToArray();
            var ct = pack.AsSpan(prefixLen + headLen + Sizes.Hmac).ToArray();
            var header = pack.AsSpan(0, prefixLen + headLen).ToArray();

            var (encKey, macKey) = Kdf.CbcKeyPair(password, salt, KdfLimits.Pbkdf2Iterations);
            try
            {
                var expected = Kdf.HmacSha256(macKey, Concat(header, ct));
                if (!CryptographicOperations.FixedTimeEquals(expected, mac))
                    throw new WrongPasswordException("Wrong password, or the volume was modified");

                var plain = AesCbcOpen(encKey, iv, ct);
                return new DecryptResult(Utf8(plain), Formats.AesCbcV3, false, null);
            }
            finally
            {
                Kdf.Zero(encKey);
                Kdf.Zero(macKey);
            }
        }

        private static DecryptResult DecryptCbcV2(byte[] pack, string password, bool allowLegacy)
        {
            if (!allowLegacy)
                throw new CryptPouchException(Codes.FormatNotSupported, "Legacy decryption is disabled");

            var prefixLen = Formats.AesCbcV2.Length;
            var headLen = Sizes.Salt + Sizes.Iv;
            if (pack.Length < prefixLen + headLen + Sizes.Hmac + 16)
                throw new CorruptedVolumeException("AES-CBC volume is truncated");

            var salt = pack.AsSpan(prefixLen, Sizes.Salt).ToArray();
            var iv = pack.AsSpan(prefixLen + Sizes.Salt, Sizes.Iv).ToArray();
            var mac = pack.AsSpan(prefixLen + headLen, Sizes.Hmac).ToArray();
            var ct = pack.AsSpan(prefixLen + headLen + Sizes.Hmac).ToArray();

            // Separated keys first (new scheme), then the same-key legacy scheme.
            var (encKey, macKey) = Kdf.CbcKeyPair(password, salt, KdfLimits.Pbkdf2Iterations);
            try
            {
                var expected = Kdf.HmacSha256(macKey, Concat(iv, ct));
                if (CryptographicOperations.FixedTimeEquals(expected, mac))
                {
                    var plain = AesCbcOpen(encKey, iv, ct);
                    return new DecryptResult(Utf8(plain), Formats.AesCbcV2, true,
                        "This volume uses the legacy same-key $AC2$ scheme; re-encrypt it to $AC3$.");
                }
            }
            finally
            {
                Kdf.Zero(encKey);
                Kdf.Zero(macKey);
            }

            var legacyKey = Kdf.Pbkdf2(password, salt, KdfLimits.Pbkdf2Iterations, HashAlgorithmName.SHA256);
            try
            {
                var expected = Kdf.HmacSha256(legacyKey, Concat(iv, ct));
                if (!CryptographicOperations.FixedTimeEquals(expected, mac))
                    throw new WrongPasswordException("Wrong password, or the volume was modified");

                var plain = AesCbcOpen(legacyKey, iv, ct);
                return new DecryptResult(Utf8(plain), Formats.AesCbcV2, true,
                    "This volume uses the legacy same-key $AC2$ scheme; re-encrypt it to $AC3$.");
            }
            finally
            {
                Kdf.Zero(legacyKey);
            }
        }

        private static DecryptResult DecryptChaCha(byte[] pack, string password, string prefix, bool authenticated,
            bool allowLegacy = true)
        {
            if (!authenticated && !allowLegacy)
                throw new CryptPouchException(Codes.FormatNotSupported, "Legacy decryption is disabled");

            var prefixLen = prefix.Length;
            var headLen = Sizes.Argon2Salt + Sizes.Nonce;
            if (pack.Length < prefixLen + headLen + Sizes.Tag)
                throw new CorruptedVolumeException("ChaCha20 volume is truncated");

            var salt = pack.AsSpan(prefixLen, Sizes.Argon2Salt).ToArray();
            var nonce = pack.AsSpan(prefixLen + Sizes.Argon2Salt, Sizes.Nonce).ToArray();
            var tag = pack.AsSpan(prefixLen + headLen, Sizes.Tag).ToArray();
            var ct = pack.AsSpan(prefixLen + headLen + Sizes.Tag).ToArray();
            var header = pack.AsSpan(0, prefixLen + headLen).ToArray();

            var key = Kdf.Argon2id(password, salt, KdfParams.Default);
            try
            {
                var aead = new ChaCha20Poly1305Aead(key, nonce, authenticated ? header : Array.Empty<byte>(),
                    encrypt: false);
                var plain = new byte[ct.Length];
                aead.Transform(ct, plain);
                var computed = aead.Finish();
                if (!ChaCha20Poly1305Aead.TagMatches(computed, tag))
                    throw new WrongPasswordException("Wrong password, or the volume was modified");

                return new DecryptResult(Utf8(plain), prefix, !authenticated,
                    authenticated ? null : "This volume uses an old $CC1$ format with an unauthenticated header.");
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        private static DecryptResult DecryptAesGcmV2(byte[] pack, string password, bool allowLegacy)
        {
            if (!allowLegacy)
                throw new CryptPouchException(Codes.FormatNotSupported, "Legacy decryption is disabled");

            var prefixLen = Formats.AesGcmV2.Length;
            if (pack.Length < prefixLen + Sizes.Salt + Sizes.Nonce + Sizes.Tag)
                throw new CorruptedVolumeException("AES-GCM volume is truncated");

            var salt = pack.AsSpan(prefixLen, Sizes.Salt).ToArray();
            var nonce = pack.AsSpan(prefixLen + Sizes.Salt, Sizes.Nonce).ToArray();
            var tag = pack.AsSpan(prefixLen + Sizes.Salt + Sizes.Nonce, Sizes.Tag).ToArray();
            var ct = pack.AsSpan(prefixLen + Sizes.Salt + Sizes.Nonce + Sizes.Tag).ToArray();

            var key = Kdf.Pbkdf2(password, salt, KdfLimits.Pbkdf2Iterations, HashAlgorithmName.SHA256);
            try
            {
                var plain = GcmOpen(key, nonce, Array.Empty<byte>(), ct, tag);
                return new DecryptResult(Utf8(plain), Formats.AesGcmV2, true,
                    "This volume uses the legacy PBKDF2 format; re-encrypt it to $CP4$.");
            }
            finally
            {
                Kdf.Zero(key);
            }
        }

        private static DecryptResult DecryptPrefixless(byte[] pack, string password, bool allowLegacy)
        {
            if (!allowLegacy)
                throw new CryptPouchException(Codes.FormatNotSupported, "Legacy decryption is disabled");

            if (pack.Length < Sizes.Salt + Sizes.Nonce + Sizes.Tag)
                throw new CorruptedVolumeException("Ciphertext is too short");

            var salt = pack.AsSpan(0, Sizes.Salt).ToArray();
            var nonce = pack.AsSpan(Sizes.Salt, Sizes.Nonce).ToArray();
            var tag = pack.AsSpan(Sizes.Salt + Sizes.Nonce, Sizes.Tag).ToArray();
            var ct = pack.AsSpan(Sizes.Salt + Sizes.Nonce + Sizes.Tag).ToArray();

            // Prefixless GCM: authenticate first, so a stray non-cipher leaves no trace.
            foreach (var probe in LegacyProbes)
            {
                var key = Kdf.Pbkdf2(password, salt, probe.Iterations, probe.Hash, probe.DkLen);
                try
                {
                    var plain = GcmOpen(key, nonce, Array.Empty<byte>(), ct, tag);
                    return new DecryptResult(Utf8(plain), "(none)", true,
                        "This volume uses the oldest prefixless format; re-encrypt it to $CP4$.");
                }
                catch (Exception)
                {
                    // next candidate
                }
                finally
                {
                    Kdf.Zero(key);
                }
            }

            // Prefixless CBC (no MAC): salt(16) | iv(16) | ciphertext. Padding validity
            // alone can be a false positive, so a candidate only counts when the
            // plaintext is also readable text.
            if (pack.Length >= Sizes.Salt + Sizes.Iv + 16)
            {
                var cbcSalt = pack.AsSpan(0, Sizes.Salt).ToArray();
                var cbcIv = pack.AsSpan(Sizes.Salt, Sizes.Iv).ToArray();
                var cbcCt = pack.AsSpan(Sizes.Salt + Sizes.Iv).ToArray();
                if (cbcCt.Length % 16 == 0)
                {
                    foreach (var probe in LegacyProbes)
                    {
                        var key = Kdf.Pbkdf2(password, cbcSalt, probe.Iterations, probe.Hash, probe.DkLen);
                        try
                        {
                            var plain = AesCbcOpen(key, cbcIv, cbcCt);
                            if (LooksLikeText(plain))
                                return new DecryptResult(Utf8(plain), "(none)", true,
                                    "This volume uses the oldest prefixless AES-CBC format; re-encrypt it.");
                        }
                        catch (Exception)
                        {
                            // next candidate
                        }
                        finally
                        {
                            Kdf.Zero(key);
                        }
                    }
                }
            }

            throw new WrongPasswordException("Wrong password: no known format matched");
        }

        // ---------------------------------------------------------------- helpers

        internal static byte[] GcmOpen(byte[] key, byte[] nonce, byte[] aad, byte[] ct, byte[] tag)
        {
            try
            {
                var gcm = new AesGcmStream(key, nonce, aad, encrypt: false);
                // BouncyCastle keeps a trailing byte back for the tag check, so the
                // plaintext is split between ProcessBytes and DoFinal. Both halves
                // are needed or the last byte of every message disappears.
                var plain = Concat(gcm.Transform(Concat(ct, tag)), gcm.Finish());
                return plain;
            }
            catch (CryptPouchException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new WrongPasswordException("Wrong password, or the volume was modified");
            }
        }

        internal static byte[] AesCbcSeal(byte[] key, byte[] iv, byte[] plain)
        {
            var padded = Pkcs7Pad(plain);
            using var aes = Aes.Create();
            aes.Key = key;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            using var enc = aes.CreateEncryptor(key, iv);
            return enc.TransformFinalBlock(padded, 0, padded.Length);
        }

        internal static byte[] AesCbcOpen(byte[] key, byte[] iv, byte[] ct)
        {
            if (ct.Length == 0 || ct.Length % 16 != 0)
                throw new CorruptedVolumeException("CBC ciphertext length is not a multiple of the block size");

            using var aes = Aes.Create();
            aes.Key = key;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            using var dec = aes.CreateDecryptor(key, iv);
            var padded = dec.TransformFinalBlock(ct, 0, ct.Length);
            return Pkcs7Unpad(padded);
        }

        internal static byte[] Pkcs7Pad(byte[] data, int block = 16)
        {
            var pad = block - data.Length % block;
            var output = new byte[data.Length + pad];
            Buffer.BlockCopy(data, 0, output, 0, data.Length);
            for (var i = data.Length; i < output.Length; i++)
                output[i] = (byte)pad;
            return output;
        }

        internal static byte[] Pkcs7Unpad(byte[] data)
        {
            if (data.Length == 0)
                throw new CorruptedVolumeException("PKCS#7 padding is missing");
            var pad = data[^1];
            if (pad < 1 || pad > 16 || pad > data.Length)
                throw new CorruptedVolumeException("PKCS#7 padding is invalid");

            for (var i = data.Length - pad; i < data.Length; i++)
                if (data[i] != pad)
                    throw new CorruptedVolumeException("PKCS#7 padding is invalid");

            return data.AsSpan(0, data.Length - pad).ToArray();
        }

        internal static bool LooksLikeText(byte[] raw)
        {
            if (raw.Length < 4)
                return false;
            try
            {
                var text = new UTF8Encoding(false, true).GetString(raw);
                var printable = 0;
                foreach (var ch in text)
                    if (!char.IsControl(ch) || ch is '\n' or '\r' or '\t')
                        printable++;
                return printable >= Math.Max(1, text.Length * 0.5);
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        internal static string Utf8(byte[] raw) => new UTF8Encoding(false, true).GetString(raw);

        internal static byte[] DecodePack(string base64)
        {
            if (string.IsNullOrWhiteSpace(base64))
                throw new CorruptedVolumeException("No ciphertext was provided");
            try
            {
                return Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                try
                {
                    var cleaned = new string(base64.Where(c => !char.IsWhiteSpace(c)).ToArray());
                    return Convert.FromBase64String(cleaned);
                }
                catch (FormatException)
                {
                    throw new CorruptedVolumeException("The ciphertext is not valid Base64");
                }
            }
        }

        internal static byte[] RandomBytes(int count)
        {
            var buffer = new byte[count];
            RandomNumberGenerator.Fill(buffer);
            return buffer;
        }

        internal static byte[] Concat(params byte[][] parts)
        {
            var total = parts.Sum(p => p.Length);
            var output = new byte[total];
            var offset = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, output, offset, part.Length);
                offset += part.Length;
            }
            return output;
        }

        internal static bool StartsWith(byte[] data, string prefix)
        {
            var bytes = Encoding.ASCII.GetBytes(prefix);
            return data.Length >= bytes.Length && data.AsSpan(0, bytes.Length).SequenceEqual(bytes);
        }
    }
}
