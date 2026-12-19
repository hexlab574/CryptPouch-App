using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class Program
{
    // Keep this in sync with CryptPouch.App's ApplicationDisplayVersion. A new
    // version gets a new cache folder, so an in-place upgrade never overwrites
    // a running copy.
    private const string Version = "2.19.2";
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
                // One process only. Two instances share the same WebView2 user
                // data folder, and the second one silently hands back a dead
                // WebView (a blank white window), so hand focus to the running
                // copy instead of starting another.
                var alreadyRunning = ActivateRunningInstance();
                if (alreadyRunning == RunningInstance.Activated)
                    return 0;
                if (alreadyRunning == RunningInstance.Windowless)
                {
                    MessageBoxW(IntPtr.Zero,
                        "CryptPouch 已经在运行，但窗口没有响应。\n请先在任务管理器中结束 CryptPouch.App.exe，然后重新打开。",
                        "CryptPouch", 0x00000030u /* MB_ICONWARNING */);
                    return 1;
                }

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

    private enum RunningInstance
    {
        None,
        Activated,
        Windowless
    }

    private static RunningInstance ActivateRunningInstance()
    {
        // The mutex above only covers preparation, so a second double-click can
        // land while the first child is still booting. Give it a few seconds to
        // put a window up before giving up on it.
        var deadline = Environment.TickCount64 + 10000;
        while (true)
        {
            var processes = Process.GetProcessesByName("CryptPouch.App");
            if (processes.Length == 0)
                return RunningInstance.None;

            foreach (var process in processes)
            {
                try
                {
                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero)
                        continue;
                    if (IsIconic(handle))
                        ShowWindow(handle, SW_RESTORE);
                    SetForegroundWindow(handle);
                    return RunningInstance.Activated;
                }
                catch
                {
                    // A process that exits mid-scan just means no window here.
                }
            }

            if (Environment.TickCount64 >= deadline)
                return RunningInstance.Windowless;
            Thread.Sleep(250);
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

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);
}
