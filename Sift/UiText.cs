using System.Globalization;

namespace Sift;

// Shared UI vocabulary. Data keys, enum values and user-entered text are not localized here.
internal static class UiText
{
    internal static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("en-US");
    internal static void UseEnglishUi()
    {
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
        // Keep CurrentCulture unchanged: regional number input and data processing
        // must not change merely because the interface language changes.
    }
    internal const string Yes = "Yes";
    internal const string No = "No";
    internal const string Ok = "OK";
    internal const string Files = "Files";
    internal const string Rules = "Rules";
    internal const string Preview = "Preview";
    internal const string History = "History";
    internal const string Settings = "Settings";
    internal const string AutoOrganize = "Auto Organize";
    internal const string Start = "Start";
    internal const string Stop = "Stop";
    internal const string Pause = "Pause";
    internal const string Resume = "Resume";
    internal const string Open = "Open";
    internal const string Exit = "Exit Sift";
    internal const string Save = "Save";
    internal const string SaveSettings = "Save Settings";
    internal const string Cancel = "Cancel";
    internal const string Undo = "Undo";
    internal const string UndoSelected = "Undo Selected";
    internal const string Reload = "Reload";
    internal const string ReloadHistory = "Reload History";
    internal const string MoveFiles = "Move Files";
    internal const string GeneratePreview = "Generate Preview";
    internal const string StopRemaining = "Stop Remaining";
    internal const string ChooseFolder = "Choose Folder";
    internal const string Browse = "Browse…";
    internal const string SourceFolder = "Source Folder";
    internal const string DestinationFolder = "Destination Folder";
    internal const string FileName = "File Name";
    internal const string Extension = "Extension";
    internal const string Extensions = "Extensions";
    internal const string Size = "Size";
    internal const string LastModified = "Last Modified";
    internal const string Status = "Status";
    internal const string Details = "Details";
    internal const string NewRule = "New Rule";
    internal const string EditRule = "Edit Rule";
    internal const string RuleName = "Rule Name";
    internal const string Active = "Active";
    internal const string Inactive = "Inactive";
    internal const string Moved = "Moved";
    internal const string Undone = "Undone";
    internal const string Failed = "Failed";
    internal const string Skipped = "Skipped";
    internal const string Waiting = "Waiting";
    internal const string Stopped = "Stopped";
    internal const string Automatic = "Automatic";
    internal const string Manual = "Manual";
    internal const string NoMatch = "No Matching Rule";
    internal const string Conflict = "Conflict";
    internal const string LastMoveResults = "Last Move Results";
    internal const string PreviewPlan = "Preview Plan";
    internal const string NoFolder = "No folder selected";
    internal const string AboutSift = "About Sift";
    internal const string Version = "Version";
    internal const string Commit = "Commit";
    internal const string ModifiedBuild = "Modified source build";

    // Win32Exception.Message can follow the Windows display language instead of .NET UI culture.
    // Keep the numeric diagnostic and original inner exception; show an English explanation.
    internal static string WindowsError(int code) => code switch
    {
        2 => "The file was not found.",
        3 => "The path was not found.",
        5 => "Access is denied.",
        32 => "The operation conflicts with an open file or folder handle.",
        80 or 183 => "The destination already exists.",
        87 => "Windows rejected an invalid parameter.",
        112 => "There is not enough space on the disk.",
        _ => "Windows could not complete the operation."
    };
}
