using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;

namespace CryptPouch.App.Services;

/// <summary>
/// Clipboard access through the platform API instead of the WebView: JSInterop
/// calls land outside the user gesture, so Android and some WebView builds
/// silently reject navigator.clipboard. Optionally clears the entry again after
/// a delay, but only if it still holds exactly what we put there.
/// </summary>
public static class ClipboardService
{
    public const int AutoClearSeconds = 30;

    private static CancellationTokenSource? _pending;

    public static async Task<bool> CopyAsync(string? text, bool autoClear = false)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        try
        {
            await MainThread.InvokeOnMainThreadAsync(() => Clipboard.Default.SetTextAsync(text));
        }
        catch
        {
            return false;
        }

        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;

        if (autoClear && AutoClearEnabled)
        {
            var cts = new CancellationTokenSource();
            _pending = cts;
            _ = ClearAfterDelayAsync(text, cts.Token);
        }

        return true;
    }

    // The switch lives in AppState so the settings page owns the policy.
    private static bool AutoClearEnabled => AppState.ClipAutoClear;

    /// <summary>
    /// Clear the clipboard only when it still holds one of the values this page
    /// just produced. Used when switching the encrypt/decrypt mode, where the
    /// previous plaintext or ciphertext must not linger in the clipboard.
    /// </summary>
    public static async Task ClearIfMatchesAsync(params string?[] values)
    {
        var candidates = values.Where(v => !string.IsNullOrEmpty(v)).ToArray();
        if (candidates.Length == 0)
            return;

        try
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                string? current = null;
                try
                {
                    current = await Clipboard.Default.GetTextAsync();
                }
                catch
                {
                    return;
                }

                if (!string.IsNullOrEmpty(current) && candidates.Contains(current))
                {
                    await Clipboard.Default.SetTextAsync(string.Empty);
                    _pending?.Cancel();
                }
            });
        }
        catch
        {
            // Clipboard housekeeping must never block the mode switch.
        }
    }

    private static async Task ClearAfterDelayAsync(string copied, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(AutoClearSeconds), token);
        }
        catch
        {
            return;
        }

        try
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                string? current = null;
                try
                {
                    current = await Clipboard.Default.GetTextAsync();
                }
                catch
                {
                    // Reading the clipboard in the background is restricted on
                    // recent Android; leaving the entry alone is the safe path.
                    return;
                }

                if (!string.IsNullOrEmpty(current) && current == copied)
                    await Clipboard.Default.SetTextAsync(string.Empty);
            });
        }
        catch
        {
            // Never surface clipboard housekeeping to the user.
        }
    }
}
