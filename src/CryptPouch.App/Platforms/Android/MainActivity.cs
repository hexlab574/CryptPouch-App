using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace CryptPouch.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // Privacy default: refuse screenshots and screen recording until the
        // user turns the switch off in Settings.
        Services.ScreenGuard.Apply(Services.AppState.ScreenGuardEnabled);
    }

    // The system folder / save-as pickers are started by AndroidStorage; route
    // their results back to the pending task instead of dropping them.
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (Services.AndroidStorage.HandleResult(requestCode, resultCode, data))
            return;

        base.OnActivityResult(requestCode, resultCode, data);
    }
}
