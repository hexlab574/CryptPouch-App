using CryptPouch.Core;
using Xunit;

namespace CryptPouch.Tests
{
    /// <summary>
    /// Pure base encodings. The point of these tests is that the output matches
    /// a standard external tool (RFC 4648 vectors) and that the decoder is
    /// forgiving in exactly the ways users need it to be.
    /// </summary>
    public class BaseCodecTests
    {
        [Theory]
        [InlineData("base64", "SGVsbG8=")]
        [InlineData("base64url", "SGVsbG8")]
        [InlineData("base32", "JBSWY3DP")]
        [InlineData("base32hex", "91IMOR3F")]
        [InlineData("base32crockford", "91JPRV3F")]
        [InlineData("base16", "48656C6C6F")]
        [InlineData("base58", "9Ajdvzr")]
        [InlineData("base62", "5TP3P3v")]
        [InlineData("ascii85", "87cURDZ")]
        [InlineData("url", "Hello")]
        [InlineData("html", "Hello")]
        [InlineData("unicode", "Hello")]
        public void EncodesRfcVectors(string scheme, string expected)
        {
            Assert.Equal(expected, BaseCodec.Encode("Hello", scheme));
        }

        [Theory]
        [InlineData("base64")]
        [InlineData("base64url")]
        [InlineData("base32")]
        [InlineData("base32hex")]
        [InlineData("base32crockford")]
        [InlineData("base16")]
        [InlineData("base58")]
        [InlineData("base62")]
        [InlineData("ascii85")]
        [InlineData("url")]
        [InlineData("html")]
        [InlineData("unicode")]
        public void RoundTripsUnicode(string scheme)
        {
            const string text = "你好，世界 🌍 hello\nline\t2 & <tag>";
            Assert.Equal(text, BaseCodec.Decode(BaseCodec.Encode(text, scheme), scheme));
        }

        [Fact]
        public void UrlEncodesSpacesAndUnicode()
        {
            Assert.Equal("%E4%BD%A0%E5%A5%BD%20hello", BaseCodec.Encode("你好 hello", "url"));
            Assert.Equal("你好 hello", BaseCodec.Decode("%E4%BD%A0%E5%A5%BD%20hello", "url"));
        }

        [Fact]
        public void UrlRejectsBrokenPercentEscape()
        {
            var ex = Assert.Throws<CryptPouchException>(() => BaseCodec.Decode("100%", "url"));
            Assert.Equal(Codes.BadInput, ex.Code);
        }

        [Fact]
        public void Base64AcceptsWhitespaceAndMissingPadding()
        {
            Assert.Equal("Hello", BaseCodec.Decode(" SGVs\nbG8 ", "base64"));
            Assert.Equal("Hello", BaseCodec.Decode("SGVsbG8", "base64"));
        }

        [Fact]
        public void Base64UrlAcceptsStandardAlphabet()
        {
            Assert.Equal("Hello", BaseCodec.Decode("SGVsbG8=", "base64url"));
        }

        [Fact]
        public void Base32IsCaseInsensitive()
        {
            Assert.Equal("Hello", BaseCodec.Decode("jbswy3dp", "base32"));
        }

        [Fact]
        public void HexAliasWorks()
        {
            Assert.Equal("Hello", BaseCodec.Decode("48656c6c6f", "hex"));
        }

        [Theory]
        [InlineData("base64", "not base64!")]
        [InlineData("base32", "JBSWY3D1")]
        [InlineData("base16", "ABC")]
        [InlineData("base16", "ZZ")]
        public void RejectsMalformedInput(string scheme, string text)
        {
            var ex = Assert.Throws<CryptPouchException>(() => BaseCodec.Decode(text, scheme));
            Assert.Equal(Codes.BadInput, ex.Code);
        }

        [Fact]
        public void RejectsBinaryThatIsNotUtf8()
        {
            var ex = Assert.Throws<CryptPouchException>(() => BaseCodec.Decode("FF", "base16"));
            Assert.Equal(Codes.BadInput, ex.Code);
        }

        [Fact]
        public void EmptyStringRoundTrips()
        {
            Assert.Equal("", BaseCodec.Decode(BaseCodec.Encode("", "base64"), "base64"));
        }

        [Fact]
        public void CrockfordReadsConfusableCharactersAndHyphens()
        {
            Assert.Equal("Hello", BaseCodec.Decode("9I-JP-RV-3F", "crockford"));
            Assert.Equal("Hello", BaseCodec.Decode("91JPRV3F", "base32-crockford"));
        }

        [Fact]
        public void Base62PreservesLeadingZeroBytes()
        {
            Assert.Equal("\0\0", BaseCodec.Decode("00", "base62"));
            Assert.Equal("00", BaseCodec.Encode("\0\0", "base62"));
        }

        [Fact]
        public void Base62RejectsCharactersOutsideItsAlphabet()
        {
            var ex = Assert.Throws<CryptPouchException>(() => BaseCodec.Decode("abc-", "base62"));
            Assert.Equal(Codes.BadInput, ex.Code);
        }

        [Fact]
        public void HtmlEscapesMarkupAndNonAscii()
        {
            Assert.Equal("&lt;Hi &amp; &#x4E16;&#x754C;&gt;", BaseCodec.Encode("<Hi & 世界>", "html"));
            Assert.Equal("<Hi & 世界>", BaseCodec.Decode("&lt;Hi &amp; &#x4E16;&#x754C;&gt;", "html"));
        }

        [Fact]
        public void UnicodeEscapesBmpAndAstralPlanes()
        {
            Assert.Equal(@"Hi \u4E16\u754C \U0001F30D", BaseCodec.Encode("Hi 世界 🌍", "unicode"));
            Assert.Equal("Hi 世界 🌍", BaseCodec.Decode(@"Hi \u4E16\u754C \U0001F30D", "unicode"));
            Assert.Equal("🌍", BaseCodec.Decode(@"\uD83C\uDF0D", "unicode"));
        }

        [Fact]
        public void UnicodeEscapeKeepsLiteralBackslashesAndRejectsUnknownEscapes()
        {
            Assert.Equal(@"C:\\temp", BaseCodec.Encode(@"C:\temp", "unicode"));
            Assert.Equal(@"C:\temp", BaseCodec.Decode(@"C:\\temp", "unicode"));
            var ex = Assert.Throws<CryptPouchException>(() => BaseCodec.Decode(@"\q", "unicode"));
            Assert.Equal(Codes.BadInput, ex.Code);
        }
    }
}
