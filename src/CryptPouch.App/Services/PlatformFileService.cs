using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Storage;

namespace CryptPouch.App.Services
{
    public sealed record PickedFile(string Path, string Name, long Size);

    /// <summary>
    /// Bridges the Blazor layer to the device file system. On Android the picker
    /// hands back a content:// URI, so anything that is not directly readable is
    /// copied into the app cache first - the crypto core needs a real path.
    /// </summary>
    public sealed class PlatformFileService
    {
        public string CacheDirectory => Path.Combine(FileSystem.CacheDirectory, "CryptPouch");

        public string OutputDirectory
        {
            get
            {
                var dir = Path.Combine(FileSystem.AppDataDirectory, "CryptPouch", "out");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public string SandboxDirectory
        {
            get
            {
                var dir = Path.Combine(FileSystem.AppDataDirectory, "CryptPouch", "inbox");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public async Task<PickedFile?> PickAsync(string title)
        {
            var options = new PickOptions { PickerTitle = title };
            var picked = await FilePicker.Default.PickAsync(options);
            if (picked is null)
                return null;

            return await MaterializeAsync(picked);
        }

        /// <summary>Multi-select picker: one go for a whole batch on Android.</summary>
        public async Task<IReadOnlyList<PickedFile>> PickManyAsync(string title)
        {
            var options = new PickOptions { PickerTitle = title };
            var picked = await FilePicker.Default.PickMultipleAsync(options);
            var result = new List<PickedFile>();
            foreach (var item in picked)
            {
                var materialized = await MaterializeAsync(item);
                if (materialized is not null)
                    result.Add(materialized);
            }
            return result;
        }

        private async Task<PickedFile?> MaterializeAsync(FileResult picked)
        {
            var path = picked.FullPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Directory.CreateDirectory(CacheDirectory);
                var target = Path.Combine(CacheDirectory, Sanitize(picked.FileName));
                await using var source = await picked.OpenReadAsync();
                await using var destination = File.Create(target);
                await source.CopyToAsync(destination);
                path = target;
            }

            var size = new FileInfo(path).Length;
            return new PickedFile(path, picked.FileName, size);
        }

        /// <summary>
        /// Android: pick a folder with the system picker and copy everything readable
        /// into the sandbox, so batch / pack can run on a real folder. No-op elsewhere.
        /// </summary>
        public async Task<(int Files, long Bytes)> ImportFolderAsync(string destination, Action<string>? report,
            CancellationToken ct = default)
        {
            var uri = await AndroidStorage.PickFolderAsync();
            if (uri is null)
                return (0, 0);
            return await AndroidStorage.ImportTreeAsync(uri, destination, report, ct);
        }

        /// <summary>
        /// Android: hand a finished file to the system "save as" dialog so it lands in
        /// Downloads / Drive / anywhere the user can actually browse. Null if cancelled.
        /// </summary>
        public async Task<string?> SaveToDeviceAsync(string sourcePath, string displayName)
        {
            var target = await AndroidStorage.PickSaveTargetAsync(displayName, MimeFor(displayName));
            if (target is null)
                return null;
            return await AndroidStorage.WriteToUriAsync(target, sourcePath) ? target : null;
        }

        private static string MimeFor(string name)
        {
            if (name.EndsWith(".cp", StringComparison.OrdinalIgnoreCase))
                return "application/octet-stream";
            return "application/octet-stream";
        }

        /// <summary>
        /// Android 10+: copy a finished file into the public Downloads/CryptPouch folder so it
        /// is visible in any file manager. Returns the location text, or null if unavailable.
        /// </summary>
        public Task<string?> PublishResultAsync(string sourcePath, string displayName)
            => AndroidStorage.PublishToDownloadsAsync(sourcePath, displayName, MimeFor(displayName));

        /// <summary>Output path next to the default output folder, never overwriting.</summary>
        public string NextOutputPath(string suggestedName)
        {
            var safe = Sanitize(suggestedName);
            var target = Path.Combine(OutputDirectory, safe);
            if (!File.Exists(target))
                return target;

            var stem = Path.GetFileNameWithoutExtension(safe);
            var ext = Path.GetExtension(safe);
            for (var i = 2; i < 10_000; i++)
            {
                var candidate = Path.Combine(OutputDirectory, $"{stem}-{i}{ext}");
                if (!File.Exists(candidate))
                    return candidate;
            }
            throw new InvalidOperationException("Could not find a free output file name");
        }

        /// <summary>
        /// A typed output path may be a folder (someone pastes a directory, or ends it
        /// with a separator). Then the file is named after the source instead of failing
        /// with "access to the path is denied" from the writer.
        /// </summary>
        public string ResolveOutputPath(string raw, string suggestedName)
        {
            var text = (raw ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(text))
                return NextOutputPath(suggestedName);

            var endsWithSeparator = text.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                                    || text.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal);
            if (!endsWithSeparator && !Directory.Exists(text))
                return text;

            var dir = text.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(dir))
                return NextOutputPath(suggestedName);
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch
            {
                // Leave it to the writer to report the real permission error.
                return Path.Combine(dir, Sanitize(suggestedName));
            }

            var target = Path.Combine(dir, Sanitize(suggestedName));
            if (!File.Exists(target))
                return target;

            var stem = Path.GetFileNameWithoutExtension(target);
            var ext = Path.GetExtension(target);
            for (var i = 2; i < 10_000; i++)
            {
                var candidate = Path.Combine(dir, $"{stem}-{i}{ext}");
                if (!File.Exists(candidate))
                    return candidate;
            }
            throw new InvalidOperationException("Could not find a free output file name");
        }

        /// <summary>Hands a finished file to the Android share sheet (no-op elsewhere).</summary>
        public async Task ShareAsync(string path, string title)
        {
            try
            {
                if (!File.Exists(path))
                    return;
                await Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = title,
                    File = new ShareFile(path),
                });
            }
            catch
            {
                // Sharing is a convenience; a device without a share target is fine.
            }
        }

        public static string HumanSize(long bytes)
        {
            if (bytes < 1024)
                return $"{bytes} B";
            if (bytes < 1024 * 1024)
                return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024)
                return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        public static string Sanitize(string name)
        {
            var cleaned = Path.GetFileName(name);
            foreach (var bad in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(bad, '_');
            return string.IsNullOrWhiteSpace(cleaned) ? "file" : cleaned;
        }
    }
}
