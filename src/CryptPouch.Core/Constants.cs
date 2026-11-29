using System.Text;

namespace CryptPouch.Core
{
    /// <summary>Magic prefixes of every format CryptPouch has ever written.</summary>
    public static class Formats
    {
        public const string AesGcmV2 = "$AG2$";
        public const string AesCbcV2 = "$AC2$";
        public const string AesV3 = "$CP3$";
        public const string AesV4 = "$CP4$";
        public const string ChaChaV1 = "$CC1$";
        public const string ChaChaV2 = "$CC2$";
        public const string AesCbcV3 = "$AC3$";
        public const string XChaCha = "$XS1$";

        public static readonly string[] All =
        {
            AesV4, AesV3, AesGcmV2, AesCbcV3, AesCbcV2, ChaChaV2, ChaChaV1, XChaCha,
        };
    }

    /// <summary>Fixed field sizes, mirroring cp_shared.py.</summary>
    public static class Sizes
    {
        public const int Salt = 16;
        public const int Nonce = 12;
        public const int Tag = 16;
        public const int Iv = 16;
        public const int Hmac = 32;
        public const int Argon2Salt = 16;
        public const int Argon2HashLen = 32;
        public const int XChaChaNonce = 24;
        public const int KdfHeader = 6;
        public const int Chunk = 1024 * 1024;
        public const int PasswordMaxLen = 128;
        public const long XChaChaMaxFileSize = 200L * 1024 * 1024 * 1024;
    }

    /// <summary>Argon2id bounds accepted from a volume header.</summary>
    public static class KdfLimits
    {
        public const int MemoryMinKib = 8 * 1024;
        public const int MemoryMaxKib = 1024 * 1024;
        public const int TimeMax = 20;
        public const int ParallelismMax = 16;
        public const int Pbkdf2Iterations = 600_000;
        public const int LegacyIterations = 100_000;
    }

    /// <summary>
    /// Argon2id cost parameters. They travel inside the $XS1$ header, so a volume
    /// always decrypts with the cost it was created with.
    /// </summary>
    public readonly record struct KdfParams(int TimeCost, int MemoryKib, int Parallelism)
    {
        public static readonly KdfParams Default = new(3, 65536, 4);
        public static readonly KdfParams High = new(4, 256 * 1024, 4);

        public static KdfParams Resolve(bool secure) => secure ? High : Default;

        public byte[] EncodeHeader()
        {
            if (!IsValid(MemoryKib, TimeCost, Parallelism))
                throw new CryptPouchException(Codes.Corrupted, "KDF parameters out of range");
            return new[]
            {
                (byte)(MemoryKib >> 24), (byte)(MemoryKib >> 16), (byte)(MemoryKib >> 8), (byte)MemoryKib,
                (byte)TimeCost, (byte)Parallelism,
            };
        }

        public static KdfParams DecodeHeader(ReadOnlySpan<byte> raw)
        {
            if (raw.Length != Sizes.KdfHeader)
                throw new CryptPouchException(Codes.Corrupted, "KDF header has the wrong size");
            int memory = (raw[0] << 24) | (raw[1] << 16) | (raw[2] << 8) | raw[3];
            int time = raw[4];
            int parall = raw[5];
            if (!IsValid(memory, time, parall))
                throw new CryptPouchException(Codes.Corrupted, "KDF header asks for an out-of-range cost");
            return new KdfParams(time, memory, parall);
        }

        private static bool IsValid(int memory, int time, int parallelism) =>
            memory >= KdfLimits.MemoryMinKib && memory <= KdfLimits.MemoryMaxKib &&
            time >= 1 && time <= KdfLimits.TimeMax &&
            parallelism >= 1 && parallelism <= KdfLimits.ParallelismMax;
    }

    /// <summary>Error code strings shared with the UI layer.</summary>
    public static class Codes
    {
        public const string WrongPassword = "wrong_password";
        public const string Corrupted = "corrupted";
        public const string FormatNotSupported = "format_not_supported";
        public const string BadInput = "bad_input";
        public const string Rsa = "rsa_error";
    }

    public class CryptPouchException : Exception
    {
        public CryptPouchException(string code, string message) : base(message) => Code = code;
        public CryptPouchException(string code, string message, Exception inner) : base(message, inner) => Code = code;
        public string Code { get; }
    }

    public sealed class WrongPasswordException : CryptPouchException
    {
        public WrongPasswordException(string message) : base(Codes.WrongPassword, message) { }
    }

    public sealed class CorruptedVolumeException : CryptPouchException
    {
        public CorruptedVolumeException(string message) : base(Codes.Corrupted, message) { }
    }

    internal static class Guard
    {
        public static byte[] Pwd(string password)
        {
            if (string.IsNullOrEmpty(password))
                throw new CryptPouchException(Codes.BadInput, "Password must not be empty");
            if (password.Length > Sizes.PasswordMaxLen)
                throw new CryptPouchException(Codes.BadInput, "Password is longer than the 128 character limit");
            return Encoding.UTF8.GetBytes(password);
        }
    }
}
