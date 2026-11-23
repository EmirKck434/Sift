namespace Sift.Forms;

internal static class AppIcon
{
    internal static Icon Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("Sift.Resources.Sift.ico")
            ?? throw new IOException("The Sift application icon could not be found.");
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }
}
