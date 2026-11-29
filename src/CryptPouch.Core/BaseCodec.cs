using System.Net;
using System.Numerics;
using System.Text;

namespace CryptPouch.Core
{
    /// <summary>
    /// Pure base encodings: Base64, Base64URL, Base32, Base32hex, Base32
    /// Crockford, Base16 (hex), Base58 (Bitcoin alphabet), Base62, Ascii85
    /// (Adobe), URL percent-encoding, HTML entities and Unicode escapes.
    ///
    /// These only re-encode bytes or characters. They are not encryption and
    /// provide no confidentiality; anyone can decode them. The decoder is
    /// deliberately tolerant (whitespace, missing padding, lower-case hex/Base32)
    /// because the usual failure is a value copied across a line break, not a
    /// tampered one.
    /// </summary>
    public static class BaseCodec
    {
        public static readonly string[] Schemes =
        {
            "base64", "base64url", "base32", "base32hex", "base32crockford",
            "base16", "base58", "base62", "ascii85", "url", "html", "unicode",
        };

        public sealed record EncodingDetection(string Scheme, string Label, double Confidence, string Reason);

        /// <summary>
        /// Heuristic detection for the "Encoding / Classic" page. It only
        /// suggests formats whose decoded bytes look like UTF-8 text; binary
        /// payloads are left for the user to choose explicitly. The result is
        /// a ranked list, not an automatic transformation.
        /// </summary>
        public static IReadOnlyList<EncodingDetection> Detect(string? text)
        {
            var found = new List<EncodingDetection>();
            if (string.IsNullOrWhiteSpace(text))
                return found;

            var source = text.Trim();
            if (source.Length > 1_000_000)
                return found; // a UI detector must not stall on a huge paste

            AddPatternDetections(source, found);
            AddBaseDetections(source, found);

            return found
                .OrderByDescending(item => item.Confidence)
                .ThenBy(item => item.Scheme, StringComparer.Ordinal)
                .ToList();
        }

        private static void AddPatternDetections(string source, List<EncodingDetection> found)
        {
            if (HasPercentEscape(source))
            {
                try
                {
                    var decoded = DecodeUrl(source);
                    if (decoded != source && IsPrintableText(decoded))
                        found.Add(new("url", "URL percent-encoding", 0.95, "contains %XX escapes"));
                }
                catch (CryptPouchException)
                {
                }
            }

            if (HasHtmlEntity(source))
            {
                var decoded = WebUtility.HtmlDecode(source);
                if (decoded != source && IsPrintableText(decoded))
                    found.Add(new("html", "HTML entities", 0.90, "contains named or numeric entities"));
            }

            if (HasUnicodeEscape(source))
            {
                try
                {
                    var decoded = DecodeUnicodeEscape(source);
                    if (decoded != source && IsPrintableText(decoded))
                        found.Add(new("unicode", "Unicode escapes", 0.95, "contains \\uXXXX or \\UXXXXXXXX"));
                }
                catch (CryptPouchException)
                {
                }
            }
        }

        private static void AddBaseDetections(string source, List<EncodingDetection> found)
        {
            var compact = Clean(source);
            if (compact.Length < 8 || compact.Length > 1_000_000)
                return;

            var hasUrlAlphabet = compact.Contains('-') || compact.Contains('_');
            if (hasUrlAlphabet)
            {
                if (IsBase64Alphabet(compact, url: true) && TryDecodeText(source, "base64url", out var decoded))
                    found.Add(new("base64url", "Base64URL", 0.90, "URL-safe Base64 alphabet"));
            }
            else if (IsBase64Alphabet(compact, url: false) && TryDecodeText(source, "base64", out var decoded))
            {
                found.Add(new("base64", "Base64", 0.90, "standard Base64 alphabet"));
            }

            if (IsAlphabet(compact, "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567=") &&
                TryDecodeText(source, "base32", out var decoded32))
            {
                found.Add(new("base32", "Base32", 0.80, "RFC 4648 Base32 alphabet"));
            }

            if (IsAlphabet(compact, "0123456789ABCDEFGHIJKLMNOPQRSTUV=") &&
                TryDecodeText(source, "base32hex", out var decoded32Hex))
            {
                var strong = compact.Any(ch => ch is '0' or '1' or '8' or '9');
                found.Add(new("base32hex", "Base32hex",
                    strong ? 0.82 : 0.68, "0-9 A-V alphabet"));
            }

            if (IsAlphabet(compact, "0123456789ABCDEFGHJKMNPQRSTVWXYZ") &&
                TryDecodeText(source, "base32crockford", out var decodedCrockford))
            {
                found.Add(new("base32crockford", "Base32 Crockford", 0.70, "Crockford alphabet"));
            }

            if (IsHex(compact) && TryDecodeText(source, "base16", out var decodedHex))
                found.Add(new("base16", "Base16 / Hex", 0.90, "even-length hexadecimal"));

            if (IsAlphabet(compact, Base58Alphabet) &&
                TryDecodeText(source, "base58", out var decoded58))
            {
                found.Add(new("base58", "Base58", 0.55, "Bitcoin Base58 alphabet"));
            }

            if (IsAlphabet(compact, Base62Alphabet) &&
                TryDecodeText(source, "base62", out var decoded62))
            {
                found.Add(new("base62", "Base62", 0.35, "alphanumeric Base62 alphabet"));
            }

            if (compact.All(ch => ch is >= '!' and <= 'u') &&
                TryDecodeText(source, "ascii85", out var decoded85))
            {
                found.Add(new("ascii85", "Ascii85", 0.40, "printable Ascii85 range"));
            }
        }

        private static bool TryDecodeText(string source, string scheme, out string decoded)
        {
            try
            {
                decoded = Decode(source, scheme);
                return IsPrintableText(decoded);
            }
            catch (CryptPouchException)
            {
                decoded = "";
                return false;
            }
        }

        private static bool IsPrintableText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            var printable = 0;
            foreach (var ch in text)
            {
                if (char.IsControl(ch) && ch is not '\n' and not '\r' and not '\t')
                    return false;
                if (!char.IsControl(ch) || ch is '\n' or '\r' or '\t')
                    printable++;
            }
            return printable >= Math.Max(1, text.Length * 0.8);
        }

        private static bool IsBase64Alphabet(string text, bool url)
        {
            foreach (var ch in text)
            {
                if (char.IsAsciiLetterOrDigit(ch) || ch == '=')
                    continue;
                if (url ? ch is '-' or '_' : ch is '+' or '/')
                    continue;
                return false;
            }
            return true;
        }

        private static bool IsAlphabet(string text, string alphabet)
            => text.All(ch => alphabet.Contains(ch));

        private static bool IsHex(string text)
        {
            if (text.Length == 0 || text.Length % 2 != 0)
                return false;
            return text.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
        }

        private static bool HasPercentEscape(string text)
        {
            for (var i = 0; i + 2 < text.Length; i++)
                if (text[i] == '%' && IsHexPair(text[i + 1], text[i + 2]))
                    return true;
            return false;
        }

        private static bool IsHexPair(char a, char b)
            => (a is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F') &&
               (b is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

        private static bool HasHtmlEntity(string text)
        {
            var ampersand = text.IndexOf('&');
            if (ampersand < 0)
                return false;
            var semicolon = text.IndexOf(';', ampersand + 1);
            return semicolon > ampersand + 1;
        }

        private static bool HasUnicodeEscape(string text)
        {
            for (var i = 0; i + 5 < text.Length; i++)
            {
                if (text[i] != '\\')
                    continue;
                if (text[i + 1] == 'u' && IsHexRun(text, i + 2, 4))
                    return true;
                if (text[i + 1] == 'U' && IsHexRun(text, i + 2, 8))
                    return true;
            }
            return false;
        }

        private static bool IsHexRun(string text, int start, int count)
        {
            if (start + count > text.Length)
                return false;
            for (var i = 0; i < count; i++)
                if (!IsHexPair(text[start + i], '0'))
                    return false;
            return true;
        }

        private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        private const string Base32HexAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUV";
        private const string Base32CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        private const string Base58Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
        private const string Base62Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

        public static string Encode(string text, string scheme)
        {
            var bytes = Encoding.UTF8.GetBytes(text ?? "");
            var normalized = Normalize(scheme);
            return normalized switch
            {
                "base64" => Convert.ToBase64String(bytes),
                "base64url" => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'),
                "base32" => EncodeBase32(bytes, Base32Alphabet),
                "base32hex" => EncodeBase32(bytes, Base32HexAlphabet),
                "base32crockford" => EncodeBase32(bytes, Base32CrockfordAlphabet).TrimEnd('='),
                "base16" => Convert.ToHexString(bytes),
                "base58" => EncodeBase58(bytes),
                "base62" => EncodeRadix(bytes, Base62Alphabet, 62, '0'),
                "ascii85" => EncodeAscii85(bytes),
                "url" => Uri.EscapeDataString(text ?? ""),
                "html" => EncodeHtml(text),
                "unicode" => EncodeUnicodeEscape(text),
                _ => throw Unknown(scheme),
            };
        }

        public static string Decode(string text, string scheme)
        {
            var normalized = Normalize(scheme);
            if (normalized == "url")
                return DecodeUrl(text);
            if (normalized == "html")
                return WebUtility.HtmlDecode(text ?? "");
            if (normalized == "unicode")
                return DecodeUnicodeEscape(text);

            var bytes = normalized switch
            {
                "base64" => DecodeBase64(text, url: false),
                "base64url" => DecodeBase64(text, url: true),
                "base32" => DecodeBase32(text, Base32Alphabet, "Base32"),
                "base32hex" => DecodeBase32(text, Base32HexAlphabet, "Base32hex"),
                "base32crockford" => DecodeBase32Crockford(text),
                "base16" => DecodeBase16(text),
                "base58" => DecodeBase58(text),
                "base62" => DecodeRadix(text, Base62Alphabet, 62, '0', "Base62"),
                "ascii85" => DecodeAscii85(text),
                _ => throw Unknown(scheme),
            };

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                throw new CryptPouchException(Codes.BadInput,
                    "Decoded bytes are not valid UTF-8 text (this looks like binary data)");
            }
        }

        private static string Normalize(string scheme)
            => (scheme ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace("_", "") switch
            {
                "base64" => "base64",
                "base64url" => "base64url",
                "base32" => "base32",
                "base32hex" => "base32hex",
                "base32crockford" or "crockford" or "base32c" => "base32crockford",
                "base16" or "hex" => "base16",
                "base58" => "base58",
                "base62" => "base62",
                "ascii85" or "a85" or "base85" => "ascii85",
                "url" or "urlencode" or "percent" or "percentencoding" => "url",
                "html" or "htmlentities" or "htmlentity" or "htmlencode" or "htmlescape" => "html",
                "unicode" or "unicodeescape" or "uescape" or "unicodeesc" or "uesc" => "unicode",
                _ => (scheme ?? "").Trim().ToLowerInvariant(),
            };

        private static CryptPouchException Unknown(string scheme)
            => new(Codes.BadInput, $"Unknown encoding: {scheme}");

        private static string Clean(string text)
        {
            var source = text ?? "";
            var builder = new StringBuilder(source.Length);
            foreach (var ch in source)
            {
                if (!char.IsWhiteSpace(ch))
                    builder.Append(ch);
            }
            return builder.ToString();
        }

        // ------------------------------------------------------------- base64

        private static byte[] DecodeBase64(string text, bool url)
        {
            var body = Clean(text);
            if (url)
                body = body.Replace('-', '+').Replace('_', '/');

            var padding = (4 - body.Length % 4) % 4;
            if (padding > 0)
                body += new string('=', padding);

            try
            {
                return Convert.FromBase64String(body);
            }
            catch (FormatException)
            {
                throw new CryptPouchException(Codes.BadInput,
                    "Not a valid Base64 string (check the characters and the length)");
            }
        }

        // ------------------------------------------------------------- base32

        private static string EncodeBase32(byte[] bytes, string alphabet)
        {
            var builder = new StringBuilder((bytes.Length + 4) / 5 * 8);
            var buffer = 0;
            var bits = 0;
            foreach (var b in bytes)
            {
                buffer = (buffer << 8) | b;
                bits += 8;
                while (bits >= 5)
                {
                    builder.Append(alphabet[(buffer >> (bits - 5)) & 0x1F]);
                    bits -= 5;
                }
            }
            if (bits > 0)
                builder.Append(alphabet[(buffer << (5 - bits)) & 0x1F]);

            while (builder.Length % 8 != 0)
                builder.Append('=');
            return builder.ToString();
        }

        private static byte[] DecodeBase32(string text, string alphabet, string label)
        {
            var body = Clean(text).TrimEnd('=').ToUpperInvariant();
            if (body.Length == 0)
                return Array.Empty<byte>();

            var output = new List<byte>(body.Length * 5 / 8);
            var buffer = 0;
            var bits = 0;
            foreach (var ch in body)
            {
                var value = alphabet.IndexOf(ch);
                if (value < 0)
                    throw new CryptPouchException(Codes.BadInput,
                        $"Not a valid {label} string: '{ch}' is outside the RFC 4648 alphabet");
                buffer = (buffer << 5) | value;
                bits += 5;
                if (bits >= 8)
                {
                    output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                    bits -= 8;
                }
            }

            // Leftover bits must be zero, otherwise the string is truncated or wrong.
            if (bits > 0 && (buffer & ((1 << bits) - 1)) != 0)
                throw new CryptPouchException(Codes.BadInput,
                    $"Not a valid {label} string: trailing bits are not zero");
            return output.ToArray();
        }

        private static byte[] DecodeBase32Crockford(string text)
        {
            // Crockford treats O as 0, I/L as 1, ignores hyphens and case.
            var body = Clean(text).TrimEnd('=').Replace("-", "").ToUpperInvariant();
            var normalized = new StringBuilder(body.Length);
            foreach (var ch in body)
            {
                normalized.Append(ch switch
                {
                    'O' => '0',
                    'I' or 'L' => '1',
                    _ => ch,
                });
            }

            return DecodeBase32(normalized.ToString(), Base32CrockfordAlphabet, "Base32 Crockford");
        }

        // ------------------------------------------------------------- base16

        private static byte[] DecodeBase16(string text)
        {
            var body = Clean(text);
            if (body.Length == 0)
                return Array.Empty<byte>();
            if (body.Length % 2 != 0)
                throw new CryptPouchException(Codes.BadInput,
                    "Not a valid hex string: an even number of digits is required");

            var output = new byte[body.Length / 2];
            for (var i = 0; i < output.Length; i++)
            {
                var hi = HexValue(body[i * 2]);
                var lo = HexValue(body[i * 2 + 1]);
                if (hi < 0 || lo < 0)
                    throw new CryptPouchException(Codes.BadInput,
                        $"Not a valid hex string: '{body[i * 2]}{body[i * 2 + 1]}' is not a hex pair");
                output[i] = (byte)((hi << 4) | lo);
            }
            return output;
        }

        private static int HexValue(char ch)
        {
            if (ch >= '0' && ch <= '9')
                return ch - '0';
            if (ch >= 'a' && ch <= 'f')
                return ch - 'a' + 10;
            if (ch >= 'A' && ch <= 'F')
                return ch - 'A' + 10;
            return -1;
        }

        // ------------------------------------------------------------- base58

        private static string EncodeBase58(byte[] bytes)
        {
            if (bytes.Length == 0)
                return "";

            var zeros = 0;
            while (zeros < bytes.Length && bytes[zeros] == 0)
                zeros++;

            var value = new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
            var builder = new StringBuilder(bytes.Length * 2);
            while (value > 0)
            {
                value = BigInteger.DivRem(value, 58, out var remainder);
                // Append, then reverse once: Insert(0) would be quadratic on long input.
                builder.Append(Base58Alphabet[(int)remainder]);
            }

            var digits = builder.ToString().ToCharArray();
            Array.Reverse(digits);
            return new string('1', zeros) + new string(digits);
        }

        private static byte[] DecodeBase58(string text)
        {
            var body = Clean(text);
            if (body.Length == 0)
                return Array.Empty<byte>();

            var value = BigInteger.Zero;
            foreach (var ch in body)
            {
                var digit = Base58Alphabet.IndexOf(ch);
                if (digit < 0)
                    throw new CryptPouchException(Codes.BadInput,
                        $"Not a valid Base58 string: '{ch}' is outside the Bitcoin alphabet");
                value = value * 58 + digit;
            }

            var zeros = 0;
            while (zeros < body.Length && body[zeros] == '1')
                zeros++;

            var raw = value.IsZero
                ? Array.Empty<byte>()
                : value.ToByteArray(isUnsigned: true, isBigEndian: true);
            var output = new byte[zeros + raw.Length];
            Array.Copy(raw, 0, output, zeros, raw.Length);
            return output;
        }

        // ------------------------------------------------------------- base62

        private static string EncodeRadix(byte[] bytes, string alphabet, int radix, char zeroChar)
        {
            if (bytes.Length == 0)
                return "";

            var zeros = 0;
            while (zeros < bytes.Length && bytes[zeros] == 0)
                zeros++;

            var value = new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
            var builder = new StringBuilder(bytes.Length * 2);
            while (value > 0)
            {
                value = BigInteger.DivRem(value, radix, out var remainder);
                builder.Append(alphabet[(int)remainder]);
            }

            var digits = builder.ToString().ToCharArray();
            Array.Reverse(digits);
            return new string(zeroChar, zeros) + new string(digits);
        }

        private static byte[] DecodeRadix(string text, string alphabet, int radix, char zeroChar, string label)
        {
            var body = Clean(text);
            if (body.Length == 0)
                return Array.Empty<byte>();

            var value = BigInteger.Zero;
            foreach (var ch in body)
            {
                var digit = alphabet.IndexOf(ch);
                if (digit < 0)
                    throw new CryptPouchException(Codes.BadInput,
                        $"Not a valid {label} string: '{ch}' is outside the alphabet");
                value = value * radix + digit;
            }

            var zeros = 0;
            while (zeros < body.Length && body[zeros] == zeroChar)
                zeros++;

            var raw = value.IsZero
                ? Array.Empty<byte>()
                : value.ToByteArray(isUnsigned: true, isBigEndian: true);
            var output = new byte[zeros + raw.Length];
            Array.Copy(raw, 0, output, zeros, raw.Length);
            return output;
        }

        // ------------------------------------------------------------ ascii85

        private static string EncodeAscii85(byte[] bytes)
        {
            var builder = new StringBuilder((bytes.Length * 5 + 3) / 4);
            Span<char> digits = stackalloc char[5];
            for (var i = 0; i < bytes.Length; i += 4)
            {
                var count = Math.Min(4, bytes.Length - i);
                uint value = 0;
                for (var j = 0; j < 4; j++)
                {
                    value <<= 8;
                    if (j < count)
                        value |= bytes[i + j];
                }

                if (value == 0 && count == 4)
                {
                    builder.Append('z');
                    continue;
                }

                for (var j = 4; j >= 0; j--)
                {
                    digits[j] = (char)(value % 85 + 33);
                    value /= 85;
                }
                for (var j = 0; j < count + 1; j++)
                    builder.Append(digits[j]);
            }
            return builder.ToString();
        }

        private static byte[] DecodeAscii85(string text)
        {
            var body = Clean(text);
            if (body.StartsWith("<~", StringComparison.Ordinal))
                body = body[2..];
            if (body.EndsWith("~>", StringComparison.Ordinal))
                body = body[..^2];

            var output = new List<byte>(body.Length);
            var group = new List<int>(5);
            foreach (var ch in body)
            {
                if (ch == 'z')
                {
                    if (group.Count != 0)
                        throw new CryptPouchException(Codes.BadInput,
                            "Not a valid Ascii85 string: 'z' inside a group");
                    output.Add(0);
                    output.Add(0);
                    output.Add(0);
                    output.Add(0);
                    continue;
                }

                if (ch < 33 || ch > 117)
                    throw new CryptPouchException(Codes.BadInput,
                        $"Not a valid Ascii85 string: character U+{(int)ch:X4} is outside '!'..'u'");

                group.Add(ch - 33);
                if (group.Count == 5)
                {
                    output.AddRange(ExpandAscii85Group(group, 4));
                    group.Clear();
                }
            }

            if (group.Count == 1)
                throw new CryptPouchException(Codes.BadInput,
                    "Not a valid Ascii85 string: a final group needs at least two characters");
            if (group.Count > 1)
            {
                var count = group.Count;
                while (group.Count < 5)
                    group.Add(84); // 'u' padding
                output.AddRange(ExpandAscii85Group(group, count - 1));
            }
            return output.ToArray();
        }

        private static byte[] ExpandAscii85Group(List<int> group, int byteCount)
        {
            ulong value = 0;
            foreach (var digit in group)
                value = value * 85 + (ulong)digit;
            if (value > uint.MaxValue)
                throw new CryptPouchException(Codes.BadInput,
                    "Not a valid Ascii85 string: group value overflows 32 bits");

            var output = new byte[byteCount];
            for (var i = 0; i < byteCount; i++)
            {
                var shift = 8 * (3 - i);
                output[i] = (byte)((value >> shift) & 0xFF);
            }
            return output;
        }

        // --------------------------------------------------------------- html

        private static string EncodeHtml(string? text)
        {
            var source = text ?? "";
            var builder = new StringBuilder(source.Length);
            foreach (var rune in source.EnumerateRunes())
            {
                switch (rune.Value)
                {
                    case '&':
                        builder.Append("&amp;");
                        break;
                    case '<':
                        builder.Append("&lt;");
                        break;
                    case '>':
                        builder.Append("&gt;");
                        break;
                    case '"':
                        builder.Append("&quot;");
                        break;
                    case '\'':
                        builder.Append("&#39;");
                        break;
                    case '\n' or '\r' or '\t':
                        builder.Append((char)rune.Value);
                        break;
                    default:
                        if (rune.Value >= 0x20 && rune.Value <= 0x7E)
                        {
                            builder.Append((char)rune.Value);
                        }
                        else
                        {
                            builder.Append("&#x").Append(rune.Value.ToString("X")).Append(';');
                        }
                        break;
                }
            }
            return builder.ToString();
        }

        // ------------------------------------------------------------ unicode

        private static string EncodeUnicodeEscape(string? text)
        {
            var source = text ?? "";
            var builder = new StringBuilder(source.Length);
            foreach (var rune in source.EnumerateRunes())
            {
                switch (rune.Value)
                {
                    case '\\':
                        builder.Append(@"\\");
                        break;
                    case '\n':
                        builder.Append(@"\n");
                        break;
                    case '\r':
                        builder.Append(@"\r");
                        break;
                    case '\t':
                        builder.Append(@"\t");
                        break;
                    default:
                        if (rune.Value >= 0x20 && rune.Value <= 0x7E)
                        {
                            builder.Append((char)rune.Value);
                        }
                        else if (rune.Value <= 0xFFFF)
                        {
                            builder.Append(@"\u").Append(rune.Value.ToString("X4"));
                        }
                        else
                        {
                            builder.Append(@"\U").Append(rune.Value.ToString("X8"));
                        }
                        break;
                }
            }
            return builder.ToString();
        }

        private static string DecodeUnicodeEscape(string? text)
        {
            var source = text ?? "";
            var builder = new StringBuilder(source.Length);
            for (var i = 0; i < source.Length; i++)
            {
                if (source[i] != '\\')
                {
                    builder.Append(source[i]);
                    continue;
                }

                if (++i >= source.Length)
                    throw new CryptPouchException(Codes.BadInput,
                        "Not a valid Unicode escape: a trailing backslash");

                switch (source[i])
                {
                    case '\\':
                        builder.Append('\\');
                        break;
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'u':
                        builder.Append((char)ReadHexDigits(source, ref i, 4));
                        break;
                    case 'U':
                        var codePoint = ReadHexDigits(source, ref i, 8);
                        if (codePoint > 0x10FFFF || (codePoint >= 0xD800 && codePoint <= 0xDFFF))
                            throw new CryptPouchException(Codes.BadInput,
                                "Not a valid Unicode escape: the code point is outside Unicode");
                        builder.Append(char.ConvertFromUtf32(codePoint));
                        break;
                    default:
                        throw new CryptPouchException(Codes.BadInput,
                            $"Not a valid Unicode escape: unknown escape '\\{source[i]}'");
                }
            }
            return builder.ToString();
        }

        private static int ReadHexDigits(string source, ref int index, int count)
        {
            if (index + count >= source.Length)
                throw new CryptPouchException(Codes.BadInput,
                    "Not a valid Unicode escape: too few hex digits");

            var value = 0;
            for (var j = 0; j < count; j++)
            {
                var digit = HexValue(source[index + 1 + j]);
                if (digit < 0)
                    throw new CryptPouchException(Codes.BadInput,
                        "Not a valid Unicode escape: a non-hex digit");
                value = (value << 4) | digit;
            }
            index += count;
            return value;
        }

        // ----------------------------------------------------------------- url

        private static string DecodeUrl(string text)
        {
            var body = text ?? "";
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] != '%')
                    continue;
                if (i + 2 >= body.Length || HexValue(body[i + 1]) < 0 || HexValue(body[i + 2]) < 0)
                    throw new CryptPouchException(Codes.BadInput,
                        "Not a valid URL encoding: '%' must be followed by two hex digits");
            }

            try
            {
                return Uri.UnescapeDataString(body);
            }
            catch (UriFormatException)
            {
                throw new CryptPouchException(Codes.BadInput, "Not a valid URL encoding");
            }
        }
    }
}
