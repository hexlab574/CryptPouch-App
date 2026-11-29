namespace CryptPouch.App.Services;

/// <summary>
/// Android only: raises FLAG_SECURE on the activity window so the OS refuses
/// screenshots and screen recording, and keeps the app out of the recent-apps
/// thumbnail. No effect on Windows.
/// </summary>
public static class ScreenGuard
{
    public static void Apply(bool block)
    {
#if ANDROID
        try
        {
            var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var window = activity?.Window;
            if (window is null)
                return;

            if (block)
                window.SetFlags(Android.Views.WindowManagerFlags.Secure, Android.Views.WindowManagerFlags.Secure);
            else
                window.ClearFlags(Android.Views.WindowManagerFlags.Secure);
        }
        catch
        {
            // A missing window must never break startup.
        }
#endif
    }
}
