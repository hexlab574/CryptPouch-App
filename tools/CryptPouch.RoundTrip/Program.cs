using System.Security.Cryptography;
using System.Text.Json;
using CryptPouch.Core;

// Emits volumes written by the C# core so the real Python CLI can be asked to
// read them. Run: dotnet run --project tools/CryptPouch.RoundTrip -- <outputDir>

var outDir = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "roundtrip");
Directory.CreateDirectory(Path.Combine(outDir, "files"));

const string Password = "CorrectHorseBatteryStaple9";
var text = new List<object>();

void AddText(string name, string alg, string plaintext, string cipher)
{
    text.Add(new Dictionary<string, object?>
    {
        ["name"] = name,
        ["alg"] = alg,
        ["password"] = Password,
        ["plaintext"] = plaintext,
        ["cipher_b64"] = cipher,
    });
}

AddText("rt_gcm", TextCipher.AlgGcm, "C# AES-GCM 中文 🔐 newline\nline2", TextCipher.Encrypt("C# AES-GCM 中文 🔐 newline\nline2", Password, TextCipher.AlgGcm));
AddText("rt_cbc", TextCipher.AlgCbc, "C# AES-CBC + HMAC 中文测试", TextCipher.Encrypt("C# AES-CBC + HMAC 中文测试", Password, TextCipher.AlgCbc));
AddText("rt_chacha", TextCipher.AlgChaCha, "C# ChaCha20-Poly1305 payload", TextCipher.Encrypt("C# ChaCha20-Poly1305 payload", Password, TextCipher.AlgChaCha));
AddText("rt_xchacha", TextCipher.AlgXChaCha, "C# XChaCha20-Poly1305 中文", TextCipher.Encrypt("C# XChaCha20-Poly1305 中文", Password, TextCipher.AlgXChaCha));
AddText("rt_xchacha_high", TextCipher.AlgXChaCha, "C# high profile 高安全档", TextCipher.Encrypt("C# high profile 高安全档", Password, TextCipher.AlgXChaCha, secure: true));

// A tiny payload exercises the empty/near-empty path where GCM implementations
// disagree most often.
AddText("rt_gcm_tiny", TextCipher.AlgGcm, "x", TextCipher.Encrypt("x", Password, TextCipher.AlgGcm));
AddText("rt_xchacha_tiny", TextCipher.AlgXChaCha, "x", TextCipher.Encrypt("x", Password, TextCipher.AlgXChaCha));
AddText("rt_chacha_tiny", TextCipher.AlgChaCha, "x", TextCipher.Encrypt("x", Password, TextCipher.AlgChaCha));

File.WriteAllText(Path.Combine(outDir, "text.json"),
    JsonSerializer.Serialize(new Dictionary<string, object> { ["text"] = text },
        new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

// ------------------------------------------------------------- file volumes

var rnd = new Random(20261027);
var big = new byte[2 * 1024 * 1024 + 300];
rnd.NextBytes(big);
var small = new byte[65536];
rnd.NextBytes(small);

var files = new List<object>();
var plainFolder = Path.Combine(outDir, "plain");
Directory.CreateDirectory(plainFolder);
var encFolder = Path.Combine(outDir, "files");

void AddFile(string name, string alg, byte[] payload, bool secure)
{
    var plainPath = Path.Combine(plainFolder, name + ".bin");
    File.WriteAllBytes(plainPath, payload);
    var encPath = Path.Combine(encFolder, name + ".cp");
    var result = FileCipher.Encrypt(plainPath, encPath, Password, alg, secure);
    files.Add(new Dictionary<string, object?>
    {
        ["name"] = name,
        ["alg"] = alg,
        ["secure"] = secure,
        ["password"] = Password,
        ["enc_file"] = name + ".cp",
        ["plain_file"] = name + ".bin",
        ["plain_sha256"] = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(),
        ["plain_size"] = payload.Length,
        ["format"] = result.Format,
    });
}

AddFile("rt_file_gcm", TextCipher.AlgGcm, big, false);
AddFile("rt_file_xchacha", TextCipher.AlgXChaCha, big, false);
AddFile("rt_file_xchacha_high", TextCipher.AlgXChaCha, small, true);
AddFile("rt_file_gcm_small", TextCipher.AlgGcm, small, false);

File.WriteAllText(Path.Combine(outDir, "files.json"),
    JsonSerializer.Serialize(new Dictionary<string, object> { ["files"] = files },
        new JsonSerializerOptions { WriteIndented = true }));

Console.WriteLine($"roundtrip written: {text.Count} text volumes, {files.Count} file volumes -> {outDir}");
