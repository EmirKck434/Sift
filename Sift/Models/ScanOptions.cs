namespace Sift.Models;

public sealed record ScanOptions(bool ShowHidden = false, bool IncludeSubfolders = false);
public sealed record ScanResult(List<FileItem> Files, int SkippedItems);
