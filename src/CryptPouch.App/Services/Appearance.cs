using Microsoft.JSInterop;

namespace CryptPouch.App.Services
{
    /// <summary>
    /// Appearance preferences: colour mode, one accent palette (or a custom hex),
    /// wallpaper, gradient strength plus three looks for each of the button, card
    /// and badge elements. Values live in UiStore and are pushed to the WebView,
    /// which keys the CSS off attributes on &lt;html&gt; and a few inline variables.
    /// </summary>
    public static class Appearance
    {
        public const string Light = "light";
        public const string Dark = "dark";
        public const string System = "system";

        public const string Solid = "solid";
        public const string OutlineButtons = "outline";
        public const string Soft = "soft";

        public const string Line = "line";
        public const string Raised = "raised";
        public const string Glass = "glass";

        public const string Fill = "fill";
        public const string OutlineBadges = "outline";
        public const string Dot = "dot";

        public const string AccentTeal = "teal";
        public const string AccentIndigo = "indigo";
        public const string AccentRose = "rose";
        public const string AccentAmber = "amber";
        public const string AccentGreen = "green";
        public const string AccentSlate = "slate";
        public const string AccentCustom = "custom";

        public const string WallNone = "none";
        public const string WallMist = "mist";
        public const string WallAurora = "aurora";
        public const string WallDusk = "dusk";
        public const string WallGrid = "grid";
        public const string WallCustom = "custom";

        public const string GradientOff = "off";
        public const string GradientSoft = "soft";
        public const string GradientVivid = "vivid";

        private const string ThemeKey = "cp_theme";
        private const string ButtonsKey = "cp_btn";
        private const string CardsKey = "cp_card";
        private const string BadgesKey = "cp_badge";
        private const string AccentKey = "cp_accent";
        private const string AccentHexKey = "cp_accent_hex";
        private const string WallKey = "cp_wall";
        private const string WallImageKey = "cp_wall_img";
        private const string GradientKey = "cp_grad";
        private const int WallpaperImageMaxChars = 600_000;

        private static readonly string[] ThemeValues = { Light, Dark, System };
        private static readonly string[] ButtonValues = { Solid, OutlineButtons, Soft };
        private static readonly string[] CardValues = { Line, Raised, Glass };
        private static readonly string[] BadgeValues = { Fill, OutlineBadges, Dot };
        private static readonly string[] AccentValues =
            { AccentTeal, AccentIndigo, AccentRose, AccentAmber, AccentGreen, AccentSlate, AccentCustom };
        private static readonly string[] WallValues =
            { WallNone, WallMist, WallAurora, WallDusk, WallGrid, WallCustom };
        private static readonly string[] GradientValues = { GradientOff, GradientSoft, GradientVivid };

        private static string _theme = Read(ThemeKey, Light, ThemeValues);
        private static string _buttons = Read(ButtonsKey, Solid, ButtonValues);
        private static string _cards = Read(CardsKey, Line, CardValues);
        private static string _badges = Read(BadgesKey, Fill, BadgeValues);
        private static string _accent = Read(AccentKey, AccentTeal, AccentValues);
        private static string _accentHex = ReadHex(AccentHexKey, "#0e7490");
        private static string _wall = Read(WallKey, WallNone, WallValues);
        private static string _gradient = Read(GradientKey, GradientSoft, GradientValues);
        private static string _wallImage = UiStore.GetString(WallImageKey, "");

        // Every setter bumps the revision. ApplyAsync skips the JS interop when
        // the WebView already has this exact revision, which removes a duplicate
        // full repaint when the shell and the settings page both ask on startup.
        private static int _revision;
        private static int _appliedRevision = -1;

        private static void Touch() => _revision++;

        static Appearance()
        {
            // A stale store can point at "custom" after the image was cleared,
            // or hold a non-image string. Fall back to the plain background
            // instead of painting an empty layer.
            if (!IsSafeWallpaperImage(_wallImage))
                _wallImage = "";
            if (_wall == WallCustom && _wallImage.Length == 0)
                _wall = WallNone;
        }

        /// <summary>light | dark | system. Light is the shipped default.</summary>
        public static string Theme
        {
            get => _theme;
            set => _theme = Write(ThemeKey, value, ThemeValues, Light);
        }

        /// <summary>solid | outline | soft.</summary>
        public static string Buttons
        {
            get => _buttons;
            set => _buttons = Write(ButtonsKey, value, ButtonValues, Solid);
        }

        /// <summary>line | raised | glass.</summary>
        public static string Cards
        {
            get => _cards;
            set => _cards = Write(CardsKey, value, CardValues, Line);
        }

        /// <summary>fill | outline | dot.</summary>
        public static string Badges
        {
            get => _badges;
            set => _badges = Write(BadgesKey, value, BadgeValues, Fill);
        }

        /// <summary>teal | indigo | rose | amber | green | slate | custom.</summary>
        public static string Accent
        {
            get => _accent;
            set => _accent = Write(AccentKey, value, AccentValues, AccentTeal);
        }

        /// <summary>Six-digit hex used when <see cref="Accent"/> is custom.</summary>
        public static string AccentHex
        {
            get => _accentHex;
            set
            {
                var next = NormalizeHex(value, "#0e7490");
                UiStore.Set(AccentHexKey, next);
                _accentHex = next;
                Touch();
            }
        }

        /// <summary>none | mist | aurora | dusk | grid | custom.</summary>
        public static string Wallpaper
        {
            get => _wall;
            set => _wall = Write(WallKey, value, WallValues, WallNone);
        }

        /// <summary>JPEG data URL of the custom wallpaper; empty means none.</summary>
        public static string WallpaperImage
        {
            get => _wallImage;
            set
            {
                var next = value ?? "";
                var applied = IsSafeWallpaperImage(next) ? next : "";
                UiStore.Set(WallImageKey, applied);
                _wallImage = applied;
                Touch();
            }
        }

        /// <summary>off | soft | vivid.</summary>
        public static string Gradient
        {
            get => _gradient;
            set => _gradient = Write(GradientKey, value, GradientValues, GradientSoft);
        }

        /// <summary>Push the stored look to the WebView. Safe to call repeatedly.</summary>
        public static async Task ApplyAsync(IJSRuntime js, bool force = false)
        {
            if (!force && _appliedRevision == _revision)
                return;

            try
            {
                var payload = new Dictionary<string, object?>
                {
                    ["theme"] = _theme,
                    ["buttons"] = _buttons,
                    ["cards"] = _cards,
                    ["badges"] = _badges,
                    ["accent"] = _accent,
                    ["accentHex"] = _accentHex,
                    ["wall"] = _wall,
                    ["wallImage"] = _wallImage,
                    ["gradient"] = _gradient,
                };
                var revision = _revision;
                await js.InvokeVoidAsync("cp.appearance.apply", payload);
                _appliedRevision = revision;
            }
            catch
            {
                // A missing script (very early startup) must not break the shell;
                // MainLayout retries after the first render.
            }
        }

        private static bool IsSafeWallpaperImage(string? value)
        {
            var text = value ?? "";
            if (text.Length == 0 || text.Length > WallpaperImageMaxChars)
                return false;
            if (text.Contains('"') || text.Contains('\n') || text.Contains('\r'))
                return false;

            // Only raster data URLs the WebView can reliably paint. ICO/SVG and
            // other exotic formats are rejected before they reach CSS or UiStore.
            var prefixes = new[]
            {
                "data:image/jpeg;base64,",
                "data:image/jpg;base64,",
                "data:image/png;base64,",
                "data:image/webp;base64,",
                "data:image/gif;base64,",
                "data:image/bmp;base64,",
            };
            foreach (var prefix in prefixes)
            {
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string Read(string key, string fallback, string[] allowed)
        {
            var stored = UiStore.GetString(key, fallback);
            foreach (var value in allowed)
            {
                if (value == stored)
                    return value;
            }
            return fallback;
        }

        private static string ReadHex(string key, string fallback)
        {
            var stored = NormalizeHex(UiStore.GetString(key, fallback), fallback);
            return stored;
        }

        private static string NormalizeHex(string? value, string fallback)
        {
            var trimmed = (value ?? "").Trim();
            if (trimmed.Length != 7 || trimmed[0] != '#')
                return fallback;
            for (var i = 1; i < trimmed.Length; i++)
            {
                var ch = trimmed[i];
                var digit = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!digit)
                    return fallback;
            }
            return "#" + trimmed[1..].ToLowerInvariant();
        }

        private static string Write(string key, string value, string[] allowed, string fallback)
        {
            var next = fallback;
            foreach (var candidate in allowed)
            {
                if (candidate == value)
                {
                    next = value;
                    break;
                }
            }

            UiStore.Set(key, next);
            Touch();
            return next;
        }
    }
}
