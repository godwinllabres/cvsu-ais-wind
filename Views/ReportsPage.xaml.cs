using CvSU.Ais.Desktop.ViewModels;

namespace CvSU.Ais.Desktop.Views;

public partial class ReportsPage : ContentPage
{
    private readonly ReportsViewModel _vm;
    private readonly AppHeaderViewModel _header;

    public ReportsPage(ReportsViewModel vm, AppHeaderViewModel header)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
        _header = header;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _header.CurrentArea = "reports";
        _vm.LoadCommand.Execute(null);
    }
}
