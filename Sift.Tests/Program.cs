using Sift.Models;

namespace Sift.Tests;

// Gruplar derleme sırasında seçilir; varsayılan ikilide UI/reflection/ACL kodu bulunmaz.
internal static partial class Program
{
    private static int passed;
    private static TestWorkspace files = null!;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0)
        {
            Console.Error.WriteLine("Çalışma zamanı grup seçeneği yok. Grubu TestGroup proje özelliğiyle seçin; docs/testler.md dosyasına bakın.");
            return 2;
        }
        try
        {
            files = TestWorkspace.Create();
            string root = files.Root;
#if TEST_PERMISSIONS
            TestPermissions(root);
            const string group = "Permissions";
#elif TEST_UI || TEST_VISUAL
            ApplicationConfiguration.Initialize();
            TestScanning(root);
            TestEditor(root);
            TestRulesControl(root);
            RulesLoadUiTests.Run(Check);
            RulesSaveUiTests.Run(Check);
            RulesNotificationUiTests.Run(Check);
            RuleEditorResponsivenessTests.Run(Check);
            RuleEditorLifecycleTests.Run(Check);
            AutomaticPreparationTests.Run(Check);
            TestLegacyEditor(root);
            TestScanUi(root);
            TestSortingUi(root);
            TestEditorLayout(root);
            TestRulePriority(root);
            TestPreviewUi(root);
            TestMoveUi(root);
            TestUndoHistoryUi(root);
            TestBackgroundUi(root);
#if TEST_VISUAL
            const string group = "Visual";
#else
            const string group = "Ui";
#endif
#else
            TestWorkspaceGuards(root);
            TestMatching(root);
            TestJson(root);
            RulesProtectionTests.Run(Check);
            RulesLoadTests.Run(Check);
            RulesDispatchTests.Run(Check);
            RulesSaveTests.Run(Check);
            ExitConfirmationTests.Run(Check);
            MoveResultReliabilityTests.Run(Check);
            MovePathPolicyTests.Run(Check);
            TestMultipleValues(root);
            TestLegacyJson(root);
            TestSorting();
            TestScanning(root);
            TestPreview(root);
            TestPriorityPersistence(root);
            TestFileMoves(root);
            TestUndo(root);
            TestAutomaticOrganization(root);
            TestBackground(root);
            SettingsResponsivenessTests.Run(Check).GetAwaiter().GetResult();
            SettingsBootstrapTests.Run(Check).GetAwaiter().GetResult();
            const string group = "Logic";
#endif
            Console.WriteLine($"PASS [{group}]: {passed} assertions. Temporary workspace: {root}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        passed++;
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { passed++; return; }
        throw new Exception(message);
    }

    private static OrganizationRule Rule(string root) => new()
    {
        Name = "PDF dekontları", TargetFolder = root, Extension = "pdf"
    };
}
