using CommunityToolkit.Mvvm.ComponentModel;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.ViewModels;

public partial class SmbFileItemViewModel : ViewModelBase
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public long? SizeBytes { get; init; }
    public DateTimeOffset? ModifiedUtc { get; init; }

    public string TypeLabel => IsDirectory ? "Folder" : "File";

    public string SizeDisplay => IsDirectory || SizeBytes is null
        ? "—"
        : FormatSize(SizeBytes.Value);

    public string ModifiedDisplay => ModifiedUtc?.ToLocalTime().ToString("g") ?? "—";

    public static SmbFileItemViewModel FromEntry(SmbFileEntry entry) => new()
    {
        Name = entry.Name,
        FullPath = entry.FullPath,
        IsDirectory = entry.IsDirectory,
        SizeBytes = entry.SizeBytes,
        ModifiedUtc = entry.ModifiedUtc
    };

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{size:0.##} {units[unit]}";
    }
}
