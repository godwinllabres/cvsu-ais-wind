using CvSU.Ais.Desktop.ViewModels;

namespace CvSU.Ais.Desktop.Views;

public partial class BudgetPage : ContentPage
{
    private readonly BudgetViewModel _vm;
    private readonly AppHeaderViewModel _header;

    public BudgetPage(BudgetViewModel vm, AppHeaderViewModel header)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
        _header = header;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _header.CurrentArea = "budget";
        _vm.LoadCommand.Execute(null);
    }
}
