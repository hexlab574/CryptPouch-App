using CryptPouch.Core;

namespace CryptPouch.App.Services
{
    /// <summary>
    /// Tiny shared UI state: language, the "high security" toggle and the last
    /// algorithm chosen. It is static on purpose - one WebView, one user.
    /// </summary>
    public static class AppState
    {
        public static event Action? Changed;

        private const string LangKey = "cp_lang";
        private const string LangModeKey = "cp_lang_mode";

        public const string LangSystem = "system";
        public const string LangZh = "zh";
        public const string LangEn = "en";

        private static readonly string[] LangModes = { LangSystem, LangZh, LangEn };

        /// <summary>The culture the OS reports, e.g. "zh-CN" or "en-US".</summary>
        public static string SystemCulture { get; } = ReadSystemCulture();

        /// <summary>Language the OS asks for, limited to the two we ship.</summary>
        public static string SystemLang { get; } = DetectSystemLang();

        private static string _langMode = ReadLangMode();

        /// <summary>
        /// "system" (follow the OS), "zh" or "en" (pinned by the user).
        /// A fresh install starts on "system" so the first window already
        /// matches the operating system instead of defaulting to Chinese.
        /// </summary>
        public static string LangMode
        {
            get => _langMode;
            set
            {
                var next = value == LangEn ? LangEn : value == LangZh ? LangZh : LangSystem;
                if (_langMode == next)
                    return;
                _langMode = next;
                UiStore.Set(LangModeKey, next);
                Changed?.Invoke();
            }
        }

        /// <summary>Effective UI language: the pinned pick, or what the OS uses.</summary>
        public static string Lang
        {
            get => _langMode == LangSystem ? SystemLang : _langMode;
            set => LangMode = value;
        }

        private static string ReadLangMode()
        {
            var saved = UiStore.GetString(LangModeKey, "");
            if (Array.IndexOf(LangModes, saved) >= 0)
                return saved;
            // Upgrade path: an install that already picked a language keeps it.
            var legacy = UiStore.GetString(LangKey, "");
            if (legacy == LangEn || legacy == LangZh)
                return legacy;
            return LangSystem;
        }

        private static string ReadSystemCulture()
        {
            try
            {
                var name = System.Globalization.CultureInfo.CurrentUICulture.Name;
                return string.IsNullOrWhiteSpace(name) ? "zh-CN" : name;
            }
            catch
            {
                return "zh-CN";
            }
        }

        private static string DetectSystemLang()
        {
            try
            {
                var two = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                return string.Equals(two, "zh", StringComparison.OrdinalIgnoreCase) ? LangZh : LangEn;
            }
            catch
            {
                return LangZh;
            }
        }

        private static bool _secure;
        public static bool Secure
        {
            get => _secure;
            set
            {
                if (_secure == value)
                    return;
                _secure = value;
                Changed?.Invoke();
            }
        }

        private static string _algorithm = TextCipher.AlgXChaCha;
        public static string Algorithm
        {
            get => _algorithm;
            set
            {
                if (_algorithm == value)
                    return;
                _algorithm = value;
                Changed?.Invoke();
            }
        }

        /// <summary>Bilingual string pick.</summary>
        public static string T(string zh, string en) => Lang == LangZh ? zh : en;

        private const string ClipAutoClearKey = "cp_clip_autoclear";
        private const string ScreenGuardKey = "cp_screen_guard";

        private static bool _clipAutoClear = ReadFlag(ClipAutoClearKey, true);

        /// <summary>Wipe the clipboard 30 seconds after this app copied to it.</summary>
        public static bool ClipAutoClear
        {
            get => _clipAutoClear;
            set
            {
                if (_clipAutoClear == value)
                    return;
                _clipAutoClear = value;
                WriteFlag(ClipAutoClearKey, value);
                Changed?.Invoke();
            }
        }

        private static bool _screenGuard = ReadFlag(ScreenGuardKey, true);

        /// <summary>Android: block screenshots and screen recording for the app window.</summary>
        public static bool ScreenGuardEnabled
        {
            get => _screenGuard;
            set
            {
                if (_screenGuard == value)
                    return;
                _screenGuard = value;
                WriteFlag(ScreenGuardKey, value);
                ScreenGuard.Apply(value);
                Changed?.Invoke();
            }
        }

        private const string BetaNoticeKey = "cp_beta_notice";

        private static bool _betaNoticeSeen = ReadFlag(BetaNoticeKey, false);

        /// <summary>True once the user ticked "do not show this again" on the beta notice.</summary>
        public static bool BetaNoticeSeen
        {
            get => _betaNoticeSeen;
            set
            {
                if (_betaNoticeSeen == value)
                    return;
                _betaNoticeSeen = value;
                WriteFlag(BetaNoticeKey, value);
                Changed?.Invoke();
            }
        }

        private static bool ReadFlag(string key, bool fallback)
            => UiStore.GetBool(key, fallback);
        private static void WriteFlag(string key, bool value)
            => UiStore.Set(key, value ? "1" : "0");

        public static string Bilingual(string zh, string en)
            => Lang == LangZh ? zh : en;

        public static string AlgorithmLabel(string algorithm) => algorithm switch
        {
            TextCipher.AlgXChaCha => T("XChaCha20-Poly1305", "XChaCha20-Poly1305"),
            TextCipher.AlgGcm => T("AES-256-GCM", "AES-256-GCM"),
            TextCipher.AlgCbc => T("AES-256-CBC + HMAC", "AES-256-CBC + HMAC"),
            TextCipher.AlgChaCha => T("ChaCha20-Poly1305", "ChaCha20-Poly1305"),
            _ => algorithm,
        };

        public static void NotifyChanged() => Changed?.Invoke();
    }
}
