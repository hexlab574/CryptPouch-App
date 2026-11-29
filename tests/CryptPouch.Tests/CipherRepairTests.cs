using System.Linq;
using System.Text;
using CryptPouch.Core;
using Xunit;

namespace CryptPouch.Tests
{
    public class CipherRepairTests
    {
        [Fact]
        public void CleanCiphertextIsLeftUnchanged()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);

            var result = CipherRepair.Repair(cipher);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.False(result.Changed);
            Assert.Equal(cipher, result.Normalized);
            Assert.Equal(Formats.XChaCha, result.Format);
        }

        [Fact]
        public void RemovesWhitespaceLabelQuotesAndFullwidthCharacters()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var fullwidth = string.Concat(cipher.Select(c => c is >= '!' and <= '~' ? (char)(c + 0xFEE0) : c));
            var polluted = $"  密文：  \"{fullwidth[..40]}\n{fullwidth[40..]}\"  ";

            var result = CipherRepair.Repair(polluted);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.True(result.Changed);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void RemovesMarkdownFenceAndEnglishLabel()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var polluted = $"ciphertext: ```\n{cipher}\n```";

            var result = CipherRepair.Repair(polluted);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void AddsMissingBase64Padding()
        {
            var result = CipherRepair.Repair("SGVsbG8");

            Assert.True(result.Base64Decodable);
            Assert.Equal("SGVsbG8=", result.Normalized);
            Assert.Contains(result.Issues, issue => issue.Message.Contains("padding"));
        }

        [Fact]
        public void ConvertsUrlSafeBase64Alphabet()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var urlSafe = cipher.Replace('+', '-').Replace('/', '_');

            var result = CipherRepair.Repair(urlSafe);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void RemovesOneOuterBase64Wrapper()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var wrapped = Convert.ToBase64String(Encoding.UTF8.GetBytes(cipher));

            var result = CipherRepair.Repair(wrapped);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal("base64", result.Wrapper);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void RemovesOneOuterUrlEncodingWrapper()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var wrapped = cipher
                .Replace("+", "%2B")
                .Replace("/", "%2F")
                .Replace("=", "%3D");

            var result = CipherRepair.Repair(wrapped);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal("url", result.Wrapper);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void ReportsInvalidBase64InsteadOfGuessing()
        {
            var result = CipherRepair.Repair("!!! not base64 !!!");

            Assert.False(result.Base64Decodable);
            Assert.False(result.LooksCipher);
            Assert.Contains(result.Issues, issue => issue.Severity == RepairIssue.Error);
        }

        [Fact]
        public void PlainTextIsNotMarkedAsCiphertext()
        {
            var result = CipherRepair.Repair("hello world");

            Assert.False(result.LooksCipher);
            Assert.DoesNotContain(result.Issues, issue => issue.Severity == RepairIssue.Error);
        }

        [Fact]
        public void FormatCheckStatesThatIntegrityNeedsDecryption()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);

            var result = CipherRepair.Repair(cipher);

            Assert.True(result.RepairReady);
            Assert.Contains(result.Issues, issue =>
                issue.Severity == RepairIssue.Info && issue.Message.Contains("Only decryption can confirm"));
        }

        [Fact]
        public void TruncatedButDecodablePackIsNotReportedAsRepairError()        {
            var cipher = TextCipher.Encrypt(new string('a', 24), "pw", TextCipher.AlgXChaCha);
            var truncated = cipher[..(cipher.Length - 16)];

            var result = CipherRepair.Repair(truncated);

            // The pack lost real bytes, but it still decodes and stays above the minimum
            // size, so the format layer cannot tell it apart from a healthy pack. The
            // tool must say so instead of claiming the ciphertext is intact.
            Assert.True(result.LooksCipher, $"len {cipher.Length}->{truncated.Length}, pack={result.PackBytes}, min={result.MinBytes}, fmt={result.Format}, issues={string.Join(" | ", result.Issues.Select(i => i.Severity + ":" + i.Message))}");
            Assert.DoesNotContain(result.Issues, issue => issue.Severity == RepairIssue.Error);
            Assert.Contains(result.Issues, issue =>
                issue.Severity == RepairIssue.Info && issue.Message.Contains("Only decryption can confirm"));
        }

        [Fact]
        public void RemovesBalancedBracketPairs()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var polluted = $"【({cipher})】";

            var result = CipherRepair.Repair(polluted);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void RemovesTwoOuterEncodingLayers()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var inner = Convert.ToBase64String(Encoding.UTF8.GetBytes(cipher));
            var outer = Convert.ToBase64String(Encoding.UTF8.GetBytes(inner));

            var result = CipherRepair.Repair(outer);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
            Assert.Equal(2, result.WrapperLayers.Count);
        }

        [Fact]
        public void PlainBase64TextDoesNotClaimARemovedWrapper()
        {
            var result = CipherRepair.Repair("SGVsbG8=");

            Assert.Null(result.Wrapper);
            Assert.Empty(result.WrapperLayers);
            Assert.DoesNotContain(result.Issues, issue => issue.Message.Contains("wrapper"));
        }

        [Fact]
        public void InvalidBase64CharactersAreNamedInsteadOfDeleted()
        {
            var result = CipherRepair.Repair("SGVsbG8#!");

            Assert.False(result.Base64Decodable);
            Assert.Contains(result.Issues, issue =>
                issue.Severity == RepairIssue.Error &&
                issue.Message.Contains("outside the Base64 alphabet"));
        }

        [Fact]
        public void StripsDataUriPrefix()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var polluted = $"data:application/octet-stream;base64,{cipher}";

            var result = CipherRepair.Repair(polluted);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
            Assert.Contains(result.Issues, issue => issue.Message.Contains("Data-URI"));
        }

        [Fact]
        public void StripsPemArmorLines()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var polluted = $"-----BEGIN CRYPTPOUCH-----\n{cipher}\n-----END CRYPTPOUCH-----";

            var result = CipherRepair.Repair(polluted);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
            Assert.Contains(result.Issues, issue => issue.Message.Contains("armor"));
        }

        [Fact]
        public void ExtraTrailingPaddingIsNormalized()
        {
            // "SGVsbG8=" decodes to Hello; one stray extra '=' must be trimmed and
            // the correct padding recomputed, not passed on to the decoder.
            var result = CipherRepair.Repair("SGVsbG8==");

            Assert.True(result.Base64Decodable);
            Assert.Equal("SGVsbG8=", result.Normalized);
        }

        [Fact]
        public void Base64WithOneLeftoverCharacterReportsError()
        {
            // Length % 4 == 1 can never be valid Base64: a body byte is missing.
            // Padding cannot be guessed back, so this stays an Error for review.
            var result = CipherRepair.Repair("SGVsb");

            Assert.False(result.Base64Decodable);
            Assert.False(result.RepairReady);
            Assert.Contains(result.Issues, issue =>
                issue.Severity == RepairIssue.Error && issue.Message.Contains("leftover"));
        }

        [Fact]
        public void AddsMissingPaddingToARealCipher()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var noPadding = cipher.TrimEnd('=');

            var result = CipherRepair.Repair(noPadding);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
        }

        [Fact]
        public void DirectionalFormatMarksAreRemoved()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var polluted = string.Concat(cipher.Select((c, i) =>
                i == 30 ? "\u200E\u202C" + c : c.ToString()));

            var result = CipherRepair.Repair(polluted);

            Assert.True(result.LooksCipher);
            Assert.True(result.RepairReady);
            Assert.Equal(cipher, result.Normalized);
        }
    }
}
