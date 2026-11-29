using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class Program
{
    // Keep this in sync with CryptPouch.App's ApplicationDisplayVersion. A new
    // version gets a new cache folder, so an in-place upgrade never overwrites
    // a running copy.
    private const string Version = "2.18.3";
    // Bump this whenever the payload changes without a version bump. The
    // runtime folder is keyed by both, so an older extraction cannot silently
    // serve stale UI from %LOCALAPPDATA%.
    private const string BuildId = "r1";
    private const string CacheKey = Version + "-" + BuildId;
    private const string AppExe = "CryptPouch.App.exe";

    [STAThread]
    private static int Main()
    {
        try
        {
            using var mutex = new Mutex(false, @"Local\CryptPouchLauncher-" + Version);
            if (!mutex.WaitOne(TimeSpan.FromMinutes(3)))
                throw new InvalidOperationException("Another CryptPouch launch is still preparing the runtime.");

            try
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(local))
                    throw new InvalidOperationException("Cannot resolve LocalApplicationData.");

                var runtimeRoot = Path.Combine(local, "CryptPouch", "runtime");
                var appRoot = Path.Combine(runtimeRoot, CacheKey);
                var appPath = Path.Combine(appRoot, AppExe);

                if (!IsComplete(appRoot))
                    Extract(appRoot);

                var start = new ProcessStartInfo(appPath)
                {
                    WorkingDirectory = appRoot,
                    UseShellExecute = true
                };
                Process.Start(start);
                return 0;
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (Exception ex)
        {
            MessageBoxW(IntPtr.Zero, ex.Message, "CryptPouch 启动失败 / failed to start", 0x00000010u);
            return 1;
        }
    }

    private static bool IsComplete(string appRoot)
    {
        // CryptPouch.App.exe is only an apphost (~275 KB); the managed app and
        // its static web assets are the real payload. Check all three plus the
        // marker written by a finished extraction.
        if (!File.Exists(Path.Combine(appRoot, ".ready")))
            return false;
        if (!File.Exists(Path.Combine(appRoot, AppExe)))
            return false;
        var appDll = Path.Combine(appRoot, "CryptPouch.App.dll");
        if (!File.Exists(appDll) || new FileInfo(appDll).Length < 1024)
            return false;
        var index = Path.Combine(appRoot, "wwwroot", "index.html");
        return File.Exists(index) && new FileInfo(index).Length > 0;
    }

    private static void Extract(string appRoot)
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
            ?? throw new InvalidOperationException("Embedded payload.zip is missing.");

        var tempRoot = appRoot + ".tmp-" + Environment.ProcessId;
        if (Directory.Exists(tempRoot))
            Directory.Delete(tempRoot, recursive: true);
        Directory.CreateDirectory(tempRoot);

        try
        {
            using (var archive = new ZipArchive(payload, ZipArchiveMode.Read))
                archive.ExtractToDirectory(tempRoot, overwriteFiles: true);

            // The marker is only written after every file has landed; a crash
            // midway leaves a .tmp-* folder that the next launch discards.
            File.WriteAllText(Path.Combine(tempRoot, ".ready"), CacheKey);

            if (Directory.Exists(appRoot))
                Directory.Delete(appRoot, recursive: true);
            Directory.Move(tempRoot, appRoot);
        }
        catch
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // The next launch will try again; do not hide the real error.
            }
            throw;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
