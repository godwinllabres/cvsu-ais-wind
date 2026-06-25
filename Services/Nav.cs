namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// Single switch for Shell navigation animation. MAUI has no one framework property that turns
/// off <em>all</em> Shell animations, so we route every navigation through here: flip
/// <see cref="Animate"/> once to enable/disable page-transition animations app-wide.
///
/// Default is OFF — the stock Shell transition feels sluggish on desktop. Set
/// <c>Nav.Animate = true</c> (e.g. in MauiProgram) to turn it back on everywhere.
/// </summary>
public static class Nav
{
    public static bool Animate { get; set; }

    public static Task GoAsync(string route) => Shell.Current.GoToAsync(route, Animate);
}
