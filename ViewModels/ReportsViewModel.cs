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
public partial class ReportsViewModel(AisApiClient api, ReportPrinter printer) : ObservableObject
{
    private readonly ReportPrinter _printer = printer;

    [ObservableProperty] public partial int FiscalYear { get; set; } = DateTime.UtcNow.Year;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBudgetRegistry), nameof(RaodSections), nameof(RbudSections),
        nameof(Saaodb), nameof(HasSaaodb), nameof(Scbaa), nameof(HasScbaa))]
    public partial BudgetRegistryReport? BudgetRegistry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRapal), nameof(Saaodb), nameof(HasSaaodb),
        nameof(Scbaa), nameof(HasScbaa))]
    public partial AppropriationAllotmentReport? Rapal { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrialBalance))]
    public partial TrialBalanceReport? TrialBalance { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFinancialStatements))]
    public partial FinancialStatementsReport? FinancialStatements { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRevenue))]
    public partial RevenueReport? Revenue { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMonthlyDisbursements))]
    public partial MonthlyDisbursementReport? MonthlyDisbursements { get; set; }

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
    public bool HasFinancialStatements => FinancialStatements is not null;
    public bool HasRevenue => Revenue is not null;
    public bool HasMonthlyDisbursements => MonthlyDisbursements is not null;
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
            var fsTask = api.GetFinancialStatementsAsync(year);
            var revTask = api.GetRevenueAsync(year);
            var far4Task = api.GetMonthlyDisbursementsAsync(year);
            await Task.WhenAll(budgetTask, rapalTask, trialTask, fsTask, revTask, far4Task);

            var budget = await budgetTask;
            var rapal = await rapalTask;
            var trial = await trialTask;
            var fs = await fsTask;
            var rev = await revTask;
            var far4 = await far4Task;

            BudgetRegistry = budget.Value;
            Rapal = rapal.Value;
            TrialBalance = trial.Value;
            FinancialStatements = fs.Value;
            Revenue = rev.Value;
            MonthlyDisbursements = far4.Value;

            var fromCache = budget.FromCache || rapal.FromCache || trial.FromCache || fs.FromCache || rev.FromCache || far4.FromCache;
            var oldest = new[] { budget.FetchedAtUtc, rapal.FetchedAtUtc, trial.FetchedAtUtc, fs.FetchedAtUtc, rev.FetchedAtUtc, far4.FetchedAtUtc }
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
