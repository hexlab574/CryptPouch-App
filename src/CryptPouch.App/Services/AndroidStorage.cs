using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

#if ANDROID
using Android.App;
using Android.Content;
using Android.Provider;
using Microsoft.Maui.ApplicationModel;
#endif

namespace CryptPouch.App.Services
{
    /// <summary>
    /// Android storage access through the system document pickers (SAF).
    /// The crypto core needs real file paths, so a chosen folder is imported into
    /// the app sandbox and a finished volume is written to wherever the user picks
    /// in the "save to" dialog. No MANAGE_EXTERNAL_STORAGE, no legacy permissions.
    /// </summary>
    internal static class AndroidStorage
    {
#if ANDROID
        private const int RequestPickFolder = 4001;
        private const int RequestCreateDocument = 4002;

        private static TaskCompletionSource<string?>? _folderTcs;
        private static TaskCompletionSource<string?>? _createTcs;

        /// <summary>Called from MainActivity.OnActivityResult; true when the request was ours.</summary>
        public static bool HandleResult(int requestCode, Result resultCode, Intent? data)
        {
            if (requestCode != RequestPickFolder && requestCode != RequestCreateDocument)
                return false;

            var tcs = requestCode == RequestPickFolder ? _folderTcs : _createTcs;
            if (requestCode == RequestPickFolder)
                _folderTcs = null;
            else
                _createTcs = null;

            var uri = resultCode == Result.Ok ? data?.Data?.ToString() : null;
            tcs?.TrySetResult(uri);
            return true;
        }

        /// <summary>Opens the system folder picker; returns the tree URI or null when cancelled.</summary>
        public static Task<string?> PickFolderAsync()
        {
            var activity = Platform.CurrentActivity;
            if (activity is null)
                return Task.FromResult<string?>(null);
            if (_folderTcs is not null)
                return _folderTcs.Task;

            _folderTcs = new TaskCompletionSource<string?>();
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission);
            activity.StartActivityForResult(intent, RequestPickFolder);
            return _folderTcs.Task;
        }

        /// <summary>Opens the system "save as" dialog; returns the target document URI or null.</summary>
        public static Task<string?> PickSaveTargetAsync(string displayName, string mimeType)
        {
            var activity = Platform.CurrentActivity;
            if (activity is null)
                return Task.FromResult<string?>(null);
            if (_createTcs is not null)
                return _createTcs.Task;

            _createTcs = new TaskCompletionSource<string?>();
            var intent = new Intent(Intent.ActionCreateDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType(mimeType);
            intent.PutExtra(Intent.ExtraTitle, displayName);
            activity.StartActivityForResult(intent, RequestCreateDocument);
            return _createTcs.Task;
        }

        /// <summary>Copies a finished file into the document the user picked, then returns the display path.</summary>
        public static async Task<bool> WriteToUriAsync(string documentUri, string sourcePath)
        {
            var resolver = Platform.AppContext.ContentResolver;
            if (resolver is null)
                return false;

            var uri = Android.Net.Uri.Parse(documentUri);
            if (uri is null)
                return false;

            await using var output = resolver.OpenOutputStream(uri);
            if (output is null)
                return false;

            await using var input = File.OpenRead(sourcePath);
            await input.CopyToAsync(output);
            output.Flush();
            return true;
        }

        /// <summary>
        /// Walks a document tree and copies every readable file into <paramref name="destinationDirectory"/>.
        /// Sub-folders keep their relative layout so batch / pack behave like on desktop.
        /// </summary>
        public static async Task<(int Files, long Bytes)> ImportTreeAsync(string treeUriText,
            string destinationDirectory, Action<string>? report, CancellationToken ct = default)
        {
            var resolver = Platform.AppContext.ContentResolver;
            if (resolver is null)
                return (0, 0);

            var treeUri = Android.Net.Uri.Parse(treeUriText);
            if (treeUri is null)
                return (0, 0);

            try
            {
                var takeFlags = ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission;
                Platform.CurrentActivity?.ContentResolver?.TakePersistableUriPermission(treeUri, takeFlags);
            }
            catch
            {
                // Some providers do not offer persistable grants; the read flags still hold for this session.
            }

            var treeId = DocumentsContract.GetTreeDocumentId(treeUri);
            if (string.IsNullOrEmpty(treeId))
                return (0, 0);

            Directory.CreateDirectory(destinationDirectory);

            var stack = new Stack<(string DocId, string Relative)>();
            stack.Push((treeId!, ""));

            var files = 0;
            long bytes = 0;

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (docId, relative) = stack.Pop();
                var childrenUri = DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, docId);
                if (childrenUri is null)
                    continue;

                var cursor = resolver.Query(childrenUri,
                    new[] { "document_id", "display_name", "mime_type", "_size" }, null, null, null);
                if (cursor is null)
                    continue;

                try
                {
                    var idIndex = cursor.GetColumnIndex("document_id");
                    var nameIndex = cursor.GetColumnIndex("display_name");
                    var mimeIndex = cursor.GetColumnIndex("mime_type");
                    var sizeIndex = cursor.GetColumnIndex("_size");

                    while (cursor.MoveToNext())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (idIndex < 0)
                            break;

                        var childId = cursor.GetString(idIndex);
                        if (string.IsNullOrEmpty(childId))
                            continue;

                        var name = nameIndex >= 0 ? cursor.GetString(nameIndex) : null;
                        var mime = mimeIndex >= 0 ? cursor.GetString(mimeIndex) : null;
                        name = string.IsNullOrWhiteSpace(name) ? "item" : name;

                        if (string.Equals(mime, "vnd.android.document/directory", StringComparison.Ordinal))
                        {
                            var childRelative = Path.Combine(relative, PlatformFileService.Sanitize(name));
                            stack.Push((childId!.TrimEnd('/'), childRelative));
                            continue;
                        }

                        var childUri = DocumentsContract.BuildDocumentUriUsingTree(treeUri, childId);
                        if (childUri is null)
                            continue;

                        var folder = Path.Combine(destinationDirectory, relative);
                        Directory.CreateDirectory(folder);

                        var target = UniqueTarget(folder, PlatformFileService.Sanitize(name));
                        try
                        {
                            await using var input = resolver.OpenInputStream(childUri);
                            if (input is null)
                                continue;

                            await using var output = File.Create(target);
                            await input.CopyToAsync(output, ct);
                        }
                        catch (Exception ex)
                        {
                            report?.Invoke($"skip {name}: {ex.Message}");
                            continue;
                        }

                        files++;
                        bytes += new FileInfo(target).Length;
                        report?.Invoke(relative.Length == 0 ? name : Path.Combine(relative, name));
                    }
                }
                finally
                {
                    cursor.Close();
                }
            }

            return (files, bytes);
        }

        /// <summary>
        /// Android 10+: drop a finished file into the public Downloads/CryptPouch folder
        /// through MediaStore, so it shows up in any file manager without extra permissions.
        /// Returns the human-readable location, or null on older Android / failure.
        /// </summary>
        public static async Task<string?> PublishToDownloadsAsync(string sourcePath, string displayName, string mimeType)
        {
            // Downloads collection only exists from Android 10; the caller falls back
            // to the sandbox + "save to device" picker on anything older.
            if (!OperatingSystem.IsAndroidVersionAtLeast(29))
                return null;

            var resolver = Platform.AppContext.ContentResolver;
            if (resolver is null)
                return null;

            const string relativePath = "Download/CryptPouch/";

            try
            {
                var name = displayName;
                var stem = Path.GetFileNameWithoutExtension(displayName);
                var ext = Path.GetExtension(displayName);
                for (var i = 2; i < 500 && DownloadsNameTaken(resolver, relativePath, name); i++)
                    name = $"{stem}-{i}{ext}";

                var values = new Android.Content.ContentValues();
                values.Put(MediaStore.IMediaColumns.DisplayName, name);
                values.Put(MediaStore.IMediaColumns.MimeType, mimeType);
                values.Put(MediaStore.IMediaColumns.RelativePath, relativePath);

                var target = resolver.Insert(MediaStore.Downloads.ExternalContentUri, values);
                if (target is null)
                    return null;

                try
                {
                    await using var output = resolver.OpenOutputStream(target);
                    if (output is null)
                    {
                        resolver.Delete(target, null, null);
                        return null;
                    }

                    await using var input = File.OpenRead(sourcePath);
                    await input.CopyToAsync(output);
                    output.Flush();
                }
                catch
                {
                    try { resolver.Delete(target, null, null); } catch { }
                    return null;
                }

                return "Download/CryptPouch/" + name;
            }
            catch
            {
                // MediaStore refuses on some providers; the caller falls back to the sandbox.
                return null;
            }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
        private static bool DownloadsNameTaken(ContentResolver resolver, string relativePath, string name)
        {
            var cursor = resolver.Query(MediaStore.Downloads.ExternalContentUri,
                new[] { MediaStore.IMediaColumns.DisplayName },
                "relative_path=? AND display_name=?", new[] { relativePath, name }, null);
            if (cursor is null)
                return false;
            try
            {
                return cursor.Count > 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                cursor.Close();
            }
        }

        private static string UniqueTarget(string folder, string name)
        {
            var target = Path.Combine(folder, name);
            if (!File.Exists(target))
                return target;

            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (var i = 2; i < 10_000; i++)
            {
                var candidate = Path.Combine(folder, $"{stem}-{i}{ext}");
                if (!File.Exists(candidate))
                    return candidate;
            }
            return Path.Combine(folder, Guid.NewGuid().ToString("N") + ext);
        }
#else
        public static bool HandleResult(int requestCode, object? resultCode, object? data) => false;

        public static Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

        public static Task<string?> PickSaveTargetAsync(string displayName, string mimeType) => Task.FromResult<string?>(null);

        public static Task<bool> WriteToUriAsync(string documentUri, string sourcePath) => Task.FromResult(false);

        public static Task<string?> PublishToDownloadsAsync(string sourcePath, string displayName, string mimeType)
            => Task.FromResult<string?>(null);

        public static Task<(int Files, long Bytes)> ImportTreeAsync(string treeUriText, string destinationDirectory,
            Action<string>? report, CancellationToken ct = default) => Task.FromResult<(int, long)>((0, 0L));
#endif
    }
}
