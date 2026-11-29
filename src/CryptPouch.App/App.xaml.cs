namespace CryptPouch.App;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(new MainPage()) { Title = "CryptPouch" };
		// Desktop first-run size; phones ignore it.
		window.Width = 1180;
		window.Height = 820;
		return window;
	}
}
