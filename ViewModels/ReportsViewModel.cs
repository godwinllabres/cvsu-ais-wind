using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>The COA financial registries — RAOD/RBUD, RAPAL, Trial Balance — for a fiscal
/// year. Pure reads (parallel <see cref="Task.WhenAll(System.Threading.Tasks.Task[])"/>),
/// cache-through so the registries browse offline. Derived figures (UnobligatedBalance,
/// IsBalanced, …) are computed on the shared contract records, so they match the web exactly.</summary>
public partial class ReportsViewModel(AisApiClient api) : ObservableObject
{
    [ObservableProperty] public partial int FiscalYear { get; set; } = DateTime.UtcNow.Year;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBudgetRegistry))]
    public partial BudgetRegistryReport? BudgetRegistry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRapal))]
    public partial AppropriationAllotmentReport? Rapal { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrialBalance))]
    public partial TrialBalanceReport? TrialBalance { get; set; }

    [ObservableProperty] public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStaleNotice))]
    public partial string? StaleNotice { get; set; }

    public bool HasBudgetRegistry => BudgetRegistry is not null;
    public bool HasRapal => Rapal is not null;
    public bool HasTrialBalance => TrialBalance is not null;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var year = FiscalYear;
            var budgetTask = api.GetBudgetRegistryAsync(year);
            var rapalTask = api.GetRapalAsync(year);
            var trialTask = api.GetTrialBalanceAsync(year);
            await Task.WhenAll(budgetTask, rapalTask, trialTask);

            var budget = await budgetTask;
            var rapal = await rapalTask;
            var trial = await trialTask;

            BudgetRegistry = budget.Value;
            Rapal = rapal.Value;
            TrialBalance = trial.Value;

            var fromCache = budget.FromCache || rapal.FromCache || trial.FromCache;
            var oldest = new[] { budget.FetchedAtUtc, rapal.FetchedAtUtc, trial.FetchedAtUtc }
                .Where(t => t is not null).Min();
            StaleNotice = fromCache
                ? $"Showing cached data — last synced {RelativeTime.Format(oldest)} (offline)."
                : null;
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "reports API call");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "reports operation");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private static Task CloseAsync() => Nav.GoAsync("..");
}
