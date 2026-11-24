using System.Text.Json;
using Sift.Data;
using Sift.Forms;
using Sift.Models;
using Sift.Services;

namespace Sift.Tests;

internal static class SettingsBootstrapTests
{
    public static async Task Run(Action<bool, string> check)
    {
        await ConstructorAndAdmission(check);
        await SlowBootstrap(check);
        await FailureModes(check);
        await PendingIntent(check);
        await ExitCancellation(check);
        await RenderUsesCache(check);
    }

    private static async Task ConstructorAndAdmission(Action<bool, string> check)
    {
        var repository = new ProbeRepository(new AppSettings());
        var startup = new WindowsStartupService(new ProbeStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe"));
        var service = new AppSettingsService(repository, startup);
        check(repository.Loads == 0 && service.InitializationState == SettingsInitializationState.Uninitialized,
            "Settings constructor performs no disk I/O");
        check((await service.SavePreferencesAsync(true, true, false)).Status == SettingsWriteStatus.Rejected,
            "Save is rejected before authoritative bootstrap");
        check((await service.RememberTrayNoticeAsync()).Status == SettingsWriteStatus.Rejected,
            "Tray persistence is rejected before authoritative bootstrap");
        var first = service.InitializeAsync();
        check(ReferenceEquals(first, service.InitializeAsync()), "Duplicate bootstrap reuses one worker");
        await first;
        check(service.InitializationState == SettingsInitializationState.Ready && service.IsInitialized,
            "Successful bootstrap publishes authoritative Settings");
    }

    private static async Task SlowBootstrap(Action<bool, string> check)
    {
        var repository = new ProbeRepository(new AppSettings()) { Delay = true };
        var service = new AppSettingsService(repository, new WindowsStartupService(new ProbeStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        var task = service.InitializeAsync();
        check(!task.IsCompleted && service.IsInitializing, "Slow bootstrap does not block the caller");
        repository.Release();
        await task;
        check(service.IsInitialized, "Slow bootstrap reaches Ready after worker completion");
    }

    private static async Task FailureModes(Action<bool, string> check)
    {
        var corrupt = new ProbeRepository(new AppSettings()) { Failure = new JsonException("corrupt") };
        var corruptService = new AppSettingsService(corrupt, new WindowsStartupService(new ProbeStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await corruptService.InitializeAsync();
        check(corruptService.InitializationState == SettingsInitializationState.Failed && corruptService.IsReadOnly,
            "Corrupt Settings enter Failed read-only state");
        var denied = new ProbeRepository(new AppSettings()) { Failure = new UnauthorizedAccessException("denied") };
        var deniedService = new AppSettingsService(denied, new WindowsStartupService(new ProbeStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await deniedService.InitializeAsync();
        check(deniedService.InitializationState == SettingsInitializationState.Failed && deniedService.IsReadOnly,
            "Access-denied Settings enter Failed read-only state");
    }

    private static async Task PendingIntent(Action<bool, string> check)
    {
        var pending = new AppSettings { PendingStartupCommand = "\"C:\\Sift\\Sift.exe\" --startup" };
        var service = new AppSettingsService(new ProbeRepository(pending), new WindowsStartupService(new ProbeStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await service.InitializeAsync();
        check(service.InitializationState == SettingsInitializationState.Uncertain && service.IsReadOnly,
            "Pending startup intent remains uncertain and read-only");
        check((await service.SavePreferencesAsync(false, false, false)).Status == SettingsWriteStatus.Rejected,
            "Uncertain bootstrap cannot write defaults over pending intent");
    }

    private static async Task ExitCancellation(Action<bool, string> check)
    {
        var repository = new ProbeRepository(new AppSettings()) { Delay = true };
        var service = new AppSettingsService(repository, new WindowsStartupService(new ProbeStartupStore(), () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        var first = service.InitializeAsync();
        service.SuspendForExit();
        repository.Release();
        await first;
        service.ResumeAfterCancelledExit();
        var second = service.InitializeAsync();
        check(service.IsInitialized && ReferenceEquals(first, second) && repository.Loads == 1,
            "Cancelled Exit keeps the completed bootstrap without starting a second worker");
        check((await service.SavePreferencesAsync(false, false, false)).Succeeded,
            "Cancelled Exit reopens admission after authoritative bootstrap");
    }

    private static async Task RenderUsesCache(Action<bool, string> check)
    {
        var store = new ProbeStartupStore();
        var service = new AppSettingsService(new ProbeRepository(new AppSettings()), new WindowsStartupService(store, () => Path.Combine(Path.GetTempPath(), "Sift.exe")));
        await service.InitializeAsync();
        int reads = store.Reads;
        using var control = new SettingsControl(service);
        check(store.Reads == reads, "SettingsControl.Render uses cached startup status");
        check(service.StartupStatusRevision > 0 && service.StartupStatus() == service.StartupStatusText,
            "Startup status cache has a published revision");
    }

    private sealed class ProbeRepository(AppSettings value) : IAppSettingsRepository
    {
        private readonly ManualResetEventSlim release = new(false);
        public int Loads;
        public bool Delay;
        public Exception? Failure;
        public AppSettings Load()
        {
            Interlocked.Increment(ref Loads);
            if (Delay) release.Wait(TimeSpan.FromSeconds(10));
            if (Failure is not null) throw Failure;
            return value;
        }
        public void Save(AppSettings settings) => value = settings;
        public void Release() => release.Set();
    }

    private sealed class ProbeStartupStore : IStartupRegistrationStore
    {
        public int Reads;
        public string? Read() { Interlocked.Increment(ref Reads); return null; }
        public void Replace(string? expected, string? command) { }
    }
}
