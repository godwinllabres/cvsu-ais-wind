using CvSU.Ais.Desktop.Services;
using CvSU.Ais.Desktop.ViewModels;
using CvSU.Ais.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CvSU.Ais.Desktop;

public static class MauiProgram
{
    // The AIS API base. localhost works for the Windows desktop target; an Android
    // emulator would use http://10.0.2.2:5186/. Override per environment as needed.
    // (The ASP.NET API's http launch profile serves on 5186.)
    private const string ApiBaseUrl = "http://localhost:5186/";

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

        // Session (token mode after SSO, dev-header mode otherwise) + the auth header handler.
        builder.Services.AddSingleton<Session>();
        builder.Services.AddTransient<AuthHeaderHandler>();

        // Frappe OAuth (Authorization Code + PKCE) sign-in client + its own named HttpClient.
        builder.Services.AddHttpClient(nameof(FrappeAuthClient));
        builder.Services.AddSingleton<FrappeAuthClient>();

        // Collections offline outbox (queues receipts during an outage; replays on reconnect).
        builder.Services.AddSingleton<ReceiptOutbox>();

        // COA report printing (HTML → browser print / Save as PDF).
        builder.Services.AddSingleton<ReportPrinter>();

        // Startup cache primer: warms all read endpoints after authentication so pages load instantly.
        builder.Services.AddSingleton<AppStartupService>();

        // Offline foundation: connectivity truth + a dependency-free local read cache.
        builder.Services.AddSingleton(Connectivity.Current);                 // built-in IConnectivity
        builder.Services.AddSingleton<IConnectivityService, ConnectivityService>();
        builder.Services.AddSingleton<LocalCache>();

        builder.Services
            .AddHttpClient<AisApiClient>(client => client.BaseAddress = new Uri(ApiBaseUrl))
            .AddHttpMessageHandler<AuthHeaderHandler>();

        // Sign-in screen (the window's first page; swaps to AppShell on success).
        builder.Services.AddTransient<LoginViewModel>();
        builder.Services.AddTransient<LoginPage>();

        // Pages + view models (DI-resolved by Shell). The workspace composes the
        // list + detail VMs into one master-detail page.
        builder.Services.AddSingleton<AppHeaderViewModel>();   // shared top-bar chrome
        builder.Services.AddTransient<DvListViewModel>();
        builder.Services.AddTransient<DvDetailViewModel>();
        builder.Services.AddTransient<DvWorkspaceViewModel>();
        builder.Services.AddTransient<DvWorkspacePage>();
        builder.Services.AddTransient<DvFormViewModel>();
        builder.Services.AddTransient<DvFormPage>();
        builder.Services.AddTransient<ReportsViewModel>();
        builder.Services.AddTransient<ReportsPage>();
        builder.Services.AddTransient<ReportPreviewPage>();
        builder.Services.AddTransient<BudgetViewModel>();
        builder.Services.AddTransient<BudgetPage>();
        builder.Services.AddTransient<CollectionsViewModel>();
        builder.Services.AddTransient<CollectionsPage>();

        // Verbose logging: capture everything (Trace) so no error detail is lost. AppLog (the
        // app-wide error facade, see AGENTS.md) fans this out to the Debug window + a rolling
        // file under AppDataDirectory/logs/.
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);

        var app = builder.Build();

        // Initialise the static error logger once the provider exists.
        AppLog.Init(app.Services.GetRequiredService<ILoggerFactory>());

        // Last-resort net: anything that escapes a try/catch still gets logged before the crash.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error(e.ExceptionObject as Exception ?? new Exception("Non-CLR unhandled exception"),
                "unhandled AppDomain exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error(e.Exception, "unobserved Task exception");
            e.SetObserved();
        };

        return app;
    }
}
