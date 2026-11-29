// Small helpers the Blazor pages call through JSInterop.
window.cp = {
    copy: async function (text) {
        if (!text) return false;
        try {
            if (navigator.clipboard && navigator.clipboard.writeText) {
                await navigator.clipboard.writeText(text);
                return true;
            }
        } catch (e) {
            // WebView may refuse the async clipboard API; fall through.
        }
        const area = document.createElement('textarea');
        area.value = text;
        area.style.position = 'fixed';
        area.style.left = '-9999px';
        area.style.top = '0';
        document.body.appendChild(area);
        area.focus();
        area.select();
        let ok = false;
        try {
            ok = document.execCommand('copy');
        } catch (e) {
            ok = false;
        }
        document.body.removeChild(area);
        if (!ok) throw new Error('copy not available');
        return true;
    },

    // Keep the WebView from scrolling behind the soft keyboard on Android.
    blurActive: function () {
        if (document.activeElement && document.activeElement.blur) {
            document.activeElement.blur();
        }
    },

    // Collapse / expand the nav drawer on phone-sized layouts.
    toggleNav: function () {
        var sidebar = document.querySelector('.sidebar');
        if (!sidebar) return;
        sidebar.classList.toggle('nav-open');
        var isOpen = sidebar.classList.contains('nav-open');
        var btn = document.querySelector('.nav-toggle');
        if (btn) btn.setAttribute('aria-expanded', isOpen ? 'true' : 'false');
    },

    closeNav: function () {
        var sidebar = document.querySelector('.sidebar');
        if (!sidebar) return;
        sidebar.classList.remove('nav-open');
        var btn = document.querySelector('.nav-toggle');
        if (btn) btn.setAttribute('aria-expanded', 'false');
    }
};

// Phone layout is decided here instead of by a CSS media query on purpose:
// the Android WebView inside Blazor reports a viewport width that does not
// match the CSS breakpoint, so the query fired only partially and left the
// desktop grid in place (sidebar 236px tall on the left, nav laid out in one
// horizontal row, page hidden behind it). A touch check plus a width check is
// stable on every platform.
(function () {
    function refresh() {
        if (!window.matchMedia) return;
        var coarse = window.matchMedia('(pointer: coarse)').matches;
        var narrow = window.innerWidth > 0 && window.innerWidth <= 900;
        document.documentElement.classList.toggle('is-mobile', coarse || narrow);
    }

    refresh();
    window.addEventListener('resize', refresh);
    window.addEventListener('orientationchange', refresh);
    document.addEventListener('DOMContentLoaded', refresh);
})();

// Card sheen follows the pointer. Desktop only: on touch the pointer never
// moves, and writing CSS variables per frame costs the Android WebView.
(function () {
    if (!window.matchMedia || !window.matchMedia('(hover: hover) and (pointer: fine)').matches) {
        return;
    }

    var raf = 0;
    var pending = null;

    function apply() {
        raf = 0;
        var e = pending;
        if (!e) return;
        var card = e.target && e.target.closest ? e.target.closest('.card') : null;
        if (!card) return;
        var rect = card.getBoundingClientRect();
        card.style.setProperty('--mx', (e.clientX - rect.left) + 'px');
        card.style.setProperty('--my', (e.clientY - rect.top) + 'px');
    }

    document.addEventListener('pointermove', function (e) {
        pending = { target: e.target, clientX: e.clientX, clientY: e.clientY };
        if (!raf) raf = requestAnimationFrame(apply);
    }, { passive: true });
})();

// Appearance: theme, accent palette, wallpaper, gradient strength and element
// variants. <html> carries the attributes the CSS keys off; the accent itself
// is written as inline custom properties so every existing page repaints with
// no reload. The .NET side owns the persisted values; localStorage is only a
// fast first-paint hint that index.html and the tail of this file replay.
cp.appearance = (function () {
    var allowed = {
        theme: ['light', 'dark', 'system'],
        buttons: ['solid', 'outline', 'soft'],
        cards: ['line', 'raised', 'glass'],
        badges: ['fill', 'outline', 'dot'],
        accent: ['teal', 'indigo', 'rose', 'amber', 'green', 'slate', 'custom'],
        wall: ['none', 'mist', 'aurora', 'dusk', 'grid', 'custom'],
        gradient: ['off', 'soft', 'vivid']
    };

    // Hand-tuned base colours. Light themes need a darker accent to clear 4.5:1
    // on white; dark themes need a lighter one. Custom picks go through the same
    // contrast pass below, so a pale yellow cannot become unreadable text.
    var accents = {
        teal: { light: '#0e7490', dark: '#22d3ee' },
        indigo: { light: '#4338ca', dark: '#818cf8' },
        rose: { light: '#be185d', dark: '#f472b6' },
        amber: { light: '#b45309', dark: '#fbbf24' },
        green: { light: '#047857', dark: '#34d399' },
        slate: { light: '#334155', dark: '#94a3b8' }
    };

    var state = {
        theme: 'light',
        buttons: 'solid',
        cards: 'line',
        badges: 'fill',
        accent: 'teal',
        accentHex: '#0e7490',
        wall: 'none',
        wallImage: '',
        gradient: 'soft'
    };
    var mql = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;

    function pick(kind, value) {
        return allowed[kind].indexOf(value) >= 0 ? value : allowed[kind][0];
    }

    function resolved() {
        return state.theme === 'system' ? (mql && mql.matches ? 'dark' : 'light') : state.theme;
    }

    function hexToRgb(hex) {
        var m = /^#([0-9a-f]{6})$/i.exec(hex || '');
        if (!m) return [14, 116, 144];
        var n = parseInt(m[1], 16);
        return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
    }

    function rgbToHex(rgb) {
        function part(v) {
            v = Math.max(0, Math.min(255, Math.round(v)));
            return (v < 16 ? '0' : '') + v.toString(16);
        }
        return '#' + part(rgb[0]) + part(rgb[1]) + part(rgb[2]);
    }

    function rgba(rgb, alpha) {
        return 'rgba(' + Math.round(rgb[0]) + ', ' + Math.round(rgb[1]) + ', ' + Math.round(rgb[2]) + ', ' + alpha + ')';
    }

    function mix(a, b, amount) {
        var t = Math.max(0, Math.min(1, amount));
        return [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];
    }

    function luminance(rgb) {
        function channel(v) {
            v /= 255;
            return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * channel(rgb[0]) + 0.7152 * channel(rgb[1]) + 0.0722 * channel(rgb[2]);
    }

    function contrast(a, b) {
        var la = luminance(a), lb = luminance(b);
        var hi = Math.max(la, lb), lo = Math.min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    function readable(rgb, background, target) {
        var result = rgb;
        var toward = luminance(background) > 0.45 ? [0, 0, 0] : [255, 255, 255];
        for (var i = 0; i < 24 && contrast(result, background) < target; i++) {
            result = mix(result, toward, 0.07);
        }
        return result;
    }

    function rotate(rgb, degrees) {
        function toHsl(c) {
            var r = c[0] / 255, g = c[1] / 255, b = c[2] / 255;
            var max = Math.max(r, g, b), min = Math.min(r, g, b);
            var h = 0, s = 0, l = (max + min) / 2;
            if (max !== min) {
                var d = max - min;
                s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
                if (max === r) h = (g - b) / d + (g < b ? 6 : 0);
                else if (max === g) h = (b - r) / d + 2;
                else h = (r - g) / d + 4;
                h /= 6;
            }
            return [h, s, l];
        }
        function fromHsl(hsl) {
            var h = hsl[0], s = hsl[1], l = hsl[2];
            if (s === 0) {
                var v = l * 255;
                return [v, v, v];
            }
            function hue(p, q, t) {
                if (t < 0) t += 1;
                if (t > 1) t -= 1;
                if (t < 1 / 6) return p + (q - p) * 6 * t;
                if (t < 1 / 2) return q;
                if (t < 2 / 3) return p + (q - p) * (2 / 3 - t) * 6;
                return p;
            }
            var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            var p = 2 * l - q;
            return [hue(p, q, h + 1 / 3) * 255, hue(p, q, h) * 255, hue(p, q, h - 1 / 3) * 255];
        }
        var hsl = toHsl(rgb);
        hsl[0] = (hsl[0] + degrees / 360 + 1) % 1;
        return fromHsl(hsl);
    }

    function palette() {
        var dark = resolved() === 'dark';
        var background = dark ? [7, 10, 15] : [255, 255, 255];
        var base = state.accent === 'custom'
            ? state.accentHex
            : (accents[state.accent] || accents.teal)[dark ? 'dark' : 'light'];
        var accent = readable(hexToRgb(base), background, 4.5);
        var accent2 = readable(rotate(accent, 26), background, 4.5);
        var onAccent = dark ? [4, 18, 26] : [255, 255, 255];
        if (contrast(accent, onAccent) < 4.5) {
            accent = readable(accent, onAccent, 4.5);
            accent2 = readable(rotate(accent, 26), onAccent, 4.5);
        }
        return { accent: accent, accent2: accent2, onAccent: onAccent, dark: dark };
    }

    function paint() {
        var root = document.documentElement;
        var theme = resolved();
        root.setAttribute('data-theme', theme);
        root.setAttribute('data-buttons', state.buttons);
        root.setAttribute('data-cards', state.cards);
        root.setAttribute('data-badges', state.badges);
        root.setAttribute('data-wall', state.wall);
        root.setAttribute('data-gradient', state.gradient);

        var p = palette();
        root.style.setProperty('--accent', rgbToHex(p.accent));
        root.style.setProperty('--accent-2', rgbToHex(p.accent2));
        root.style.setProperty('--accent-soft', rgbToHex(mix(p.accent, p.accent2, 0.42)));
        root.style.setProperty('--accent-rgb', p.accent.map(Math.round).join(' '));
        root.style.setProperty('--accent-2-rgb', p.accent2.map(Math.round).join(' '));
        root.style.setProperty('--on-accent', rgbToHex(p.onAccent));
        root.style.setProperty('--card-sheen', rgba(p.accent, 0.13));

        var glow = state.gradient === 'off' ? 0.035 : state.gradient === 'vivid' ? 0.20 : 0.10;
        root.style.setProperty('--body-glow-1', rgba(p.accent, glow));
        root.style.setProperty('--body-glow-2', rgba(p.accent2, glow + 0.02));

        if (state.wall === 'custom' && state.wallImage) {
            root.style.setProperty('--wall-image', 'url("' + state.wallImage + '")');
        } else {
            root.style.removeProperty('--wall-image');
        }

        var meta = document.querySelector('meta[name="theme-color"]');
        if (meta) meta.setAttribute('content', theme === 'dark' ? '#070a0f' : '#f3f6fb');

        try {
            localStorage.setItem('cpui', JSON.stringify({
                theme: state.theme, buttons: state.buttons, cards: state.cards,
                badges: state.badges, accent: state.accent, accentHex: state.accentHex,
                wall: state.wall, gradient: state.gradient
            }));
            if (state.wallImage) localStorage.setItem('cpwallimg', state.wallImage);
            else localStorage.removeItem('cpwallimg');
        } catch (e) { /* private mode or quota: ignore */ }
    }

    function apply(options) {
        options = options || {};
        state.theme = pick('theme', options.theme);
        state.buttons = pick('buttons', options.buttons);
        state.cards = pick('cards', options.cards);
        state.badges = pick('badges', options.badges);
        state.accent = pick('accent', options.accent);
        state.accentHex = /^#[0-9a-f]{6}$/i.test(options.accentHex || '') ? options.accentHex.toLowerCase() : state.accentHex;
        state.wall = pick('wall', options.wall);
        if (options.wallImage === '') {
            state.wallImage = '';
        } else if (typeof options.wallImage === 'string' && options.wallImage.indexOf('data:image/') === 0) {
            state.wallImage = options.wallImage;
        }
        state.gradient = pick('gradient', options.gradient);
        paint();
        return resolved();
    }

    // Pure format/size gate so both the picker and diagnostics can use it
    // without opening a file dialog.
    function wallpaperSupport(name, type, size) {
        type = (type || '').toLowerCase();
        var extension = '';
        var dot = (name || '').lastIndexOf('.');
        if (dot >= 0) extension = name.slice(dot + 1).toLowerCase();
        var allowedTypes = ['image/png', 'image/jpeg', 'image/webp', 'image/gif', 'image/bmp'];
        var allowedExtensions = ['png', 'jpg', 'jpeg', 'webp', 'gif', 'bmp'];
        var allowed = allowedTypes.indexOf(type) >= 0 || allowedExtensions.indexOf(extension) >= 0;
        if (!allowed) {
            return 'Unsupported wallpaper format. Use PNG, JPEG, WebP, GIF or BMP; ICO, SVG, TIFF, HEIC and AVIF are not supported.';
        }
        if (size > 30 * 1024 * 1024) {
            return 'The image is larger than 30 MB. Choose a smaller picture.';
        }
        return '';
    }

    // Reads the first bytes and rejects formats the WebView cannot decode even
    // when the file name lies about its type. ICO/SVG/TIFF/HEIC/AVIF are the
    // formats that used to take the whole WebView down, so they are stopped
    // here before an <img> element ever sees them.
    function sniffImage(file) {
        return new Promise(function (resolve) {
            if (!window.FileReader || !file.slice) {
                resolve('');
                return;
            }
            var settled = false;
            function done(error) {
                if (settled) return;
                settled = true;
                resolve(error || '');
            }
            var reader = new FileReader();
            reader.onerror = function () {
                done('Could not read the first bytes of this file. Choose another picture.');
            };
            reader.onload = function () {
                try {
                    var bytes = new Uint8Array(reader.result || []);
                    var text = '';
                    for (var i = 0; i < bytes.length && i < 64; i++)
                        text += String.fromCharCode(bytes[i]);
                    text = text.toLowerCase();

                    if (bytes.length >= 4 && bytes[0] === 0 && bytes[1] === 0 && bytes[2] === 1 && bytes[3] === 0) {
                        done('ICO and CUR files are not supported as wallpapers. Use PNG, JPEG, WebP, GIF or BMP.');
                        return;
                    }
                    if (bytes.length >= 4 &&
                        ((bytes[0] === 0x49 && bytes[1] === 0x49 && bytes[2] === 0x2A && bytes[3] === 0x00) ||
                         (bytes[0] === 0x4D && bytes[1] === 0x4D && bytes[2] === 0x00 && bytes[3] === 0x2A))) {
                        done('TIFF images are not supported as wallpapers. Use PNG, JPEG, WebP, GIF or BMP.');
                        return;
                    }
                    if (bytes.length >= 12 && bytes[4] === 0x66 && bytes[5] === 0x74 && bytes[6] === 0x79 && bytes[7] === 0x70) {
                        var brand = String.fromCharCode(bytes[8], bytes[9], bytes[10], bytes[11]).toLowerCase();
                        if (brand === 'heic' || brand === 'heix' || brand === 'hevc' || brand === 'hevx' ||
                            brand === 'mif1' || brand === 'msf1' || brand === 'avif' || brand === 'avis') {
                            done('HEIC and AVIF images are not supported as wallpapers. Use PNG, JPEG, WebP, GIF or BMP.');
                            return;
                        }
                    }
                    if (text.indexOf('<svg') >= 0 || (text.indexOf('<?xml') >= 0 && text.indexOf('svg') >= 0)) {
                        done('SVG images are not supported as wallpapers. Use PNG, JPEG, WebP, GIF or BMP.');
                        return;
                    }
                    done('');
                } catch (e) {
                    done('');
                }
            };
            reader.readAsArrayBuffer(file.slice(0, 64));
            setTimeout(function () { done(''); }, 4000);
        });
    }

    // Opens the OS file picker, downscales the chosen image in a canvas and
    // returns a JPEG data URL small enough for UiStore and localStorage.
    // Resolves [dataUrl, error]: [""] means cancelled; ["" err] means the file
    // is unsupported, too large or cannot be decoded. ICO/SVG/TIFF/HEIC/AVIF
    // are rejected before an <img> decode so a bad file cannot take down the
    // WebView.
    function chooseWallpaper() {
        return new Promise(function (resolve) {
            var finished = false;
            var input = document.createElement('input');
            input.type = 'file';
            input.accept = 'image/png,image/jpeg,image/webp,image/gif,image/bmp,.png,.jpg,.jpeg,.webp,.gif,.bmp';
            input.style.position = 'fixed';
            input.style.left = '-9999px';
            document.body.appendChild(input);

            function finish(value, error) {
                if (finished) return;
                finished = true;
                window.removeEventListener('focus', onFocus);
                try { document.body.removeChild(input); } catch (e) { }
                resolve([value || '', error || '']);
            }

            function fail(message) {
                finish('', message);
            }

            function encode(file) {
                var objectUrl = URL.createObjectURL(file);
                var image = new Image();
                image.onload = function () {
                    try {
                        var max = 1600;
                        var width = image.naturalWidth || image.width || 1;
                        var height = image.naturalHeight || image.height || 1;
                        var scale = Math.min(1, max / Math.max(width, height));
                        width = Math.max(1, Math.round(width * scale));
                        height = Math.max(1, Math.round(height * scale));

                        var canvas = document.createElement('canvas');
                        var ctx = canvas.getContext('2d');
                        if (!ctx) {
                            fail('This WebView cannot create a 2D canvas.');
                            return;
                        }

                        var quality = 0.82;
                        var data = '';
                        for (var attempt = 0; attempt < 4; attempt++) {
                            canvas.width = width;
                            canvas.height = height;
                            try {
                                ctx.drawImage(image, 0, 0, width, height);
                            } catch (drawError) {
                                fail('This image cannot be drawn on the wallpaper canvas. Use PNG, JPEG, WebP, GIF or BMP.');
                                return;
                            }
                            try {
                                data = canvas.toDataURL('image/jpeg', quality);
                            } catch (encodeError) {
                                fail('This image cannot be encoded as JPEG. Use PNG, JPEG, WebP, GIF or BMP.');
                                return;
                            }
                            if (data.length <= 360000) break;
                            quality = Math.max(0.5, quality - 0.12);
                            width = Math.max(1, Math.round(width * 0.82));
                            height = Math.max(1, Math.round(height * 0.82));
                        }

                        if (data.length > 520000) {
                            fail('The image is still too detailed after compression. Choose a smaller picture.');
                            return;
                        }
                        finish(data, '');
                    } catch (error) {
                        fail('Could not read this image. Use PNG, JPEG, WebP, GIF or BMP.');
                    } finally {
                        URL.revokeObjectURL(objectUrl);
                    }
                };
                image.onerror = function () {
                    URL.revokeObjectURL(objectUrl);
                    fail('This image format cannot be decoded by the WebView. Use PNG, JPEG, WebP, GIF or BMP (ICO, SVG, TIFF, HEIC and AVIF are not supported).');
                };
                image.src = objectUrl;
            }

            input.addEventListener('change', function () {
                var file = input.files && input.files[0];
                if (!file) {
                    finish('', '');
                    return;
                }

                var error = wallpaperSupport(file.name, file.type, file.size);
                if (error) {
                    fail(error);
                    return;
                }
                sniffImage(file).then(function (sniffError) {
                    if (sniffError) {
                        fail(sniffError);
                        return;
                    }
                    encode(file);
                });
            });

            // Windows returns focus when the dialog closes. Give change a beat
            // to fire first, then resolve empty on a cancelled dialog.
            function onFocus() {
                setTimeout(function () { if (!finished) finish('', ''); }, 900);
            }
            window.addEventListener('focus', onFocus);

            input.click();
        });
    }

    if (mql) {
        var onScheme = function () { if (state.theme === 'system') paint(); };
        if (mql.addEventListener) mql.addEventListener('change', onScheme);
        else if (mql.addListener) mql.addListener(onScheme);
    }

    return { apply: apply, resolved: resolved, chooseWallpaper: chooseWallpaper, wallpaperSupport: wallpaperSupport, sniffImage: sniffImage, state: state, palette: palette };
})();

// Re-read the hint after the framework script had a chance to reset attributes.
(function () {
    try {
        var raw = localStorage.getItem('cpui');
        var wall = localStorage.getItem('cpwallimg') || '';
        if (!raw && !wall) return;
        var s = raw ? (JSON.parse(raw) || {}) : {};
        cp.appearance.apply({
            theme: s.theme || 'light',
            buttons: s.buttons || 'solid',
            cards: s.cards || 'line',
            badges: s.badges || 'fill',
            accent: s.accent || 'teal',
            accentHex: s.accentHex || '#0e7490',
            wall: s.wall || 'none',
            wallImage: wall,
            gradient: s.gradient || 'soft'
        });
    } catch (e) { /* ignore */ }
})();
