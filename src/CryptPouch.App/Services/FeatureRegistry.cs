using System.Security.Cryptography;
using System.Text;
using Microsoft.Maui.Storage;

namespace CryptPouch.App.Services
{
    public enum FeatureGroup
    {
        Encryption,
        Tools,
        Encoding,
        Developer,
    }

    public sealed record Feature(
        string Id,
        FeatureGroup Group,
        bool Beta,
        bool RequiresAuthorization,
        bool DefaultOn,
        string ZhName,
        string EnName,
        string ZhNote,
        string EnNote);

    /// <summary>
    /// One place that knows what exists, which group it belongs to, whether it is
    /// a beta, and whether it needs the internal test authorization code.
    ///
    /// Beta features carry a green tag. Security-sensitive developer features stay
    /// red and switched off until the authorization code is entered; the code is
    /// stored only as a SHA-256 hash here, so it does not sit in the binary as text.
    /// </summary>
    public static class Features
    {
        private const string UnlockKey = "cp_dev_unlock";
        private const string DevCodeHash = "ceebac13ecbc58a106f113ab553af9a8fe44085efc69b39da6d1653bb9937e71";

        private static bool _unlocked = UiStore.GetBool(UnlockKey, false);

        public static bool Unlocked => _unlocked;

        public static readonly Feature[] All =
        {
            new("base", FeatureGroup.Encoding, true, false, true,
                "Base 编码", "Base encodings",
                "Base64 / Base64URL / Base32 / Base16，纯编码，不提供保密性。",
                "Base64 / Base64URL / Base32 / Base16. Encoding only, no confidentiality."),
            new("classic", FeatureGroup.Encoding, true, false, true,
                "经典密码", "Classical ciphers",
                "凯撒、维吉尼亚、栅栏等 10 种，谜题与教学用途，零保密性。",
                "Caesar, Vigenere, rail fence and 7 more. Puzzles and teaching only."),
            new("selftest", FeatureGroup.Developer, false, true, true,
                "平台兼容自检", "Platform self-test",
                "逐项验证写入、哈希、KDF、AEAD 在本机可用，用于定位平台级故障。",
                "Checks write, hash, KDF and AEAD step by step; used to locate platform failures."),
            new("diag", FeatureGroup.Developer, false, true, true,
                "诊断日志导出", "Diagnostic log export",
                "把异常类型、堆栈与路径写入沙盒并分享，内容可能包含文件路径。",
                "Writes exception type, stack and paths to a shareable file; it may contain file paths."),
            new("strict", FeatureGroup.Developer, false, true, false,
                "严格解密（拒绝旧格式）", "Strict decrypt (refuse legacy)",
                "只接受 $CP4$ / $XS1$；开启后 $CP3$ / $AC2$ / $AG2$ 等旧卷将无法打开。",
                "Accepts only $CP4$ / $XS1$; older $CP3$ / $AC2$ / $AG2$ volumes stop opening."),
        };

        public static Feature? Get(string id) => All.FirstOrDefault(f => f.Id == id);

        private static string ToggleKey(string id) => "cp_feat_" + id;

        /// <summary>True when the feature may actually run right now.</summary>
        public static bool Enabled(string id)
        {
            var feature = Get(id);
            if (feature is null)
                return false;
            if (!feature.RequiresAuthorization)
                return true;
            return _unlocked && UiStore.GetBool(ToggleKey(id), feature.DefaultOn);
        }

        public static bool Toggle(string id)
        {
            var feature = Get(id);
            var fallback = feature?.DefaultOn ?? false;
            var next = !UiStore.GetBool(ToggleKey(id), fallback);
            UiStore.Set(ToggleKey(id), next ? "1" : "0");
            AppState.NotifyChanged();
            return next;
        }

        public static bool IsOn(string id) => UiStore.GetBool(ToggleKey(id), Get(id)?.DefaultOn ?? false);

        /// <summary>Compares the entered code with the stored hash, in constant time.</summary>
        public static bool TryUnlock(string code)
        {
            var typed = (code ?? "").Trim();
            if (typed.Length == 0)
                return false;

            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(typed))).ToLowerInvariant();
            if (!FixedTimeEquals(hash, DevCodeHash))
                return false;

            _unlocked = true;
            UiStore.Set(UnlockKey, "1");
            AppState.NotifyChanged();
            return true;
        }

        public static void Lock()
        {
            _unlocked = false;
            UiStore.Set(UnlockKey, "0");
            AppState.NotifyChanged();
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a.Length != b.Length)
                return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }

        /// <summary>Badge text/kind for a feature tag: beta is green, gated is red.</summary>
        public static (string Text, string Kind) Tag(Feature feature)
        {
            if (feature.Beta)
                return (AppState.T("测试版", "BETA"), "beta");
            if (!feature.RequiresAuthorization)
                return ("", "");
            if (!Unlocked)
                return (AppState.T("未授权", "LOCKED"), "locked");
            return IsOn(feature.Id)
                ? (AppState.T("已启用", "ENABLED"), "ok")
                : (AppState.T("已关闭", "DISABLED"), "");
        }
    }
}
