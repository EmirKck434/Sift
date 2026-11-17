namespace Sift.Models;

public sealed class FileItem
{
    public string FullPath { get; init; } = "";
    public string Location => Path.GetDirectoryName(FullPath) ?? "";
    public required string Name { get; init; }
    public required string Extension { get; init; }
    public long SizeInBytes { get; init; }
    public DateTime LastModified { get; init; }

    public string DisplaySize => SizeInBytes >= 1024 * 1024
        ? $"{SizeInBytes / (1024d * 1024):N2} MB"
        : $"{SizeInBytes / 1024d:N2} KB";
}
