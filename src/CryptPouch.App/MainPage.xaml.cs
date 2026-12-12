using CryptPouch.App.Services;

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
		if (_dropHooked || sender is not Microsoft.UI.Xaml.FrameworkElement platform)
			return;

		if (HookDrop(platform))
		{
			platform.LayoutUpdated -= OnLayoutUpdated;
		}
	}

	/// <summary>
	/// Drag and drop has to be handled natively: the web layer only receives
	/// File objects, which never carry a real path, and the crypto core streams
	/// from a path. So the WebView2 element accepts the drop itself and pushes
	/// the resolved paths into the Blazor side through cp.drop.
	/// </summary>
	private bool HookDrop(Microsoft.UI.Xaml.DependencyObject root)
	{
		var view = FindWebView2(root);
		if (view is null)
			return false;

		_webView = view;
		_dropHooked = true;

		view.AllowDrop = true;

		view.DragOver += (_, e) =>
		{
			if (!HasFiles(e))
				return;
			e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
			e.DragUIOverride.Caption = "释放以读取路径 / drop to read the path";
			e.DragUIOverride.IsCaptionVisible = true;
			e.DragUIOverride.IsGlyphVisible = true;
			e.Handled = true;
			Run("cp.drop.hover(true)");
			Log("dragover");
		};

		view.DragLeave += (_, _) =>
		{
			Run("cp.drop.hover(false)");
			Log("dragleave");
		};

		view.Drop += async (_, e) =>
		{
			e.Handled = true;
			Run("cp.drop.hover(false)");
			if (!HasFiles(e))
			{
				Log("drop without storage items");
				return;
			}

			try
			{
				var items = await e.DataView.GetStorageItemsAsync();
				var paths = new List<string>();
				foreach (var item in items)
				{
					if (item is Windows.Storage.StorageFile file && !string.IsNullOrEmpty(file.Path))
						paths.Add(file.Path);
				}

				Log($"drop {paths.Count} file(s): {string.Join(" | ", paths)}");
				if (paths.Count == 0)
					return;

				var json = System.Text.Json.JsonSerializer.Serialize(paths);
				// Where the pointer let go, so the page can fill the field the user
				// aimed at instead of always the first one.
				var point = e.GetPosition(view);
				Run($"cp.drop.deliver({json}, {point.X:F0}, {point.Y:F0})");
			}
			catch (Exception ex)
			{
				Log("drop failed: " + ex.Message);
			}
		};

		Log("drop hook attached");
		return true;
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
		var core = _webView?.CoreWebView2;
		if (core is null)
			return;
		_webView!.DispatcherQueue.TryEnqueue(() =>
		{
			try { _ = core.ExecuteScriptAsync(script); }
			catch { /* the view may be tearing down */ }
		});
	}

	/// <summary>
	/// A one-line trace of what the native drop actually saw. Dragging from
	/// Explorer cannot be scripted, so this file is the only way to tell
	/// "the hook never fired" apart from "the page ignored the path".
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