using CryptPouch.Core;
using Xunit;

namespace CryptPouch.Tests
{
    /// <summary>
    /// Detection is a convenience layer, not a security boundary. These tests
    /// pin the cases the UI is allowed to auto-select and the false positives it
    /// must ignore.
    /// </summary>
    public class TextDetectionTests
    {
        [Fact]
        public void DetectsCurrentTextCiphertext()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var detection = TextCipher.Detect(cipher);

            Assert.True(detection.IsCipher);
            Assert.Equal(Formats.XChaCha, detection.Format);
            Assert.False(detection.Legacy);
            Assert.True(detection.Confidence >= 0.95);
        }

        [Fact]
        public void DetectsCiphertextWithTransportNoise()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var urlSafe = cipher.Replace('+', '-').Replace('/', '_');
            var noisy = $" {urlSafe[..30]}\u200B{urlSafe[30..]} ";

            var detection = TextCipher.Detect(noisy);

            Assert.True(detection.IsCipher);
            Assert.Equal(Formats.XChaCha, detection.Format);
        }

        [Fact]
        public void DetectsCiphertextWrappedInQuotes()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);

            Assert.True(TextCipher.Detect($"\"{cipher}\"").IsCipher);
            Assert.True(TextCipher.Detect($"`{cipher}`").IsCipher);
        }

        [Fact]
        public void DetectsCiphertextAfterDataUriPrefix()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);

            var detection = TextCipher.Detect($"data:application/octet-stream;base64,{cipher}");

            Assert.True(detection.IsCipher);
            Assert.Equal(Formats.XChaCha, detection.Format);
        }

        [Fact]
        public void DetectsCiphertextInsidePemArmor()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);

            var armored = $"-----BEGIN CRYPTPOUCH-----\n{cipher}\n-----END CRYPTPOUCH-----";

            var detection = TextCipher.Detect(armored);

            Assert.True(detection.IsCipher);
            Assert.Equal(Formats.XChaCha, detection.Format);
        }

        [Fact]
        public void DoesNotTreatPlainTextAsCiphertext()
        {
            Assert.False(TextCipher.Detect("hello world").IsCipher);
            Assert.False(TextCipher.Detect("").IsCipher);
            Assert.False(TextCipher.Detect("SGVsbG8=").IsCipher);
        }

        [Theory]
        [InlineData("SGVsbG8=", "base64")]
        [InlineData("48656C6C6F", "base16")]
        [InlineData("%E4%BD%A0%E5%A5%BD", "url")]
        [InlineData("&amp;", "html")]
        [InlineData("\\u4F60\\u597D", "unicode")]
        public void DetectsEncoding(string input, string scheme)
        {
            var detections = BaseCodec.Detect(input);
            Assert.Contains(detections, item => item.Scheme == scheme);
        }

        [Fact]
        public void DoesNotDetectPlainHelloAsEncoding()
        {
            Assert.Empty(BaseCodec.Detect("Hello"));
        }

        [Fact]
        public void DetectsMorse()
        {
            var detections = ClassicCiphers.Detect("... --- ...");
            Assert.Contains(detections, item => item.Method == "morse");
        }

        [Fact]
        public void DetectsCaesar()
        {
            const string plain = "THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG";
            var cipher = ClassicCiphers.Transform(plain, "caesar", "3");
            Assert.Contains(ClassicCiphers.Detect(cipher), item => item.Method == "caesar" && item.Key == "3");
        }

        [Fact]
        public void DetectsRot13()
        {
            const string plain = "THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG";
            var cipher = ClassicCiphers.Transform(plain, "rot13", "");
            Assert.Contains(ClassicCiphers.Detect(cipher), item => item.Method == "rot13");
        }

        [Fact]
        public void DoesNotGuessPlainEnglishAsClassicalCipher()
        {
            const string plain = "THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG";
            var detections = ClassicCiphers.Detect(plain);
            Assert.DoesNotContain(detections, item => item.Method == "caesar");
            Assert.DoesNotContain(detections, item => item.Method == "rot13");
            Assert.DoesNotContain(detections, item => item.Method == "atbash");
        }
    }
}
