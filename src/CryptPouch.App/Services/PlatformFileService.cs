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

        /// <summary>
        /// Turns a typed, pasted or dropped path into the same shape the picker
        /// returns. Drops and pastes routinely arrive with surrounding quotes or
        /// a stray trailing space, so those come off before the existence check.
        /// </summary>
        public PickedFile FromPath(string? raw)
        {
            var text = (raw ?? "").Trim().Trim('"').Trim();
            if (string.IsNullOrEmpty(text))
                throw new InvalidOperationException("Path is empty");

            var full = Path.GetFullPath(text);
            if (Directory.Exists(full))
                throw new InvalidOperationException($"That path is a folder: {full}");
            if (!File.Exists(full))
                throw new InvalidOperationException($"File not found: {full}");

            return new PickedFile(full, Path.GetFileName(full), new FileInfo(full).Length);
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

        /// <summary>
        /// Windows "save as" dialog for the output path. The picker creates the
        /// file empty; the crypto core then writes over it.
        /// </summary>
        public async Task<string?> PickSaveFileAsync(string suggestedName)
        {
#if WINDOWS
            var ext = Path.GetExtension(suggestedName);
            if (string.IsNullOrEmpty(ext))
                ext = ".cp";

            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName),
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeChoices.Add("CryptPouch", new List<string> { ext });
            AttachToWindow(picker);

            var file = await picker.PickSaveFileAsync();
            return file?.Path;
#else
            // Android writes through the system save dialog after the fact.
            return await Task.FromResult<string?>(null);
#endif
        }

        /// <summary>Windows folder picker: the result keeps the source file name.</summary>
        public async Task<string?> PickFolderAsync()
        {
#if WINDOWS
            var picker = new Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop
            };
            picker.FileTypeFilter.Add("*");
            AttachToWindow(picker);

            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
#else
            return await Task.FromResult<string?>(null);
#endif
        }

#if WINDOWS
        /// <summary>
        /// WinRT pickers are not modal to anything by default; without an owner
        /// HWND they open behind the app or fail outright.
        /// </summary>
        private static void AttachToWindow(object picker)
        {
            var native = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?
                .Handler?.PlatformView as Microsoft.UI.Xaml.Window;
            if (native is null)
                return;

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(native);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        }
#endif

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
