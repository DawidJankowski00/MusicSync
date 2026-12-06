using Microsoft.Extensions.DependencyInjection;

namespace MusicSync.AndroidApp;

public partial class App : Application
{
	public App()
	{
		InitializeComponent();
		// Aplikacja ma zawsze ciemny motyw (czarne tła + pomarańczowy akcent), niezależnie od ustawień systemu.
		UserAppTheme = AppTheme.Dark;
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		return new Window(new AppShell());
	}
}