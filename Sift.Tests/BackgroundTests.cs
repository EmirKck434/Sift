using System.Text.Json;
using Sift.Data;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static partial class Program
{
    private static void TestBackground(string root)
    {
        Check(AppLifecyclePolicy.Decide(CloseReason.UserClosing, false, true, false, false) == AppCloseIntent.Exit, "Default X exits");
        Check(AppLifecyclePolicy.Decide(CloseReason.UserClosing, true, true, false, false) == AppCloseIntent.Hide, "Opt-in X hides");
        Check(AppLifecyclePolicy.Decide(CloseReason.UserClosing, true, false, false, false) == AppCloseIntent.Exit, "Missing tray cannot hide window");
        Check(AppLifecyclePolicy.Decide(CloseReason.UserClosing, true, true, true, false) == AppCloseIntent.WaitForDialog, "Modal confirmation prevents hiding");
        Check(AppLifecyclePolicy.Decide(CloseReason.WindowsShutDown, true, true, true, true) == AppCloseIntent.SystemShutdown, "Windows shutdown is never converted to hide/wait");
        Check(AppLifecyclePolicy.Decide(CloseReason.ApplicationExitCall, true, true, false, false) == AppCloseIntent.Exit, "Explicit application exit cannot become hide");
        TestBackgroundSettings(root);
        TestStartupOwnership(root);
        TestBackgroundShutdown(root).GetAwaiter().GetResult();
        TestPauseResume(root).GetAwaiter().GetResult();
        TestSingleInstance();
    }
    private static IAppSettingsRepository Preferences(string path) => new JsonAppSettingsRepository(path, files.CreateJsonFileStore());
    private static void TestBackgroundSettings(string root)
    {
        string folder = files.CreateDirectory(Path.Combine(root, "background-settings")).FullName;
        string path = Path.Combine(folder, "settings.json");
        var repo = Preferences(path);
        Check(repo.Load() == new AppSettings() && !files.FileExists(path), "Missing settings use defaults without creating a file");
        repo.Save(new AppSettings { CloseToTray = true });
        var loaded = Preferences(path).Load();
        Check(loaded.CloseToTray && !loaded.StartWithWindows && !loaded.StartHidden, "Settings persist without auto-starting anything");
        string broken = Path.Combine(folder, "broken.json"); files.WriteAllText(broken, "{broken");
        var invalid = Preferences(broken);
        Throws<JsonException>(() => invalid.Load(), "Corrupt settings rejected");
        Throws<IOException>(() => invalid.Save(new()), "Corrupt settings cannot be overwritten with defaults");
        Check(files.ReadAllText(broken) == "{broken", "Original corrupt bytes retained");
        var fake = new FakeStartupStore();
        var readOnly = new AppSettingsService(Preferences(broken), new(fake, () => Path.Combine(root, "Sift.exe")));
        readOnly.InitializeAsync().GetAwaiter().GetResult();
        Check(readOnly.IsReadOnly && !readOnly.Current.CloseToTray && !readOnly.Current.StartWithWindows, "Corrupt settings fail closed");
        Throws<IOException>(() => readOnly.SavePreferences(true, true, true), "Read-only settings block registry changes");
        Check(fake.Writes == 0, "Corrupt settings cause zero startup writes");
        var stale = Preferences(path); stale.Load(); files.WriteAllText(path, "{}");
        Throws<IOException>(() => stale.Save(new()), "External settings edit prevents replacement");
        Check(files.ReadAllText(path) == "{}", "External settings content preserved");
        var denied = new JsonAppSettingsRepository(Path.Combine(folder, "denied.json"), new DeniedSettingsStore(files.CreateJsonFileStore()));
        Throws<UnauthorizedAccessException>(() => denied.Load(), "Unreadable settings are not missing settings");
        Throws<IOException>(() => denied.Save(new()), "Unreadable settings cannot be reset");
    }
    private static void TestStartupOwnership(string root)
    {
        string folder = files.CreateDirectory(Path.Combine(root, "startup-receipts")).FullName;
        string path = Path.Combine(folder, "settings.json");
        string executable = Path.Combine(root, "application", "Sift.exe"); // Only text in a fake registry, never an executable.
        var fake = new FakeStartupStore();
        var startup = new WindowsStartupService(fake, () => executable);
        var service = new AppSettingsService(Preferences(path), startup);
        service.InitializeAsync().GetAwaiter().GetResult();
        Check(fake.Writes == 0, "Reading preferences/startup status does not register startup");
        service.SavePreferences(true, true, true);
        Check(fake.Value == "\"" + executable + "\" --startup" && service.Current.StartHidden, "Quoted owned startup command registered after explicit Save");
        Check(Preferences(path).Load().OwnedStartupCommand == fake.Value, "Startup ownership receipt persisted");
        executable = Path.Combine(root, "moved-application", "Sift.exe");
        int writes = fake.Writes;
        Check(service.StartupStatus().Contains("outdated") && fake.Writes == writes, "Moved path detected without silent repair");
        service.SavePreferences(true, true, false);
        Check(fake.Value == startup.Command(), "Explicit Save repairs only an owned old command");
        service.SavePreferences(false, false, false);
        Check(fake.Value is null && !service.Current.StartWithWindows, "Disable removes only owned startup value");
        fake.Value = "foreign command";
        string before = files.ReadAllText(path); writes = fake.Writes;
        Throws<IOException>(() => service.SavePreferences(true, true, false), "Foreign startup value cannot be adopted/overwritten");
        Check(fake.Value == "foreign command" && fake.Writes == writes && files.ReadAllText(path) == before, "Foreign value and settings untouched");

        foreach (bool afterWrite in new[] { false, true })
        {
            string failurePath = Path.Combine(folder, "failure-" + afterWrite + ".json");
            var failing = new FakeStartupStore { Fail = true, FailAfterWrite = afterWrite };
            var registration = new WindowsStartupService(failing, () => executable);
            var settings = new AppSettingsService(Preferences(failurePath), registration);
            settings.InitializeAsync().GetAwaiter().GetResult();
            Throws<IOException>(() => settings.SavePreferences(true, true, false), "Startup failure surfaces to UI");
            Check(settings.IsReadOnly && Preferences(failurePath).Load().PendingStartupCommand == registration.Command(), "Interrupted registry operation retains intent receipt");
            failing.Fail = false; writes = failing.Writes;
            var reopened = new AppSettingsService(Preferences(failurePath), registration);
            reopened.InitializeAsync().GetAwaiter().GetResult();
            Check(failing.Writes == writes, "Restart never silently repairs registry");
            Check(reopened.IsReadOnly && reopened.InitializationState == SettingsInitializationState.Uncertain,
                "Restart keeps incomplete startup intent read-only for explicit review");
            Check(failing.Value is not null, "Restart never silently changes pending startup registration");
        }
    }
    private static async Task TestBackgroundShutdown(string root)
    {
        var fixture = MoveFixture(root, "exit-pending.pdf");
        var queued = MoveFixture(root, "exit-queued.pdf");
        var history = files.HistoryRepository(files.HistoryPath("exit-pending.json"));
        var coordinator = new FileOperationCoordinator();
        using var reached = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var store = new MoveStoreProbe(files.CreateMoveStore()) { BeforeMove = (_, _) =>
        { reached.Set(); if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Shutdown barrier timeout"); } };
        var move = Task.Run(() => new FileMoveService(store, history, coordinator).Execute(Approved(fixture.SourceFolder, fixture.Item)));
        try
        {
            await WaitAutomatic(() => reached.IsSet, "Move reaches verified commit boundary");
            coordinator.BeginShutdown(); coordinator.BeginShutdown();
            var idle = coordinator.WaitForIdleAsync();
            Check(!idle.IsCompleted, "Exit cannot pass operation gate while native move/history may still be running");
            var rejected = new FileMoveService(files.CreateMoveStore(), history, coordinator).Execute(Approved(queued.SourceFolder, queued.Item));
            Check(rejected.MovedCount == 0 && files.FileExists(queued.Item.SourcePath), "Shutdown rejects queued/new move without touching its source");
            release.Set();
            var result = await move.WaitAsync(TimeSpan.FromSeconds(15)); await idle.WaitAsync(TimeSpan.FromSeconds(15));
            Check(result.MovedCount == 1 && files.FileExists(fixture.Item.DestinationPath), "Active committed move is not falsely reported as cancelled");
            using var session = history.Open();
            Check(session.Entries.Single().State == FileHistoryState.Moved, "Exit wait includes completed durable history record");
        }
        finally { release.Set(); }
    }
    private static async Task TestPauseResume(string root)
    {
        string source = files.CreateDirectory(Path.Combine(root, "tray-source")).FullName;
        string target = files.CreateDirectory(Path.Combine(root, "tray-target")).FullName;
        string storage = files.CreateDirectory(Path.Combine(root, "tray-rules")).FullName;
        var rules = files.RuleRepository(Path.Combine(storage, "rules.json")); rules.Save([Rule(target)]);
        var history = files.HistoryRepository(files.HistoryPath("tray-history.json"));
        var coordinator = new FileOperationCoordinator();
        await using var controller = new AutomaticOrganizationController(rules, history, coordinator);
        controller.SetFolder(source);
        Check(controller.Progress.State == AutomaticState.Stopped && !await controller.StartAsync(false), "Window/controller initialization and refused confirmation never start watching");
        Check(await controller.StartAsync(true), "Explicit start creates watch session");
        await controller.PauseAsync();
        string old = Path.Combine(source, "arrived-while-paused.pdf"); files.WriteAllText(old, "must become baseline");
        Check(controller.CanResume && !await controller.StartAsync(false, resume: true), "Resume requires confirmation");
        Check(await controller.StartAsync(true, resume: true), "Resume creates new initial inventory");
        await Task.Delay(8200);
        Check(files.FileExists(old) && !files.FileExists(Path.Combine(target, Path.GetFileName(old))), "Files arriving while paused are not bulk-moved on Resume");
        await controller.PauseAsync();
        var changed = Rule(target); changed.Name = "changed rules"; rules.Save([changed]);
        try { await controller.StartAsync(true, resume: true); throw new Exception("Changed rules resumed without restart"); }
        catch (InvalidOperationException) { Check(controller.Progress.State == AutomaticState.Stopped, "Changed rules invalidate Resume"); }
        controller.RequestShutdown();
        Check(!await controller.StartAsync(true), "Closing controller cannot start a new session");
    }
    private static void TestSingleInstance()
    {
        string product = "Sift.Tests." + Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceService(product);
        using var signalled = new ManualResetEventSlim(); primary.Listen(() => signalled.Set());
        using var secondary = new SingleInstanceService(product);
        Check(primary.IsPrimary && !secondary.IsPrimary, "Same-user second instance cannot own the product mutex, even on same thread");
        Check(secondary.SignalExisting() && signalled.Wait(TimeSpan.FromSeconds(3)), "Second instance sends only activation signal");
    }
    private sealed class FakeStartupStore : IStartupRegistrationStore
    {
        public string? Value;
        public int Writes;
        public bool Fail, FailAfterWrite;
        public string? Read() => Value;
        public void Replace(string? expected, string? command)
        {
            Writes++;
            if (Value != expected) throw new IOException("Concurrent fake change");
            if (Fail && !FailAfterWrite) throw new IOException("Fake access denial before write");
            Value = command;
            if (Fail) throw new IOException("Fake interruption after write");
        }
    }
    private sealed class DeniedSettingsStore(IJsonFileStore inner) : IJsonFileStore
    {
        public string ReadAllText(string path) => throw new UnauthorizedAccessException("Fake settings access denial");
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void WriteNewText(string path, string text) => inner.WriteNewText(path, text);
        public void ReplaceFile(string source, string destination) => inner.ReplaceFile(source, destination);
        public void DeleteIfExists(string path) => inner.DeleteIfExists(path);
    }
}
