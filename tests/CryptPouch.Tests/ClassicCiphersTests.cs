using CryptPouch.Core;
using Xunit;

namespace CryptPouch.Tests
{
    /// <summary>
    /// Vector parity with the Python reference (cp_classic.py) plus round-trip
    /// and rejection behaviour. These ciphers are for puzzles and teaching,
    /// so the vectors are what a user would compare by hand.
    /// </summary>
    public class ClassicCiphersTests
    {
        [Theory]
        [InlineData("caesar", "3", "HELLO, WORLD!", "KHOOR, ZRUOG!")]
        [InlineData("rot13", "", "Attack at dawn", "Nggnpx ng qnja")]
        [InlineData("atbash", "", "Hello", "Svool")]
        [InlineData("affine", "5 8", "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "INSXCHMRWBGLQVAFKPUZEJOTYD")]
        [InlineData("vigenere", "LEMON", "ATTACKATDAWN", "LXFOPVEFRNHR")]
        [InlineData("beaufort", "KEY", "ABC", "KDW")]
        [InlineData("gronsfeld", "31415", "ABCDEFGHIJ", "DCGEJIHLJO")]
        [InlineData("railfence", "3", "WEAREDISCOVEREDFLEEATONCE", "WECRLTEERDSOEEFEAOCAIVDEN")]
        [InlineData("columnar", "CBA", "ABCDEF", "CFBEAD")]
        [InlineData("columnar", "ZEBRAS", "WEAREDISCOVEREDFLEEATONCE", "EVLNACDTESEAROFODEECWIREE")]
        [InlineData("morse", "", "SOS", "... --- ...")]
        public void EncodesKnownVectors(string method, string key, string plain, string expected)
        {
            Assert.Equal(expected, ClassicCiphers.Transform(plain, method, key, decode: false));
        }

        [Theory]
        [InlineData("caesar", "3", "HELLO, WORLD!")]
        [InlineData("rot13", "", "Attack at dawn")]
        [InlineData("atbash", "", "Hello")]
        [InlineData("affine", "5 8", "ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
        [InlineData("vigenere", "LEMON", "ATTACKATDAWN")]
        [InlineData("beaufort", "KEY", "ABC")]
        [InlineData("gronsfeld", "31415", "ABCDEFGHIJ")]
        [InlineData("railfence", "3", "WEAREDISCOVEREDFLEEATONCE")]
        [InlineData("columnar", "CBA", "ABCDEF")]
        [InlineData("columnar", "ZEBRAS", "WEAREDISCOVEREDFLEEATONCE")]
        [InlineData("morse", "", "SOS 123")]
        public void DecodeUndoesEncode(string method, string key, string plain)
        {
            var cipher = ClassicCiphers.Transform(plain, method, key, decode: false);
            Assert.Equal(plain, ClassicCiphers.Transform(cipher, method, key, decode: true));
        }

        [Fact]
        public void NonAsciiPassesThrough()
        {
            const string text = "你好 ABC 世界！";
            var shifted = ClassicCiphers.Transform(text, "caesar", "1", decode: false);
            Assert.Equal("你好 BCD 世界！", shifted);
        }

        [Fact]
        public void SentenceSurvivesDecode()
        {
            const string text = "Attack at dawn, bring 3 lanterns.";
            var cipher = ClassicCiphers.Transform(text, "vigenere", "lemon", decode: false);
            Assert.Equal(text, ClassicCiphers.Transform(cipher, "vigenere", "lemon", decode: true));
        }

        [Theory]
        [InlineData("affine", "13 4")]
        [InlineData("caesar", "abc")]
        [InlineData("vigenere", "123")]
        [InlineData("gronsfeld", "abc")]
        [InlineData("railfence", "1")]
        [InlineData("columnar", "A")]
        [InlineData("morse", "字")]
        public void RejectsBadInput(string method, string key)
        {
            var source = method == "morse" ? "字" : "ABC";
            var ex = Assert.Throws<CryptPouchException>(() =>
                ClassicCiphers.Transform(source, method, key, decode: false));
            Assert.Equal(Codes.BadInput, ex.Code);
        }

        [Fact]
        public void RejectsUnknownMethod()
        {
            var ex = Assert.Throws<CryptPouchException>(() =>
                ClassicCiphers.Transform("ABC", "enigma", "", decode: false));
            Assert.Equal(Codes.BadInput, ex.Code);
        }

        [Fact]
        public void MorseDecodeAcceptsPipeWordSeparator()
        {
            Assert.Equal("SOS SOS", ClassicCiphers.Transform("... --- ... | ... --- ...", "morse", "", decode: true));
        }
    }
}
