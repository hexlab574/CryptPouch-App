namespace CryptPouch.App;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		// DropHub is the same singleton the Blazor pages resolve, so a dropped
		// file lands on whichever page is open.
		var drop = IPlatformApplication.Current?.Services.GetService(typeof(Services.DropHub)) as Services.DropHub
			?? new Services.DropHub();
		var window = new Window(new MainPage(drop)) { Title = "CryptPouch" };
		// Desktop first-run size; phones ignore it.
		window.Width = 1180;
		window.Height = 820;
		return window;
	}
}
