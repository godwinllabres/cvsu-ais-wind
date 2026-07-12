using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.Views;

/// <summary>
/// In-app report viewer. Renders the COA-formatted report HTML in an embedded
/// <see cref="WebView"/> (no browser redirect), and prints it through the platform's native
/// WebView print UI — on Windows that is WebView2's <c>ShowPrintUIAsync</c>, which opens the OS
/// print dialog (including "Microsoft Print to PDF"). The HTML is handed over via
/// <see cref="ReportViewState"/> so navigation stays a simple Shell route.
/// </summary>
public partial class ReportPreviewPage : ContentPage
{
    public ReportPreviewPage()
    {
        InitializeComponent();

        TitleLabel.Text = string.IsNullOrWhiteSpace(ReportViewState.Title)
            ? "Report Preview" : ReportViewState.Title;

        var html = ReportViewState.Html ?? "<html><body>No report.</body></html>";
        Web.Source = new HtmlWebViewSource { Html = html };
    }

    private void OnNavigated(object? sender, WebNavigatedEventArgs e) => Busy.IsRunning = false;

    private async void OnBack(object? sender, EventArgs e) => await Nav.GoAsync("..");

    private async void OnPrint(object? sender, EventArgs e)
    {
        try
        {
            // The embedded WebView2 hosts the print dialog itself: window.print() opens its
            // native print preview (with "Microsoft Print to PDF" and any installed printer),
            // all in-app — no browser redirect.
            await Web.EvaluateJavaScriptAsync("window.print()");
        }
        catch (Exception ex)
        {
            AppLog.Error(ex, "printing report from preview");
            await DisplayAlertAsync("Print", "Could not open the print dialog: " + ex.Message, "OK");
        }
    }
}

/// <summary>Hands the rendered report HTML to <see cref="ReportPreviewPage"/> across the Shell
/// navigation boundary (the page is created by the Shell, so it cannot take constructor args).</summary>
public static class ReportViewState
{
    public static string? Html { get; set; }
    public static string? Title { get; set; }
}
