using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Domain.Disbursement;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

public partial class DvDetailViewModel : ObservableObject
{
    private readonly AisApiClient _api;
    private readonly IConnectivityService _connectivity;

    public DvDetailViewModel(AisApiClient api, IConnectivityService connectivity)
    {
        _api = api;
        _connectivity = connectivity;
        // Workflow buttons are enabled only while online; re-evaluate when connectivity flips.
        _connectivity.Changed += () => MainThread.BeginInvokeOnMainThread(() =>
        {
            OnPropertyChanged(nameof(IsOnline));
            OnPropertyChanged(nameof(IsOffline));
        });
    }

    [ObservableProperty] public partial string? Name { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDv), nameof(NoSelection),
        nameof(CanSubmit), nameof(CanReturnToClerk), nameof(CanApprove),
        nameof(CanApproveForPayment), nameof(CanPost), nameof(CanRelease), nameof(CanClose),
        nameof(CanRecordPayment), nameof(PaymentButtonLabel), nameof(CanEdit), nameof(StatusText),
        nameof(DvTypeText), nameof(FiscalYear), nameof(ControlNumberText), nameof(FundClusterText),
        nameof(ExpenseClassText), nameof(PaymentMethodDisplay), nameof(PaymentReferenceDisplay),
        nameof(CertLines), nameof(TrailLines))]
    public partial DvDetailView? Dv { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSelection))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStaleNotice))]
    public partial string? StaleNotice { get; set; }

    [ObservableProperty] public partial DvPaymentMethod PaymentMethod { get; set; }
    [ObservableProperty] public partial string? PaymentReference { get; set; }

    public bool HasDv => Dv is not null;
    public bool NoSelection => Dv is null && !IsBusy;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);
    public string StatusText => Dv?.Status.ToString() ?? "";

    // ── Display projections (parity with the web DV detail) ──────────────────────────
    public string DvTypeText => Dv is null ? "" : Dv.DvType switch
    {
        DvType.Suppliers => "Suppliers / Creditors",
        DvType.CashAdvance => "Cash Advance",
        _ => Dv.DvType.ToString(),
    };
    public int? FiscalYear => Dv?.FiscalYear;
    public string ControlNumberText => Dv?.ControlNumber ?? "— assigned at approval —";
    public string FundClusterText => Dv is null ? "" : $"{Dv.FundClusterCode} — {Dv.FundClusterName}";
    public string ExpenseClassText => Dv?.ExpenseClass?.ToString() ?? "— not set —";
    public string PaymentMethodDisplay =>
        Dv?.PaymentMethod is null ? "— not yet recorded —" : PaymentMethodLabel(Dv.PaymentMethod.Value);
    public string PaymentReferenceDisplay => Dv?.PaymentReference ?? "—";

    // Certifications are recorded before approval (Draft / IA / Submitted); locked afterwards.
    public bool IsPreApproval =>
        Dv?.Status is DvWorkflowStatus.Draft or DvWorkflowStatus.IaAuditRequired or DvWorkflowStatus.Submitted;

    /// <summary>The five (or four) certifications with done/by/at state and whether the acting
    /// officer can still record them (a pending cert while the DV is pre-approval).</summary>
    public IReadOnlyList<CertLine> CertLines
    {
        get
        {
            if (Dv is null) return [];
            var rows = new List<(string Label, string Role, Certification Cert, CertificationView V)>
            {
                ("Budget Office fund sufficiency", "Budget Officer", Certification.BudgetSufficiency, Dv.Budget),
                ("Internal Audit confirmation", "Internal Auditor", Certification.InternalAudit, Dv.InternalAudit),
                ("End-user acceptance", "End-user", Certification.EndUserAcceptance, Dv.EndUser),
                ("Accountant Box D signature", "Accountant", Certification.AccountantSignature, Dv.Accountant),
            };
            if (Dv.DvType == DvType.Suppliers)
                rows.Add(("Supply/Property inspection & acceptance", "Supply/Property Officer", Certification.SupplyPropertyInspection, Dv.SupplyProperty));

            var pre = IsPreApproval;
            return [.. rows.Select(r => new CertLine(
                r.Label,
                r.V.Done,
                r.V.Done
                    ? (r.V.By is null ? "recorded" : $"by {r.V.By}" + (r.V.At is null ? "" : $" · {r.V.At:yyyy-MM-dd HH:mm} UTC"))
                    : $"awaits {r.Role}",
                r.Cert,
                CanCertify: !r.V.Done && pre))];
        }
    }

    /// <summary>The approval/audit milestones (parity with the web's trail).</summary>
    public IReadOnlyList<TrailLine> TrailLines
    {
        get
        {
            if (Dv is null) return [];
            return
            [
                new TrailLine("Encoded", Dv.Encoder, true),
                new TrailLine("Approved (Accounting)", Dv.ApprovedBy ?? "—", Dv.ApprovedBy is not null),
                new TrailLine("Approved for Payment", Dv.ApprovedForPaymentBy ?? "—", Dv.ApprovedForPaymentBy is not null),
                new TrailLine("Posted to GL", "—", Reached(DvWorkflowStatus.Posted)),
                new TrailLine("Released", "—", Reached(DvWorkflowStatus.Released)),
            ];
        }
    }

    private static readonly DvWorkflowStatus[] StatusPath =
    [
        DvWorkflowStatus.Draft, DvWorkflowStatus.IaAuditRequired, DvWorkflowStatus.Submitted,
        DvWorkflowStatus.Approved, DvWorkflowStatus.ApprovedForPayment, DvWorkflowStatus.Posted,
        DvWorkflowStatus.Released, DvWorkflowStatus.Closed,
    ];

    private bool Reached(DvWorkflowStatus s)
    {
        if (Dv is null) return false;
        int cur = Array.IndexOf(StatusPath, Dv.Status), target = Array.IndexOf(StatusPath, s);
        return cur >= 0 && target >= 0 && cur >= target;
    }

    private static string PaymentMethodLabel(DvPaymentMethod m) => m switch
    {
        DvPaymentMethod.Ada => "ADA (LDDAP-ADA)",
        DvPaymentMethod.BankTransfer => "Bank Transfer",
        _ => m.ToString(),
    };

    // Workflow actions are online-only — they are audit-anchored consent events whose timestamp
    // must reflect real consent, never a queued replay (AGENTS.md, offline scope).
    public bool IsOnline => _connectivity.IsOnline;
    public bool IsOffline => !_connectivity.IsOnline;

    /// <summary>Raised after a workflow action succeeds so the host (the workspace)
    /// can re-sync the list row whose status just changed.</summary>
    public event Action? Transitioned;

    // Contextual approval actions — one (or two) per status. The server re-checks role,
    // SoD and guards, so a shown button that the acting identity may not use yields a
    // clear 403/422 surfaced in Error.
    public bool CanSubmit => Dv?.Status == DvWorkflowStatus.IaAuditRequired;
    public bool CanReturnToClerk => Dv?.Status == DvWorkflowStatus.IaAuditRequired;
    public bool CanApprove => Dv?.Status == DvWorkflowStatus.Submitted;
    public bool CanApproveForPayment => Dv?.Status == DvWorkflowStatus.Approved;
    public bool CanPost => Dv?.Status == DvWorkflowStatus.ApprovedForPayment;
    public bool CanRelease => Dv?.Status == DvWorkflowStatus.Posted;
    public bool CanClose => Dv?.Status == DvWorkflowStatus.Released;

    // Payment recording (Cashier) — available once the DV is approved for payment / posted /
    // released. Online-only (cash-release, same audit class as approvals). The server enforces
    // the Cashier role and the cross-DV reference uniqueness.
    public bool CanRecordPayment =>
        Dv?.Status is DvWorkflowStatus.ApprovedForPayment or DvWorkflowStatus.Posted or DvWorkflowStatus.Released;
    public string PaymentButtonLabel =>
        string.IsNullOrEmpty(Dv?.PaymentReference) ? "Record payment" : "Update payment";
    public IReadOnlyList<DvPaymentMethod> PaymentMethods { get; } = Enum.GetValues<DvPaymentMethod>();

    // Encoder re-encode — only while the DV is still a Draft (server is the real guard).
    public bool CanEdit => Dv?.Status == DvWorkflowStatus.Draft;

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (string.IsNullOrEmpty(Name)) return;
        IsBusy = true;
        Error = null;
        try
        {
            var result = await _api.GetDvAsync(Name);
            Dv = result.Value;
            PaymentMethod = Dv?.PaymentMethod ?? DvPaymentMethod.Cheque;
            PaymentReference = Dv?.PaymentReference;
            StaleNotice = result.FromCache
                ? $"Showing cached data — last synced {RelativeTime.Format(result.FetchedAtUtc)} (offline)."
                : null;
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "loading DV detail");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
            Dv = null;
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "loading DV detail");
            Error = ex.Message;
            Dv = null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TransitionAsync(string action)
    {
        if (string.IsNullOrEmpty(Name) || string.IsNullOrEmpty(action)) return;
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            await _api.TransitionAsync(Name, action);
            var refreshed = await _api.GetDvAsync(Name);
            Dv = refreshed.Value;
            Message = $"Done — '{action}'. Status is now {Dv.Status}.";
            Transitioned?.Invoke();
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "DV action");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "DV action");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        if (string.IsNullOrEmpty(Name)) return;
        await Nav.GoAsync($"edit?name={Uri.EscapeDataString(Name)}");
    }

    [RelayCommand]
    private async Task CertifyAsync(Certification certification)
    {
        if (string.IsNullOrEmpty(Name)) return;
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            Dv = await _api.CertifyAsync(Name, certification);
            Message = "Certification recorded.";
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "DV action");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "DV action");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RecordPaymentAsync()
    {
        if (string.IsNullOrEmpty(Name)) return;
        if (string.IsNullOrWhiteSpace(PaymentReference))
        {
            Error = "Enter a payment reference (cheque / ADA / transfer no).";
            return;
        }
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            await _api.RecordPaymentAsync(
                Name, new DvPaymentRequest { Method = PaymentMethod, Reference = PaymentReference.Trim() });
            var refreshed = await _api.GetDvAsync(Name);
            Dv = refreshed.Value;
            Message = $"Payment recorded — {PaymentMethod} {PaymentReference}.";
        }
        catch (ApiException ex)
        {
            AppLog.Error(ex, "DV action");
            Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})";
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "DV action");
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>One certification row: ✔/✕ + "by … · date", plus the certify action when pending.</summary>
public sealed record CertLine(string Label, bool Done, string Note, Certification Cert, bool CanCertify)
{
    public bool NotDone => !Done;
}

/// <summary>One approval/audit milestone for read-only display (●/○ + actor).</summary>
public sealed record TrailLine(string Label, string By, bool Done)
{
    public bool NotDone => !Done;
}
