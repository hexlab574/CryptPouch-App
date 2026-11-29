using CryptPouch.Core;

namespace CryptPouch.App.Services
{
    public sealed record TextHandoffPayload(
        string Text,
        TextContentKind Kind,
        string Method,
        string Key,
        bool Legacy = false);

    /// <summary>
    /// Carries a detected value from the auto-detect tool to the text or
    /// encoding page without putting plaintext in the URL, browser history or
    /// a log.
    /// </summary>
    public static class TextHandoff
    {
        private static readonly object Gate = new();
        private static TextHandoffPayload? _pending;

        public static void Set(string text, TextContentKind kind, string method, string key, bool legacy = false)
        {
            lock (Gate)
                _pending = new TextHandoffPayload(text, kind, method, key, legacy);
        }

        public static TextHandoffPayload? Take()
        {
            lock (Gate)
            {
                var pending = _pending;
                _pending = null;
                return pending;
            }
        }

        public static void Clear()
        {
            lock (Gate)
                _pending = null;
        }
    }
}
