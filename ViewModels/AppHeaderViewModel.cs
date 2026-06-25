using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>The shared top app-bar chrome (mirrors the cvsu-ais-web header): brand + the
/// top-level navigation (Disbursement Vouchers / Budget / Reports), the online/offline pill,
/// and the editable "Acting as" identity. A singleton so every page shows the same state.</summary>
public partial class AppHeaderViewModel : ObservableObject
{
    private readonly Session _session;
    private readonly IConnectivityService _connectivity;
    private readonly FrappeAuthClient _auth;

    public AppHeaderViewModel(Session session, IConnectivityService connectivity, FrappeAuthClient auth)
    {
        _session = session;
        _connectivity = connectivity;
        _auth = auth;

        ActingUser = session.User;
        RoleToggles = [.. Session.AllRoles.Select(r => new RoleToggle(session, r))];

        // When the API pipeline can't refresh an expired token, drop back to the login screen.
        _session.Expired += () => ReturnToLogin();

        _session.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            OnPropertyChanged(nameof(ActingAs));
            OnPropertyChanged(nameof(IsDevMode));
            OnPropertyChanged(nameof(IsTokenMode));
        });
        _connectivity.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            OnPropertyChanged(nameof(IsOnline));
            OnPropertyChanged(nameof(IsOffline));
        });
    }

    public bool IsOnline => _connectivity.IsOnline;
    public bool IsOffline => !_connectivity.IsOnline;

    /// <summary>Compact identity for the bar: just the user + a role count, so a user holding
    /// many roles can't overflow the header (the full list belongs in a tooltip/expander, not
    /// the bar). The dev-identity editor only applies in dev mode.</summary>
    public string ActingAs
    {
        get
        {
            var n = _session.Roles.Count;
            var roleText = n == 1 ? "1 role" : $"{n} roles";
            return $"{_session.User} · {roleText}";
        }
    }

    /// <summary>True only when signed in via the dev header (no Frappe token). The "Acting as
    /// (dev identity)" editor is shown only then — in token mode the identity comes from Frappe
    /// and is not editable here.</summary>
    public bool IsDevMode => !_session.IsTokenMode;
    public bool IsTokenMode => _session.IsTokenMode;

    // ── Active-area highlighting (the current top-level page sets CurrentArea on appearing) ──
    private static readonly Color ActiveBg = Color.FromArgb("#E2E8F0");
    private static readonly Color ActiveText = Color.FromArgb("#0F172A");
    private static readonly Color IdleText = Color.FromArgb("#475569");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VouchersBg), nameof(BudgetBg), nameof(ReportsBg), nameof(CollectionsBg),
        nameof(VouchersText), nameof(BudgetText), nameof(ReportsText), nameof(CollectionsText))]
    public partial string CurrentArea { get; set; } = "vouchers";

    public Color VouchersBg => CurrentArea == "vouchers" ? ActiveBg : Colors.Transparent;
    public Color BudgetBg => CurrentArea == "budget" ? ActiveBg : Colors.Transparent;
    public Color ReportsBg => CurrentArea == "reports" ? ActiveBg : Colors.Transparent;
    public Color CollectionsBg => CurrentArea == "collections" ? ActiveBg : Colors.Transparent;
    public Color VouchersText => CurrentArea == "vouchers" ? ActiveText : IdleText;
    public Color BudgetText => CurrentArea == "budget" ? ActiveText : IdleText;
    public Color ReportsText => CurrentArea == "reports" ? ActiveText : IdleText;
    public Color CollectionsText => CurrentArea == "collections" ? ActiveText : IdleText;

    public IReadOnlyList<RoleToggle> RoleToggles { get; }

    [ObservableProperty] public partial bool IdentityEditorOpen { get; set; }
    [ObservableProperty] public partial string? ActingUser { get; set; }

    [RelayCommand] private void ToggleIdentityEditor() => IdentityEditorOpen = !IdentityEditorOpen;

    [RelayCommand]
    private void ApplyIdentity()
    {
        _session.SetUser(ActingUser);
        IdentityEditorOpen = false;
    }

    // Top-level navigation. Absolute routes reset to the vouchers root then push the area,
    // so switching areas never stacks pages. (Workspace ShellContent Route = "main".)
    // Navigation goes through Nav so the animation on/off switch is global (see Nav.Animate).
    [RelayCommand] private static Task GoVouchers() => Nav.GoAsync("//main");
    [RelayCommand] private static Task GoBudget() => Nav.GoAsync("//main/budget");
    [RelayCommand] private static Task GoReports() => Nav.GoAsync("//main/reports");
    [RelayCommand] private static Task GoCollections() => Nav.GoAsync("//main/collections");

    /// <summary>Sign out: revoke the Frappe token (best-effort), forget the session identity,
    /// and return the window to the login screen.</summary>
    [RelayCommand]
    private async Task LogoutAsync()
    {
        var token = _session.AccessToken;
        if (!string.IsNullOrEmpty(token))
            await _auth.RevokeAsync(token);

        _session.SignOut();
        ReturnToLogin();
    }

    /// <summary>Swap the window root back to a fresh login page (resolved from DI, same as App
    /// startup). Shared by explicit logout and the session-expired fallback.</summary>
    private static void ReturnToLogin()
    {
        var services = Application.Current?.Handler?.MauiContext?.Services;
        var login = services?.GetService<Views.LoginPage>();
        if (login is not null && Application.Current?.Windows.Count > 0)
            Application.Current.Windows[0].Page = login;
    }
}
