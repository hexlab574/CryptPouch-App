namespace CryptPouch.Core
{
    /// <summary>
    /// Classical ciphers: Caesar, ROT13, Atbash, Affine, Vigenere, Beaufort,
    /// Gronsfeld, rail fence, columnar transposition and Morse.
    ///
    /// NOT encryption. Letter substitution gives zero confidentiality. These are
    /// for puzzles, CTF work and teaching, and they never produce a volume.
    /// Only ASCII letters (plus digits/punctuation for Morse) are transformed;
    /// CJK text, spaces and punctuation pass through unchanged so a mixed
    /// sentence is not mangled.
    /// </summary>
    public static class ClassicCiphers
    {
        public static readonly string[] Methods =
        {
            "caesar", "rot13", "atbash", "affine", "vigenere",
            "beaufort", "gronsfeld", "railfence", "columnar", "morse",
        };

        public sealed record ClassicDetection(string Method, string Key, string Label, double Confidence, string Reason);

        /// <summary>
        /// Suggestions for the UI. Morse has a real syntax and is safe to
        /// identify. Caesar/ROT13/Atbash are only guessed from English letter
        /// frequencies, so they are marked low-confidence and never applied
        /// without the user pressing the transform button. Keyed ciphers
        /// (Vigenere, Beaufort, Gronsfeld, rail fence, columnar, affine) cannot
        /// be identified without the key and are deliberately not guessed.
        /// </summary>
        public static IReadOnlyList<ClassicDetection> Detect(string? text)
        {
            var found = new List<ClassicDetection>();
            if (string.IsNullOrWhiteSpace(text))
                return found;

            var source = text.Trim();
            if (source.Length > 1_000_000)
                return found;

            if (LooksLikeMorse(source))
            {
                try
                {
                    var decoded = MorseDecode(source);
                    if (!string.IsNullOrWhiteSpace(decoded))
                        found.Add(new("morse", "", "Morse", 0.95, "only dots, dashes and separators"));
                }
                catch (CryptPouchException)
                {
                }
            }

            var letters = source.Count(IsLetter);
            if (letters < 24)
                return found;

            var original = EnglishScore(source);
            if (double.IsInfinity(original))
                return found;

            var bestShift = 0;
            var bestScore = double.MaxValue;
            for (var shift = 1; shift < 26; shift++)
            {
                var score = EnglishScore(Shift(source, shift));
                if (score < bestScore)
                {
                    bestScore = score;
                    bestShift = shift;
                }
            }

            if (bestShift != 0 && bestScore < original - 1.0 && bestScore < 4.5)
            {
                var confidence = Math.Clamp(0.35 + (original - bestScore) * 0.18, 0.35, 0.75);
                if (bestShift == 13)
                    found.Add(new("rot13", "", "ROT13", confidence, "English word/frequency score improves at shift 13"));
                else
                {
                    // bestShift decrypts the text; the key the user must supply
                    // for the encode direction is its inverse.
                    var encryptionShift = (26 - bestShift) % 26;
                    found.Add(new("caesar", encryptionShift.ToString(), $"Caesar (shift {encryptionShift})", confidence,
                        "English word/frequency score improves after a letter shift"));
                }
            }

            var atbash = Atbash(source);
            var atbashScore = EnglishScore(atbash);
            if (atbashScore < original - 1.3 && atbashScore < 3.5)
            {
                found.Add(new("atbash", "", "Atbash", 0.55, "letter reversal improves the English word/frequency score"));
            }

            return found
                .OrderByDescending(item => item.Confidence)
                .ThenBy(item => item.Method, StringComparer.Ordinal)
                .ToList();
        }

        private static bool LooksLikeMorse(string text)
        {
            var dot = false;
            var dash = false;
            foreach (var ch in text)
            {
                switch (ch)
                {
                    case '.':
                        dot = true;
                        break;
                    case '-':
                        dash = true;
                        break;
                    case '/' or '|' or ' ' or '\t' or '\r' or '\n':
                        break;
                    default:
                        return false;
                }
            }
            return dot && dash;
        }

        private static readonly double[] EnglishFrequencies =
        {
            0.08167, 0.01492, 0.02782, 0.04253, 0.12702, 0.02228, 0.02015,
            0.06094, 0.06966, 0.00153, 0.00772, 0.04025, 0.02406, 0.06749,
            0.07507, 0.01929, 0.00095, 0.05987, 0.06327, 0.09056, 0.02758,
            0.00978, 0.02360, 0.00150, 0.01974, 0.00074,
        };

        private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
        {
            "the", "and", "of", "to", "in", "is", "that", "for", "it", "with",
            "as", "was", "on", "are", "you", "this", "be", "or", "from", "at",
            "not", "by", "we", "can", "but", "have", "has", "had", "he", "she",
            "they", "his", "her", "their", "our", "your", "my", "me", "him",
            "them", "who", "what", "when", "where", "why", "how", "all", "any",
            "some", "more", "most", "very", "no", "so", "do", "does", "did",
            "will", "would", "should", "could", "may", "might", "must", "about",
            "after", "before", "over", "under", "into", "out", "up", "down",
            "than", "then", "there", "here", "one", "two", "three",
        };

        private static double EnglishScore(string text)
        {
            var counts = new int[26];
            var total = 0;
            foreach (var ch in text)
            {
                if (!IsLetter(ch))
                    continue;
                counts[LetterIndex(ch)]++;
                total++;
            }

            if (total < 24)
                return double.MaxValue;

            var chi = 0.0;
            for (var i = 0; i < 26; i++)
            {
                var expected = total * EnglishFrequencies[i];
                var delta = counts[i] - expected;
                chi += delta * delta / expected;
            }

            var commonChars = 0;
            var word = new System.Text.StringBuilder();
            foreach (var ch in text.ToLowerInvariant())
            {
                if (IsLetter(ch))
                {
                    word.Append(ch);
                    continue;
                }
                commonChars += CommonWordLength(word);
                word.Clear();
            }
            commonChars += CommonWordLength(word);

            // A chi-square fit alone cannot separate a short Caesar text from
            // ordinary English. Common-word hits give the correct decryption a
            // decisive edge without making the detector claim certainty.
            return chi / total - commonChars * 0.12;
        }

        private static int CommonWordLength(System.Text.StringBuilder word)
        {
            if (word.Length < 2)
                return 0;
            var value = word.ToString();
            return CommonWords.Contains(value) ? value.Length : 0;
        }

        public static string Transform(string text, string method, string key, bool decode = false)
        {
            text ??= "";
            var name = Normalize(method);
            key ??= "";

            return name switch
            {
                "caesar" => Shift(text, decode ? -ParseInt(key, "Caesar") : ParseInt(key, "Caesar")),
                "rot13" => Shift(text, 13),
                "atbash" => Atbash(text),
                "affine" => decode ? AffineDecode(text, key) : AffineEncode(text, key),
                "vigenere" => Poly(text, KeyShifts(key, "Vigenere"), decode ? "sub" : "add"),
                "beaufort" => Poly(text, KeyShifts(key, "Beaufort"), "beaufort"),
                "gronsfeld" => Poly(text, DigitShifts(key), decode ? "sub" : "add"),
                "railfence" => decode ? RailDecode(text, key) : RailEncode(text, key),
                "columnar" => decode ? ColumnDecode(text, key) : ColumnEncode(text, key),
                "morse" => decode ? MorseDecode(text) : MorseEncode(text),
                _ => throw new CryptPouchException(Codes.BadInput,
                    $"Unknown method: {method}; available: {string.Join(", ", Methods)}"),
            };
        }

        private static string Normalize(string method)
            => (method ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");

        // ------------------------------------------------------------ caesar

        private static bool IsUpper(char ch) => ch >= 'A' && ch <= 'Z';
        private static bool IsLower(char ch) => ch >= 'a' && ch <= 'z';
        private static bool IsLetter(char ch) => IsUpper(ch) || IsLower(ch);

        private static int LetterIndex(char ch) => IsUpper(ch) ? ch - 'A' : ch - 'a';

        private static char LetterFrom(int index, bool upper)
        {
            var value = ((index % 26) + 26) % 26;
            return (char)(value + (upper ? 'A' : 'a'));
        }

        private static int ParseInt(string key, string name)
        {
            var trimmed = key.Trim();
            if (trimmed.Length == 0)
                throw new CryptPouchException(Codes.BadInput, $"{name} needs a numeric key");
            try
            {
                return int.Parse(trimmed, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                throw new CryptPouchException(Codes.BadInput,
                    $"{name} key must be a whole number, got '{key}'");
            }
            catch (OverflowException)
            {
                throw new CryptPouchException(Codes.BadInput,
                    $"{name} key is too large, got '{key}'");
            }
        }

        private static string Shift(string text, int shift)
        {
            var step = ((shift % 26) + 26) % 26;
            var chars = new char[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                chars[i] = IsLetter(ch) ? LetterFrom(LetterIndex(ch) + step, IsUpper(ch)) : ch;
            }
            return new string(chars);
        }

        // ------------------------------------------------------------ atbash

        private static string Atbash(string text)
        {
            var chars = new char[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                chars[i] = IsLetter(ch) ? LetterFrom(25 - LetterIndex(ch), IsUpper(ch)) : ch;
            }
            return new string(chars);
        }

        // ------------------------------------------------------------ affine

        private static (int A, int B) AffineParams(string key)
        {
            var parts = key.Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                throw new CryptPouchException(Codes.BadInput,
                    "Affine key must be two numbers 'a b', e.g. '5 8'");
            int a, b;
            try
            {
                a = ((int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) % 26) + 26) % 26;
                b = ((int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) % 26) + 26) % 26;
            }
            catch (FormatException)
            {
                throw new CryptPouchException(Codes.BadInput,
                    $"Affine key must be two whole numbers, got '{key}'");
            }
            if (Gcd(a, 26) != 1)
                throw new CryptPouchException(Codes.BadInput,
                    $"Affine multiplier {a} is not coprime with 26; use 1,3,5,7,9,11,15,17,19,21,23 or 25");
            return (a, b);
        }

        private static int Gcd(int a, int b)
        {
            a = Math.Abs(a);
            b = Math.Abs(b);
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }
            return a;
        }

        private static int InverseMod26(int a)
        {
            for (var i = 1; i < 26; i++)
                if ((a * i) % 26 == 1)
                    return i;
            throw new CryptPouchException(Codes.BadInput, $"{a} has no inverse modulo 26");
        }

        private static string AffineEncode(string text, string key)
        {
            var (a, b) = AffineParams(key);
            var chars = new char[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                chars[i] = IsLetter(ch)
                    ? LetterFrom(a * LetterIndex(ch) + b, IsUpper(ch))
                    : ch;
            }
            return new string(chars);
        }

        private static string AffineDecode(string text, string key)
        {
            var (a, b) = AffineParams(key);
            var inverse = InverseMod26(a);
            var chars = new char[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                chars[i] = IsLetter(ch)
                    ? LetterFrom(inverse * (LetterIndex(ch) - b), IsUpper(ch))
                    : ch;
            }
            return new string(chars);
        }

        // ------------------------------------------------- polyalphabetic family

        private static List<int> KeyShifts(string key, string name)
        {
            var letters = new List<int>();
            foreach (var ch in key)
                if (IsLetter(ch))
                    letters.Add(LetterIndex(ch));
            if (letters.Count == 0)
                throw new CryptPouchException(Codes.BadInput,
                    $"{name} needs a key containing at least one A-Z letter");
            return letters;
        }

        private static List<int> DigitShifts(string key)
        {
            var digits = new List<int>();
            foreach (var ch in key)
                if (ch >= '0' && ch <= '9')
                    digits.Add(ch - '0');
            if (digits.Count == 0)
                throw new CryptPouchException(Codes.BadInput,
                    "Gronsfeld needs a key of digits 0-9, e.g. '31415'");
            return digits;
        }

        private static string Poly(string text, List<int> shifts, string mode)
        {
            var chars = new char[text.Length];
            var index = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (!IsLetter(ch))
                {
                    chars[i] = ch;
                    continue;
                }

                var step = shifts[index % shifts.Count];
                var baseValue = LetterIndex(ch);
                var value = mode switch
                {
                    "add" => baseValue + step,
                    "sub" => baseValue - step,
                    _ => step - baseValue,
                };
                chars[i] = LetterFrom(value, IsUpper(ch));
                index++;
            }
            return new string(chars);
        }

        // ------------------------------------------------- transposition family

        private static int[] RailPattern(int length, int rails)
        {
            var cycle = 2 * (rails - 1);
            var pattern = new int[length];
            for (var i = 0; i < length; i++)
            {
                var rail = i % cycle;
                if (rail >= rails)
                    rail = cycle - rail;
                pattern[i] = rail;
            }
            return pattern;
        }

        private static int RailCount(string key)
        {
            var rails = ParseInt(key, "Rail fence");
            if (rails < 2)
                throw new CryptPouchException(Codes.BadInput, "Rail fence needs at least 2 rails");
            if (rails > 2000)
                throw new CryptPouchException(Codes.BadInput, "Rail fence key is unrealistically large");
            return rails;
        }

        private static string RailEncode(string text, string key)
        {
            var rails = RailCount(key);
            var pattern = RailPattern(text.Length, rails);
            var buckets = new System.Text.StringBuilder[rails];
            for (var i = 0; i < rails; i++)
                buckets[i] = new System.Text.StringBuilder();

            for (var i = 0; i < text.Length; i++)
                buckets[pattern[i]].Append(text[i]);

            var output = new System.Text.StringBuilder(text.Length);
            foreach (var bucket in buckets)
                output.Append(bucket);
            return output.ToString();
        }

        private static string RailDecode(string text, string key)
        {
            var rails = RailCount(key);
            var pattern = RailPattern(text.Length, rails);
            var counts = new int[rails];
            foreach (var rail in pattern)
                counts[rail]++;

            var buckets = new List<char>[rails];
            var cursor = 0;
            for (var i = 0; i < rails; i++)
            {
                buckets[i] = text.Substring(cursor, counts[i]).ToList();
                cursor += counts[i];
            }

            var pointers = new int[rails];
            var chars = new char[text.Length];
            for (var i = 0; i < text.Length; i++)
            {
                var rail = pattern[i];
                chars[i] = buckets[rail][pointers[rail]++];
            }
            return new string(chars);
        }

        private static int[] ColumnOrder(string key)
        {
            var letters = new List<char>();
            foreach (var ch in key)
                if (IsLetter(ch))
                    letters.Add(char.ToUpperInvariant(ch));
            if (letters.Count < 2)
                throw new CryptPouchException(Codes.BadInput,
                    "Columnar transposition needs a key of at least 2 letters");

            var indices = Enumerable.Range(0, letters.Count).ToArray();
            Array.Sort(indices, (left, right) =>
            {
                if (letters[left] != letters[right])
                    return letters[left] < letters[right] ? -1 : 1;
                return left - right;
            });
            return indices;
        }

        private static string ColumnEncode(string text, string key)
        {
            var order = ColumnOrder(key);
            var width = order.Length;
            var rows = (text.Length + width - 1) / width;
            var output = new System.Text.StringBuilder(text.Length);
            foreach (var column in order)
                for (var row = 0; row < rows; row++)
                {
                    var index = row * width + column;
                    if (index < text.Length)
                        output.Append(text[index]);
                }
            return output.ToString();
        }

        private static string ColumnDecode(string text, string key)
        {
            var order = ColumnOrder(key);
            var width = order.Length;
            var rows = (text.Length + width - 1) / width;

            var lengths = new int[width];
            for (var column = 0; column < width; column++)
                for (var row = 0; row < rows; row++)
                    if (row * width + column < text.Length)
                        lengths[column]++;

            var segments = new List<char>[width];
            var cursor = 0;
            foreach (var column in order)
            {
                segments[column] = text.Substring(cursor, lengths[column]).ToList();
                cursor += lengths[column];
            }

            var pointers = new int[width];
            var chars = new char[text.Length];
            for (var index = 0; index < text.Length; index++)
            {
                var column = index % width;
                chars[index] = segments[column][pointers[column]++];
            }
            return new string(chars);
        }

        // ------------------------------------------------------------ morse

        private static readonly Dictionary<char, string> MorseTable = new()
        {
            ['A'] = ".-", ['B'] = "-...", ['C'] = "-.-.", ['D'] = "-..", ['E'] = ".",
            ['F'] = "..-.", ['G'] = "--.", ['H'] = "....", ['I'] = "..", ['J'] = ".---",
            ['K'] = "-.-", ['L'] = ".-..", ['M'] = "--", ['N'] = "-.", ['O'] = "---",
            ['P'] = ".--.", ['Q'] = "--.-", ['R'] = ".-.", ['S'] = "...", ['T'] = "-",
            ['U'] = "..-", ['V'] = "...-", ['W'] = ".--", ['X'] = "-..-", ['Y'] = "-.--",
            ['Z'] = "--..",
            ['0'] = "-----", ['1'] = ".----", ['2'] = "..---", ['3'] = "...--", ['4'] = "....-",
            ['5'] = ".....", ['6'] = "-....", ['7'] = "--...", ['8'] = "---..", ['9'] = "----.",
            ['.'] = ".-.-.-", [','] = "--..--", ['?'] = "..--..", ['\''] = ".----.",
            ['!'] = "-.-.--", ['-'] = "-....-", ['/'] = "-..-.", ['('] = "-.--.",
            [')'] = "-.--.-", ['@'] = ".--.-.", [':'] = "---...", [';'] = "-.-.-.",
            ['='] = "-...-", ['+'] = ".-.-.", ['_'] = "..--.-",
        };

        private static readonly Dictionary<string, char> MorseReverse =
            MorseTable.ToDictionary(pair => pair.Value, pair => pair.Key);

        private static string MorseEncode(string text)
        {
            var words = new List<string>();
            foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var symbols = new List<string>(word.Length);
                foreach (var ch in word)
                {
                    var upper = char.ToUpperInvariant(ch);
                    var code = MorseTable.TryGetValue(upper, out var found) ? found : null;
                    if (code is null)
                        throw new CryptPouchException(Codes.BadInput,
                            $"Morse cannot represent '{ch}'; use A-Z, 0-9 and basic punctuation");
                    symbols.Add(code);
                }
                words.Add(string.Join(' ', symbols));
            }
            return string.Join(" / ", words);
        }

        private static string MorseDecode(string text)
        {
            var words = new List<string>();
            var normalized = text.Replace('|', '/');
            foreach (var word in normalized.Split('/'))
            {
                var symbols = new List<char>();
                foreach (var token in word.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!MorseReverse.TryGetValue(token, out var symbol))
                        throw new CryptPouchException(Codes.BadInput,
                            $"Unknown Morse token '{token}'");
                    symbols.Add(symbol);
                }
                if (symbols.Count > 0)
                    words.Add(new string(symbols.ToArray()));
            }
            return string.Join(' ', words);
        }
    }
}
