using CryptPouch.App.Services;
using System.Runtime.InteropServices;

namespace CryptPouch.App;

public partial class MainPage : ContentPage
{
	private readonly DropHub _drop;

	public MainPage(DropHub drop)
	{
		InitializeComponent();
		_drop = drop;
	}

#if WINDOWS
	private Microsoft.UI.Xaml.Controls.WebView2? _webView;
	private bool _dropHooked;
	private bool _messageHooked;
	private bool _hookedLogged;
	private bool _hovering;

	protected override void OnHandlerChanged()
	{
		base.OnHandlerChanged();
		if (blazorWebView.Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement platform)
			return;

		platform.Loaded += (_, _) => HookDrop(platform);
		platform.LayoutUpdated += OnLayoutUpdated;
	}

	private void OnLayoutUpdated(object? sender, object e)
	{
		// Retried until the WebView exists and its CoreWebView2 is initialised;
		// MAUI creates both after the first layout pass, and CoreWebView2 can
		// arrive a pass later still.
		if ((_dropHooked && _messageHooked) || sender is not Microsoft.UI.Xaml.FrameworkElement platform)
			return;

		if (HookDrop(platform))
		{
			platform.LayoutUpdated -= OnLayoutUpdated;
		}
	}

	/// <summary>
	/// A dropped file has to be resolved natively. The browser turns a drop into a
	/// DOM event whose File object carries a name and bytes but no path, and the
	/// crypto core streams from a path, so the drop is handed back to the host.
	/// </summary>
	private bool HookDrop(Microsoft.UI.Xaml.FrameworkElement platform)
	{
		var view = FindWebView2(platform);
		if (view is null)
			return false;

		if (!_dropHooked)
		{
			_webView = view;

			// Secondary route: if some host build ever delivers the drop to XAML
			// instead of to the web content, the same handoff happens here.
			Accept(view);
			if (view.Parent is Microsoft.UI.Xaml.FrameworkElement parent)
				Accept(parent);

			// CoreWebView2 is created asynchronously; this is the signal that it
			// exists and can carry the message channel.
			try
			{
				view.CoreWebView2Initialized += (_, _) => TryHookMessage();
			}
			catch (Exception ex)
			{
				Log("CoreWebView2Initialized subscribe failed: " + ex.Message);
			}

			_dropHooked = true;
		}

		// WinUI delivers an external drop to the WebView2, never to the XAML
		// elements around it, and the WinUI WebView2 control has no public switch
		// to change that. The supported route is therefore the page itself: it
		// posts the DOM File objects to the host, and CoreWebView2 hands them back
		// as CoreWebView2File carrying the real path.
		TryHookMessage();

		if (!_hookedLogged && _messageHooked)
		{
			_hookedLogged = true;
			Log("drop hook attached (webMessage=True)");
		}

		return _messageHooked;
	}

	private bool TryHookMessage()
	{
		if (_messageHooked || _webView is null)
			return _messageHooked;

		try
		{
			var core = _webView.CoreWebView2;
			if (core is null)
				return false;

			core.WebMessageReceived += OnWebMessage;
			_messageHooked = true;
			Log("web message channel hooked");
		}
		catch (Exception ex)
		{
			Log("WebMessageReceived hook failed: " + ex.Message);
		}

		return _messageHooked;
	}

	private bool Accept(Microsoft.UI.Xaml.UIElement element)
	{
		try
		{
			element.AllowDrop = true;
			element.DragOver += OnDragOver;
			element.DragLeave += OnDragLeave;
			element.Drop += OnXamlDrop;
			return true;
		}
		catch (Exception ex)
		{
			Log($"accept failed on {element.GetType().Name}: {ex.Message}");
			return false;
		}
	}

	/// <summary>
	/// The page posts a drop as a WebMessage carrying the DOM File objects; the
	/// additional objects come back as CoreWebView2File, which is the only API
	/// that exposes the real path of a file dropped on the WebView.
	/// </summary>
	private void OnWebMessage(Microsoft.Web.WebView2.Core.CoreWebView2 sender,
		Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs args)
	{
		string raw;
		try
		{
			raw = args.TryGetWebMessageAsString();
		}
		catch
		{
			return;
		}

		// Blazor's own interop rides the same channel; only the drop envelope is
		// ours, and everything else is left alone.
		if (string.IsNullOrEmpty(raw) || !raw.Contains("\"cp-drop\"", StringComparison.Ordinal))
			return;

		try
		{
			using var doc = System.Text.Json.JsonDocument.Parse(raw);
			var root = doc.RootElement;
			if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
				return;
			if (!root.TryGetProperty("kind", out var kind) ||
			    kind.ValueKind != System.Text.Json.JsonValueKind.String ||
			    !string.Equals(kind.GetString(), "cp-drop", StringComparison.Ordinal))
				return;

			var x = root.TryGetProperty("x", out var xe) && xe.ValueKind == System.Text.Json.JsonValueKind.Number
				? xe.GetDouble()
				: -1;
			var y = root.TryGetProperty("y", out var ye) && ye.ValueKind == System.Text.Json.JsonValueKind.Number
				? ye.GetDouble()
				: -1;

			var paths = new List<string>();
			foreach (var item in args.AdditionalObjects ?? Array.Empty<object>())
			{
				if (item is Microsoft.Web.WebView2.Core.CoreWebView2File file && !string.IsNullOrEmpty(file.Path))
					paths.Add(file.Path);
			}

			Log($"dropped {paths.Count} path(s) at {x:F0},{y:F0}: {string.Join(" | ", paths)}");
			HideStrayDragImages();
			if (paths.Count == 0)
				return;

			Deliver(paths, x, y);
		}
		catch (Exception ex)
		{
			Log("web message failed: " + ex.Message);
		}
	}

	private void OnDragOver(object? sender, Microsoft.UI.Xaml.DragEventArgs e)
	{
		if (!HasFiles(e))
			return;

		e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
		try
		{
			e.DragUIOverride.Caption = "释放以读取路径 / drop to read the path";
			e.DragUIOverride.IsCaptionVisible = true;
			e.DragUIOverride.IsGlyphVisible = true;
		}
		catch
		{
			// The drag visual is decoration; never let it block the drop.
		}

		e.Handled = true;

		// DragOver fires for every pointer move, so the page is told once per
		// drag rather than on every pixel.
		if (!_hovering)
		{
			_hovering = true;
			Run("cp.drop.hover(true)");
		}
	}

	private void OnDragLeave(object? sender, Microsoft.UI.Xaml.DragEventArgs e)
	{
		// A drag that leaves the window can strand the WebView2 drag image, and
		// this is the only notification the app gets for that gesture.
		HideStrayDragImages();

		if (!_hovering)
			return;

		_hovering = false;
		Run("cp.drop.hover(false)");
	}

	private void OnXamlDrop(object? sender, Microsoft.UI.Xaml.DragEventArgs e)
	{
		e.Handled = true;
		// Answering the drop with the same effect that DragOver announced is what
		// ends the shell's drag loop cleanly.
		e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
		_hovering = false;
		Run("cp.drop.hover(false)");
		HideStrayDragImages();

		if (!HasFiles(e))
			return;

		// The drag arguments are only valid while this handler runs, so the
		// pointer position is read now and the item list is taken under a
		// deferral.
		var point = _webView is null ? default(Windows.Foundation.Point) : e.GetPosition(_webView);
		var deferral = e.GetDeferral();
		_ = ResolveAsync(e, point, deferral);
		_ = CompleteIfStuckAsync(deferral);
	}

	/// <summary>
	/// The drop loop belongs to the shell, so a drop that never completes its
	/// deferral keeps Explorer waiting and leaves the drag image on screen. This
	/// releases the deferral anyway once the item query has had its chance.
	/// </summary>
	private static async Task CompleteIfStuckAsync(Microsoft.UI.Xaml.DragOperationDeferral deferral)
	{
		await Task.Delay(3000);
		try { deferral.Complete(); }
		catch { /* already completed by the normal path */ }
	}

	private async Task ResolveAsync(Microsoft.UI.Xaml.DragEventArgs e, Windows.Foundation.Point point,
		Microsoft.UI.Xaml.DragOperationDeferral deferral)
	{
		try
		{
			var paths = new List<string>();
			foreach (var item in await e.DataView.GetStorageItemsAsync())
			{
				switch (item)
				{
					case Windows.Storage.StorageFile file when !string.IsNullOrEmpty(file.Path):
						paths.Add(file.Path);
						break;
					// A folder is a legitimate answer for the output field; the page
					// rejects it for the source field with a readable message.
					case Windows.Storage.StorageFolder folder when !string.IsNullOrEmpty(folder.Path):
						paths.Add(folder.Path);
						break;
				}
			}

			Log($"xaml drop {paths.Count} item(s): {string.Join(" | ", paths)}");
			if (paths.Count > 0)
				Deliver(paths, point.X, point.Y);
		}
		catch (Exception ex)
		{
			Log("xaml drop failed: " + ex.Message);
		}
		finally
		{
			try { deferral.Complete(); }
			catch { /* the drag is already gone */ }
			HideStrayDragImages();
		}
	}

	/// <summary>
	/// The WebView2 runtime answers an incoming drag with an OLE drag image of its
	/// own, and that image window is left visible when the gesture ends: it stays
	/// on screen after the drop, over the page and over other windows, until the
	/// app exits. It is a numbered "SysDragImage" window inside the WebView2 child
	/// process, created by the runtime rather than by this app, so it is only ever
	/// removed from the outside - which is what this does once a drag is over.
	/// </summary>
	private static void HideStrayDragImages()
	{
		try
		{
			var hidden = StrayDragImage.Hide(Environment.ProcessId);
			if (hidden > 0)
				Log($"hid {hidden} stray drag image window(s)");
		}
		catch (Exception ex)
		{
			Log("drag image cleanup failed: " + ex.Message);
		}
	}

	/// <summary>
	/// Finds system drag images owned by this app's own WebView2 processes and
	/// hides them. Windows are matched only for descendants of this process, so a
	/// drag from Explorer or from another app is never touched.
	/// </summary>
	private static class StrayDragImage
	{
		private const string SysDragImageClass = "SysDragImage";
		private const uint SnapshotProcesses = 0x00000002;

		private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

		[DllImport("user32.dll")]
		private static extern bool EnumWindows(EnumProc callback, IntPtr param);

		[DllImport("user32.dll", CharSet = CharSet.Unicode)]
		private static extern int GetClassNameW(IntPtr hwnd, [Out] char[] name, int max);

		[DllImport("user32.dll")]
		private static extern bool IsWindowVisible(IntPtr hwnd);

		[DllImport("user32.dll")]
		private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

		[DllImport("user32.dll")]
		private static extern bool ShowWindow(IntPtr hwnd, int command);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
		private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

		[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
		private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool CloseHandle(IntPtr handle);

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct ProcessEntry
		{
			public uint Size;
			public uint Usage;
			public uint ProcessId;
			public IntPtr DefaultHeapId;
			public uint ModuleId;
			public uint Threads;
			public uint ParentProcessId;
			public int PriorityClassBase;
			public uint Flags;
			[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
		}

		public static int Hide(int rootProcessId)
		{
			var own = OwnProcessTree(rootProcessId);
			if (own.Count == 0)
				return 0;

			var hidden = 0;
			EnumWindows((hwnd, _) =>
			{
				if (!IsWindowVisible(hwnd))
					return true;

				var name = new char[64];
				if (GetClassNameW(hwnd, name, name.Length) == 0)
					return true;
				var length = 0;
				while (length < name.Length && name[length] != '\0')
					length++;
				if (!string.Equals(new string(name, 0, length), SysDragImageClass, StringComparison.Ordinal))
					return true;

				GetWindowThreadProcessId(hwnd, out var owner);
				if (!own.Contains(owner))
					return true;

				if (ShowWindow(hwnd, 0) || !IsWindowVisible(hwnd))
					hidden++;
				return true;
			}, IntPtr.Zero);
			return hidden;
		}

		private static HashSet<uint> OwnProcessTree(int rootProcessId)
		{
			var parentOf = new Dictionary<uint, uint>();
			var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
			if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
				return new HashSet<uint>();

			try
			{
				var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
				if (Process32FirstW(snapshot, ref entry))
				{
					do
					{
						parentOf[entry.ProcessId] = entry.ParentProcessId;
					}
					while (Process32NextW(snapshot, ref entry));
				}
			}
			finally
			{
				CloseHandle(snapshot);
			}

			var tree = new HashSet<uint> { (uint)rootProcessId };
			var changed = true;
			while (changed)
			{
				changed = false;
				foreach (var pair in parentOf)
				{
					if (tree.Contains(pair.Key) || !tree.Contains(pair.Value))
						continue;
					tree.Add(pair.Key);
					changed = true;
				}
			}
			tree.Remove((uint)rootProcessId);
			return tree;
		}
	}

	private void Deliver(IReadOnlyList<string> paths, double x, double y)
	{
		var json = System.Text.Json.JsonSerializer.Serialize(paths);
		Run($"cp.drop.deliver({json}, {x:F0}, {y:F0})");
	}

	private static bool HasFiles(Microsoft.UI.Xaml.DragEventArgs e)
		=> e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);

	private static Microsoft.UI.Xaml.Controls.WebView2? FindWebView2(Microsoft.UI.Xaml.DependencyObject root)
	{
		if (root is Microsoft.UI.Xaml.Controls.WebView2 found)
			return found;

		var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
		for (var i = 0; i < count; i++)
		{
			var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
			var hit = FindWebView2(child);
			if (hit is not null)
				return hit;
		}
		return null;
	}

	private void Run(string script)
	{
		var view = _webView;
		var core = view?.CoreWebView2;
		if (view is null || core is null)
		{
			Log("script skipped, no CoreWebView2: " + Preview(script));
			return;
		}

		var queued = view.DispatcherQueue.TryEnqueue(async () =>
		{
			try
			{
				// Awaiting the result is what separates "the page never ran the
				// script" from "the page ran it and refused the path".
				var result = await core.ExecuteScriptAsync(script);
				Log($"script ok -> {result}: {Preview(script)}");
			}
			catch (Exception ex)
			{
				Log($"script failed ({ex.GetType().Name}: {ex.Message}): {Preview(script)}");
			}
		});

		if (!queued)
			Log("script not queued: " + Preview(script));
	}

	private static string Preview(string script)
		=> script.Length <= 160 ? script : script.Substring(0, 160);

	/// <summary>
	/// A one-line trace of what the drop actually saw. Dragging from Explorer
	/// cannot be scripted, so this file is the only way to tell "nothing reached
	/// the app" apart from "the page ignored the path".
	/// </summary>
	private static void Log(string line)
	{
		try
		{
			var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptPouch");
			Directory.CreateDirectory(dir);
			var file = Path.Combine(dir, "drop.log");
			if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
				File.Delete(file);
			File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff}  {line}{Environment.NewLine}");
		}
		catch
		{
			// Diagnostics must never break the drop itself.
		}
	}
#endif
}
