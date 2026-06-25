using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Domain.Funds;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>Budget registry — Appropriation → Allotment → Obligation (parity with the web's
/// Budget page). Appropriations are cache-through (browse offline). All writes are ONLINE-ONLY
/// and non-idempotent (each mints a gapless number); budget:manage (Budget Officer) is enforced
/// server-side → a 403 surfaces in the banner. Like the web, there is no GET-allotments
/// endpoint, so allotments shown here are this session's POST responses only.</summary>
public partial class BudgetViewModel(AisApiClient api) : ObservableObject
{
    public ObservableCollection<AppropriationView> Appropriations { get; } = [];
    public ObservableCollection<AllotmentView> SessionAllotments { get; } = [];

    public AppropriationCreateRequest NewAppropriation { get; private set; } =
        new() { FiscalYear = DateTime.UtcNow.Year };

    public IReadOnlyList<string> FundingSources { get; } = ["01101101", "05101101"];
    public IReadOnlyList<ExpenseClass> ExpenseClasses { get; } = Enum.GetValues<ExpenseClass>();

    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool NewAppropriationOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAppropriationLabel))]
    public partial AppropriationView? SelectedAppropriation { get; set; }

    [ObservableProperty] public partial decimal AllotAmount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAllotmentLabel))]
    public partial AllotmentView? SelectedAllotment { get; set; }

    [ObservableProperty] public partial decimal ObligateAmount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStaleNotice))]
    public partial string? StaleNotice { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    public string SelectedAppropriationLabel =>
        SelectedAppropriation is null ? "Tap an appropriation above to select it." : $"Selected: {SelectedAppropriation.Id}";
    public string SelectedAllotmentLabel =>
        SelectedAllotment is null ? "Allot first, then tap an allotment to select it." : $"Selected: {SelectedAllotment.Id}";

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var result = await api.ListAppropriationsAsync();
            Appropriations.Clear();
            foreach (var a in result.Value)
                Appropriations.Add(a);
            StaleNotice = result.FromCache
                ? $"Showing cached data — last synced {RelativeTime.Format(result.FetchedAtUtc)} (offline)."
                : null;
        }
        catch (ApiException ex) { AppLog.Error(ex, "budget API call"); Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})"; }
        catch (Exception ex) { AppLog.Error(ex, "budget operation"); Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand] private void ToggleNewAppropriation() => NewAppropriationOpen = !NewAppropriationOpen;
    [RelayCommand] private void SelectAppropriation(AppropriationView a) => SelectedAppropriation = a;
    [RelayCommand] private void SelectAllotment(AllotmentView a) => SelectedAllotment = a;

    [RelayCommand]
    private async Task CreateAppropriationAsync()
    {
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            var view = await api.CreateAppropriationAsync(NewAppropriation);
            Message = $"Appropriation {view.Id} created.";
            NewAppropriation = new() { FiscalYear = DateTime.UtcNow.Year };
            OnPropertyChanged(nameof(NewAppropriation));
            NewAppropriationOpen = false;
            await LoadAsync();
        }
        catch (ApiException ex) { AppLog.Error(ex, "budget API call"); Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})"; }
        catch (Exception ex) { AppLog.Error(ex, "budget operation"); Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task AllotAsync()
    {
        if (SelectedAppropriation is null) { Error = "Select an appropriation to allot against."; return; }
        if (AllotAmount <= 0) { Error = "Enter an allotment amount greater than zero."; return; }
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            var view = await api.AllotAsync(SelectedAppropriation.Id, AllotAmount);
            SessionAllotments.Add(view);
            Message = $"Allotment {view.Id} recorded ({AllotAmount:N2}).";
            AllotAmount = 0;
            await LoadAsync();   // refresh appropriation balances
        }
        catch (ApiException ex) { AppLog.Error(ex, "budget API call"); Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})"; }
        catch (Exception ex) { AppLog.Error(ex, "budget operation"); Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ObligateAsync()
    {
        if (SelectedAllotment is null) { Error = "Select an allotment to obligate against."; return; }
        if (ObligateAmount <= 0) { Error = "Enter an obligation amount greater than zero."; return; }
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            var view = await api.ObligateAsync(SelectedAllotment.Id, ObligateAmount);
            Message = $"Obligation {view.Id} recorded ({ObligateAmount:N2}). Allotment unobligated balance: {view.AllotmentUnobligatedBalance:N2}.";
            ObligateAmount = 0;
        }
        catch (ApiException ex) { AppLog.Error(ex, "budget API call"); Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})"; }
        catch (Exception ex) { AppLog.Error(ex, "budget operation"); Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private static Task CloseAsync() => Nav.GoAsync("..");
}
