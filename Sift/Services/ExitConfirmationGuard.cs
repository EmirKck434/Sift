namespace Sift.Services;

// UI-thread gate: nested message loops must not open a second discard prompt.
public sealed class ExitConfirmationGuard
{
    private bool confirming;

    public bool Confirm(bool hasUnsavedChanges, Func<bool> askUser)
    {
        if (confirming) return false;
        if (!hasUnsavedChanges) return true;
        confirming = true;
        try { return askUser(); }
        finally { confirming = false; }
    }
}
