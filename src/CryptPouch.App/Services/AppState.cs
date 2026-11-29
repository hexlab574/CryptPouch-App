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

        private static string _lang = ReadLang();
        public static string Lang
        {
            get => _lang;
            set
            {
                var next = value == "en" ? "en" : "zh";
                if (_lang == next)
                    return;
                _lang = next;
                UiStore.Set(LangKey, next);
                Changed?.Invoke();
            }
        }

        private static string ReadLang()
            => UiStore.GetString(LangKey, "zh") == "en" ? "en" : "zh";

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
        public static string T(string zh, string en) => _lang == "zh" ? zh : en;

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
            => _lang == "zh" ? zh : en;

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
