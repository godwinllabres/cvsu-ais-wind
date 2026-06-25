using CvSU.Ais.Desktop.ViewModels;

namespace CvSU.Ais.Desktop.Views;

/// <summary>
/// Sign-in screen. Shown as the window's first page; on successful sign-in it asks the
/// host (App) to swap the window root to the main <see cref="AppShell"/>. A simple,
/// dependency-free entrance animation (fade + scale + rise on the card, a soft pulse on the
/// brand badge) using MAUI's built-in animation API — no third-party libraries, per the
/// app's framework-light convention.
/// </summary>
public partial class LoginPage : ContentPage
{
    private readonly LoginViewModel _vm;
    private bool _animated;

    public LoginPage(LoginViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
        _vm.SignedIn += OnSignedIn;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_animated) return;
        _animated = true;
        // Ask Frappe whether "Login with Google" is configured (best-effort; non-blocking).
        _ = _vm.DiscoverProvidersAsync();
        await PlayEntranceAsync();
        // A gentle, indefinite badge pulse so the screen feels alive while idle.
        _ = PulseBadgeAsync();
    }

    /// <summary>Card rises and fades in; the badge scales up just ahead of it.</summary>
    private async Task PlayEntranceAsync()
    {
        Card.Scale = 0.92;
        Card.TranslationY = 16;
        Badge.Scale = 0.6;

        var badgePop = Badge.ScaleToAsync(1.0, 420, Easing.SpringOut);
        var fade = Card.FadeToAsync(1, 380, Easing.CubicOut);
        var rise = Card.TranslateToAsync(0, 0, 420, Easing.CubicOut);
        var grow = Card.ScaleToAsync(1.0, 420, Easing.CubicOut);
        await Task.WhenAll(badgePop, fade, rise, grow);
    }

    /// <summary>Soft, slow breathing pulse on the brand badge while the page is shown.</summary>
    private async Task PulseBadgeAsync()
    {
        while (Badge is not null && IsLoaded)
        {
            await Badge.ScaleToAsync(1.06, 1100, Easing.SinInOut);
            await Badge.ScaleToAsync(1.00, 1100, Easing.SinInOut);
        }
    }

    private void OnSignedIn()
    {
        // Swap the whole window root from the login page to the app shell.
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Application.Current?.Windows.Count > 0)
                Application.Current.Windows[0].Page = new AppShell();
        });
    }
}
