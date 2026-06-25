using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Domain.Disbursement;
using CvSU.Ais.Domain.Funds;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>The DV encode form, used in two modes (parity with the web's reusable DvForm):
/// <b>create</b> (POST api/disbursement-vouchers) and <b>edit/re-encode a Draft</b>
/// (POST .../{name}/edit — this client is GET/POST-only, §2.4). Both are ONLINE-ONLY: create
/// is non-idempotent, and the server sets the encoder from X-User and validates the budget
/// line + certifications. No client-side rule re-implementation.</summary>
public partial class DvFormViewModel(AisApiClient api) : ObservableObject
{
    // A plain (non-observable) request DTO; replaced wholesale in edit mode then notified so
    // the form re-binds its fields. Two-way edits write straight into this instance.
    public DvCreateRequest Request { get; private set; } = new() { FiscalYear = DateTime.UtcNow.Year };

    public IReadOnlyList<DvType> DvTypes { get; } = Enum.GetValues<DvType>();
    public IReadOnlyList<ExpenseClass> ExpenseClasses { get; } = Enum.GetValues<ExpenseClass>();
    public IReadOnlyList<string> FundingSources { get; } = ["01101101", "05101101"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEdit), nameof(IsCreate), nameof(Heading), nameof(SaveLabel))]
    public partial string? EditName { get; set; }

    public bool IsEdit => !string.IsNullOrEmpty(EditName);
    public bool IsCreate => !IsEdit;
    public string Heading => IsEdit ? $"Edit {EditName}" : "New Disbursement Voucher";
    public string SaveLabel => IsEdit ? "Save changes" : "Create";

    [ObservableProperty] public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>Edit mode: load the Draft DV and hydrate the form from it (same DV number kept).</summary>
    public async Task LoadForEditAsync(string name)
    {
        EditName = name;
        IsBusy = true;
        Error = null;
        try
        {
            var detail = (await api.GetDvAsync(name)).Value;
            Request = new DvCreateRequest
            {
                FiscalYear = detail.FiscalYear,
                Amount = detail.Amount,
                TaxWithheld = detail.TaxWithheld,
                DvType = detail.DvType,
                FundingSourceCode = detail.FundingSourceCode,
                PapCode = detail.PapCode ?? "",
                LocationCode = detail.LocationCode ?? "",
                ExpenseClass = detail.ExpenseClass ?? ExpenseClass.Mooe,
                ObjectAccountCode = detail.ObjectAccountCode ?? "",
                // Certifications are not part of the create/edit body — each is asserted
                // separately by its responsible officer via the certify action.
            };
            OnPropertyChanged(nameof(Request));
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "DV form API call");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "DV form operation");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            if (IsEdit)
                await api.UpdateDvAsync(EditName!, Request);
            else
                await api.CreateDvAsync(Request);
            await Nav.GoAsync("..");
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "DV form API call");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "DV form operation");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private static Task CancelAsync() => Nav.GoAsync("..");
}
