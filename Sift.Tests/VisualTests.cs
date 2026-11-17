using Sift.Forms;
using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void CaptureVisual(Form form, string path)
    {
        files.EnsureOwnedPath(path);
        if (!form.Visible)
        {
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
        }
        PrepareLayout(form);
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        files.WriteArtifact(path, stream => bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png));
    }
}
