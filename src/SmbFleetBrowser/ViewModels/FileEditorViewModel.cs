using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SmbFleetBrowser.Models;
using SmbFleetBrowser.Services;

namespace SmbFleetBrowser.ViewModels;

/// <summary>
/// Backs the in-app text editor used to change config files on the remote share. The text is read once, edited
/// locally, and written back with the original encoding, BOM and line endings.
/// </summary>
public partial class FileEditorViewModel : ViewModelBase
{
    private readonly IRemoteFileSession _files;
    private RemoteTextDocument? _document;
    private string _originalText = string.Empty;

    public FileEditorViewModel(IRemoteFileSession files, SmbFileItemViewModel entry)
    {
        _files = files;
        FilePath = entry.FullPath;
        FileName = entry.Name;
    }

    public string FilePath { get; }
    public string FileName { get; }

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "Loading…";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isLoaded;

    public bool HasUnsavedChanges => IsLoaded && !string.Equals(Text, _originalText, StringComparison.Ordinal);

    /// <summary>True once a save has written to the share; the host window uses it to decide whether to reload the listing.</summary>
    public bool SavedAnyChange { get; private set; }

    public bool CanSave => IsLoaded && !IsBusy;

    public string WindowTitle => HasUnsavedChanges
        ? $"{FileName}* — remote edit"
        : $"{FileName} — remote edit";

    public string EncodingLabel => _document?.EncodingDisplay ?? "—";
    public string FormatLabel => _document is null
        ? "—"
        : $"{_document.EncodingDisplay} · {_document.LineEndingDisplay} · {FormatSize(_document.SizeBytes)}";

    /// <summary>Raised when the editor wants a yes/no answer (discarding changes, reloading).</summary>
    public event Func<string, string, Task<bool>>? RequestConfirm;

    partial void OnTextChanged(string value) => RaiseDirtyState();

    partial void OnIsLoadedChanged(bool value) => RaiseDirtyState();

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    private void RaiseDirtyState()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(CanSave));
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var document = await _files.ReadTextFileAsync(FilePath);
            _document = document;
            _originalText = document.Text;
            Text = document.Text;
            IsLoaded = true;
            OnPropertyChanged(nameof(EncodingLabel));
            OnPropertyChanged(nameof(FormatLabel));
            StatusMessage = document.Text.Length == 0
                ? "File is empty."
                : $"Loaded {FormatSize(document.SizeBytes)} · {document.EncodingDisplay} · {document.LineEndingDisplay}";
        }
        catch (Exception ex)
        {
            _document = null;
            IsLoaded = false;
            OnPropertyChanged(nameof(EncodingLabel));
            OnPropertyChanged(nameof(FormatLabel));
            StatusMessage = $"Cannot open this file: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            RaiseDirtyState();
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_document is null)
        {
            StatusMessage = "Nothing to save — the file has not been loaded.";
            return;
        }

        if (!HasUnsavedChanges)
        {
            StatusMessage = "No changes to save.";
            return;
        }

        IsBusy = true;
        try
        {
            await _files.WriteTextFileAsync(_document, Text);
            _originalText = Text;
            SavedAnyChange = true;
            StatusMessage = $"Saved {FileName} to the share.";
            OnPropertyChanged(nameof(FormatLabel));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            RaiseDirtyState();
        }
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        if (HasUnsavedChanges && RequestConfirm is not null)
        {
            var discard = await RequestConfirm(
                "Discard changes?",
                $"\"{FileName}\" has unsaved changes. Reloading replaces them with the copy on the share.");
            if (!discard)
            {
                return;
            }
        }

        await LoadAsync();
        StatusMessage = $"Reloaded {FileName} from the share.";
    }

    /// <summary>Used by the window before closing; false means "keep editing".</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!HasUnsavedChanges || RequestConfirm is null)
        {
            return true;
        }

        return await RequestConfirm(
            "Discard changes?",
            $"\"{FileName}\" has unsaved changes that have not been written to the share. Close without saving?");
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{size:0.#} {units[unit]}";
    }
}
