using System.Reflection;
using System.Runtime.InteropServices;

namespace Sift;

internal static class AppVersion
{
    private static string Information => typeof(AppVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "Unknown";

    internal static string Display
    {
        get
        {
            string[] parts = Information.Split('+', 2);
            string platform = $"Windows {RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
            if (parts.Length < 2) return $"{UiText.Version} {parts[0]} • {platform}";
            string revision = parts[1].Split('.')[0];
            bool isCommit = revision.Length >= 7 && revision.All(Uri.IsHexDigit);
            string commit = isCommit ? $" • {UiText.Commit} {revision[..Math.Min(7, revision.Length)]}" : "";
            string dirty = parts[1].Split('.').Contains("dirty", StringComparer.Ordinal) ? " • " + UiText.ModifiedBuild : "";
            return $"{UiText.Version} {parts[0]} • {platform}{commit}{dirty}";
        }
    }
}
