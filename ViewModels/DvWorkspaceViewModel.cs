using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>The Disbursement Vouchers area: a master-detail workspace. Selecting a row loads
/// the detail; a workflow action re-syncs the list row. The app-wide chrome (brand, top-level
/// navigation, connectivity pill, identity) lives in the shared <c>AppHeader</c>; this VM owns
/// only the voucher list/detail plus the vouchers-specific New DV / Refresh actions.</summary>
public partial class DvWorkspaceViewModel : ObservableObject
{
    private readonly IConnectivityService _connectivity;

    public DvListViewModel List { get; }
    public DvDetailViewModel Detail { get; }

    public DvWorkspaceViewModel(DvListViewModel list, DvDetailViewModel detail, IConnectivityService connectivity)
    {
        List = list;
        Detail = detail;
        _connectivity = connectivity;

        Detail.Transitioned += OnTransitioned;
        _connectivity.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            OnPropertyChanged(nameof(IsOnline));
            if (_connectivity.IsOnline) _ = ReloadListAsync();   // reconnected — refresh from server
        });
    }

    public bool IsOnline => _connectivity.IsOnline;

    [ObservableProperty] public partial DvStateView? SelectedDv { get; set; }

    partial void OnSelectedDvChanged(DvStateView? value)
    {
        // Reselecting the row already shown (e.g. after a list refresh) must not reload —
        // this is what keeps the post-transition re-sync below from looping.
        if (value is null || value.Name == Detail.Name) return;
        Detail.Name = value.Name;
        Detail.LoadCommand.Execute(null);
    }

    [RelayCommand]
    private static Task NewDvAsync() => Nav.GoAsync("new");

    /// <summary>Initial load + the explicit Refresh button in the list pane.</summary>
    [RelayCommand]
    private Task RefreshAsync() => ReloadListAsync();

    // A workflow action changed the DV — refresh the list and keep the same DV selected
    // (by name) so the detail pane stays put without re-fetching it.
    private async void OnTransitioned() => await ReloadListAsync();

    private async Task ReloadListAsync()
    {
        var keep = Detail.Name ?? SelectedDv?.Name;
        await List.LoadCommand.ExecuteAsync(null);
        if (keep is null) return;
        SelectedDv = List.Dvs.FirstOrDefault(d => d.Name == keep);
        // Reselecting the same row is guarded against in OnSelectedDvChanged, so refresh the
        // open detail explicitly — this is what makes an edit/return show the saved changes.
        if (Detail.Name == keep)
            await Detail.LoadCommand.ExecuteAsync(null);
    }
}
