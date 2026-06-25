using CommunityToolkit.Mvvm.ComponentModel;
using CvSU.Ais.Desktop.Services;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>One role checkbox in the "Acting as" editor, bound directly to the Session so a
/// tester can grant/drop a role to satisfy Segregation of Duties between workflow steps.</summary>
public sealed class RoleToggle(Session session, string role) : ObservableObject
{
    public string Role => role;

    public bool IsOn
    {
        get => session.HasRole(role);
        set
        {
            if (value == session.HasRole(role)) return;
            session.SetRole(role, value);
            OnPropertyChanged();
        }
    }
}
