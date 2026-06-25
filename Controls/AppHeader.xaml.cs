using CvSU.Ais.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace CvSU.Ais.Desktop.Controls;

/// <summary>The shared top app-bar. Resolves its singleton view model from the app's DI
/// container so every page that drops in an &lt;AppHeader/&gt; shares one identity/connectivity state.</summary>
public partial class AppHeader : ContentView
{
    public AppHeader()
    {
        InitializeComponent();
        var services = Application.Current?.Handler?.MauiContext?.Services;
        if (services is not null)
            BindingContext = services.GetService<AppHeaderViewModel>();
    }
}
