using Sift.Data;
using Sift.Forms;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    // Yalnızca Ui/Visual derlemelerine dahil edilir. Üretim registry deposu kullanılmaz.
    private static void TestBackgroundUi(string root)
    {
        string folder = files.CreateDirectory(Path.Combine(root, "background-ui")).FullName;
        var registration = new FakeStartupStore();
        var preferences = new AppSettingsService(Preferences(Path.Combine(folder, "settings.json")),
            new WindowsStartupService(registration, () => Path.Combine(root, "Sift.exe")));
        preferences.InitializeAsync().GetAwaiter().GetResult();
        using var form = new Form { Size = new Size(850, 650) };
        var settings = new SettingsControl(preferences); form.Controls.Add(settings);
        form.Show(); Application.DoEvents();
        var boxes = WalkBackgroundControls(settings).OfType<CheckBox>().ToArray();
        Check(boxes.Length == 3 && boxes.All(c => !c.Checked), "Background options default to off");
        boxes[0].Checked = true; boxes[1].Checked = true; boxes[2].Checked = true;
        WalkBackgroundControls(settings).OfType<Button>().Single(b => b.Text == "Save Settings").PerformClick();
        Check(preferences.Current.CloseToTray && preferences.Current.StartHidden && registration.Writes == 1,
            "Dark Espresso settings preserve checkbox/events and use fake startup storage only");
        form.Hide();
        Check(preferences.Current.CloseToTray, "Hiding a view does not reset preferences");
        form.Show(); form.Close();
    }
    private static IEnumerable<Control> WalkBackgroundControls(Control root)
    {
        yield return root;
        foreach (Control child in root.Controls) foreach (var control in WalkBackgroundControls(child)) yield return control;
    }
}
