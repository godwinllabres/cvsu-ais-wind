using CvSU.Ais.Desktop.Services;
using CvSU.Ais.Desktop.ViewModels;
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

		Page root;
		if (session.IsTokenMode)
		{
			// Returning user: token already valid — prime the cache immediately in the background.
			_ = _services.GetRequiredService<AppStartupService>().PrimeCacheAsync();
			root = new AppShell();
		}
		else
		{
			var login = _services.GetRequiredService<LoginPage>();
			// Fresh sign-in: subscribe via the page's own VM instance (both are transient).
			if (login.BindingContext is LoginViewModel loginVm)
				loginVm.SignedIn += () => _ = _services.GetRequiredService<AppStartupService>().PrimeCacheAsync();
			root = login;
		}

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