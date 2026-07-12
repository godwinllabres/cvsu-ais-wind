namespace CvSU.Ais.Desktop;

public partial class AppShell : Shell
{
	public AppShell()
	{
		InitializeComponent();

		// Pushed routes off the workspace (GoToAsync("…") / ".." to return).
		Routing.RegisterRoute("new", typeof(Views.DvFormPage));
		Routing.RegisterRoute("edit", typeof(Views.DvFormPage));
		Routing.RegisterRoute("reports", typeof(Views.ReportsPage));
		Routing.RegisterRoute("budget", typeof(Views.BudgetPage));
		Routing.RegisterRoute("collections", typeof(Views.CollectionsPage));
		Routing.RegisterRoute("reportpreview", typeof(Views.ReportPreviewPage));
	}
}
