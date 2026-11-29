using System.Security.Cryptography;
using Konscious.Security.Cryptography;

namespace CryptPouch.Core
{
    /// <summary>Key derivation: Argon2id (primary), PBKDF2 (legacy formats), HKDF (key separation).</summary>
    public static class Kdf
    {
        /// <summary>Argon2id, 32-byte output. Same parameters as argon2-cffi's hash_secret_raw(Type.ID).</summary>
        public static byte[] Argon2id(string password, byte[] salt, KdfParams p)
        {
            var pwd = Guard.Pwd(password);
            if (salt.Length != Sizes.Argon2Salt)
                throw new CryptPouchException(Codes.BadInput, "Argon2 salt must be 16 bytes");

            // Argon2 wants one arena of MemoryKib contiguous bytes. On a machine that
            // is merely "busy", a fragmented large-object heap makes that allocation
            // fail even though the RAM exists, so a big profile gets a compacting
            // collection and a couple of retries instead of an instant failure.
            var attempts = p.MemoryKib >= 128 * 1024 ? 3 : 1;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                if (attempt > 0)
                {
                    CompactLargeObjectHeap();
                    Thread.Sleep(250);
                }
                else if (p.MemoryKib >= 128 * 1024)
                {
                    CompactLargeObjectHeap();
                }

                try
                {
                    using var argon = new Argon2id(pwd);
                    argon.Salt = salt;
                    argon.DegreeOfParallelism = p.Parallelism;
                    argon.MemorySize = p.MemoryKib;
                    argon.Iterations = p.TimeCost;
                    return argon.GetBytes(Sizes.Argon2HashLen);
                }
                catch (Exception ex) when (IsOutOfMemory(ex))
                {
                    // retry with a cleaner heap
                }
            }

            throw new CryptPouchException(Codes.BadInput,
                $"Not enough free memory for the {p.MemoryKib / 1024} MiB Argon2id profile. " +
                "Close other applications and try again, or use the standard profile.");
        }

        private static bool IsOutOfMemory(Exception ex)
        {
            if (ex is OutOfMemoryException)
                return true;
            if (ex is AggregateException agg)
                return agg.InnerExceptions.Any(IsOutOfMemory);
            return ex.InnerException is not null && IsOutOfMemory(ex.InnerException);
        }

        private static void CompactLargeObjectHeap()
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        public static byte[] Argon2id(string password, byte[] salt) => Argon2id(password, salt, KdfParams.Default);

        /// <summary>PBKDF2 as used by the v2 / prefixless legacy formats.</summary>
        public static byte[] Pbkdf2(string password, byte[] salt, int iterations, HashAlgorithmName hash, int dkLen = 32)
        {
            var pwd = Guard.Pwd(password);
            if (iterations < 1)
                throw new CryptPouchException(Codes.BadInput, "PBKDF2 iteration count must be positive");
            return Rfc2898DeriveBytes.Pbkdf2(pwd, salt, iterations, hash, dkLen);
        }

        /// <summary>HKDF-SHA256 (RFC 5869) with an explicit info/context string.</summary>
        public static byte[] HkdfSha256(byte[] ikm, byte[] salt, byte[] info, int length)
        {
            if (length <= 0 || length > 255 * 32)
                throw new CryptPouchException(Codes.BadInput, "HKDF output length is out of range");

            var prk = HmacSha256(salt, ikm);
            var output = new byte[length];
            var block = Array.Empty<byte>();
            var counter = 1;
            var offset = 0;
            while (offset < length)
            {
                using var h = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, prk);
                if (block.Length > 0)
                    h.AppendData(block);
                h.AppendData(info);
                h.AppendData(new[] { (byte)counter });
                block = h.GetHashAndReset();

                var take = Math.Min(block.Length, length - offset);
                Buffer.BlockCopy(block, 0, output, offset, take);
                offset += take;
                counter++;
            }
            return output;
        }

        /// <summary>The separated encryption/MAC key pair used by $AC3$ and the $AC2$ fast path.</summary>
        public static (byte[] encKey, byte[] macKey) CbcKeyPair(string password, byte[] salt, int iterations)
        {
            var master = Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256);
            var encKey = HkdfSha256(master, salt, "CryptPouch-enc"u8.ToArray(), 32);
            var macKey = HkdfSha256(master, salt, "CryptPouch-mac"u8.ToArray(), 32);
            Zero(master);
            return (encKey, macKey);
        }

        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            using var h = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
            h.AppendData(data);
            return h.GetHashAndReset();
        }

        public static void Zero(byte[]? buffer)
        {
            if (buffer is not null)
                CryptographicOperations.ZeroMemory(buffer);
        }
    }
}
