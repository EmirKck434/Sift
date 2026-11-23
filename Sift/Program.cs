namespace Sift;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        UiText.UseEnglishUi();
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        ApplicationConfiguration.Initialize();
        try
        {
            bool startup = args.SequenceEqual(new[] { "--startup" });
            if (args.Length != 0 && !startup) throw new ArgumentException("Unsupported Sift startup option.");
            using var instance = new Services.SingleInstanceService();
            if (!instance.IsPrimary)
            {
                if (!instance.SignalExisting()) Sift.Forms.AppDialog.Show("Sift is already running for this user. It may be starting or running in another session.", "Sift");
                return;
            }
            using var context = new SiftApplicationContext(startupLaunch: startup, instance: instance);
            Application.Run(context);
        }
        catch (Exception ex) { Sift.Forms.AppDialog.Show("Sift could not start or continue. Check History at the next launch for operation results.\n" + ex.Message, "Sift", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }    
}
