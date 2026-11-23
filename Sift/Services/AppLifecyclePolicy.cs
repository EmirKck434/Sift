namespace Sift.Services;

public enum AppCloseIntent { Hide, Exit, SystemShutdown, WaitForDialog }

// Pencere oluşturmadan test edilebilen kapanış kararı.
public static class AppLifecyclePolicy
{
    public static AppCloseIntent Decide(CloseReason reason, bool closeToTray, bool trayReady, bool modal, bool exiting)
    {
        if (reason == CloseReason.WindowsShutDown) return AppCloseIntent.SystemShutdown;
        if (exiting || reason != CloseReason.UserClosing || !closeToTray || !trayReady) return AppCloseIntent.Exit;
        return modal ? AppCloseIntent.WaitForDialog : AppCloseIntent.Hide;
    }
}
