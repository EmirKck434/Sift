using Sift.Services;

namespace Sift.Tests;

// No windows or file operations. Exercises the same consent gate used by MainForm.
internal static class ExitConfirmationTests
{
    public static void Run(Action<bool, string> check)
    {
        var guard = new ExitConfirmationGuard();
        int prompts = 0;
        bool Ask(bool answer) { prompts++; return answer; }
        check(guard.Confirm(false, () => Ask(false)) && prompts == 0,
            "No unsaved changes: exit without prompting");
        check(!guard.Confirm(true, () => Ask(false)) && prompts == 1,
            "No rejects exit");
        check(guard.Confirm(true, () => Ask(true)) && prompts == 2,
            "A later Yes permits exit after an earlier cancellation");

        int nestedPrompts = 0;
        bool approved = guard.Confirm(true, () =>
        {
            check(!guard.Confirm(true, () => { nestedPrompts++; return true; }),
                "A reentrant exit cannot open a second prompt");
            check(!guard.Confirm(false, () => true),
                "A reentrant clean exit cannot bypass an active prompt");
            return false;
        });
        check(!approved && nestedPrompts == 0, "Nested exit leaves the outer cancellation intact");

        bool exceptionReported = false;
        try { guard.Confirm(true, () => throw new InvalidOperationException("Simulated dialog failure.")); }
        catch (InvalidOperationException) { exceptionReported = true; }
        check(exceptionReported, "A confirmation failure is propagated instead of granting consent");
        check(!guard.Confirm(true, () => false), "Confirmation failure releases the gate for a safe retry");
        check(guard.Confirm(true, () => true), "A retry can be explicitly approved");
        int before = prompts;
        check(guard.Confirm(false, () => Ask(false)) && prompts == before,
            "Cleared unsaved state does not cause another prompt");
    }
}
