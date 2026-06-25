using CvSU.Ais.Desktop.ViewModels;

namespace CvSU.Ais.Desktop.Views;

public partial class CollectionsPage : ContentPage
{
    private readonly CollectionsViewModel _vm;
    private readonly AppHeaderViewModel _header;

    public CollectionsPage(CollectionsViewModel vm, AppHeaderViewModel header)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
        _header = header;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _header.CurrentArea = "collections";
        _vm.Activate();
        _vm.LoadCommand.Execute(null);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _vm.Deactivate();
    }
}
