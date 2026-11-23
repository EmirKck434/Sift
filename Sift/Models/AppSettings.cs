namespace Sift.Models;

public sealed record AppSettings
{
    public int Version { get; init; } = 1;
    public bool CloseToTray { get; init; }
    public bool StartWithWindows { get; init; }
    public bool StartHidden { get; init; }
    public bool TrayNoticeShown { get; init; }
    // Kayıt defteri yazısından önce niyet saklanır; kesintide yabancı kayıt sahiplenilmez.
    public string? OwnedStartupCommand { get; init; }
    public string? PendingStartupCommand { get; init; }
}
