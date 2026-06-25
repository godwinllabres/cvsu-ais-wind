using CvSU.Ais.Desktop.ViewModels;

namespace CvSU.Ais.Desktop.Views;

[QueryProperty(nameof(EditName), "name")]
public partial class DvFormPage : ContentPage
{
    private readonly DvFormViewModel _vm;

    public DvFormPage(DvFormViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    // Set by the "edit?name=…" route; absent for the "new" route (create mode).
    public string? EditName
    {
        set
        {
            if (!string.IsNullOrEmpty(value))
                _ = _vm.LoadForEditAsync(Uri.UnescapeDataString(value));
        }
    }
}
