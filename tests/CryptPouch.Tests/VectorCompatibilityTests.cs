using System.Security.Cryptography;
using System.Text.Json;
using CryptPouch.Core;
using Xunit;

namespace CryptPouch.Tests
{
    /// <summary>
    /// The load-bearing test: every vector was produced by the real Python v2.13.0
    /// implementation, so a green run here proves C# reads what the CLI writes.
    /// </summary>
    public class VectorCompatibilityTests
    {
        private static readonly string VectorDir =
            Path.Combine(AppContext.BaseDirectory, "vectors");

        private static JsonDocument LoadVectors()
        {
            var path = Path.Combine(VectorDir, "vectors.json");
            Assert.True(File.Exists(path), $"vector file missing: {path}");
            return JsonDocument.Parse(File.ReadAllText(path));
        }

        [Theory]
        [MemberData(nameof(TextVectorNames))]
        public void DecryptsPythonTextVectors(string name)
        {
            using var doc = LoadVectors();
            var vector = FindVector(doc, name);
            var cipher = vector.GetProperty("cipher_b64").GetString()!;
            var password = vector.GetProperty("password").GetString()!;
            var expected = vector.GetProperty("plaintext").GetString()!;
            var format = vector.GetProperty("format").GetString()!;

            var result = TextCipher.Decrypt(cipher, password);

            Assert.Equal(expected, result.Plaintext);
            Assert.Equal(format, result.Format);
        }

        public static IEnumerable<object[]> TextVectorNames()
        {
            using var doc = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "vectors", "vectors.json")));
            foreach (var vector in doc.RootElement.GetProperty("text").EnumerateArray())
                yield return new object[] { vector.GetProperty("name").GetString()! };
        }

        [Fact]
        public void DecryptsEveryPythonFileVector()
        {
            using var doc = LoadVectors();
            var files = doc.RootElement.GetProperty("files").EnumerateArray().ToList();
            Assert.NotEmpty(files);

            var scratch = Path.Combine(Path.GetTempPath(), "cryptpouch-cs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                foreach (var vector in files)
                {
                    var name = vector.GetProperty("name").GetString()!;
                    var enc = Path.Combine(VectorDir, "files", vector.GetProperty("enc_file").GetString()!);
                    var output = Path.Combine(scratch, name + ".dec");
                    var result = FileCipher.Decrypt(enc, output, vector.GetProperty("password").GetString()!);

                    using var stream = File.OpenRead(output);
                    var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                    Assert.Equal(vector.GetProperty("plain_sha256").GetString(), hash);
                    Assert.Equal(vector.GetProperty("plain_size").GetInt64(), result.PlainBytes);
                }
            }
            finally
            {
                try { Directory.Delete(scratch, recursive: true); } catch { /* best effort */ }
            }
        }

        private static JsonElement FindVector(JsonDocument doc, string name)
        {
            foreach (var vector in doc.RootElement.GetProperty("text").EnumerateArray())
                if (vector.GetProperty("name").GetString() == name)
                    return vector;
            throw new Xunit.Sdk.XunitException($"vector not found: {name}");
        }
    }
}
