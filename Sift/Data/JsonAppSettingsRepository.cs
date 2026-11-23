using System.Text.Json;
using System.Text.Json.Serialization;
using Sift.Models;

namespace Sift.Data;

public interface IAppSettingsRepository
{
    AppSettings Load();
    void Save(AppSettings settings);
}

public sealed class JsonAppSettingsRepository : IAppSettingsRepository
{
    public static string DefaultFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sift", "settings.json");
    private readonly string path;
    private readonly IJsonFileStore files;
    private bool loaded, blocked;
    private string? expectedJson;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public JsonAppSettingsRepository(string? path = null, IJsonFileStore? files = null)
    { this.path = Path.GetFullPath(path ?? DefaultFilePath); this.files = files ?? new JsonFileStore(flushToDisk: true); }

    private string? Read()
    {
        try { return files.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public AppSettings Load()
    {
        if (blocked) throw new IOException("The settings store is read-only after an earlier error. The file is preserved.");
        try
        {
            string? json = Read();
            var settings = json is null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(json, Options)
                ?? throw new JsonException("Settings cannot be a null JSON value.");
            Validate(settings);
            expectedJson = json; loaded = true;
            return settings;
        }
        catch { blocked = true; throw; }
    }
    public void Save(AppSettings settings)
    {
        if (blocked) throw new IOException("The settings file could not be read or has changed. It was not overwritten.");
        if (!loaded) Load();
        Validate(settings);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            if (Read() != expectedJson) throw new IOException("The settings file was changed by another process. Its current contents are preserved.");
            files.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = JsonSerializer.Serialize(settings, Options);
            files.WriteNewText(temporary, json); created = true;
            files.ReplaceFile(temporary, path); expectedJson = json;
        }
        catch { blocked = true; throw; }
        finally { if (created) files.DeleteIfExists(temporary); }
    }
    private static void Validate(AppSettings settings)
    {
        if (settings.Version != 1 || (settings.StartHidden && (!settings.CloseToTray || !settings.StartWithWindows))
            || new[] { settings.OwnedStartupCommand, settings.PendingStartupCommand }.Any(s => s is not null && !Sift.Services.WindowsStartupService.IsSiftCommand(s)))
            throw new JsonException("The settings file contains invalid or unsupported values.");
    }
}
