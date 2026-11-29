using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace CryptPouch.App.Services
{
    /// <summary>
    /// Tiny key/value store for UI preferences, written as one JSON file under the
    /// app data directory. Maui Preferences relies on packaged application data on
    /// Windows, which an unpackaged build does not have, so a plain file is the
    /// only thing that survives a restart on both Windows and Android.
    /// </summary>
    public static class UiStore
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, string>? _cache;

        private static string FilePath()
        {
            try
            {
                return Path.Combine(FileSystem.AppDataDirectory, "ui-state.json");
            }
            catch
            {
                return Path.Combine(Path.GetTempPath(), "cryptpouch-ui-state.json");
            }
        }

        private static Dictionary<string, string> Load()
        {
            if (_cache != null)
                return _cache;

            var map = new Dictionary<string, string>();
            try
            {
                var path = FilePath();
                if (File.Exists(path))
                {
                    var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                    if (parsed != null)
                        map = parsed;
                }
            }
            catch
            {
                // A corrupt file must not stop the app from starting.
            }

            _cache = map;
            return map;
        }

        public static string GetString(string key, string fallback)
        {
            lock (Gate)
            {
                var value = Load().TryGetValue(key, out var stored) ? stored : null;
                return string.IsNullOrEmpty(value) ? fallback : value;
            }
        }

        public static bool GetBool(string key, bool fallback)
        {
            var value = GetString(key, fallback ? "1" : "0");
            return value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public static void Set(string key, string value)
        {
            lock (Gate)
            {
                var map = Load();
                map[key] = value;
                try
                {
                    var path = FilePath();
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    File.WriteAllText(path, JsonSerializer.Serialize(map));
                }
                catch
                {
                    // Not being able to persist still leaves the value live this session.
                }
            }
        }
    }
}
