using System.Text;

namespace CryptPouch.Core
{
    /// <summary>
    /// Shared transport-layer normalization for detection and repair. Only copies
    /// across a paste get damaged here: line breaks, zero-width characters,
    /// fullwidth variants and URL-safe Base64 symbols. This never touches the
    /// ciphertext bytes themselves and never reconstructs missing data.
    /// </summary>
    internal static class TransportNormalizer
    {
        private static readonly char[] ZeroWidth =
        {
            '\uFEFF', '\u200B', '\u200C', '\u200D', '\u2060', '\u180E',
            // Bidirectional marks and embedding/isolate controls that can ride
            // along on a paste; they carry no Base64 meaning.
            '\u200E', '\u200F', '\u202A', '\u202B', '\u202C', '\u202D', '\u202E',
            '\u2066', '\u2067', '\u2068', '\u2069',
            // Soft hyphen: a line-break hint inserted by editors, not data.
            '\u00AD',
        };

        /// <summary>
        /// Remove zero-width characters and whitespace, fold fullwidth ASCII back
        /// to halfwidth, and map URL-safe Base64 symbols (`-`, `_`) to the
        /// standard alphabet (`+`, `/`).
        /// </summary>
        public static string Compact(string source)
        {
            if (string.IsNullOrEmpty(source))
                return string.Empty;

            var sb = new StringBuilder(source.Length);
            foreach (var c in source)
            {
                if (ZeroWidth.Contains(c) || char.IsWhiteSpace(c))
                    continue;

                sb.Append(c is >= '\uFF01' and <= '\uFF5A' ? (char)(c - 0xFEE0) : c);
            }

            return sb.ToString().Replace('-', '+').Replace('_', '/');
        }

        /// <summary>
        /// Strip one Markdown fence, matching quote/backtick, matched outer
        /// bracket pair, a data-URI prefix or PEM-style armor lines around a
        /// paste. Purely structural: no ciphertext byte is added or removed,
        /// and detection only uses this to reach the header.
        /// </summary>
        public static string StripOuterDelimiters(string source)
        {
            var text = source?.Trim() ?? string.Empty;
            text = StripDataUri(text);
            text = StripArmor(text);

            if (text.StartsWith("```", StringComparison.Ordinal) &&
                text.EndsWith("```", StringComparison.Ordinal))
            {
                var lines = text.Split('\n');
                if (lines.Length >= 2)
                    text = string.Join('\n', lines.Skip(1).Take(lines.Length - 2)).Trim();
            }

            for (var pass = 0; pass < 2; pass++)
            {
                if (text.Length < 2)
                    break;

                var close = text[^1];
                char? open = close switch
                {
                    ')' => '(',
                    ']' => '[',
                    '}' => '{',
                    '）' => '（',
                    '】' => '【',
                    '」' => '「',
                    '』' => '『',
                    '》' => '《',
                    _ => null,
                };

                var isQuote = close is '"' or '\'' or '`' && text[0] == close;
                var isBracket = open is not null && text[0] == open.Value;
                if (!isQuote && !isBracket)
                    break;

                text = text[1..^1].Trim();
            }

            return text;
        }

        /// <summary>Drop a `data:[mediatype][;base64],` prefix copied along from a
        /// browser or note tool.</summary>
        internal static string StripDataUri(string text)
        {
            if (!text.StartsWith("data:", StringComparison.Ordinal))
                return text;

            var comma = text.IndexOf(',');
            return comma >= 0 ? text[(comma + 1)..].Trim() : text;
        }

        /// <summary>Drop PEM-style `-----BEGIN ...-----` / `-----END ...-----`
        /// armor lines if both ends are present.</summary>
        internal static string StripArmor(string text)
        {
            var lines = text.Split('\n');
            if (lines.Length < 2)
                return text;

            if (lines[0].Contains("-----BEGIN", StringComparison.Ordinal) &&
                lines[^1].Contains("-----END", StringComparison.Ordinal))
            {
                text = string.Join('\n', lines.Skip(1).Take(lines.Length - 2)).Trim();
            }

            return text;
        }

        /// <summary>True for characters allowed in standard Base64 text.</summary>
        public static bool IsStandardBase64Char(char c) =>
            char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=';
    }
}
