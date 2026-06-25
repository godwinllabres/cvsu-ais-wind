using CvSU.Ais.Desktop.Services;
using CvSU.Ais.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace CvSU.Ais.Desktop;

public partial class App : Application
{
	private readonly IServiceProvider _services;

	public App(IServiceProvider services)
	{
		InitializeComponent();
		_services = services;
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		// Rehydrate SSO tokens from SecureStorage before choosing the start page. Without this,
		// a restart loses the in-memory token → no Bearer sent → the first API call 401s with no
		// silent refresh (the "Unauthorized" seen on Collections). The keystore read is fast; a
		// brief block at startup is acceptable here.
		var session = _services.GetRequiredService<Session>();
		session.RestoreAsync().GetAwaiter().GetResult();

		// Already authenticated (valid token restored) → go straight to the app; otherwise sign in.
		Page root = session.IsTokenMode
			? new AppShell()
			: _services.GetRequiredService<LoginPage>();

		return new Window(root)
		{
			Title = "CvSU AIS Desktop",
			Width = 1100,
			Height = 800,
			MinimumWidth = 800,
			MinimumHeight = 600,
		};
	}
}