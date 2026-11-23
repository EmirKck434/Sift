using Microsoft.Win32;

namespace Sift.Services;

// Otomatik testler Registry yerine bu küçük sözleşmenin bellekteki uygulamasını kullanır.
public interface IStartupRegistrationStore
{
    string? Read();
    void Replace(string? expected, string? command);
}

public sealed class UserStartupRegistrationStore : IStartupRegistrationStore
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Sift.FileOrganizer";
    public string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: false);
        object? value = key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return null;
        if (value is not string text || key!.GetValueKind(ValueName) != RegistryValueKind.String)
            throw new IOException("The Sift startup entry has an unexpected registry value type. It was not changed.");
        return text;
    }
    public void Replace(string? expected, string? command)
    {
        if (Read() != expected) throw new IOException("The startup entry changed concurrently. It was not overwritten.");
        if (command is null)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (Read() != expected) throw new IOException("The startup entry changed. It was not deleted.");
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        else
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
            if (Read() != expected) throw new IOException("The startup entry changed. It was not overwritten.");
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
    }
}

public sealed class WindowsStartupService(IStartupRegistrationStore? store = null, Func<string>? executable = null)
{
    private readonly IStartupRegistrationStore store = store ?? new UserStartupRegistrationStore();
    private readonly Func<string> executable = executable ?? ProductionExecutable;
    public string? Read() => store.Read();
    public void Replace(string? expected, string? command) => store.Replace(expected, command);
    public string Command()
    {
        string file = executable();
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\") || file.Contains('"') || file.Contains('\r') || file.Contains('\n'))
            throw new IOException("A trusted full path to Sift.exe could not be determined.");
        string command = "\"" + Path.GetFullPath(file) + "\" --startup";
        if (command.Length > 260) throw new IOException("The Windows startup command exceeds the 260-character limit.");
        if (!IsSiftCommand(command)) throw new IOException("The startup command can contain only Sift.exe and --startup.");
        return command;
    }
    public static bool IsSiftCommand(string command)
    {
        const string suffix = "\" --startup";
        if (!command.StartsWith('"') || !command.EndsWith(suffix, StringComparison.Ordinal) || command.Length > 260) return false;
        string path = command[1..^suffix.Length];
        return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && path.IndexOfAny(Path.GetInvalidPathChars()) < 0
            && !path.Contains('"') && !path.Contains('\r') && !path.Contains('\n')
            && Path.GetFileName(path).Equals("Sift.exe", StringComparison.OrdinalIgnoreCase);
    }
    private static string ProductionExecutable()
    {
        string? process = Environment.ProcessPath;
        string expected = Path.ChangeExtension(typeof(WindowsStartupService).Assembly.Location, ".exe");
        if (process is null || !Path.GetFullPath(process).Equals(expected, StringComparison.OrdinalIgnoreCase) || !File.Exists(expected))
            throw new IOException("Windows startup can be configured only when running Sift.exe directly. A dotnet or test launcher cannot be registered.");
        return expected;
    }
}
