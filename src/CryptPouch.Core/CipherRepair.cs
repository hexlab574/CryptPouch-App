using System.Text;

namespace CryptPouch.Core
{
    /// <summary>
    /// Format-only ciphertext repair. This normalizes transport damage such as
    /// line breaks, surrounding quotes, brackets, fullwidth characters, URL-safe
    /// symbols and missing Base64 padding, then checks headers and decoded length.
    /// It never decrypts, asks for a password, or reconstructs bytes that are
    /// missing from the input.
    /// </summary>
    public sealed record RepairIssue(string Severity, string Message)
    {
        public const string Error = "error";
        public const string Warn = "warn";
        public const string Info = "info";
    }

    public sealed record CipherRepairResult(
        string Normalized,
        bool Changed,
        bool LooksCipher,
        string? Format,
        bool Legacy,
        double Confidence,
        bool Base64Decodable,
        int OriginalLength,
        int NormalizedLength,
        int? PackBytes,
        int? MinBytes,
        string? Wrapper,
        IReadOnlyList<string> WrapperLayers,
        IReadOnlyList<RepairIssue> Issues)
    {
        public bool RepairReady =>
            LooksCipher &&
            Base64Decodable &&
            !Issues.Any(issue => issue.Severity == RepairIssue.Error);
    }

    public static class CipherRepair
    {
        private const int MaxWrapperDepth = 2;

        public static CipherRepairResult Repair(string? source)
        {
            var issues = new List<RepairIssue>();
            var original = source?.Trim() ?? string.Empty;
            if (original.Length == 0)
            {
                issues.Add(new RepairIssue(RepairIssue.Error, "No ciphertext was provided."));
                return Empty(original, issues);
            }

            if (original.Length > 1_000_000)
            {
                issues.Add(new RepairIssue(RepairIssue.Error, "The text is over 1 MB; the repair check only handles 1 MB of text."));
                return Empty(original, issues);
            }

            var transport = StripLabel(original, issues);
            transport = StripWrapper(transport, issues);
            transport = NormalizeTransport(transport, issues);

            var unwrapped = TryUnwrap(transport);
            var text = AddPadding(unwrapped?.Text ?? transport, issues);
            var wrapperLayers = unwrapped?.Layers ?? new List<string>();
            var wrapper = wrapperLayers.Count > 0 ? wrapperLayers[0] : null;
            var direct = TextCipher.Detect(text);
            var pack = DecodePack(text, out var outerDecodable);
            var decodable = outerDecodable;
            var packBytes = pack?.Length;

            if (wrapperLayers.Count > 0)
            {
                var chain = string.Join(" → ", wrapperLayers);
                issues.Add(new RepairIssue(RepairIssue.Info, wrapperLayers.Count == 1
                    ? $"One outer {wrapperLayers[0]} wrapper was removed; the inner pack is ready."
                    : $"{wrapperLayers.Count} outer wrappers ({chain}) were removed; the inner pack is ready."));
            }

            if (direct.IsCipher)
            {
                var minBytes = TextCipher.MinBytes(direct.Format);
                if (packBytes is not null && packBytes.Value < minBytes)
                {
                    issues.Add(new RepairIssue(
                        RepairIssue.Error,
                        $"Decoded pack is {packBytes.Value} bytes; {direct.Format} needs at least {minBytes} bytes. The pack appears truncated."));
                }
                else
                {
                    issues.Add(new RepairIssue(
                        RepairIssue.Info,
                        "Format check only: bytes missing above the minimum pack size and a damaged AEAD tag look identical here. Only decryption can confirm the pack is intact."));
                }
            }
            else if (decodable)
            {
                issues.Add(new RepairIssue(
                    RepairIssue.Warn,
                    "The text decodes as Base64, but no CryptPouch header was found. A headerless legacy pack cannot be identified from its shape alone."));
            }
            else
            {
                issues.Add(new RepairIssue(RepairIssue.Error,
                    "The ciphertext is not valid Base64 after normalization." + InvalidCharHint(text)));
            }

            var normalized = text;
            return new CipherRepairResult(
                normalized,
                normalized != original,
                direct.IsCipher,
                direct.Format,
                direct.Legacy,
                direct.Confidence,
                decodable,
                original.Length,
                normalized.Length,
                packBytes,
                direct.IsCipher ? TextCipher.MinBytes(direct.Format) : null,
                wrapper,
                wrapperLayers,
                issues);
        }

        private static string StripWrapper(string text, List<RepairIssue> issues)
        {
            var dataUri = TransportNormalizer.StripDataUri(text);
            if (dataUri != text)
            {
                text = dataUri;
                issues.Add(new RepairIssue(RepairIssue.Info, "Data-URI prefix removed."));
            }

            var armored = TransportNormalizer.StripArmor(text);
            if (armored != text)
            {
                text = armored;
                issues.Add(new RepairIssue(RepairIssue.Info, "PEM-style BEGIN/END armor lines removed."));
            }

            if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal))
            {
                var lines = text.Split('\n');
                if (lines.Length >= 2)
                {
                    text = string.Join('\n', lines.Skip(1).Take(lines.Length - 2)).Trim();
                    issues.Add(new RepairIssue(RepairIssue.Info, "Markdown code fence removed."));
                }
            }

            if (text.Length >= 2 &&
                (text[0] == '"' || text[0] == '\'' || text[0] == '`') &&
                text[^1] == text[0])
            {
                text = text[1..^1].Trim();
                issues.Add(new RepairIssue(RepairIssue.Info, "Surrounding quote or backtick removed."));
            }

            text = StripBrackets(text, issues);
            return text;
        }

        private static string StripBrackets(string text, List<RepairIssue> issues)
        {
            static char? OpenOf(char close) => close switch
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

            var changed = false;
            for (var pass = 0; pass < 2; pass++)
            {
                if (text.Length < 2)
                    break;

                var open = OpenOf(text[^1]);
                if (open is null || text[0] != open.Value)
                    break;

                text = text[1..^1].Trim();
                changed = true;
            }

            if (changed)
                issues.Add(new RepairIssue(RepairIssue.Info, "Surrounding bracket pair removed."));

            return text;
        }

        private static string StripLabel(string text, List<RepairIssue> issues)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                text,
                @"^\s*(?:密文|ciphertext|cipher|encrypted|text\s*ciphertext)\s*[:：]\s*",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success)
            {
                text = text[match.Length..].Trim();
                issues.Add(new RepairIssue(RepairIssue.Info, "Leading label removed."));
            }

            return text;
        }

        private static string NormalizeTransport(string text, List<RepairIssue> issues)
        {
            var hadUrlSafe = text.Contains('-') || text.Contains('_');
            var normalized = TransportNormalizer.Compact(text);

            if (hadUrlSafe)
                issues.Add(new RepairIssue(RepairIssue.Info, "URL-safe Base64 symbols converted to the standard `+`/`/` alphabet."));

            return normalized;
        }

        private static string AddPadding(string text, List<RepairIssue> issues)
        {
            // Drop any stray trailing padding first, then recompute the marks
            // from the real body length. A remainder of 1 can never be valid
            // Base64: it means a body byte was lost, so padding cannot be restored.
            var trimmed = text.TrimEnd('=');
            if (trimmed.Length != text.Length)
                issues.Add(new RepairIssue(RepairIssue.Info, "Stray trailing padding marks were normalized."));

            var remainder = trimmed.Length % 4;
            if (remainder == 1)
            {
                issues.Add(new RepairIssue(RepairIssue.Error,
                    "The Base64 length leaves one leftover character; a decoded byte appears to be missing, so padding cannot be restored."));
                return trimmed;
            }

            var padding = (4 - remainder) % 4;
            if (padding > 0)
            {
                trimmed += new string('=', padding);
                issues.Add(new RepairIssue(RepairIssue.Info, $"Added {padding} Base64 padding mark(s)."));
            }

            return trimmed;
        }

        private static byte[]? DecodePack(string packed, out bool decodable)
        {
            try
            {
                var raw = Convert.FromBase64String(packed);
                decodable = true;
                return raw;
            }
            catch (FormatException)
            {
                decodable = false;
                return null;
            }
        }

        private static string InvalidCharHint(string text)
        {
            var invalid = text
                .Where(c => !TransportNormalizer.IsStandardBase64Char(c))
                .Distinct()
                .Take(6)
                .ToList();
            if (invalid.Count == 0)
                return string.Empty;

            var sample = string.Join(" ", invalid.Select(c => $"U+{(int)c:X4}"));
            return $" Unexpected character(s) outside the Base64 alphabet: {sample}. The repair layer does not delete unknown characters, because dropping them silently could hide real damage.";
        }

        /// <summary>
        /// Peel outer transport encodings up to a small depth limit, the same way
        /// CyberChef Magic recurses over decoders. A decoding that returns the
        /// same text (loop guard) or cannot decode is skipped; the deepest layer
        /// that matches a CryptPouch header is what repair works on.
        /// </summary>
        private static (string Text, List<string> Layers)? TryUnwrap(string source)
        {
            var layers = new List<string>();
            var current = source;

            for (var depth = 0; depth < MaxWrapperDepth; depth++)
            {
                var branch = FindBranch(current);
                if (branch is null)
                    break;

                layers.Add(branch.Value.Scheme);
                current = NormalizeLayer(branch.Value.Text);

                // Commit the peeled layers only once the inner text proves to be a
                // CryptPouch pack. A speculative branch that never reaches a header
                // is rolled back instead of being reported as a removed wrapper.
                if (TextCipher.Detect(current).IsCipher)
                    return (current, layers);
            }

            return null;
        }

        /// <summary>Apply the same structural cleanup to a peeled layer that the
        /// top-level paste receives, so transport noise inside a wrapper does
        /// not hide the inner header.</summary>
        private static string NormalizeLayer(string text) =>
            TransportNormalizer.Compact(TransportNormalizer.StripOuterDelimiters(text));

        private static (string Text, string Scheme)? FindBranch(string source)
        {
            foreach (var encoding in BaseCodec.Detect(source))
            {
                try
                {
                    var inner = BaseCodec.Decode(source, encoding.Scheme);
                    if (string.IsNullOrWhiteSpace(inner) || inner == source)
                        continue;

                    return (inner, encoding.Scheme);
                }
                catch (Exception)
                {
                    // A wrapper that cannot be decoded is not evidence for repair.
                }
            }

            return null;
        }

        private static CipherRepairResult Empty(string source, List<RepairIssue> issues) =>
            new(
                source,
                false,
                false,
                null,
                false,
                0,
                false,
                source.Length,
                source.Length,
                null,
                null,
                null,
                Array.Empty<string>(),
                issues);
    }
}
