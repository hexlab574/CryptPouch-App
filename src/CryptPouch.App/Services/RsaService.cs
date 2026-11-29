using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;
using CryptPouch.Core;

namespace CryptPouch.App.Services
{
    public sealed record RsaKeyPair(string PublicPem, string PrivatePem, int Bits, bool PassphraseProtected);

    /// <summary>
    /// RSA-3072 with OAEP-SHA256, matching cp_crypto's PKCS#1 OAEP + SHA-256.
    /// Private keys are exported as PKCS#8; when a passphrase is supplied the DER
    /// is wrapped in PBES2 (PBKDF2-HMAC-SHA256 + AES-256-CBC), which every .NET
    /// platform can read back. The Python CLI's scrypt-protected PEMs cannot be
    /// imported here, and say so plainly instead of failing cryptically.
    /// </summary>
    public static class RsaService
    {
        private const string Pbes2Oid = "1.2.840.113549.1.5.13";
        private const string Pbkdf2Oid = "1.2.840.113549.1.5.12";
        private const string HmacSha256Oid = "1.2.840.113549.2.7";
        private const string Aes256CbcOid = "2.16.840.1.101.3.4.1.42";
        private const string ScryptOid = "1.3.6.1.4.1.11591.4.11";

        public static RsaKeyPair Generate(int bits = 3072, string? passphrase = null)
        {
            if (bits is not (2048 or 3072 or 4096))
                throw new CryptPouchException(Codes.BadInput, "Key size must be 2048, 3072 or 4096 bits");

            using var rsa = RSA.Create(bits);
            var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
            string privatePem;
            var protectedKey = !string.IsNullOrEmpty(passphrase);

            if (protectedKey)
            {
                var der = rsa.ExportPkcs8PrivateKey();
                privatePem = EncryptPkcs8Pem(der, passphrase!);
            }
            else
            {
                privatePem = rsa.ExportPkcs8PrivateKeyPem();
            }

            return new RsaKeyPair(publicPem, privatePem, bits, protectedKey);
        }

        public static string Encrypt(string publicPem, string plaintext)
        {
            using var rsa = LoadPublic(publicPem);
            var bytes = Encoding.UTF8.GetBytes(plaintext);
            var max = rsa.KeySize / 8 - 2 * 32 - 2;
            if (bytes.Length > max)
                throw new CryptPouchException(Codes.BadInput,
                    $"Message is too long for this key: {bytes.Length} bytes, limit {max}. Use a file volume for bulk data.");
            var cipher = rsa.Encrypt(bytes, RSAEncryptionPadding.OaepSHA256);
            return Convert.ToBase64String(cipher);
        }

        public static string Decrypt(string privatePem, string? passphrase, string base64)
        {
            using var rsa = LoadPrivate(privatePem, passphrase);
            byte[] cipher;
            try
            {
                cipher = Convert.FromBase64String(base64.Trim());
            }
            catch (FormatException)
            {
                throw new CryptPouchException(Codes.BadInput, "Ciphertext is not valid Base64");
            }
            var plain = rsa.Decrypt(cipher, RSAEncryptionPadding.OaepSHA256);
            return Encoding.UTF8.GetString(plain);
        }

        public static RSA LoadPublic(string pem)
        {
            var rsa = RSA.Create();
            try
            {
                rsa.ImportFromPem(pem);
                return rsa;
            }
            catch (Exception)
            {
                rsa.Dispose();
                throw new CryptPouchException(Codes.BadInput,
                    "That does not look like a PEM public key (expected -----BEGIN PUBLIC KEY-----).");
            }
        }

        public static RSA LoadPrivate(string pem, string? passphrase)
        {
            var trimmed = pem.Trim();
            if (trimmed.Contains("-----BEGIN ENCRYPTED PRIVATE KEY-----"))
            {
                if (string.IsNullOrEmpty(passphrase))
                    throw new CryptPouchException(Codes.BadInput, "This private key is passphrase protected; enter the passphrase.");

                byte[] der;
                try
                {
                    der = DecryptPkcs8Pem(trimmed, passphrase);
                }
                catch (CryptPouchException)
                {
                    throw;
                }
                catch (Exception)
                {
                    throw new CryptPouchException(Codes.BadInput, "Wrong passphrase, or the key file is damaged.");
                }

                var protectedRsa = RSA.Create();
                try
                {
                    protectedRsa.ImportPkcs8PrivateKey(der, out _);
                    return protectedRsa;
                }
                catch (Exception)
                {
                    protectedRsa.Dispose();
                    throw new CryptPouchException(Codes.BadInput,
                        "This key was protected with a scheme this app cannot read (the Python CLI's scrypt PEM). " +
                        "Export it without a passphrase in the CLI, then import it here.");
                }
            }

            var rsa = RSA.Create();
            try
            {
                rsa.ImportFromPem(trimmed);
                return rsa;
            }
            catch (Exception)
            {
                rsa.Dispose();
                throw new CryptPouchException(Codes.BadInput,
                    "That does not look like a PEM private key (expected -----BEGIN PRIVATE KEY-----).");
            }
        }

        // ------------------------------------------------------------ PBES2

        public static string EncryptPkcs8Pem(byte[] pkcs8Der, string passphrase, int iterations = 100_000)
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            var iv = RandomNumberGenerator.GetBytes(16);
            var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, 32);

            byte[] encrypted;
            using (var aes = Aes.Create())
            {
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var enc = aes.CreateEncryptor();
                encrypted = enc.TransformFinalBlock(pkcs8Der, 0, pkcs8Der.Length);
            }
            CryptographicOperations.ZeroMemory(key);

            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence()) // EncryptedPrivateKeyInfo
            {
                using (writer.PushSequence()) // AlgorithmIdentifier
                {
                    writer.WriteObjectIdentifier(Pbes2Oid);
                    using (writer.PushSequence()) // PBES2-params
                    {
                        using (writer.PushSequence()) // keyDerivationFunc
                        {
                            writer.WriteObjectIdentifier(Pbkdf2Oid);
                            using (writer.PushSequence())
                            {
                                writer.WriteOctetString(salt);
                                writer.WriteInteger(iterations);
                                using (writer.PushSequence()) // prf: hmacWithSHA256
                                {
                                    writer.WriteObjectIdentifier(HmacSha256Oid);
                                    writer.WriteNull();
                                }
                            }
                        }
                        using (writer.PushSequence()) // encryptionScheme
                        {
                            writer.WriteObjectIdentifier(Aes256CbcOid);
                            writer.WriteOctetString(iv);
                        }
                    }
                }
                writer.WriteOctetString(encrypted);
            }

            return ToPem(writer.Encode(), "ENCRYPTED PRIVATE KEY");
        }

        public static byte[] DecryptPkcs8Pem(string pem, string passphrase)
        {
            var der = FromPem(pem);
            var reader = new AsnReader(der, AsnEncodingRules.DER);
            var outer = reader.ReadSequence();
            var algorithm = outer.ReadSequence();
            var oid = algorithm.ReadObjectIdentifier();
            if (oid != Pbes2Oid)
                throw new CryptPouchException(Codes.BadInput,
                    "This key uses a legacy protection scheme (possibly scrypt) this app cannot read. " +
                    "Export it without a passphrase in the Python CLI, then import it here.");

            var pbes2 = algorithm.ReadSequence();
            var kdf = pbes2.ReadSequence();
            var kdfOid = kdf.ReadObjectIdentifier();
            if (kdfOid != Pbkdf2Oid)
                throw new CryptPouchException(Codes.BadInput,
                    oid == ScryptOid || kdfOid == ScryptOid
                        ? "This key is scrypt protected; export it without a passphrase in the Python CLI."
                        : "Unsupported key derivation for this encrypted key.");

            var kdfParams = kdf.ReadSequence();
            var salt = kdfParams.ReadOctetString();
            var iterations = (int)kdfParams.ReadInteger();
            if (kdfParams.HasData)
                kdfParams.ReadSequence(); // prf algorithm identifier, must be HMAC-SHA256 in our writer

            var scheme = pbes2.ReadSequence();
            var schemeOid = scheme.ReadObjectIdentifier();
            if (schemeOid != Aes256CbcOid)
                throw new CryptPouchException(Codes.BadInput, "Unsupported private key cipher (expected AES-256-CBC).");
            var iv = scheme.ReadOctetString();
            var encrypted = outer.ReadOctetString();

            var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, 32);
            try
            {
                using var aes = Aes.Create();
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var dec = aes.CreateDecryptor();
                return dec.TransformFinalBlock(encrypted, 0, encrypted.Length);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        private static string ToPem(byte[] der, string label)
        {
            var base64 = Convert.ToBase64String(der);
            var builder = new StringBuilder();
            builder.Append("-----BEGIN ").Append(label).Append("-----\n");
            for (var i = 0; i < base64.Length; i += 64)
            {
                var take = Math.Min(64, base64.Length - i);
                builder.Append(base64, i, take).Append('\n');
            }
            builder.Append("-----END ").Append(label).Append("-----\n");
            return builder.ToString();
        }

        private static byte[] FromPem(string pem)
        {
            var body = pem
                .Replace("-----BEGIN ENCRYPTED PRIVATE KEY-----", string.Empty)
                .Replace("-----END ENCRYPTED PRIVATE KEY-----", string.Empty)
                .Replace("\r", string.Empty)
                .Replace("\n", string.Empty)
                .Trim();
            return Convert.FromBase64String(body);
        }
    }
}
