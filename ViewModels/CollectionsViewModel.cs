using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>Collections (Official Receipts) — the offline-resilient surface. A cashier can record a
/// receipt even during a server outage: it's stamped with the real receipt time, queued in the
/// <see cref="ReceiptOutbox"/>, and replayed (idempotency-keyed) on reconnect, where the server
/// assigns the official gapless OR number. Issued receipts are cache-through (browsable offline).</summary>
public partial class CollectionsViewModel(AisApiClient api, ReceiptOutbox outbox, IConnectivityService connectivity)
    : ObservableObject
{
    public ObservableCollection<ReceiptView> Receipts { get; } = [];
    public ObservableCollection<RecordReceiptRequest> Pending { get; } = [];

    public IReadOnlyList<string> Modes { get; } = ["Cash", "Check", "BankTransfer", "Online"];
    public IReadOnlyList<string> FundClusters { get; } = ["01", "02", "03", "04", "05", "06", "07"];

    // ── New-receipt form ──
    [ObservableProperty] public partial string Payor { get; set; } = "";
    [ObservableProperty] public partial decimal AmountPaid { get; set; }
    [ObservableProperty] public partial string Mode { get; set; } = "Cash";
    [ObservableProperty] public partial string FundCluster { get; set; } = "01";

    [ObservableProperty] public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStaleNotice))]
    public partial string? StaleNotice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingSummary), nameof(HasPending))]
    public partial int PendingCount { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public bool HasStaleNotice => !string.IsNullOrEmpty(StaleNotice);
    public bool HasPending => PendingCount > 0;
    public string PendingSummary => PendingCount == 0
        ? "All receipts synced."
        : $"{PendingCount} receipt(s) captured offline, waiting to sync.";

    /// <summary>Wire up auto-sync: when the network returns, drain the outbox and refresh.</summary>
    public void Activate()
    {
        connectivity.Changed += OnConnectivityChanged;
    }

    public void Deactivate()
    {
        connectivity.Changed -= OnConnectivityChanged;
    }

    private void OnConnectivityChanged() => MainThread.BeginInvokeOnMainThread(async () =>
    {
        if (connectivity.IsOnline) await SyncAsync();
    });

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            RefreshPending();
            await SyncAsync();   // best-effort drain on entry

            var result = await api.ListReceiptsAsync();
            Receipts.Clear();
            foreach (var r in result.Value) Receipts.Add(r);
            StaleNotice = result.FromCache
                ? $"Showing cached receipts — last synced {RelativeTime.Format(result.FetchedAtUtc)} (offline)."
                : null;
        }
        catch (ApiException ex) { AppLog.Error(ex, "loading receipts"); Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})"; }
        catch (Exception ex) { AppLog.Error(ex, "loading receipts"); Error = ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>Record a collection. Online → posts immediately. Offline (or transport failure) →
    /// queues to the outbox with a fresh idempotency key, stamped at the real receipt time.</summary>
    [RelayCommand]
    private async Task RecordAsync()
    {
        Error = null;
        Message = null;
        if (string.IsNullOrWhiteSpace(Payor)) { Error = "Payor is required."; return; }
        if (AmountPaid <= 0) { Error = "Amount must be greater than zero."; return; }

        var request = new RecordReceiptRequest
        {
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            Payor = Payor.Trim(),
            AmountPaid = AmountPaid,
            Mode = Mode,
            FundCluster = FundCluster,
            ReceivedAtUtc = DateTimeOffset.UtcNow,   // when cash actually changed hands
        };

        IsBusy = true;
        try
        {
            if (connectivity.IsOnline)
            {
                var view = await api.RecordReceiptAsync(request);
                Receipts.Insert(0, view);
                Message = $"Receipt {view.OrNumber} issued.";
                ClearForm();
            }
            else
            {
                await outbox.EnqueueAsync(request);
                RefreshPending();
                Message = "Offline — receipt captured and queued. It will sync (and get its OR number) when the connection returns.";
                ClearForm();
            }
        }
        catch (ApiException ex) when (ex.HttpStatus is 0)
        {
            // Transport failure mid-send: fall back to the outbox so the receipt is never lost.
            AppLog.Warn($"Record failed at transport ({ex.Code}) — queuing to outbox.");
            await outbox.EnqueueAsync(request);
            RefreshPending();
            Message = "Server unreachable — receipt queued and will sync automatically.";
            ClearForm();
        }
        catch (ApiException ex) { AppLog.Error(ex, "recording receipt"); Error = ex.Code is null ? ex.Message : $"{ex.Message} ({ex.Code})"; }
        catch (Exception ex) { AppLog.Error(ex, "recording receipt"); Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SyncAsync()
    {
        try
        {
            var synced = await outbox.SyncAsync();
            RefreshPending();
            if (synced > 0)
            {
                Message = $"Synced {synced} queued receipt(s).";
                var result = await api.ListReceiptsAsync();   // refresh with the now-numbered receipts
                Receipts.Clear();
                foreach (var r in result.Value) Receipts.Add(r);
            }
        }
        catch (Exception ex) { AppLog.Error(ex, "syncing receipt outbox"); }
    }

    private void RefreshPending()
    {
        Pending.Clear();
        foreach (var p in outbox.Pending()) Pending.Add(p);
        PendingCount = Pending.Count;
    }

    private void ClearForm()
    {
        Payor = "";
        AmountPaid = 0;
        Mode = "Cash";
        FundCluster = "01";
    }
}
