using CvSU.Ais.Desktop.ViewModels;

namespace CvSU.Ais.Desktop.Views;

public partial class DvWorkspacePage : ContentPage
{
    private readonly DvWorkspaceViewModel _vm;
    private readonly AppHeaderViewModel _header;

    public DvWorkspacePage(DvWorkspaceViewModel vm, AppHeaderViewModel header)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
        _header = header;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _header.CurrentArea = "vouchers";
        _vm.RefreshCommand.Execute(null);
    }
}
