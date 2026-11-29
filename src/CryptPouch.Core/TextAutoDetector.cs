namespace CryptPouch.Core
{
    /// <summary>
    /// The kind of text a paste most likely contains. Detection is a UI
    /// convenience: it never decrypts, decodes or transforms anything by itself.
    /// </summary>
    public enum TextContentKind
    {
        Unknown,
        Cipher,
        Encoding,
        Classic,
    }

    public sealed record TextAutoDetection(
        TextContentKind Kind,
        string Method,
        string Label,
        string Key,
        double Confidence,
        string Reason,
        string? Format = null,
        bool Legacy = false,
        string? Payload = null);

    /// <summary>
    /// One ranked answer for "what is this text?". CryptPouch ciphertext wins
    /// outright because it has a self-describing header. If it is not ciphertext,
    /// the existing encoding and classical-cipher heuristics are merged, so the
    /// UI does not have to run two separate detectors and reconcile the results.
    /// </summary>
    public static class TextAutoDetector
    {
        public static IReadOnlyList<TextAutoDetection> Detect(string? text)
        {
            var found = new List<TextAutoDetection>();
            if (string.IsNullOrWhiteSpace(text))
                return found;

            var source = text.Trim();
            if (source.Length > 1_000_000)
                return found; // do not stall the UI on a huge paste

            var cipher = TextCipher.Detect(source);
            if (cipher.IsCipher)
            {
                found.Add(new TextAutoDetection(
                    TextContentKind.Cipher,
                    cipher.Format ?? "",
                    cipher.Format ?? "CryptPouch",
                    "",
                    cipher.Confidence,
                    cipher.Reason,
                    cipher.Format,
                    cipher.Legacy));
                return found;
            }

            // Encoding branches get the structurally cleaned copy; classic
            // ciphers keep the raw paste because Morse spacing is meaningful.
            var clean = NormalizeLayer(source);

            var encodings = BaseCodec.Detect(clean);
            foreach (var encoding in encodings)
            {
                found.Add(new TextAutoDetection(
                    TextContentKind.Encoding,
                    encoding.Scheme,
                    encoding.Label,
                    "",
                    encoding.Confidence,
                    encoding.Reason));
            }

            // Up to two outer encoding layers, as CyberChef Magic recurses over
            // decoders with a depth limit and a loop guard (a decoder that returns
            // the same text stops the branch). The decoded pack is carried as
            // Payload so "open Text encryption" receives the real pack, not a
            // transport wrapper.
            var current = clean;
            var chain = new List<string>();
            TextCipher.CipherDetection? nested = null;

            for (var depth = 0; depth < 2; depth++)
            {
                var candidates = BaseCodec.Detect(current);
                string? deeper = null;
                string? scheme = null;

                foreach (var encoding in candidates)
                {
                    try
                    {
                        var decoded = NormalizeLayer(BaseCodec.Decode(current, encoding.Scheme));
                        if (string.IsNullOrWhiteSpace(decoded) || decoded == current)
                            continue;

                        var detected = TextCipher.Detect(decoded);
                        if (detected.IsCipher)
                        {
                            nested = detected;
                            deeper = decoded;
                            scheme = encoding.Scheme;
                            break;
                        }

                        // Keep digging one more layer when the decoded text still
                        // looks like an encoding wrapper.
                        if (deeper is null)
                        {
                            deeper = decoded;
                            scheme = encoding.Scheme;
                        }
                    }
                    catch (CryptPouchException)
                    {
                        // A candidate that cannot be decoded is not evidence.
                    }
                }

                if (deeper is null)
                    break;

                chain.Add(scheme!);
                current = deeper!;
                if (nested is { IsCipher: true })
                    break;
            }

            if (nested is { IsCipher: true } match)
            {
                var method = chain.FirstOrDefault() ?? "";
                var reason = chain.Count == 1
                    ? $"Decoded as {chain[0]}; found CryptPouch {match.Format} header"
                    : $"Decoded through {string.Join(" → ", chain)}; found CryptPouch {match.Format} header";

                found.Add(new TextAutoDetection(
                    TextContentKind.Cipher,
                    method,
                    match.Format ?? "CryptPouch",
                    "",
                    match.Confidence,
                    reason,
                    match.Format,
                    match.Legacy,
                    current));
            }

            foreach (var classic in ClassicCiphers.Detect(source))
            {
                found.Add(new TextAutoDetection(
                    TextContentKind.Classic,
                    classic.Method,
                    classic.Label,
                    classic.Key,
                    classic.Confidence,
                    classic.Reason));
            }

            return found
                .OrderByDescending(item => item.Confidence)
                .ThenBy(item => item.Kind)
                .ThenBy(item => item.Method, StringComparer.Ordinal)
                .ToList();
        }

        public static TextAutoDetection? Best(string? text) => Detect(text).FirstOrDefault();

        /// <summary>Same structural cleanup for a peeled layer as for the top-level
        /// paste: outer delimiters off, then transport noise compacted away.</summary>
        private static string NormalizeLayer(string text) =>
            TransportNormalizer.Compact(TransportNormalizer.StripOuterDelimiters(text));
    }
}
