using System.Security.Cryptography;
using CryptPouch.Core;

namespace CryptPouch.App.Services
{
    public sealed record PasswordReport(int Score, string Label, int EntropyBits, IReadOnlyList<string> Warnings);

    /// <summary>
    /// Strength scoring shaped like the CLI's check: length and character classes
    /// carry the score, and dictionary hits, keyboard runs, repeats, sequences and
    /// birth-year patterns pull it back down.
    /// </summary>
    public static class PasswordService
    {
        private static readonly string[] WeakWords =
        {
            "password", "passw0rd", "123456", "12345678", "123456789", "1234567890", "qwerty", "qwertyuiop",
            "abc123", "111111", "000000", "admin", "administrator", "letmein", "welcome", "monkey", "dragon",
            "iloveyou", "sunshine", "princess", "football", "baseball", "master", "shadow", "superman",
            "trustno1", "whatever", "freedom", "starwars", "computer", "internet", "secret", "changeme",
            "test123", "root", "toor", "guest", "login", "pass", "lovely", "hello123", "aa123456",
            "woaini", "5201314", "1314520", "密码", "mima", "woshishui", "nihao", "qazwsx", "zaq12wsx",
        };

        private static readonly string[] KeyboardRuns =
        {
            "qwertyuiop", "asdfghjkl", "zxcvbnm", "1234567890", "1qaz2wsx", "qazwsx", "zaq1", "xsw2",
        };

        public static PasswordReport Score(string password)
        {
            var warnings = new List<string>();
            if (string.IsNullOrEmpty(password))
                return new PasswordReport(0, "空", 0, new[] { "密码不能为空" });

            var length = password.Length;
            var lower = password.Any(char.IsLower);
            var upper = password.Any(char.IsUpper);
            var digit = password.Any(char.IsDigit);
            var symbol = password.Any(c => !char.IsLetterOrDigit(c));

            var classes = (lower ? 1 : 0) + (upper ? 1 : 0) + (digit ? 1 : 0) + (symbol ? 1 : 0);
            var pool = (lower ? 26 : 0) + (upper ? 26 : 0) + (digit ? 10 : 0) + (symbol ? 33 : 0);
            var entropy = pool > 1 ? (int)Math.Round(length * Math.Log2(pool)) : 0;

            var score = Math.Min(60, length * 3) + classes * 8;
            if (length >= 12) score += 6;
            if (length >= 16) score += 8;
            if (classes == 1) score -= 10;

            if (!lower && !upper) warnings.Add("没有字母");
            if (!digit) warnings.Add("没有数字");
            if (!symbol) warnings.Add("没有符号");

            var flat = password.ToLowerInvariant();

            foreach (var word in WeakWords)
            {
                if (flat.Contains(word, StringComparison.Ordinal))
                {
                    score -= 25;
                    warnings.Add($"包含常见弱口令「{word}」");
                    break;
                }
            }

            foreach (var run in KeyboardRuns)
            {
                if (flat.Contains(run, StringComparison.Ordinal))
                {
                    score -= 15;
                    warnings.Add("包含键盘连排字符");
                    break;
                }
            }

            if (HasRepeatRun(flat, 3))
            {
                score -= 10;
                warnings.Add("有连续重复字符");
            }

            if (HasSequenceRun(flat, 3))
            {
                score -= 10;
                warnings.Add("有连续递增/递减序列");
            }

            for (var year = 1940; year <= 2035; year++)
            {
                if (flat.Contains(year.ToString(), StringComparison.Ordinal))
                {
                    score -= 12;
                    warnings.Add("包含年份");
                    break;
                }
            }

            if (length < 8)
                warnings.Add("长度不足 8 位");
            else if (length < 12)
                warnings.Add("建议至少 12 位");

            score = Math.Clamp(score, 0, 100);
            var label = score switch
            {
                < 25 => "极弱",
                < 45 => "弱",
                < 65 => "一般",
                < 85 => "强",
                _ => "很强",
            };
            return new PasswordReport(score, label, entropy, warnings);
        }

        public static string Generate(int length = 20, bool symbols = true, bool digits = true, bool ambiguous = true)
        {
            if (length < 6 || length > 128)
                throw new CryptPouchException(Codes.BadInput, "Password length must be 6 to 128");

            var lower = "abcdefghijkmnopqrstuvwxyz";
            var upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
            var numbers = digits ? "23456789" : string.Empty;
            var marks = symbols ? "!@#$%^&*()-_=+[]{}:,.?" : string.Empty;
            if (!ambiguous)
            {
                // Drop the pairs people misread from each other: 0/O, 1/l/I.
                lower = lower.Replace("l", string.Empty);
                upper = upper.Replace("I", string.Empty);
                numbers = numbers.Replace("0", string.Empty);
            }

            var buckets = new[] { lower, upper, numbers, marks }.Where(b => b.Length > 0).ToArray();
            var all = string.Concat(buckets);
            var builder = new System.Text.StringBuilder(length);

            foreach (var bucket in buckets)
                builder.Append(bucket[RandomNumberGenerator.GetInt32(bucket.Length)]);

            while (builder.Length < length)
                builder.Append(all[RandomNumberGenerator.GetInt32(all.Length)]);

            // Shuffle so the guaranteed-character positions are not predictable.
            var chars = builder.ToString().ToCharArray();
            for (var i = chars.Length - 1; i > 0; i--)
            {
                var j = RandomNumberGenerator.GetInt32(i + 1);
                (chars[i], chars[j]) = (chars[j], chars[i]);
            }
            return new string(chars);
        }

        private static bool HasRepeatRun(string value, int run)
        {
            var streak = 1;
            for (var i = 1; i < value.Length; i++)
            {
                streak = value[i] == value[i - 1] ? streak + 1 : 1;
                if (streak >= run)
                    return true;
            }
            return false;
        }

        private static bool HasSequenceRun(string value, int run)
        {
            if (value.Length < run)
                return false;
            var ascending = 1;
            var descending = 1;
            for (var i = 1; i < value.Length; i++)
            {
                var delta = value[i] - value[i - 1];
                ascending = delta == 1 ? ascending + 1 : 1;
                descending = delta == -1 ? descending + 1 : 1;
                if (ascending >= run || descending >= run)
                    return true;
            }
            return false;
        }
    }
}
