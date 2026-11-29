using CryptPouch.Core;
using System.Text;
using Xunit;

namespace CryptPouch.Tests
{
    /// <summary>
    /// The unified detector is only a router. These tests pin the precedence
    /// (real ciphertext wins) and the cases that may be handed to the encoding
    /// page. They do not assert that anything is transformed automatically.
    /// </summary>
    public class TextAutoDetectorTests
    {
        [Fact]
        public void CiphertextWinsOverItsBase64Shape()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var detections = TextAutoDetector.Detect(cipher);

            var only = Assert.Single(detections);
            Assert.Equal(TextContentKind.Cipher, only.Kind);
            Assert.Equal(Formats.XChaCha, only.Format);
            Assert.False(only.Legacy);
            Assert.True(only.Confidence >= 0.95);
        }

        [Fact]
        public void Base64WrappedCipherIsDetectedAsCipher()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var wrapped = Convert.ToBase64String(Encoding.UTF8.GetBytes(cipher));

            var detections = TextAutoDetector.Detect(wrapped);
            var best = detections[0];

            Assert.Equal(TextContentKind.Cipher, best.Kind);
            Assert.Equal(Formats.XChaCha, best.Format);
            Assert.Equal("base64", best.Method);
            Assert.Equal(cipher, best.Payload);
            Assert.Contains(detections, item =>
                item.Kind == TextContentKind.Encoding && item.Method == "base64");
        }

        [Fact]
        public void TwoLayerBase64WrappedCipherIsDetectedAsCipher()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var inner = Convert.ToBase64String(Encoding.UTF8.GetBytes(cipher));
            var outer = Convert.ToBase64String(Encoding.UTF8.GetBytes(inner));

            var detections = TextAutoDetector.Detect(outer);
            var best = detections[0];

            Assert.Equal(TextContentKind.Cipher, best.Kind);
            Assert.Equal(Formats.XChaCha, best.Format);
            Assert.Equal(cipher, best.Payload);
        }

        [Fact]
        public void NestedWrappedCipherKeepsHeaderConfidence()
        {
            var cipher = TextCipher.Encrypt("hello", "pw", TextCipher.AlgXChaCha);
            var wrapped = Convert.ToBase64String(Encoding.UTF8.GetBytes(cipher));

            var best = TextAutoDetector.Detect(wrapped)[0];

            Assert.Equal(TextContentKind.Cipher, best.Kind);
            Assert.True(best.Confidence >= 0.95);
        }

        [Fact]
        public void DetectsBase64WithoutCallingItCiphertext()
        {
            var detections = TextAutoDetector.Detect("SGVsbG8=");

            Assert.Contains(detections, item =>
                item.Kind == TextContentKind.Encoding && item.Method == "base64");
            Assert.DoesNotContain(detections, item => item.Kind == TextContentKind.Cipher);
        }

        [Fact]
        public void DetectsMorseAsClassic()
        {
            var detections = TextAutoDetector.Detect("... --- ...");

            Assert.Contains(detections, item =>
                item.Kind == TextContentKind.Classic && item.Method == "morse");
        }

        [Fact]
        public void SuggestsCaesarButLeavesItUnapplied()
        {
            const string plain = "THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG";
            var cipher = ClassicCiphers.Transform(plain, "caesar", "3");
            var detections = TextAutoDetector.Detect(cipher);

            var caesar = Assert.Single(detections, item =>
                item.Kind == TextContentKind.Classic && item.Method == "caesar");
            Assert.Equal("3", caesar.Key);
            Assert.True(caesar.Confidence < 0.85);
        }

        [Fact]
        public void PlainTextIsNotCiphertext()
        {
            var detections = TextAutoDetector.Detect("hello world");

            Assert.DoesNotContain(detections, item => item.Kind == TextContentKind.Cipher);
        }

        [Fact]
        public void EmptyInputReturnsNothing()
        {
            Assert.Empty(TextAutoDetector.Detect(""));
            Assert.Empty(TextAutoDetector.Detect("   "));
        }
    }
}
