using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.ViewModels;

public partial class SmbFileItemViewModel : ViewModelBase
{
    private static readonly IBrush FolderBrush = new SolidColorBrush(Color.Parse("#1A1A1A"));
    private static readonly IBrush FileBrush = new SolidColorBrush(Color.Parse("#1A1A1A"));
    private static readonly IBrush GlyphFolderBrush = new SolidColorBrush(Color.Parse("#0067C0"));
    private static readonly IBrush GlyphFileBrush = new SolidColorBrush(Color.Parse("#8A8A8A"));

    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public bool IsShare { get; init; }
    public long? SizeBytes { get; init; }
    public DateTimeOffset? ModifiedUtc { get; init; }

    public string Glyph => IsShare ? "⊞" : IsDirectory ? "▸" : "·";
    public IBrush GlyphBrush => IsDirectory ? GlyphFolderBrush : GlyphFileBrush;
    public IBrush NameBrush => IsDirectory ? FolderBrush : FileBrush;

    public string TypeLabel => IsShare ? "SHARE" : IsDirectory ? "DIR" : "FILE";

    public string SizeDisplay => IsDirectory || SizeBytes is null
        ? "—"
        : FormatSize(SizeBytes.Value);

    public string ModifiedDisplay => ModifiedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";

    public static SmbFileItemViewModel FromEntry(SmbFileEntry entry) => new()
    {
        Name = entry.Name,
        FullPath = entry.FullPath,
        IsDirectory = entry.IsDirectory,
        IsShare = entry.IsShare,
        SizeBytes = entry.SizeBytes,
        ModifiedUtc = entry.ModifiedUtc
    };

    public SmbFileEntry ToEntry() => new()
    {
        Name = Name,
        FullPath = FullPath,
        IsDirectory = IsDirectory,
        IsShare = IsShare,
        SizeBytes = SizeBytes,
        ModifiedUtc = ModifiedUtc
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
