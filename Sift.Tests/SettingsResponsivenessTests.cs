using Sift.Data;
using Sift.Models;
using Sift.Services;
using Sift.Forms;
using System.Reflection;

namespace Sift.Tests;

internal static class SettingsResponsivenessTests
{
    public static async Task Run(Action<bool, string> check)
    {
        await TestSaveAndTraySerialization(check);
        await TestFailuresAndRecovery(check);
        await TestNotificationIsolation(check);
        await TestDispatchRecovery(check);
        await TestExitDrainBoundary(check);
        await TestStartupStatusAccess(check);
    }

    private static async Task TestSaveAndTraySerialization(Action<bool, string> check)
    {
        var repository = new RecordingRepository(new AppSettings());
        var startupStore = new MemoryStartupStore();
        var startup = new WindowsStartupService(startupStore, () => Path.Combine(Path.GetTempPath(), "Sift.exe"));
        var service = new AppSettingsService(repository, startup);
        await service.InitializeAsync();
        repository.Delay = true;
        Task<SettingsWriteResult> first = service.SavePreferencesAsync(true, true, false);
        Task<SettingsWriteResult> duplicate = service.SavePreferencesAsync(false, false, false);
        check((await duplicate).Status == SettingsWriteStatus.Rejected, "Settings duplicate writes are rejected without a waiter");
        check(!first.IsCompleted, "Slow settings persistence remains asynchronous");
        repository.Release();
        check((await first).Succeeded, "Settings snapshot persists after worker completion");
        check(repository.Saves == 2 && repository.History.Count == 2, "Intent and final JSON writes are both recorded");
        check(repository.History[0].PendingStartupCommand is not null && repository.History[0].OwnedStartupCommand is null,
            "Pending startup intent is written before registry completion");
        check(repository.History[1].OwnedStartupCommand is not null && repository.History[1].PendingStartupCommand is null,
            "Final settings record clears pending intent after registry completion");
        var tray = service.RememberTrayNoticeAsync();
        check((await tray).Succeeded, "Tray notification persistence shares the settings gate");
        check(repository.Saves == 3 && repository.History.Count == 3, "Tray notification creates exactly one additional JSON write");
        check(repository.History[^1].TrayNoticeShown && repository.History[^1].CloseToTray && repository.History[^1].StartWithWindows,
            "Tray persistence preserves existing Settings preferences");
        check(service.Current.TrayNoticeShown && service.Current.CloseToTray && service.Current.StartWithWindows,
            "Current Settings matches the persisted final record");
    }

    private static async Task TestFailuresAndRecovery(Action<bool, string> check)
    {
        var firstFailureRepo = new RecordingRepository(new AppSettings()) { FailAtSave = 1 };
        var firstStore = new MemoryStartupStore();
        var firstService = new AppSettingsService(firstFailureRepo, new WindowsStartupService(firstStore, () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await firstService.InitializeAsync();
        var first = await firstService.SavePreferencesAsync(true, true, false);
        check(first.Status == SettingsWriteStatus.Uncertain && firstStore.Writes == 0, "First JSON failure prevents registry changes");
        check(firstService.IsReadOnly, "First JSON failure enters read-only protection");

        var registryFailureRepo = new RecordingRepository(new AppSettings());
        var registryStore = new MemoryStartupStore { Fail = true };
        var registryService = new AppSettingsService(registryFailureRepo, new WindowsStartupService(registryStore, () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await registryService.InitializeAsync();
        var registry = await registryService.SavePreferencesAsync(true, true, false);
        check(registry.Status == SettingsWriteStatus.Uncertain && registryStore.Writes == 1, "Registry failure is not reported as success");
        check(registryService.IsReadOnly, "Registry failure enters read-only protection");
        var retry = await registryService.SavePreferencesAsync(false, false, false);
        check(retry.Status == SettingsWriteStatus.Rejected && registryStore.Writes == 1, "Uncertain persistence rejects retry without rollback or repetition");

        var finalFailureRepo = new RecordingRepository(new AppSettings()) { FailAtSave = 2 };
        var finalStore = new MemoryStartupStore();
        var finalService = new AppSettingsService(finalFailureRepo, new WindowsStartupService(finalStore, () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await finalService.InitializeAsync();
        var final = await finalService.SavePreferencesAsync(true, true, false);
        check(final.Status == SettingsWriteStatus.Uncertain && finalStore.Value is not null, "Registry side effect plus final JSON failure is uncertain");
        check(finalService.IsReadOnly, "Partial persistence keeps the service read-only");
    }

    private static async Task TestNotificationIsolation(Action<bool, string> check)
    {
        var repository = new RecordingRepository(new AppSettings());
        var service = new AppSettingsService(repository, new WindowsStartupService(new MemoryStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await service.InitializeAsync();
        bool secondCalled = false;
        service.Changed += (_, _) => throw new InvalidOperationException("subscriber failure");
        service.Changed += (_, _) => secondCalled = true;
        var result = await service.SavePreferencesAsync(true, false, false);
        check(result.Succeeded, "Notification failure does not change successful persistence");
        SpinWait.SpinUntil(() => secondCalled, TimeSpan.FromSeconds(2));
        check(secondCalled, "A failing Changed subscriber does not block later subscribers");
        check(service.Current.CloseToTray && repository.History.Count == 2, "Notification isolation preserves the authoritative Settings state");
    }

    private static async Task TestDispatchRecovery(Action<bool, string> check)
    {
        var throwing = new RecordingRepository(new AppSettings());
        var throwingService = new AppSettingsService(throwing, new WindowsStartupService(new MemoryStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await throwingService.InitializeAsync();
        throwingService.AttachOwnerContext(new ThrowingContext());
        var result = await throwingService.SavePreferencesAsync(true, false, false);
        check(result.Succeeded && !throwingService.IsWriting, "Post exception does not leave settings busy");
        check(throwingService.Current.CloseToTray, "Post exception preserves completed persistence");
        var rejected = await throwingService.SavePreferencesAsync(false, false, false);
        check(rejected.Succeeded, "Admission reopens after a lost UI callback");

        var dropped = new RecordingRepository(new AppSettings());
        var droppedService = new AppSettingsService(dropped, new WindowsStartupService(new MemoryStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await droppedService.InitializeAsync();
        droppedService.AttachOwnerContext(new DroppingContext());
        var droppedResult = await droppedService.SavePreferencesAsync(true, false, false);
        check(droppedResult.Succeeded && !droppedService.IsWriting, "Dropped callback does not change worker completion");
        check(droppedService.Current.CloseToTray, "Dropped callback cannot erase the authoritative Settings state");
    }

    private static async Task TestExitDrainBoundary(Action<bool, string> check)
    {
        var repository = new RecordingRepository(new AppSettings()) { Delay = true };
        var service = new AppSettingsService(repository, new WindowsStartupService(new MemoryStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await service.InitializeAsync();
        var save = service.SavePreferencesAsync(true, false, false);
        var drain = service.WaitForIdleAsync();
        check(!drain.IsCompleted, "Settings drain waits for the active worker");
        service.SuspendForExit();
        check((await service.SavePreferencesAsync(false, false, false)).Status == SettingsWriteStatus.Rejected,
            "Exit admission rejects new settings writes");
        repository.Release();
        await drain;
        check(drain.IsCompleted && (await save).Succeeded, "Settings drain completes after final JSON write");
        service.ResumeAfterCancelledExit();
        check((await service.SavePreferencesAsync(false, false, false)).Succeeded,
            "Cancelled exit reopens settings admission");
    }

    private static async Task TestStartupStatusAccess(Action<bool, string> check)
    {
        var store = new ThreadRecordingStartupStore();
        var service = new AppSettingsService(new RecordingRepository(new AppSettings()),
            new WindowsStartupService(store, () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await service.InitializeAsync();
        using var settings = new SettingsControl(service);
        var render = typeof(SettingsControl).GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic)!;
        render.Invoke(settings, null);
        check(store.ReadThreads.Count > 0 && store.ReadThreads.All(id => id == Environment.CurrentManagedThreadId),
            "StartupStatus reads are observed on the UI thread");
    }

    private sealed class RecordingRepository(AppSettings initial) : IAppSettingsRepository
    {
        private readonly ManualResetEventSlim release = new(false);
        private AppSettings value = initial;
        public bool Delay;
        public int Saves;
        public int FailAtSave;
        public List<AppSettings> History { get; } = [];
        public AppSettings Load() => value;
        public void Save(AppSettings settings)
        {
            if (Delay) release.Wait(TimeSpan.FromSeconds(10));
            Saves++;
            if (FailAtSave == Saves) throw new IOException("Controlled settings write failure");
            value = settings; History.Add(settings);
        }
        public void Release() => release.Set();
    }

    private sealed class MemoryStartupStore : IStartupRegistrationStore
    {
        public string? Value;
        public int Writes;
        public bool Fail;
        public string? Read() => Value;
        public void Replace(string? expected, string? command)
        {
            Writes++;
            if (Value != expected) throw new IOException("Concurrent startup change");
            Value = command;
            if (Fail) throw new IOException("Controlled startup write failure");
        }
    }

    private sealed class ThrowingContext : SynchronizationContext
    { public override void Post(SendOrPostCallback d, object? state) => throw new InvalidOperationException("dispatch failure"); }
    private sealed class DroppingContext : SynchronizationContext
    { public override void Post(SendOrPostCallback d, object? state) { } }
    private sealed class ThreadRecordingStartupStore : IStartupRegistrationStore
    {
        public List<int> ReadThreads { get; } = [];
        public string? Read() { ReadThreads.Add(Environment.CurrentManagedThreadId); return null; }
        public void Replace(string? expected, string? command) { }
    }
}
