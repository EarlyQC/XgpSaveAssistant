using Microsoft.UI.Xaml;

namespace XgpSaveAssistant.App;

public partial class App : Application
{
	private Window? _window;

	public App()
	{
		InitializeComponent();
	}

	protected override void OnLaunched(LaunchActivatedEventArgs args)
	{
		AppLanguage.Initialize();
		_window = new MainWindow();
		_window.Activate();
	}
}
