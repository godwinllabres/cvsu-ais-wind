using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Domain.Disbursement;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>The DV list. Fetches the full list (the API has no server-side filter/paging),
/// then filters (search + status) and paginates IN MEMORY. The filtering is a presentation
/// convenience only — never a server gate — so it introduces no rule drift.</summary>
public partial class DvListViewModel : ObservableObject
{
    private const int PageSize = 25;
    private readonly AisApiClient _api;
    private readonly List<DvStateView> _all = [];
    private int _filteredCount;

    public DvListViewModel(AisApiClient api)
    {
        _api = api;
        StatusFilter = "All";
    }

    /// <summary>The current filtered + paged window the list view binds to.</summary>
    public ObservableCollection<DvStateView> Dvs { get; } = [];

    /// <summary>"All" plus every workflow status, for the status filter dropdown.</summary>
    public IReadOnlyList<string> StatusFilters { get; } = ["All", .. Enum.GetNames<DvWorkflowStatus>()];

    [ObservableProperty] public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStaleNotice))]
    public partial string? StaleNotice { get; set; }

    [ObservableProperty] public partial string? SearchText { get; set; }
    [ObservableProperty] public partial string? StatusFilter { get; set; }
    [ObservableProperty] public partial int CurrentPage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);

    public int TotalPages => Math.Max(1, (int)Math.Ceiling(_filteredCount / (double)PageSize));
    public bool CanPrev => CurrentPage > 1;
    public bool CanNext => CurrentPage < TotalPages;
    public string PageInfo => $"Page {CurrentPage} of {TotalPages} · {_filteredCount} item{(_filteredCount == 1 ? "" : "s")}";

    // Re-filter from the first page whenever a filter changes.
    partial void OnSearchTextChanged(string? value) { CurrentPage = 1; Apply(); }
    partial void OnStatusFilterChanged(string? value) { CurrentPage = 1; Apply(); }

    [RelayCommand(CanExecute = nameof(CanPrev))]
    private void PrevPage() { CurrentPage--; Apply(); }

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void NextPage() { CurrentPage++; Apply(); }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            var result = await _api.ListDvsAsync();
            _all.Clear();
            _all.AddRange(result.Value);
            if (CurrentPage < 1) CurrentPage = 1;
            Apply();
            StaleNotice = result.FromCache
                ? $"Showing cached data — last synced {RelativeTime.Format(result.FetchedAtUtc)} (offline)."
                : null;
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "DV list API call");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "DV list operation");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool Match(DvStateView dv)
    {
        if (!string.IsNullOrEmpty(StatusFilter) && StatusFilter != "All"
            && dv.Status.ToString() != StatusFilter)
            return false;

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var q = SearchText.Trim();
            var hit = dv.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (dv.ControlNumber?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!hit) return false;
        }
        return true;
    }

    private void Apply()
    {
        var filtered = _all.Where(Match).ToList();
        _filteredCount = filtered.Count;

        var totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)PageSize));
        if (CurrentPage > totalPages) CurrentPage = totalPages;
        if (CurrentPage < 1) CurrentPage = 1;

        Dvs.Clear();
        foreach (var dv in filtered.Skip((CurrentPage - 1) * PageSize).Take(PageSize))
            Dvs.Add(dv);

        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(PageInfo));
        OnPropertyChanged(nameof(CanPrev));
        OnPropertyChanged(nameof(CanNext));
        PrevPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
    }
}
